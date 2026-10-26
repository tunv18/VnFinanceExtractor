using System.Globalization;
using System.Text.Json;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

public sealed record ResearchBrief(string Ticker, string Period, string Workflow, string LocalReport, string EvidenceJson);
public static class FinancialResearchBrief
{
    public static ResearchBrief Build(IEnumerable<MarketSummaryItem> inputs, string workflow, string question, ValuationAssumptions? valuation = null)
    {
        var reports = inputs.OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey).Select(VerifiedFinancialData.Snapshot).ToArray();
        if (reports.Length == 0) return new("", "", workflow, "Chưa có BCTC để phân tích. Cập nhật dữ liệu của mã đang chọn trước.", "{}");
        var latest = reports[0];
        var previous = reports.FirstOrDefault(x => x.Year == latest.Year - 1 && x.Quarter == latest.Quarter);
        var health = FinancialHealthAnalyzer.Assess(latest, previous, reports);
        var review = FinancialAnomalyAnalyzer.Analyze(latest, previous);
        var metrics = SectorFinancialAnalyzer.Evaluate(latest, previous, reports);
        var value = EnterpriseValuation.Calculate(latest, valuation);
        var evidencePeriods = reports.Take(4).Concat(previous == null ? [] : new[] { previous })
            .Concat(reports.Where(x => x.Quarter == 0).Take(2)).Distinct().Take(7).ToArray();
        var facts = new List<object>();
        foreach (var report in evidencePeriods)
            foreach (var field in FinancialFieldCatalog.Fields)
            {
                var evidence = VerifiedFinancialData.Evidence(report, field.Statement);
                var amount = (decimal?)typeof(MarketSummaryItem).GetProperty(field.Field)!.GetValue(report);
                if (!amount.HasValue || !VerifiedFinancialData.Has(evidence, field.Field) || field.Field != "BasicEarningsPerShare" && evidence.UnitMultiplier is not > 0) continue;
                string source = field.Statement == "BS" ? report.BalanceSheetSource : field.Statement == "IS" ? report.IncomeStatementSource : report.CashFlowSource;
                evidence.FieldCodes.TryGetValue(field.Field, out string? code);
                var row = evidence.Rows.FirstOrDefault(r => r.ItemCode == code);
                facts.Add(new { Id = "F" + (facts.Count + 1), report.Ticker, Period = report.PeriodLabel, field.Statement, field.Field, field.Label,
                    Value = amount, Unit = field.Field == "BasicEarningsPerShare" ? "VNĐ/CP" : evidence.Unit, UnitMultiplier = field.Field == "BasicEarningsPerShare" ? 1m : evidence.UnitMultiplier, evidence.Scope, evidence.PeriodBasis, SourceCode = code, Page = row?.SourcePage, Line = row?.SourceLineNumber, Source = source });
            }
        var bundle = new { Latest = new { latest.Ticker, latest.PeriodLabel, Family = SectorFinancialAnalyzer.ProfileLabel(latest), latest.ReportScope },
            Facts = facts, Health = health, Checks = review, SectorMetrics = metrics, Valuation = value, Assumptions = valuation == null ? null : new { valuation.InputSources, valuation.ValuationDate, valuation.DiscountMethod, valuation.ForecastYears,
                valuation.FinancialMethod, valuation.SustainableRoe, valuation.InitialForecastRoe, valuation.ForecastBookGrowth, valuation.TerminalGrowth,
                valuation.FcffMethod, valuation.ForecastGrowth, valuation.ExplicitFcffForecastBillions, valuation.CommonSharesMillions,
                PriceSource = valuation.PriceHistory?.Source, PriceSha256 = valuation.PriceHistory?.SourceSha256, PriceCount = valuation.PriceHistory?.Prices.Count },
            Limits = "Chỉ facts đã xác minh; không có số OCR/nguồn bảng còn chờ xác minh. Thiếu consensus, thị giá, guidance hoặc dữ liệu đồng ngành thì không kết luận beat/miss, đắt/rẻ hay xếp hạng. Không thay LNST mẹ bằng LNST toàn doanh nghiệp. Không thường niên hóa quý tùy tiện." };
        string reportText = $"{latest.Ticker} · {latest.PeriodLabel}\n{workflow}\nCâu hỏi: {question}\n\n{health.Status}\n{health.Detail}\n\nĐịnh giá\n{value.Model}: {(value.PriceVnd.HasValue ? value.PriceVnd.Value.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) + " VNĐ/CP" : value.Status)}\n{value.Formula}\n"
            + string.Join("\n", value.Missing.Select(x => "• " + x))
            + "\n\nChất lượng nguồn và dữ liệu còn thiếu\n" + string.Join("\n", review.Findings.Where(x => x.Severity is not ("Cần theo dõi" or "Sai lệch cần đối chiếu")).Select(x => "• " + x.Message))
            + "\n\nSố liệu nguồn đã xác minh\n" + (facts.Count == 0 ? "Chưa có ô đủ điều kiện sử dụng." : JsonSerializer.Serialize(facts, new JsonSerializerOptions { WriteIndented = true }))
            + "\n\nChế độ quy tắc và công thức xác định; chưa có diễn giải từ mô hình AI. Không có dữ liệu đồng ngành/consensus thì không tạo so sánh giả.";
        return new(latest.Ticker, latest.PeriodLabel, workflow, reportText, JsonSerializer.Serialize(bundle));
    }
}
