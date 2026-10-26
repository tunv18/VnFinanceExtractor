using System.Globalization;
using System.Text;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

public sealed record PeerMetricItem(
    string Ticker,
    string CompanyName,
    string Industry,
    string PeriodLabel,
    decimal RevenueBillions,
    decimal ProfitBillions,
    decimal AssetsBillions,
    decimal EquityBillions,
    decimal? NetMarginPercent,
    decimal? RoePercent,
    decimal? RoaPercent,
    decimal? DebtToAssetsPercent,
    decimal? PeMultiple,
    decimal? PbMultiple,
    decimal? ImpliedSharePriceVnd = null
);

public sealed record PeerBenchmarkStats(
    string MetricName,
    string Unit,
    decimal? P25,
    decimal? Median,
    decimal? Mean,
    decimal? P75
);

public sealed record CompsAnalysisResult(
    string TargetTicker,
    string TargetIndustry,
    FinancialReportingFamily TargetFamily,
    PeerMetricItem TargetMetrics,
    IReadOnlyList<PeerMetricItem> Peers,
    IReadOnlyList<PeerBenchmarkStats> Benchmarks,
    decimal? ImpliedPriceFromPe,
    decimal? ImpliedPriceFromPb,
    decimal? BlendedTargetPrice,
    string MarkdownReport
);

public static class ComparableCompanyAnalyzer
{
    private static decimal ToBillion(decimal? val, StatementEvidence? ev)
    {
        if (!val.HasValue || val.Value == 0) return 0m;
        decimal mult = ev?.UnitMultiplier is > 0 ? ev.UnitMultiplier.Value : 1m;
        return Math.Round(val.Value * mult / 1_000_000_000m, 2);
    }

    private static decimal? Divide(decimal? num, decimal? den)
        => num.HasValue && den.HasValue && den.Value != 0 ? num.Value / den.Value : null;

    private static decimal? Percentile(List<decimal> sorted, double p)
    {
        if (sorted.Count == 0) return null;
        if (sorted.Count == 1) return sorted[0];
        double index = p * (sorted.Count - 1);
        int lower = (int)Math.Floor(index);
        int upper = (int)Math.Ceiling(index);
        if (lower == upper) return sorted[lower];
        decimal fraction = (decimal)(index - lower);
        return sorted[lower] + fraction * (sorted[upper] - sorted[lower]);
    }

    public static CompsAnalysisResult Analyze(string targetTicker, IEnumerable<MarketSummaryItem> allItems, ValuationAssumptions? assumptions = null)
    {
        targetTicker = targetTicker.Trim().ToUpperInvariant();
        var itemsList = allItems.ToList();
        var targetItems = itemsList.Where(x => string.Equals(x.Ticker, targetTicker, StringComparison.OrdinalIgnoreCase)).ToList();

        var targetLatest = targetItems.OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey).FirstOrDefault()
            ?? throw new ArgumentException($"Không tìm thấy dữ liệu tài chính cho mã {targetTicker}");

        var targetFamily = SectorFinancialAnalyzer.Family(targetLatest);
        string targetIndustry = targetLatest.Industry ?? "";

        // Extract latest record per unique ticker
        var latestPerTicker = itemsList
            .GroupBy(x => x.Ticker, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey).First())
            .Where(x => (x.TotalAssets ?? 0) > 0 || (x.Equity ?? 0) > 0)
            .ToList();

        // Find industry peers (minimum 3 peers, otherwise broaden to reporting family)
        var peerCandidates = latestPerTicker
            .Where(x => !string.Equals(x.Ticker, targetTicker, StringComparison.OrdinalIgnoreCase))
            .Where(x => !string.IsNullOrWhiteSpace(targetIndustry) && string.Equals(x.Industry, targetIndustry, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (peerCandidates.Count < 3)
        {
            peerCandidates = latestPerTicker
                .Where(x => !string.Equals(x.Ticker, targetTicker, StringComparison.OrdinalIgnoreCase))
                .Where(x => SectorFinancialAnalyzer.Family(x) == targetFamily)
                .ToList();
        }

        // Limit to top 12 peers by total assets for concise institutional overview
        var selectedPeers = peerCandidates
            .OrderByDescending(x => (x.TotalAssets ?? 0) * (x.BalanceEvidence?.UnitMultiplier ?? 1m))
            .Take(12)
            .ToList();

        PeerMetricItem BuildMetric(MarketSummaryItem m, decimal? explicitPrice = null)
        {
            decimal mult = m.BalanceEvidence?.UnitMultiplier is > 0 ? m.BalanceEvidence.UnitMultiplier.Value : 1m;
            decimal rev = ToBillion(m.NetRevenue, m.IncomeEvidence);
            decimal pat = ToBillion(m.ProfitAfterTax, m.IncomeEvidence);
            decimal assets = ToBillion(m.TotalAssets, m.BalanceEvidence);
            decimal equity = ToBillion(m.Equity, m.BalanceEvidence);

            decimal? netMargin = rev > 0 ? Math.Round(pat / rev * 100m, 2) : null;
            decimal? roe = equity > 0 ? Math.Round(pat / equity * 100m, 2) : null;
            decimal? roa = assets > 0 ? Math.Round(pat / assets * 100m, 2) : null;
            decimal? debtToAssets = assets > 0 && m.Liabilities.HasValue ? Math.Round(ToBillion(m.Liabilities, m.BalanceEvidence) / assets * 100m, 2) : null;

            // Price and Shares calculation
            decimal sharesMillions = 0m;
            if (m.ShareCapital.HasValue && m.ShareCapital.Value > 0)
                sharesMillions = (m.ShareCapital.Value * mult / 10_000m) / 1_000_000m;
            else if (m.BasicEarningsPerShare.HasValue && m.BasicEarningsPerShare.Value > 0 && m.ProfitAfterTax.HasValue && m.ProfitAfterTax.Value > 0)
                sharesMillions = (m.ProfitAfterTax.Value * mult / m.BasicEarningsPerShare.Value) / 1_000_000m;

            decimal? eps = m.BasicEarningsPerShare.HasValue && m.BasicEarningsPerShare.Value > 0 ? m.BasicEarningsPerShare.Value
                : (sharesMillions > 0 && pat > 0 ? Math.Round((pat * 1_000_000_000m) / (sharesMillions * 1_000_000m), 0) : null);

            decimal? bvps = sharesMillions > 0 && equity > 0 ? Math.Round((equity * 1_000_000_000m) / (sharesMillions * 1_000_000m), 0) : null;

            decimal? price = explicitPrice;
            if (!price.HasValue && assumptions != null && string.Equals(m.Ticker, targetTicker, StringComparison.OrdinalIgnoreCase))
                price = assumptions.SpotPriceVnd;

            decimal? pe = null;
            if (price.HasValue && eps.HasValue && eps.Value > 0)
                pe = Math.Round(price.Value / eps.Value, 2);

            decimal? pb = null;
            if (price.HasValue && bvps.HasValue && bvps.Value > 0)
                pb = Math.Round(price.Value / bvps.Value, 2);

            return new PeerMetricItem(
                m.Ticker,
                m.CompanyName ?? m.Ticker,
                m.Industry ?? "",
                m.PeriodLabel,
                rev,
                pat,
                assets,
                equity,
                netMargin,
                roe,
                roa,
                debtToAssets,
                pe,
                pb
            );
        }

        var targetMetric = BuildMetric(targetLatest, assumptions?.SpotPriceVnd);
        var peerMetrics = selectedPeers.Select(p => BuildMetric(p)).ToList();

        // Calculate Benchmarks across peers
        PeerBenchmarkStats CalculateStats(string name, string unit, Func<PeerMetricItem, decimal?> selector)
        {
            var vals = peerMetrics.Select(selector).Where(v => v.HasValue).Select(v => v!.Value).OrderBy(v => v).ToList();
            if (vals.Count == 0) return new(name, unit, null, null, null, null);
            decimal p25 = Math.Round(Percentile(vals, 0.25) ?? 0m, 2);
            decimal median = Math.Round(Percentile(vals, 0.50) ?? 0m, 2);
            decimal mean = Math.Round(vals.Average(), 2);
            decimal p75 = Math.Round(Percentile(vals, 0.75) ?? 0m, 2);
            return new(name, unit, p25, median, mean, p75);
        }

        var benchmarks = new List<PeerBenchmarkStats>
        {
            CalculateStats("Biên LN ròng (Net Margin)", "%", p => p.NetMarginPercent),
            CalculateStats("Sinh lời trên VCSH (ROE)", "%", p => p.RoePercent),
            CalculateStats("Sinh lời trên Tổng TS (ROA)", "%", p => p.RoaPercent),
            CalculateStats("Nợ phải trả / Tổng TS", "%", p => p.DebtToAssetsPercent),
            CalculateStats("Định giá P/E", "lần", p => p.PeMultiple),
            CalculateStats("Định giá P/B", "lần", p => p.PbMultiple)
        };

        // Implied valuation for target
        decimal multTarget = targetLatest.BalanceEvidence?.UnitMultiplier is > 0 ? targetLatest.BalanceEvidence.UnitMultiplier.Value : 1m;
        decimal targetSharesMillions = 0m;
        if (targetLatest.ShareCapital.HasValue && targetLatest.ShareCapital.Value > 0)
            targetSharesMillions = (targetLatest.ShareCapital.Value * multTarget / 10_000m) / 1_000_000m;
        else if (targetLatest.BasicEarningsPerShare.HasValue && targetLatest.BasicEarningsPerShare.Value > 0 && targetLatest.ProfitAfterTax.HasValue && targetLatest.ProfitAfterTax.Value > 0)
            targetSharesMillions = (targetLatest.ProfitAfterTax.Value * multTarget / targetLatest.BasicEarningsPerShare.Value) / 1_000_000m;

        decimal? targetEps = targetLatest.BasicEarningsPerShare.HasValue && targetLatest.BasicEarningsPerShare.Value > 0 ? targetLatest.BasicEarningsPerShare.Value
            : (targetSharesMillions > 0 && targetMetric.ProfitBillions > 0 ? Math.Round((targetMetric.ProfitBillions * 1_000_000_000m) / (targetSharesMillions * 1_000_000m), 0) : null);

        decimal? targetBvps = targetSharesMillions > 0 && targetMetric.EquityBillions > 0 ? Math.Round((targetMetric.EquityBillions * 1_000_000_000m) / (targetSharesMillions * 1_000_000m), 0) : null;

        var peBenchmark = benchmarks.FirstOrDefault(b => b.MetricName.Contains("P/E"));
        var pbBenchmark = benchmarks.FirstOrDefault(b => b.MetricName.Contains("P/B"));

        decimal? impliedPePrice = null;
        if (targetEps.HasValue && targetEps.Value > 0 && peBenchmark?.Median.HasValue == true && peBenchmark.Median.Value > 0)
        {
            impliedPePrice = Math.Round(peBenchmark.Median.Value * targetEps.Value / 100m, 0) * 100m;
        }

        decimal? impliedPbPrice = null;
        if (targetBvps.HasValue && targetBvps.Value > 0 && pbBenchmark?.Median.HasValue == true && pbBenchmark.Median.Value > 0)
        {
            impliedPbPrice = Math.Round(pbBenchmark.Median.Value * targetBvps.Value / 100m, 0) * 100m;
        }

        decimal? blended = null;
        if (impliedPePrice.HasValue && impliedPbPrice.HasValue)
            blended = Math.Round((impliedPePrice.Value + impliedPbPrice.Value) / 200m, 0) * 100m;
        else if (impliedPePrice.HasValue)
            blended = impliedPePrice;
        else if (impliedPbPrice.HasValue)
            blended = impliedPbPrice;

        string markdown = BuildMarkdownReport(targetTicker, targetIndustry, targetFamily, targetMetric, peerMetrics, benchmarks, targetEps, targetBvps, impliedPePrice, impliedPbPrice, blended);

        return new CompsAnalysisResult(
            targetTicker,
            targetIndustry,
            targetFamily,
            targetMetric,
            peerMetrics,
            benchmarks,
            impliedPePrice,
            impliedPbPrice,
            blended,
            markdown
        );
    }

    private static string BuildMarkdownReport(
        string targetTicker,
        string targetIndustry,
        FinancialReportingFamily family,
        PeerMetricItem target,
        IReadOnlyList<PeerMetricItem> peers,
        IReadOnlyList<PeerBenchmarkStats> benchmarks,
        decimal? targetEps,
        decimal? targetBvps,
        decimal? impliedPePrice,
        decimal? impliedPbPrice,
        decimal? blended)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# PHÂN TÍCH SO SÁNH DOANH NGHIỆP CÙNG NGÀNH (/comps)");
        sb.AppendLine($"**Mã phân tích:** `{targetTicker}` | **Ngành:** {(!string.IsNullOrWhiteSpace(targetIndustry) ? targetIndustry : FinancialReportingClassifier.Label(family))} | **Kỳ:** {target.PeriodLabel}");
        sb.AppendLine($"*Dữ liệu nguồn xác thực từ BCTC CafeF, đơn vị: Tỷ đồng, EPS/BVPS tính bằng VNĐ/CP.*\n");

        sb.AppendLine("### 1. Bảng so sánh chỉ số quy mô và hiệu quả kinh doanh");
        sb.AppendLine("| Mã CK | Kỳ BCTC | Doanh thu (Tỷ) | LNST (Tỷ) | VCSH (Tỷ) | Biên LNST | ROE (%) | ROA (%) | Nợ/TTS (%) |");
        sb.AppendLine("|:---|:---:|---:|---:|---:|---:|---:|---:|---:|");

        // Print Target first with highlight
        sb.AppendLine($"| **{target.Ticker} ★** | {target.PeriodLabel} | {target.RevenueBillions:N2} | {target.ProfitBillions:N2} | {target.EquityBillions:N2} | {(target.NetMarginPercent.HasValue ? target.NetMarginPercent.Value.ToString("N2") + "%" : "-")} | {(target.RoePercent.HasValue ? target.RoePercent.Value.ToString("N2") + "%" : "-")} | {(target.RoaPercent.HasValue ? target.RoaPercent.Value.ToString("N2") + "%" : "-")} | {(target.DebtToAssetsPercent.HasValue ? target.DebtToAssetsPercent.Value.ToString("N2") + "%" : "-")} |");

        // Print Peers
        foreach (var p in peers)
        {
            sb.AppendLine($"| {p.Ticker} | {p.PeriodLabel} | {p.RevenueBillions:N2} | {p.ProfitBillions:N2} | {p.EquityBillions:N2} | {(p.NetMarginPercent.HasValue ? p.NetMarginPercent.Value.ToString("N2") + "%" : "-")} | {(p.RoePercent.HasValue ? p.RoePercent.Value.ToString("N2") + "%" : "-")} | {(p.RoaPercent.HasValue ? p.RoaPercent.Value.ToString("N2") + "%" : "-")} | {(p.DebtToAssetsPercent.HasValue ? p.DebtToAssetsPercent.Value.ToString("N2") + "%" : "-")} |");
        }
        sb.AppendLine();

        sb.AppendLine("### 2. Thống kê phân vị chỉ số nhóm cùng ngành");
        sb.AppendLine("| Chỉ số tài chính | Đơn vị | Phân vị 25% (P25) | Trung vị ngành (Median) | Trung bình (Mean) | Phân vị 75% (P75) | Vị thế của " + targetTicker + " |");
        sb.AppendLine("|:---|:---:|---:|---:|---:|---:|:---|");

        foreach (var b in benchmarks)
        {
            decimal? targetVal = b.MetricName switch
            {
                var s when s.Contains("Net Margin") => target.NetMarginPercent,
                var s when s.Contains("ROE") => target.RoePercent,
                var s when s.Contains("ROA") => target.RoaPercent,
                var s when s.Contains("Nợ") => target.DebtToAssetsPercent,
                var s when s.Contains("P/E") => target.PeMultiple,
                var s when s.Contains("P/B") => target.PbMultiple,
                _ => null
            };

            string position = "-";
            if (targetVal.HasValue && b.Median.HasValue)
            {
                if (targetVal.Value > (b.P75 ?? b.Median.Value)) position = "🟢 Top dẫn đầu (> P75)";
                else if (targetVal.Value >= b.Median.Value) position = "🟢 Trên trung vị (P50 - P75)";
                else if (targetVal.Value >= (b.P25 ?? b.Median.Value)) position = "🟡 Dưới trung vị (P25 - P50)";
                else position = "🔴 Nhóm thấp (< P25)";
            }

            sb.AppendLine($"| {b.MetricName} | {b.Unit} | {(b.P25.HasValue ? b.P25.Value.ToString("N2") : "-")} | **{(b.Median.HasValue ? b.Median.Value.ToString("N2") : "-")}** | {(b.Mean.HasValue ? b.Mean.Value.ToString("N2") : "-")} | {(b.P75.HasValue ? b.P75.Value.ToString("N2") : "-")} | {position} |");
        }
        sb.AppendLine();

        sb.AppendLine("### 3. Định giá hàm ý theo Bội số ngành (Implied Valuation)");
        if (blended.HasValue)
        {
            sb.AppendLine($"- **EPS mục tiêu ({targetTicker}):** {(targetEps.HasValue ? targetEps.Value.ToString("N0") + " VNĐ/CP" : "Chưa có")}");
            sb.AppendLine($"- **BVPS mục tiêu ({targetTicker}):** {(targetBvps.HasValue ? targetBvps.Value.ToString("N0") + " VNĐ/CP" : "Chưa có")}");
            if (impliedPePrice.HasValue)
                sb.AppendLine($"- **Giá ngụ ý từ P/E trung vị ({benchmarks.FirstOrDefault(b => b.MetricName.Contains("P/E"))?.Median:N2}x):** `{impliedPePrice.Value:N0} VNĐ/CP`");
            if (impliedPbPrice.HasValue)
                sb.AppendLine($"- **Giá ngụ ý từ P/B trung vị ({benchmarks.FirstOrDefault(b => b.MetricName.Contains("P/B"))?.Median:N2}x):** `{impliedPbPrice.Value:N0} VNĐ/CP`");
            sb.AppendLine($"- **🎯 Giá mục tiêu kết hợp (Blended Fair Value):** **`{blended.Value:N0} VNĐ/CP`**");
        }
        else
        {
            sb.AppendLine("*Chưa đủ bội số thị trường khớp kỳ để tính giá hàm ý; bảng trên phản ánh đúng định lượng BCTC đã công bố.*");
        }

        return sb.ToString();
    }
}
