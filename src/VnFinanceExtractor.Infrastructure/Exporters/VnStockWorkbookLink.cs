using System.Data;
using System.Globalization;
using System.Text.Json;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Exporters;

/// <summary>Versioned Excel contract for tunv18/vn_stock_data_new, independent of human-facing column captions.</summary>
public static class VnStockWorkbookLink
{
    public const string Schema = "vnfinance-vnstock-excel-v1";
    public const string SheetName = "VnStock Link";

    public static DataTable Build(IEnumerable<MarketSummaryItem> source)
    {
        var items = source.Select(VerifiedFinancialData.Snapshot).ToArray();
        var histories = items.GroupBy(x => x.Ticker, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        var table = new DataTable();
        foreach (string name in new[] { "SchemaVersion", "Symbol", "Year", "Quarter", "PayloadJson" }) table.Columns.Add(name, name is "Year" or "Quarter" ? typeof(int) : typeof(string));
        foreach (var item in items)
        {
            var history = histories[item.Ticker];
            string json = BuildPayload(item, history);
            if (json.Length > 30_000) throw new InvalidDataException($"Dữ liệu liên kết {item.Ticker}/{item.PeriodLabel} vượt giới hạn ô Excel; chưa ghi đè file tổng hợp.");
            table.Rows.Add(Schema, item.Ticker.ToUpperInvariant(), item.Year, item.Quarter, json);
        }
        return table;
    }

    public static string BuildPayload(MarketSummaryItem item, IEnumerable<MarketSummaryItem> history)
    {
        var reports = history.Where(r => r.Ticker.Equals(item.Ticker, StringComparison.OrdinalIgnoreCase)).ToArray();
        var prior = reports.FirstOrDefault(x => x.Year == item.Year - 1 && x.Quarter == item.Quarter);
        var window = new FinancialAnalysisWindow(item, prior, reports);
        var ratios = FinancialRatioCalculator.ComputeSummary(item, prior);
        var sector = SectorFinancialAnalyzer.Evaluate(item, prior, reports);
        decimal? Safe(Func<decimal?> read) { try { return read(); } catch (OverflowException) { return null; } }
        decimal? Divide(decimal? n, decimal? d) => Safe(() => d > 0 ? n / d : null);
        decimal? Percent(decimal? value) => Safe(() => value * 100m);
        decimal? revenue = Safe(() => window.Flow("NetRevenue")), profit = Safe(() => window.Flow("ProfitAfterTax"));
        decimal? totalAssets = Safe(() => window.End("TotalAssets"));
        var family = SectorFinancialAnalyzer.Family(item);
        string? industry = !string.IsNullOrWhiteSpace(item.Industry) && !item.Industry.StartsWith("Chưa", StringComparison.Ordinal) ? item.Industry : family switch
        {
            FinancialReportingFamily.CreditInstitution => SectorFinancialAnalyzer.ProfileLabel(item),
            FinancialReportingFamily.Securities => "Chứng khoán", FinancialReportingFamily.Insurance => "Bảo hiểm",
            // Avoid "phi tài chính"/"NONFINANCIAL": the consumer matches those substrings as financial companies.
            FinancialReportingFamily.Corporate => "Corporate", _ => null
        };
        string scope = item.BalanceEvidence.Scope == "Hợp nhất" ? "Consolidated" : item.BalanceEvidence.Scope == "Riêng lẻ" ? "Separate" : "Unspecified";
        string Basis(StatementEvidence p) => p.PeriodBasis switch { "Năm" => "Annual", "Quý đơn lẻ" => "Quarterly", "Lũy kế" => "YTD", _ => "Unknown" };
        string Section(string statement) => statement == "BS" ? "CDKT" : statement == "IS" ? "KQKD" : "LCTT";
        string English(string field) => field switch
        {
            "TotalAssets" => "Total assets", "Equity" => "Owners equity", "NetRevenue" => "Net revenue",
            "ProfitAfterTax" => "Net profit after tax", "GrossProfit" => "Gross profit", "ShortTermAssets" => "Current assets",
            "ShortTermLiabilities" => "Current liabilities", "OperatingCashFlow" => "Net cash flows from operating activities",
            "LongTermDebt" => "Long term borrowings and finance lease liabilities", _ => field
        };
        var statements = new List<object>();
        foreach (var group in new[] { (Proof: item.BalanceEvidence, Kind: "BS"), (Proof: item.IncomeEvidence, Kind: "IS"), (Proof: item.CashFlowEvidence, Kind: "CF") }
            .GroupBy(x => x.Proof.Scope))
        {
            var lines = new List<object>();
            foreach (var (proof, kind) in group)
                foreach (string field in proof.Fields.OrderBy(x => x, StringComparer.Ordinal))
                {
                    var definition = FinancialFieldCatalog.Find(field);
                    if (definition?.Statement != kind) continue;
                    bool eps = field == "BasicEarningsPerShare";
                    bool known = VerifiedFinancialData.Has(proof, field) && proof.Values.ContainsKey(field) && proof.UnitMultiplier > 0
                        && proof.ReportingFamily != FinancialReportingFamily.Unknown && proof.Scope is "Hợp nhất" or "Riêng lẻ";
                    decimal? value = known ? Safe(() => proof.Values[field] * (eps ? 1m : proof.UnitMultiplier)) : null;
                    lines.Add(new { Statement = Section(kind), Code = proof.FieldCodes.GetValueOrDefault(field, "FIELD:" + field),
                        Name = definition.Label, EnglishName = English(field), Value = value, Unit = eps ? "VND_PER_SHARE" : "VND" });
                }
            if (lines.Count > 0)
                statements.Add(new { Symbol = item.Ticker.ToUpperInvariant(), item.Year, item.Quarter, Source = "VnFinanceExtractor",
                    Scope = group.Key == "Hợp nhất" ? "Consolidated" : group.Key == "Riêng lẻ" ? "Separate" : "Unspecified", Unit = "VND", Lines = lines,
                    IncomeBasis = Basis(item.IncomeEvidence), CashFlowBasis = Basis(item.CashFlowEvidence), AuditOpinion = item.AuditorOpinion });
        }
        var attempts = new List<string> { "Excel link v1: chỉ số từ dữ liệu đã xác minh; ngày công bố chưa có thì để null; không dùng ngày tải thay ngày công bố." };
        foreach (var proof in new[] { item.BalanceEvidence, item.IncomeEvidence, item.CashFlowEvidence })
            attempts.Add($"{proof.SourcePath} | {proof.Unit} | {proof.Scope} | {proof.PeriodBasis} | {proof.Fields.Count} trường, {proof.UnverifiedFields.Count} chưa xác minh");
        var payload = new Dictionary<string, object?>
        {
            ["Symbol"] = item.Ticker.ToUpperInvariant(), ["Year"] = item.Year.ToString(CultureInfo.InvariantCulture), ["Quarter"] = item.Quarter == 0 ? "Year" : "Q" + item.Quarter,
            ["Source"] = "VnFinanceExtractor", ["CompanyName"] = item.CompanyName, ["Exchange"] = item.Exchange, ["IndustryL1"] = industry,
            ["RevenueBillion"] = revenue / 1_000_000_000m, ["NetProfitBillion"] = profit / 1_000_000_000m,
            ["TotalAssetsBillion"] = totalAssets / 1_000_000_000m, ["LongTermDebtBillion"] = Safe(() => window.End("LongTermDebt")) / 1_000_000_000m,
            ["OperatingCashFlowBillion"] = Safe(() => window.Flow("OperatingCashFlow")) / 1_000_000_000m,
            ["Roe"] = Percent(Divide(profit, Safe(() => window.Average("Equity")))),
            ["Roa"] = Percent(Divide(profit, Safe(() => window.Average("TotalAssets")))),
            ["Eps"] = item.Quarter == 0 && item.IncomeEvidence.PeriodBasis == "Năm" && item.IncomeEvidence.UnitMultiplier > 0 && item.IncomeEvidence.Scope is "Hợp nhất" or "Riêng lẻ" && VerifiedFinancialData.Has(item.IncomeEvidence, "BasicEarningsPerShare") ? item.BasicEarningsPerShare : null,
            ["DebtToEquity"] = ratios["LiabilitiesToEquity"], ["DebtToAssets"] = Percent(ratios["LiabilitiesToAssets"]),
            ["CurrentRatio"] = ratios["CurrentRatio"], ["QuickRatio"] = ratios["QuickRatio"], ["FinancialLeverage"] = ratios["FinancialLeverage"],
            ["GrossMargin"] = Percent(Divide(Safe(() => window.Flow("GrossProfit")), revenue)), ["NetMargin"] = Percent(Divide(profit, revenue)),
            ["SectorIndicators"] = sector.Where(m => m.Value.HasValue && (m.Unit != "%" || Percent(m.Value).HasValue)).ToDictionary(m => m.Key, m => (object)new
            {
                Value = m.Unit == "%" ? Percent(m.Value) : m.Value, Unit = m.Unit == "%" ? "PERCENT_POINTS" : m.Unit == "lần" ? "RATIO" : m.Unit == "ngày" ? "DAYS" : m.Unit,
                Year = item.Year.ToString(CultureInfo.InvariantCulture), Quarter = item.Quarter == 0 ? "Year" : "Q" + item.Quarter,
                Source = "VnFinanceExtractor", Reference = m.Label + " | " + m.Formula + " | " + m.RuleBasis
            }),
            ["Roic"] = Percent(sector.FirstOrDefault(m => m.Key == "CORP_ROIC")?.Value),
            ["NplPct"] = Percent(sector.FirstOrDefault(m => m.Key == "BANK_NPL")?.Value),
            ["RevenueTtmBillion"] = item.Quarter > 0 ? revenue / 1_000_000_000m : null,
            ["NetProfitTtmBillion"] = item.Quarter > 0 ? profit / 1_000_000_000m : null,
            ["ReportBasis"] = item.Quarter == 0 ? "Annual" : "TTM", ["ReportingScope"] = scope,
            ["StatementHistory"] = statements, ["FinancialDataAttempts"] = attempts,
            ["FinancialStatus"] = revenue.HasValue || profit.HasValue || totalAssets.HasValue ? "Excel: có dữ liệu đã xác minh; xem đầu vào còn thiếu" : "Excel: kỳ đã lưu nhưng chưa đủ metadata/giá trị xác minh",
            // Market prices/shares, beta and F-score are not invented from accounting amounts.
            ["Pe"] = null, ["Pb"] = null, ["MarketCapBillion"] = null, ["Beta"] = null, ["SharesOutstanding"] = null,
            ["DividendYield"] = null, ["BookValue"] = null, ["FScore"] = null, ["HealthScore"] = null, ["FinancialReportPublishedAt"] = null
        };
        return JsonSerializer.Serialize(payload, FinancialJsonOptions.Snapshot);
    }
}
