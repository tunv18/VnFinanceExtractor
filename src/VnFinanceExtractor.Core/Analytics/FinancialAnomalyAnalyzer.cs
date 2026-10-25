using System.Globalization;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

public sealed record FinancialFinding(string Code, string Group, string Severity, string Message, string Fields,
    string Observed, string Expected, string Difference, string Sources);
public sealed record FinancialReview(int ChecksPerformed, int ChecksSkipped, IReadOnlyList<FinancialFinding> Findings)
{
    public int Alerts => Findings.Count(x => x.Severity is "Sai lệch cần đối chiếu" or "Cần theo dõi");
    public string Summary => $"{ChecksPerformed} phép kiểm tra đã thực hiện; {ChecksSkipped} chưa đủ cơ sở; {Alerts} điểm cần đối chiếu/theo dõi";
}

/// <summary>Factual arithmetic and financial signals, not an audit opinion or a fraud detector.</summary>
public static class FinancialAnomalyAnalyzer
{
    public static FinancialReview Analyze(MarketSummaryItem input, MarketSummaryItem? previous = null)
    {
        try { return AnalyzeCore(input, previous); }
        catch (OverflowException)
        {
            return new(0, 1, [new("INPUT_RANGE", "Chất lượng dữ liệu", "Sai lệch cần đối chiếu",
                "Số hoặc hệ số đơn vị vượt phạm vi tính decimal. Kiểm tra OCR/đơn vị; không tính tiếp hoặc coi báo cáo đã hợp lệ.", "", "", "", "",
                input.BalanceSheetSource + " | " + input.IncomeStatementSource + " | " + input.CashFlowSource)]);
        }
    }

    private static FinancialReview AnalyzeCore(MarketSummaryItem input, MarketSummaryItem? previous)
    {
        var m = VerifiedFinancialData.Snapshot(input);
        var prior = previous == null ? null : VerifiedFinancialData.Snapshot(previous);
        var findings = new List<FinancialFinding>(); int done = 0, skipped = 0;
        bool specialized = FinancialRatioCalculator.UsesSpecialFinancialStatements(m);
        string SourceOf(MarketSummaryItem item, string statement)
        {
            string path = statement == "BS" ? item.BalanceSheetSource : statement == "IS" ? item.IncomeStatementSource : item.CashFlowSource;
            if (path.Length > 0) return path;
            int count = VerifiedFinancialData.Evidence(item, statement).SupplementarySources.Count;
            return count == 0 ? "" : $"{count} ô bổ sung có provenance; xem nguồn từng ô của {item.Ticker}/{item.PeriodLabel}/{statement}";
        }
        string Source(string statement) => SourceOf(m, statement);
        decimal? Value(MarketSummaryItem item, string field) => (decimal?)typeof(MarketSummaryItem).GetProperty(field)!.GetValue(item);
        bool Ready(string statement, params string[] fields)
        {
            var e = VerifiedFinancialData.Evidence(m, statement);
            return Source(statement).Length > 0 && e.UnitMultiplier > 0 && e.Scope is "Hợp nhất" or "Riêng lẻ"
                && fields.All(f => VerifiedFinancialData.Has(e, f) && Value(m, f).HasValue);
        }
        static string Number(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);
        // Half of the least significant recorded unit for each operand; this is an explicit rounding bound,
        // not a chosen percentage threshold. Cross-statement comparisons convert it to VND.
        static decimal HalfQuantum(decimal value)
        {
            int scale = (decimal.GetBits(value)[3] >> 16) & 0xff;
            decimal quantum = 1m; for (int i = 0; i < scale; i++) quantum /= 10m;
            return quantum / 2m;
        }
        void Identity(string code, string statement, string formula, string result, params (string Field, decimal Sign)[] terms)
        {
            var fields = terms.Select(t => t.Field).Append(result).ToArray();
            if (!Ready(statement, fields)) { skipped++; return; }
            done++;
            decimal expected = terms.Sum(t => Value(m, t.Field)!.Value * t.Sign), observed = Value(m, result)!.Value;
            decimal tolerance = fields.Sum(f => HalfQuantum(Value(m, f)!.Value));
            if (Math.Abs(observed - expected) > tolerance)
                findings.Add(new(code, "Đẳng thức kế toán", "Sai lệch cần đối chiếu",
                    formula + $"; chênh lệch vượt biên làm tròn {Number(tolerance)} {VerifiedFinancialData.Evidence(m, statement).Unit}. Kiểm tra PDF/ánh xạ trước khi đánh giá doanh nghiệp.",
                    string.Join(", ", fields), Number(observed), Number(expected), Number(observed - expected), Source(statement)));
        }
        Identity("BS_TOTAL", "BS", "Tổng tài sản = tổng nguồn vốn", "TotalAssets", ("TotalResources", 1m));
        Identity("BS_FUNDING", "BS", "Tổng nguồn vốn = nợ phải trả + vốn chủ sở hữu", "TotalResources", ("Liabilities", 1m), ("Equity", 1m));
        if (!specialized)
        {
            Identity("BS_ASSETS", "BS", "Tổng tài sản = tài sản ngắn hạn + tài sản dài hạn", "TotalAssets", ("ShortTermAssets", 1m), ("LongTermAssets", 1m));
            Identity("IS_REVENUE", "IS", "Doanh thu thuần = doanh thu bán hàng - giảm trừ", "NetRevenue", ("GrossRevenue", 1m), ("RevenueDeductions", -1m));
            Identity("IS_GROSS", "IS", "Lợi nhuận gộp = doanh thu thuần - giá vốn", "GrossProfit", ("NetRevenue", 1m), ("CostOfGoodsSold", -1m));
            Identity("IS_TAX", "IS", "LNST = lợi nhuận trước thuế - thuế hiện hành - thuế hoãn lại", "ProfitAfterTax", ("ProfitBeforeTax", 1m), ("CurrentTaxExpense", -1m), ("DeferredTaxExpense", -1m));
        }
        else skipped += 4;
        Identity("CF_TOTAL", "CF", "LCTT thuần = CFO + CFI + CFF", "NetCashFlow", ("OperatingCashFlow", 1m), ("InvestingCashFlow", 1m), ("FinancingCashFlow", 1m));
        bool Compatible(StatementEvidence a, StatementEvidence b) => a.UnitMultiplier > 0 && b.UnitMultiplier > 0
            && a.Scope is "Hợp nhất" or "Riêng lẻ" && a.Scope == b.Scope
            && (a.ReportingFamily == FinancialReportingFamily.Unknown || b.ReportingFamily == FinancialReportingFamily.Unknown || a.ReportingFamily == b.ReportingFamily);
        if (Ready("BS", "CashAndEquivalents") && Ready("CF", "EndingCash") && Compatible(m.BalanceEvidence, m.CashFlowEvidence))
        {
            done++; decimal bs = m.CashAndEquivalents!.Value * m.BalanceEvidence.UnitMultiplier!.Value;
            decimal cf = m.EndingCash!.Value * m.CashFlowEvidence.UnitMultiplier!.Value;
            decimal bound = HalfQuantum(m.CashAndEquivalents.Value) * m.BalanceEvidence.UnitMultiplier.Value + HalfQuantum(m.EndingCash.Value) * m.CashFlowEvidence.UnitMultiplier.Value;
            if (Math.Abs(bs - cf) > bound) findings.Add(new("CASH_CROSS", "Đối chiếu chéo", "Sai lệch cần đối chiếu", "Tiền cuối kỳ LCTT khác tiền và tương đương tiền CĐKT sau quy đổi VNĐ.",
                "CashAndEquivalents, EndingCash", Number(cf), Number(bs), Number(cf - bs), Source("CF") + " | " + Source("BS")));
        }
        else skipped++;
        if (Ready("BS", "Equity"))
        {
            done++;
            if (m.Equity < 0) findings.Add(new("NEGATIVE_EQUITY", "Cấu trúc vốn", "Cần theo dõi", "Vốn chủ sở hữu âm tại ngày báo cáo; cần kiểm tra lỗ lũy kế và khả năng hoạt động liên tục.", "Equity", Number(m.Equity!.Value), "", "", Source("BS")));
        }
        else skipped++;
        bool annualFlows = m.Quarter == 0 && m.IncomeEvidence.PeriodBasis == "Năm" && m.CashFlowEvidence.PeriodBasis == "Năm";
        if (!specialized && annualFlows && Ready("IS", "ProfitAfterTax") && Ready("CF", "OperatingCashFlow") && Compatible(m.IncomeEvidence, m.CashFlowEvidence))
        {
            done++;
            if (m.ProfitAfterTax > 0 && m.OperatingCashFlow <= 0) findings.Add(new("PROFIT_WITHOUT_CASH", "Lợi nhuận và dòng tiền", "Cần theo dõi",
                "LNST năm dương nhưng CFO không dương. Đây là tín hiệu đối chiếu vốn lưu động, không phải kết luận gian lận.", "ProfitAfterTax, OperatingCashFlow",
                $"LNST={Number(m.ProfitAfterTax!.Value)} {m.IncomeEvidence.Unit}; CFO={Number(m.OperatingCashFlow!.Value)} {m.CashFlowEvidence.Unit}", "", "", Source("IS") + " | " + Source("CF")));
        }
        else skipped++;
        foreach (string field in new[] { "ShortTermReceivables", "Inventories" })
        {
            bool validPrior = prior != null && prior.Ticker.Equals(m.Ticker, StringComparison.OrdinalIgnoreCase) && prior.Year == m.Year - 1 && prior.Quarter == 0;
            bool verifiedPrior = validPrior && SourceOf(prior!, "BS").Length > 0 && SourceOf(prior!, "IS").Length > 0
                && Compatible(m.BalanceEvidence, prior.BalanceEvidence) && Compatible(m.IncomeEvidence, prior.IncomeEvidence)
                && prior.IncomeEvidence.PeriodBasis == "Năm" && VerifiedFinancialData.Has(prior.BalanceEvidence, field)
                && VerifiedFinancialData.Has(prior.IncomeEvidence, "NetRevenue") && prior.NetRevenue > 0 && Value(prior, field) > 0;
            if (!specialized && m.Quarter == 0 && m.IncomeEvidence.PeriodBasis == "Năm" && Ready("BS", field) && Ready("IS", "NetRevenue") && m.NetRevenue > 0 && verifiedPrior)
            {
                done++;
                decimal change = Value(m, field)!.Value * m.BalanceEvidence.UnitMultiplier!.Value / (Value(prior!, field)!.Value * prior!.BalanceEvidence.UnitMultiplier!.Value) - 1;
                decimal revenueChange = m.NetRevenue!.Value * m.IncomeEvidence.UnitMultiplier!.Value / (prior!.NetRevenue!.Value * prior.IncomeEvidence.UnitMultiplier!.Value) - 1;
                if (change > 0 && change > revenueChange) findings.Add(new("WORKING_CAPITAL_" + field, "Biến động cùng kỳ", "Cần theo dõi",
                    (field == "Inventories" ? "Hàng tồn kho" : "Phải thu ngắn hạn") + " tăng nhanh hơn doanh thu năm. Không dùng ngưỡng % tùy ý; cần xem cơ cấu khoản mục.", field + ", NetRevenue",
                    change.ToString("P2", CultureInfo.GetCultureInfo("vi-VN")), revenueChange.ToString("P2", CultureInfo.GetCultureInfo("vi-VN")), "",
                    Source("BS") + " | " + Source("IS") + " | " + SourceOf(prior!, "BS") + " | " + SourceOf(prior!, "IS")));
            }
            else skipped++;
        }
        int pending = m.BalanceEvidence.UnverifiedFields.Count + m.IncomeEvidence.UnverifiedFields.Count + m.CashFlowEvidence.UnverifiedFields.Count;
        if (pending > 0) findings.Add(new("UNVERIFIED_INPUTS", "Chất lượng dữ liệu", "Chưa đủ cơ sở", $"{pending} ô OCR/dữ liệu chưa xác minh không được dùng kiểm tra bất thường hoặc tính chỉ số.", "", "", "", "", ""));
        if (specialized) findings.Add(new("SECTOR_MODEL", "Biểu mẫu", "Chưa đủ cơ sở", "Áp dụng bộ đánh giá chuyên ngành; xem sheet Phan tich chuyen nganh để biết chỉ tiêu đã tính và dữ liệu còn thiếu. Không dùng mẫu sản xuất hoặc tự gán đạt ngưỡng pháp lý.", "", "", "", "", ""));
        return new(done, skipped, findings);
    }
}
