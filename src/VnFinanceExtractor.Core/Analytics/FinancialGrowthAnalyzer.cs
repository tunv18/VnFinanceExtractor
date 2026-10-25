using System.Globalization;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

public sealed record GrowthCriteria(decimal MinRevenueGrowth = 0m, decimal MinProfitGrowth = 0m,
    bool RequirePositiveCfo = false, decimal? MinRoe = null)
{
    public void Validate()
    {
        if (MinRevenueGrowth < 0 || MinProfitGrowth < 0 || MinRoe < 0)
            throw new ArgumentOutOfRangeException(nameof(GrowthCriteria), "Ngưỡng tăng trưởng/ROE không được âm.");
    }
}

public sealed record FinancialObservation(string Group, string Message);

public sealed class GrowthAnalysis
{
    public int Index { get; set; }
    public string Ticker { get; init; } = "";
    public string CompanyName { get; init; } = "";
    public int Year { get; init; }
    public string Status { get; set; } = "Thiếu dữ liệu";
    public bool Passed => Status == "Đạt tiêu chí";
    public decimal? RevenueGrowth { get; init; }
    public decimal? ProfitGrowth { get; init; }
    public decimal? Roe { get; init; }
    public decimal? CfoToProfit { get; init; }
    public MarketSummaryItem? Current { get; init; }
    public MarketSummaryItem? Prior { get; init; }
    public List<string> Missing { get; } = [];
    public List<string> FailedRules { get; } = [];
    public List<FinancialObservation> Observations { get; } = [];
    public string GrowthBasis => RevenueGrowth.HasValue && ProfitGrowth.HasValue
        ? RevenueGrowth > 0 && ProfitGrowth > 0 ? "Doanh thu và LNST cùng tăng" : "Chưa tăng đồng thời DT và LNST"
        : Current?.ProfitAfterTax is > 0 && Prior?.ProfitAfterTax is <= 0 ? "Phục hồi lợi nhuận; không tính %" : "Chưa đủ cơ sở so sánh";
    public string CashAssessment => CfoToProfit.HasValue
        ? CfoToProfit < 0 ? "CFO âm khi có lãi" : CfoToProfit < 1 ? "CFO chưa bù đắp LNST" : "CFO bù đắp LNST"
        : "Chưa đủ cơ sở CFO/LNST";
    public string Reason => string.Join("; ", Missing.Concat(FailedRules));
    private static string Percent(decimal? value) => value?.ToString("P2", CultureInfo.GetCultureInfo("vi-VN")) ?? "—";
    public string RevenueGrowthText => Percent(RevenueGrowth);
    public string ProfitGrowthText => Percent(ProfitGrowth);
    public string RoeText => Percent(Roe);
    public string CfoToProfitText => CfoToProfit?.ToString("N2", CultureInfo.GetCultureInfo("vi-VN")) ?? "—";
}

/// <summary>Annual growth screening and factual observations from verified PDF fields. No prices, projections or fabricated inputs.</summary>
public static class FinancialGrowthAnalyzer
{
    public static List<GrowthAnalysis> Screen(IEnumerable<MarketSummaryItem> reports, IEnumerable<string> tickers,
        int year, GrowthCriteria criteria, DateTime asOf)
    {
        criteria.Validate();
        var grouped = reports.Where(r => r.Quarter == 0 && (r.Year == year || r.Year == year - 1))
            .GroupBy(r => r.Ticker.Trim().ToUpperInvariant()).ToDictionary(g => g.Key, g => g.ToArray());
        var output = new List<GrowthAnalysis>();
        foreach (string ticker in tickers.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim().ToUpperInvariant()).Distinct().Order())
        {
            grouped.TryGetValue(ticker, out var rows);
            rows ??= [];
            var current = rows.Where(r => r.Year == year).ToArray();
            var prior = rows.Where(r => r.Year == year - 1).ToArray();
            if (current.Length > 1 || prior.Length > 1)
            {
                var duplicate = new GrowthAnalysis { Ticker = ticker, CompanyName = ticker, Year = year };
                duplicate.Missing.Add("Trùng mã/năm; cần xác minh phạm vi và phiên bản trước khi so sánh");
                output.Add(duplicate); continue;
            }
            output.Add(Analyze(ticker, year, current.SingleOrDefault(), prior.SingleOrDefault(), criteria, asOf));
        }
        int index = 0;
        foreach (var result in output) result.Index = ++index;
        return output;
    }

    public static GrowthAnalysis Analyze(string ticker, int year, MarketSummaryItem? current, MarketSummaryItem? prior,
        GrowthCriteria criteria, DateTime asOf)
    {
        criteria.Validate();
        if (current != null) current = VerifiedFinancialData.Snapshot(current);
        if (prior != null) prior = VerifiedFinancialData.Snapshot(prior);
        if (year < 2000 || year > 2100) throw new ArgumentOutOfRangeException(nameof(year));
        bool completeYear = new DateTime(year, 12, 31) <= asOf.Date;
        bool currentIdentity = current?.Ticker.Equals(ticker, StringComparison.OrdinalIgnoreCase) == true && current.Year == year && current.Quarter == 0;
        bool priorIdentity = prior?.Ticker.Equals(ticker, StringComparison.OrdinalIgnoreCase) == true && prior.Year == year - 1 && prior.Quarter == 0;
        bool identity = current?.Ticker.Equals(ticker, StringComparison.OrdinalIgnoreCase) == true && current.Year == year && current.Quarter == 0
            && prior?.Ticker.Equals(ticker, StringComparison.OrdinalIgnoreCase) == true && prior.Year == year - 1 && prior.Quarter == 0;
        var ratios = currentIdentity && completeYear
            ? FinancialRatioCalculator.ComputeSummary(current!, identity ? prior : null) : null;
        bool currentSource = currentIdentity && completeYear && VerifiedIncome(current!);
        bool priorSource = priorIdentity && VerifiedIncome(prior!);
        bool comparable = identity && currentSource && priorSource && SameScope(current!.IncomeEvidence, prior!.IncomeEvidence)
            && new DateTime(year, 12, 31) <= asOf.Date;
        var result = new GrowthAnalysis
        {
            Ticker = ticker, CompanyName = current?.CompanyName ?? ticker, Year = year, Current = current, Prior = prior,
            RevenueGrowth = comparable ? ratios?["RevenueYoY"] : null,
            ProfitGrowth = comparable ? ratios?["ProfitYoY"] : null,
            Roe = currentSource ? ratios?["ROEAverage"] : null,
            CfoToProfit = currentSource && current != null && VerifiedCash(current) ? ratios?["CfoToProfit"] : null
        };
        if (new DateTime(year, 12, 31) > asOf.Date) result.Missing.Add("Năm tài chính chưa kết thúc tại ngày đánh giá");
        if (current == null) result.Missing.Add($"Chưa có BCTC năm {year}");
        if (prior == null) result.Missing.Add($"Chưa có BCTC so sánh năm {year - 1}");
        if (current != null && !currentSource) result.Missing.Add("KQKD hiện tại thiếu trường, nguồn PDF, đơn vị hoặc phạm vi đã xác minh");
        if (prior != null && !priorSource) result.Missing.Add("KQKD năm trước thiếu trường, nguồn PDF, đơn vị hoặc phạm vi đã xác minh");
        if (current != null && prior != null && !identity) result.Missing.Add("Mã/năm/kỳ không khớp yêu cầu so sánh năm");
        if (identity && currentSource && priorSource && !SameScope(current!.IncomeEvidence, prior!.IncomeEvidence))
            result.Missing.Add("Hai năm khác phạm vi hợp nhất/riêng lẻ");
        if (comparable)
        {
            if (prior!.NetRevenue <= 0) result.Missing.Add("Doanh thu nền không dương: không tính phần trăm tăng trưởng");
            if (prior.ProfitAfterTax <= 0) result.Missing.Add("LNST nền không dương: đánh giá phục hồi riêng, không tính tăng trưởng phần trăm");
        }
        if (result.RevenueGrowth is <= 0) result.FailedRules.Add("Doanh thu không tăng so với năm trước");
        if (result.ProfitGrowth is <= 0) result.FailedRules.Add("LNST không tăng so với năm trước");
        CheckGrowth(result.RevenueGrowth, criteria.MinRevenueGrowth, "Doanh thu", result);
        CheckGrowth(result.ProfitGrowth, criteria.MinProfitGrowth, "LNST", result);
        if (currentSource && current?.ProfitAfterTax is <= 0) result.FailedRules.Add("LNST năm hiện tại không dương");
        if (criteria.RequirePositiveCfo)
        {
            if (current == null || !VerifiedCash(current) || !currentSource || !SameScope(current.CashFlowEvidence, current.IncomeEvidence))
                result.Missing.Add("Thiếu CFO năm cùng phạm vi/đơn vị được xác minh");
            else if (current.OperatingCashFlow is <= 0) result.FailedRules.Add("CFO năm không dương");
        }
        if (criteria.MinRoe.HasValue)
        {
            if (!result.Roe.HasValue) result.Missing.Add("Thiếu ROE năm trên VCSH bình quân cùng phạm vi");
            else if (result.Roe < criteria.MinRoe) result.FailedRules.Add($"ROE thấp hơn {Pct(criteria.MinRoe.Value)}");
        }
        if (currentIdentity && completeYear && current != null
            && FinancialAnomalyAnalyzer.Analyze(current, prior).Findings.Any(f => f.Severity == "Sai lệch cần đối chiếu"))
            result.Missing.Add("Có sai lệch đẳng thức/đối chiếu báo cáo; xác minh số liệu trước khi chấp nhận kết quả bộ lọc");
        if (current != null && FinancialRatioCalculator.UsesSpecialFinancialStatements(current)) result.Status = "Cần mẫu chuyên ngành";
        else if (result.Missing.Count > 0 || !result.RevenueGrowth.HasValue || !result.ProfitGrowth.HasValue) result.Status = "Thiếu dữ liệu";
        else result.Status = result.FailedRules.Count == 0 ? "Đạt tiêu chí" : "Chưa đạt";
        Describe(result, ratios, comparable, currentIdentity && completeYear);
        return result;
    }

    private static bool SameScope(StatementEvidence a, StatementEvidence b)
        => a.UnitMultiplier > 0 && b.UnitMultiplier > 0 && !string.IsNullOrWhiteSpace(a.Scope) && a.Scope != "Chưa xác minh" && a.Scope == b.Scope
            && (a.ReportingFamily == FinancialReportingFamily.Unknown || b.ReportingFamily == FinancialReportingFamily.Unknown || a.ReportingFamily == b.ReportingFamily);
    private static bool VerifiedIncome(MarketSummaryItem m)
        => m.Quarter == 0 && (m.IncomeStatementSource.Length > 0 || m.IncomeEvidence.SupplementarySources.ContainsKey("NetRevenue") && m.IncomeEvidence.SupplementarySources.ContainsKey("ProfitAfterTax")) && m.IncomeEvidence.UnitMultiplier > 0
            && m.IncomeEvidence.Scope is "Hợp nhất" or "Riêng lẻ"
            && m.IncomeEvidence.PeriodBasis == "Năm"
            && VerifiedFinancialData.Has(m.IncomeEvidence, nameof(IncomeStatement.NetRevenue)) && VerifiedFinancialData.Has(m.IncomeEvidence, nameof(IncomeStatement.ProfitAfterTax))
            && m.NetRevenue.HasValue && m.ProfitAfterTax.HasValue;
    private static bool VerifiedCash(MarketSummaryItem m)
        => m.Quarter == 0 && (m.CashFlowSource.Length > 0 || m.CashFlowEvidence.SupplementarySources.ContainsKey("OperatingCashFlow")) && m.CashFlowEvidence.UnitMultiplier > 0
            && m.CashFlowEvidence.Scope is "Hợp nhất" or "Riêng lẻ"
            && m.CashFlowEvidence.PeriodBasis == "Năm" && VerifiedFinancialData.Has(m.CashFlowEvidence, nameof(CashFlowStatement.OperatingCashFlow)) && m.OperatingCashFlow.HasValue;
    private static string Pct(decimal value) => value.ToString("P2", CultureInfo.GetCultureInfo("vi-VN"));
    private static void CheckGrowth(decimal? growth, decimal threshold, string label, GrowthAnalysis result)
    {
        if (threshold > 0 && growth.HasValue && growth < threshold) result.FailedRules.Add($"Tăng trưởng {label} {Pct(growth.Value)} thấp hơn {Pct(threshold)}");
    }

    private static void Describe(GrowthAnalysis result, IReadOnlyDictionary<string, decimal?>? ratios, bool comparable, bool validCurrent)
    {
        void Add(string group, string text) => result.Observations.Add(new(group, text));
        if (result.RevenueGrowth.HasValue) Add("Tăng trưởng", $"Doanh thu năm {result.Year} tăng/giảm {Pct(result.RevenueGrowth.Value)} so với năm {result.Year - 1}.");
        if (result.ProfitGrowth.HasValue) Add("Tăng trưởng", $"LNST tăng/giảm {Pct(result.ProfitGrowth.Value)} so với cùng kỳ năm trước.");
        if (comparable && result.Prior?.ProfitAfterTax is <= 0 && result.Current?.ProfitAfterTax is > 0)
            Add("Phục hồi", "LNST chuyển từ nền không dương sang có lãi; không diễn đạt thành phần trăm tăng trưởng.");
        if (ratios != null)
        {
            foreach (var (key, label, percent) in new[]
            {
                ("NetMargin", "Biên lợi nhuận sau thuế", true), ("ROAAverage", "ROA năm trên TS bình quân", true),
                ("ROEAverage", "ROE năm trên VCSH bình quân", true), ("CurrentRatio", "Thanh toán hiện hành", false),
                ("LiabilitiesToAssets", "Nợ phải trả/Tổng tài sản", true), ("BorrowingsToEquity", "Nợ vay/VCSH", false)
            })
                if (ratios[key] is decimal value) Add("Chỉ số", label + ": " + (percent ? Pct(value) : value.ToString("N2", CultureInfo.GetCultureInfo("vi-VN")) + " lần") + ".");
            if (result.CfoToProfit is decimal cfo)
                Add("Dòng tiền", $"CFO/LNST năm: {cfo.ToString("N2", CultureInfo.GetCultureInfo("vi-VN"))} lần." + (cfo < 1 ? " CFO thấp hơn LNST; cần đối chiếu vốn lưu động và thuyết minh." : ""));
            if (ratios["CurrentRatio"] is decimal current && current < 1)
                Add("Cần rà soát", "Tài sản ngắn hạn thấp hơn nợ ngắn hạn tại ngày báo cáo; cần xem cơ cấu khoản phải thu, hàng tồn kho và lịch trả nợ.");
        }
        if (validCurrent && result.Current is { } m)
        {
            if (VerifiedCash(m)) Add("Dòng tiền", m.OperatingCashFlow > 0 ? "CFO năm dương." : m.OperatingCashFlow < 0 ? "CFO năm âm." : "CFO năm bằng 0 theo số liệu đã bóc tách.");
            if (m.BalanceDiscrepancy is > 0) Add("Cần đối chiếu", "Tổng tài sản và tổng nguồn vốn có chênh lệch; kiểm tra lại tài liệu gốc và đơn vị.");
            if (m.Equity is <= 0) Add("Cần rà soát", "Vốn chủ sở hữu không dương; không công bố ROE theo phép chia vốn không dương.");
            if (m.DataNotes.Length > 0) Add("Chất lượng dữ liệu", m.DataNotes);
            if (m.UpdatedAt.Length > 0) Add("Cập nhật dữ liệu", m.UpdatedAt + " (UTC)");
            if (m.BalanceSheetSource.Length > 0) Add("Nguồn CĐKT", m.BalanceSheetSource);
            if (m.IncomeStatementSource.Length > 0) Add("Nguồn KQKD", m.IncomeStatementSource);
            if (m.CashFlowSource.Length > 0) Add("Nguồn LCTT", m.CashFlowSource);
        }
        if (validCurrent && result.Current != null)
        {
            var review = FinancialAnomalyAnalyzer.Analyze(result.Current, result.Prior);
            Add("Kiểm tra bất thường", review.Summary);
            foreach (var metric in SectorFinancialAnalyzer.Evaluate(result.Current, result.Prior))
            {
                string value = metric.Value.HasValue ? (metric.Unit == "%" ? (metric.Value.Value * 100m).ToString("N2", CultureInfo.GetCultureInfo("vi-VN")) : metric.Value.Value.ToString("N2", CultureInfo.GetCultureInfo("vi-VN"))) + " " + metric.Unit : "Chưa đủ dữ liệu";
                Add("Chuyên ngành / " + metric.Group, metric.Label + ": " + value + ". " + metric.Status + " | " + metric.Formula + " | Thiếu: " + metric.Missing + " | " + metric.RuleBasis);
            }
            foreach (var finding in review.Findings)
                Add(finding.Severity + " / " + finding.Group, finding.Message + " | Chỉ tiêu: " + finding.Fields
                    + " | Thực tế: " + finding.Observed + " | Đối chiếu: " + finding.Expected + " | Nguồn: " + finding.Sources);
        }
        foreach (string missing in result.Missing) Add("Thiếu dữ liệu", missing);
        foreach (string failed in result.FailedRules) Add("Chưa đạt bộ lọc", failed);
        if (result.Status == "Cần mẫu chuyên ngành") Add("Phạm vi", "Ngân hàng/chứng khoán/bảo hiểm cần bộ tiêu chí chuyên ngành; không gán đạt theo bộ lọc doanh nghiệp phi tài chính.");
        Add("Phân loại tăng trưởng", result.GrowthBasis);
        Add("Đối chiếu lợi nhuận với tiền", result.CashAssessment + ". CFO/LNST một năm không đủ kết luận chất lượng lợi nhuận hoặc tăng trưởng bền vững.");
        Add("Giới hạn kết luận", "Doanh thu và LNST cùng tăng chỉ mô tả tăng trưởng năm; chưa xác minh lợi nhuận bất thường, điều chỉnh hồi tố, ý kiến kiểm toán, xu hướng nhiều năm hay so sánh ngành thì chưa kết luận tăng trưởng bền vững. Không có ngưỡng tăng trưởng/ROE chung cho mọi ngành.");
        Add("Cơ sở đánh giá", "Phân tích tự động theo công thức và dữ liệu đã lưu. Không suy từ một quý thành cả năm, không bổ sung giá thị trường hoặc dự báo khi thiếu nguồn.");
    }
}
