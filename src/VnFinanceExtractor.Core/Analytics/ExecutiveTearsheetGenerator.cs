using System.Globalization;
using System.Text;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

public sealed record ExecutiveTearsheetResult(
    string Ticker,
    string CompanyName,
    string Industry,
    string PeriodLabel,
    FinancialReportingFamily Family,
    FinancialHealthAssessment Health,
    DuPontAnalysisResult DuPont,
    EnterpriseValuationResult Valuation,
    CompsAnalysisResult? Comps,
    string MarkdownTearsheet
);

public static class ExecutiveTearsheetGenerator
{
    private static decimal ToBillion(decimal? val, StatementEvidence? ev)
    {
        if (!val.HasValue || val.Value == 0) return 0m;
        decimal mult = ev?.UnitMultiplier is > 0 ? ev.UnitMultiplier.Value : 1m;
        return Math.Round(val.Value * mult / 1_000_000_000m, 2);
    }

    public static ExecutiveTearsheetResult Generate(
        string ticker,
        IEnumerable<MarketSummaryItem> allItems,
        ValuationAssumptions? customAssumptions = null)
    {
        ticker = ticker.Trim().ToUpperInvariant();
        var itemsList = allItems.ToList();
        var tickerItems = itemsList
            .Where(x => string.Equals(x.Ticker, ticker, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey)
            .ToList();

        var latest = tickerItems.FirstOrDefault()
            ?? throw new ArgumentException($"Không tìm thấy dữ liệu tài chính cho mã {ticker}");

        var prior = tickerItems.Skip(1).FirstOrDefault();
        var family = SectorFinancialAnalyzer.Family(latest);

        // 1. Health Assessment (Altman Z-Score)
        var health = FinancialHealthAnalyzer.Assess(latest, prior, tickerItems);

        // 2. DuPont Analysis
        var dupont = DuPontAnalyzer.Analyze(latest, prior, tickerItems);

        // 3. Valuation (Auto DCF / Justified P/B)
        var assumptions = customAssumptions ?? EnterpriseValuation.CreateDefaultAssumptions(latest);
        var valuation = EnterpriseValuation.Calculate(latest, assumptions);

        // 4. Comparable Company Analysis (Peer Comps)
        CompsAnalysisResult? comps = null;
        try
        {
            comps = ComparableCompanyAnalyzer.Analyze(ticker, itemsList, assumptions);
        }
        catch
        {
            // Fallback if insufficient peer data in the batch
        }

        string markdown = BuildMarkdownTearsheet(latest, health, dupont, valuation, comps, tickerItems);

        return new ExecutiveTearsheetResult(
            ticker,
            latest.CompanyName ?? ticker,
            latest.Industry ?? "",
            latest.PeriodLabel,
            family,
            health,
            dupont,
            valuation,
            comps,
            markdown
        );
    }

    private static string BuildMarkdownTearsheet(
        MarketSummaryItem target,
        FinancialHealthAssessment health,
        DuPontAnalysisResult dupont,
        EnterpriseValuationResult valuation,
        CompsAnalysisResult? comps,
        IReadOnlyList<MarketSummaryItem> history)
    {
        decimal mult = target.BalanceEvidence?.UnitMultiplier is > 0 ? target.BalanceEvidence.UnitMultiplier.Value : 1m;
        decimal rev = ToBillion(target.NetRevenue, target.IncomeEvidence);
        decimal pat = ToBillion(target.ProfitAfterTax, target.IncomeEvidence);
        decimal assets = ToBillion(target.TotalAssets, target.BalanceEvidence);
        decimal equity = ToBillion(target.Equity, target.BalanceEvidence);
        decimal liabilities = ToBillion(target.Liabilities, target.BalanceEvidence);
        decimal cash = ToBillion(target.CashAndEquivalents, target.BalanceEvidence);
        decimal debt = ToBillion((target.ShortTermDebt ?? 0) + (target.LongTermDebt ?? 0), target.BalanceEvidence);
        decimal cfo = ToBillion(target.OperatingCashFlow, target.CashFlowEvidence);

        decimal? sharesMillions = null;
        if (target.ShareCapital.HasValue && target.ShareCapital.Value > 0)
            sharesMillions = Math.Round((target.ShareCapital.Value * mult / 10_000m) / 1_000_000m, 1);

        decimal? currentRatio = (target.ShortTermLiabilities ?? 0) > 0 ? Math.Round((target.ShortTermAssets ?? 0) / target.ShortTermLiabilities!.Value, 2) : null;
        decimal? quickRatio = (target.ShortTermLiabilities ?? 0) > 0 ? Math.Round(((target.CashAndEquivalents ?? 0) + (target.ShortTermInvestments ?? 0) + (target.ShortTermReceivables ?? 0)) / target.ShortTermLiabilities!.Value, 2) : null;

        var sb = new StringBuilder();
        sb.AppendLine($"# EXECUTIVE FINANCIAL TEARSHEET — {target.Ticker} (/tearsheet)");
        sb.AppendLine($"**Doanh nghiệp:** {target.CompanyName ?? target.Ticker} | **Sàn:** {target.Exchange ?? "HOSE/HNX"} | **Ngành:** {target.Industry ?? "Doanh nghiệp niêm yết"}");
        sb.AppendLine($"**Kỳ BCTC mới nhất:** {target.PeriodLabel} | **Chuẩn mực:** {SectorFinancialAnalyzer.ProfileLabel(target)}");
        sb.AppendLine($"*Báo cáo tổng hợp chuẩn tổ chức theo phương pháp Anthropic FSI. Đơn vị: Tỷ đồng, EPS/Giá: VNĐ/CP.*\n");

        sb.AppendLine("---");
        sb.AppendLine("### 1. Sức khỏe tài chính & Bảng điểm rủi ro phá sản (Altman Z-Score)");
        string statusIcon = (health.AltmanZScore ?? 0) >= 2.99m ? "🟢" : (health.AltmanZScore ?? 0) >= 1.81m ? "🟡" : "🔴";
        sb.AppendLine($"- **Điểm số Z-Score:** {statusIcon} **`{(health.AltmanZScore.HasValue ? health.AltmanZScore.Value.ToString("N2") : "-")}`** ({health.HealthRating})");
        sb.AppendLine($"- **Kết luận sức khỏe:** {health.Status}");
        sb.AppendLine("| Chỉ số thanh khoản | Giá trị | Ngưỡng tham chiếu an toàn |");
        sb.AppendLine("|:---|---:|:---|");
        sb.AppendLine($"| Tiền & tương đương tiền | {cash:N2} Tỷ | Dự trữ thanh khoản tức thời |");
        sb.AppendLine($"| Tổng nợ vay chịu lãi | {debt:N2} Tỷ | Vay ngắn hạn + dài hạn ngân hàng/trái phiếu |");
        sb.AppendLine($"| Nợ phải trả / VCSH | {(equity > 0 ? Math.Round(liabilities / equity, 2).ToString("N2") + "x" : "-")} | Mức độ tài trợ bằng nguồn vốn nợ |");
        sb.AppendLine($"| Hệ số thanh toán hiện hành | {(currentRatio.HasValue ? currentRatio.Value.ToString("N2") + " lần" : "-")} | Khả năng trang trải nợ ngắn hạn (Chuẩn $\\ge 1.2$) |");
        sb.AppendLine($"| Hệ số thanh toán nhanh | {(quickRatio.HasValue ? quickRatio.Value.ToString("N2") + " lần" : "-")} | Khả năng thanh toán không phụ thuộc hàng tồn kho |");
        sb.AppendLine();

        sb.AppendLine("---");
        sb.AppendLine("### 2. Hiệu quả kinh doanh & Bóc tách DuPont 3 nhân tố");
        sb.AppendLine("| Chỉ tiêu hoạt động | Giá trị (Tỷ đồng) | Chỉ số DuPont | Đóng góp vào ROE |");
        sb.AppendLine("|:---|---:|:---|:---|");
        sb.AppendLine($"| Doanh thu thuần | {rev:N2} | **Biên LN ròng:** `{dupont.CurrentPeriod.NetMarginPercent:N2}%` | Khả năng sinh lời trên doanh số |");
        sb.AppendLine($"| Lợi nhuận sau thuế (LNST) | {pat:N2} | **Vòng quay tài sản:** `{dupont.CurrentPeriod.AssetTurnover:N3}x` | Tốc độ luân chuyển tài sản |");
        sb.AppendLine($"| Tổng tài sản | {assets:N2} | **Đòn bẩy tài chính:** `{dupont.CurrentPeriod.FinancialLeverage:N2}x` | Hệ số khuếch đại nợ |");
        sb.AppendLine($"| Vốn chủ sở hữu (VCSH) | {equity:N2} | **👉 ROE hiện hành:** **`{dupont.CurrentPeriod.RoePercent:N2}%`** | Tỷ suất sinh lời trên vốn CSH |");
        sb.AppendLine($"| Dòng tiền thuần HĐKD (CFO) | {cfo:N2} | **Hệ số dòng tiền (CFO/LNST):** `{(dupont.CurrentPeriod.CashConversionRatio.HasValue ? dupont.CurrentPeriod.CashConversionRatio.Value.ToString("N2") + "x" : "-")}` | {dupont.Verdict.CashQualityAssessment} |");
        sb.AppendLine();

        sb.AppendLine("---");
        sb.AppendLine("### 3. Ma trận định giá đa phương pháp (Valuation Matrix)");
        sb.AppendLine("| Phương pháp định giá | Định giá ngụ ý (VNĐ/CP) | Cơ sở tính toán |");
        sb.AppendLine("|:---|---:|:---|");
        string dcfPriceStr = valuation.PriceVnd.HasValue ? $"{valuation.PriceVnd.Value:N0} VNĐ" : "Chưa đủ dữ liệu";
        sb.AppendLine($"| **Mô hình nội tại ({valuation.Model})** | **`{dcfPriceStr}`** | {valuation.Formula} |");

        if (comps != null)
        {
            if (comps.ImpliedPriceFromPe.HasValue)
                sb.AppendLine($"| Bội số P/E trung vị ngành ({comps.Benchmarks.FirstOrDefault(b => b.MetricName.Contains("P/E"))?.Median:N2}x) | `{comps.ImpliedPriceFromPe.Value:N0} VNĐ` | P/E ngành $\\times$ EPS ({target.Ticker}) |");
            if (comps.ImpliedPriceFromPb.HasValue)
                sb.AppendLine($"| Bội số P/B trung vị ngành ({comps.Benchmarks.FirstOrDefault(b => b.MetricName.Contains("P/B"))?.Median:N2}x) | `{comps.ImpliedPriceFromPb.Value:N0} VNĐ` | P/B ngành $\\times$ BVPS ({target.Ticker}) |");
            if (comps.BlendedTargetPrice.HasValue)
                sb.AppendLine($"| **🎯 Giá hợp lý kết hợp (Blended Comps)** | **`{comps.BlendedTargetPrice.Value:N0} VNĐ`** | Trung bình trọng số bội số ngành |");
        }
        sb.AppendLine();

        sb.AppendLine("---");
        sb.AppendLine("### 4. Diễn biến tài chính qua các kỳ (Historical Trajectory)");
        sb.AppendLine("| Kỳ BCTC | Doanh thu (Tỷ) | LNST (Tỷ) | CFO (Tỷ) | Tổng TS (Tỷ) | VCSH (Tỷ) | EPS (VNĐ/CP) |");
        sb.AppendLine("|:---|---:|---:|---:|---:|---:|---:|");

        foreach (var h in history.Take(6))
        {
            decimal hRev = ToBillion(h.NetRevenue, h.IncomeEvidence);
            decimal hPat = ToBillion(h.ProfitAfterTax, h.IncomeEvidence);
            decimal hCfo = ToBillion(h.OperatingCashFlow, h.CashFlowEvidence);
            decimal hAssets = ToBillion(h.TotalAssets, h.BalanceEvidence);
            decimal hEquity = ToBillion(h.Equity, h.BalanceEvidence);
            decimal? hEps = h.BasicEarningsPerShare;

            sb.AppendLine($"| {h.PeriodLabel} | {hRev:N2} | {hPat:N2} | {hCfo:N2} | {hAssets:N2} | {hEquity:N2} | {(hEps.HasValue ? hEps.Value.ToString("N0") : "-")} |");
        }
        sb.AppendLine();

        return sb.ToString();
    }
}
