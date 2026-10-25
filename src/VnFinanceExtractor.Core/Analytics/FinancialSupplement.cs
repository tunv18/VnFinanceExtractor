using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

public sealed record FinancialSupplement(string Ticker, int Year, int Quarter, string Field, decimal Value,
    string Unit, decimal UnitMultiplier, string Scope, string PeriodBasis, string Provider, string Source, DateTime EnteredAtUtc,
    bool BasisConfirmed = false, string Currency = "VND", FinancialReportingFamily ReportingFamily = FinancialReportingFamily.Unknown);

public static class FinancialSupplementMerger
{
    public static string? Apply(MarketSummaryItem target, FinancialSupplement input)
    {
        var definition = FinancialFieldCatalog.Find(input.Field);
        if (definition == null) return "Không có ánh xạ chỉ tiêu đã xác minh";
        if (!input.Ticker.Equals(target.Ticker, StringComparison.OrdinalIgnoreCase) || input.Year != target.Year || input.Quarter != target.Quarter)
            return "Khác mã hoặc kỳ báo cáo";
        if (input.Currency != "VND") return "Chưa hỗ trợ ghép số liệu khác đồng tiền VNĐ";
        if (!input.BasisConfirmed || input.UnitMultiplier <= 0 || input.Scope is not ("Hợp nhất" or "Riêng lẻ") || string.IsNullOrWhiteSpace(input.Source))
            return "Thiếu xác nhận đơn vị/phạm vi/cơ sở số liệu và nguồn";
        string expectedBasis = definition.Statement == "BS" ? "Cuối kỳ" : input.Quarter == 0 ? "Năm" : input.PeriodBasis;
        if (definition.Statement != "BS" && input.Quarter == 0 && input.PeriodBasis != "Năm") return "BCTC năm cần cơ sở số liệu năm";
        if (expectedBasis is not ("Cuối kỳ" or "Năm" or "Quý đơn lẻ" or "Lũy kế")) return "Chưa xác minh quý đơn lẻ/lũy kế";
        var evidence = definition.Statement == "BS" ? target.BalanceEvidence : definition.Statement == "IS" ? target.IncomeEvidence : target.CashFlowEvidence;
        if (evidence.Scope is "Hợp nhất" or "Riêng lẻ" && evidence.Scope != input.Scope) return "Khác phạm vi báo cáo";
        if (evidence.PeriodBasis != "Chưa xác minh" && evidence.PeriodBasis != expectedBasis) return "Khác cơ sở kỳ hoặc quý/lũy kế";
        var sector = SectorFinancialCatalog.Fields.FirstOrDefault(f => f.Key == input.Field);
        if (sector != null && input.ReportingFamily != FinancialReportingFamily.Unknown && input.ReportingFamily != sector.Family)
            return "Chỉ tiêu và loại hình đã chọn không khớp";
        var incomingFamily = sector?.Family ?? input.ReportingFamily;
        if (incomingFamily != FinancialReportingFamily.Unknown && evidence.ReportingFamily != FinancialReportingFamily.Unknown && evidence.ReportingFamily != incomingFamily)
            return "Chỉ tiêu khác loại hình báo cáo; không ghép ngân hàng/chứng khoán/bảo hiểm";
        var property = typeof(MarketSummaryItem).GetProperty(input.Field);
        decimal factor = input.Field == "BasicEarningsPerShare" ? 1m : evidence.UnitMultiplier is > 0 ? evidence.UnitMultiplier.Value : input.UnitMultiplier;
        decimal normalized = input.Value * input.UnitMultiplier / factor;
        decimal? existing = property != null ? (decimal?)property.GetValue(target)
            : VerifiedFinancialData.Has(evidence, input.Field) && evidence.Values.TryGetValue(input.Field, out var amount) ? amount : null;
        if (existing is decimal present)
            return present == normalized ? null : "Xung đột với số đã xác minh; giữ nguyên dữ liệu gốc";
        property?.SetValue(target, normalized);
        if (incomingFamily != FinancialReportingFamily.Unknown) evidence.ReportingFamily = incomingFamily;
        if (input.Field != "BasicEarningsPerShare" && evidence.UnitMultiplier is not > 0) { evidence.UnitMultiplier = input.UnitMultiplier; evidence.Unit = input.Unit; }
        evidence.Scope = input.Scope; evidence.PeriodBasis = expectedBasis;
        if (evidence.ExtractionVersion == "legacy") evidence.ExtractionVersion = "manual-v1";
        evidence.Fields.Add(input.Field); evidence.UnverifiedFields.Remove(input.Field); evidence.Values[input.Field] = normalized;
        evidence.SupplementarySources[input.Field] = $"{input.Provider}: {input.Source} | {input.EnteredAtUtc:O} | {input.Unit} | {input.Scope} | {expectedBasis}";
        return null;
    }

    public static void ApplyToBatch(ReportBatch batch, IEnumerable<FinancialSupplement> inputs)
    {
        foreach (var group in inputs.Where(x => x.Ticker.Equals(batch.Ticker, StringComparison.OrdinalIgnoreCase)).GroupBy(x => (x.Year, x.Quarter)))
        {
            var bs = batch.BalanceSheets.FirstOrDefault(x => x.Year == group.Key.Year && x.Quarter == group.Key.Quarter);
            var income = batch.IncomeStatements.FirstOrDefault(x => x.Year == group.Key.Year && x.Quarter == group.Key.Quarter);
            var cash = batch.CashFlows.FirstOrDefault(x => x.Year == group.Key.Year && x.Quarter == group.Key.Quarter);
            var summary = FinancialStatementSnapshot.Create(batch.Ticker, group.Key.Year, group.Key.Quarter, bs, income, cash);
            foreach (var value in group) Apply(summary, value);
            void Update<T>(T statement, StatementEvidence evidence, List<BctcStandardRow> rows, string type)
            {
                foreach (var field in FinancialFieldCatalog.Fields.Concat(SectorFinancialCatalog.Fields.Select(f => new FinancialFieldDefinition(f.Key, f.Statement, "", f.Label)))
                    .Where(f => f.Statement == type && evidence.SupplementarySources.ContainsKey(f.Field)))
                {
                    var property = typeof(MarketSummaryItem).GetProperty(field.Field);
                    var amount = property != null ? (decimal?)property.GetValue(summary) : evidence.Values.TryGetValue(field.Field, out var raw) ? raw : (decimal?)null;
                    if (!amount.HasValue) continue;
                    typeof(T).GetProperty(field.Field)?.SetValue(statement, amount.Value);
                    bool knownCode = evidence.FieldCodes.TryGetValue(field.Field, out string? sourceCode);
                    var candidates = rows.Where(x => (!knownCode || x.ItemCode == sourceCode)
                        && FinancialStatementMapping.Find(type, x.ItemName, evidence.ReportingFamily)?.Field == field.Field).ToArray();
                    var row = rows.FirstOrDefault(x => x.ItemCode == "MANUAL:" + field.Field) ?? (candidates.Length == 1 ? candidates[0] : null);
                    if (row == null)
                    {
                        row = new() { RowIndex = rows.Count + 1, ItemCode = "MANUAL:" + field.Field, ItemName = field.Label, ReportType = type,
                            CurrentPeriod = amount, SourceText = evidence.SupplementarySources[field.Field] };
                        rows.Add(row);
                    }
                    // Preserve immutable source values/text. The confirmed canonical value has its own column.
                    row.ConfirmedValue = amount; row.ConfirmationSource = evidence.SupplementarySources[field.Field];
                }
            }
            if (summary.BalanceEvidence.Fields.Count > 0)
            {
                if (bs == null) { bs = new() { Ticker = batch.Ticker, Year = group.Key.Year, Quarter = group.Key.Quarter }; batch.BalanceSheets.Add(bs); }
                bs.Evidence = summary.BalanceEvidence; Update(bs, bs.Evidence, bs.StandardRows, "BS");
            }
            if (summary.IncomeEvidence.Fields.Count > 0)
            {
                if (income == null) { income = new() { Ticker = batch.Ticker, Year = group.Key.Year, Quarter = group.Key.Quarter }; batch.IncomeStatements.Add(income); }
                income.Evidence = summary.IncomeEvidence; Update(income, income.Evidence, income.StandardRows, "IS");
            }
            if (summary.CashFlowEvidence.Fields.Count > 0)
            {
                if (cash == null) { cash = new() { Ticker = batch.Ticker, Year = group.Key.Year, Quarter = group.Key.Quarter }; batch.CashFlows.Add(cash); }
                cash.Evidence = summary.CashFlowEvidence; Update(cash, cash.Evidence, cash.StandardRows, "CF");
            }
        }
    }
}
