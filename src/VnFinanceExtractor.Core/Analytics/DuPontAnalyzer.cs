using System.Globalization;
using System.Text;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

public sealed record DuPontPeriodBreakdown(
    string PeriodLabel,
    int Year,
    int Quarter,
    decimal RevenueBillions,
    decimal ProfitBillions,
    decimal AssetsBillions,
    decimal EquityBillions,
    decimal CfoBillions,
    decimal NetMarginPercent,
    decimal AssetTurnover,
    decimal FinancialLeverage,
    decimal RoePercent,
    decimal? TaxBurden,
    decimal? InterestBurden,
    decimal? OperatingMarginPercent,
    decimal? CashConversionRatio
);

public sealed record DuPontQualityVerdict(
    string Rating,
    string CoreDriver,
    string CashQualityAssessment,
    string DetailedCommentary
);

public sealed record DuPontAnalysisResult(
    string Ticker,
    string CompanyName,
    FinancialReportingFamily Family,
    DuPontPeriodBreakdown CurrentPeriod,
    DuPontPeriodBreakdown? PriorPeriod,
    IReadOnlyList<DuPontPeriodBreakdown> HistoricalTrajectory,
    DuPontQualityVerdict Verdict,
    string MarkdownReport
);

public static class DuPontAnalyzer
{
    private static decimal ToBillion(decimal? val, StatementEvidence? ev)
    {
        if (!val.HasValue || val.Value == 0) return 0m;
        decimal mult = ev?.UnitMultiplier is > 0 ? ev.UnitMultiplier.Value : 1m;
        return Math.Round(val.Value * mult / 1_000_000_000m, 2);
    }

    public static DuPontAnalysisResult Analyze(
        MarketSummaryItem target,
        MarketSummaryItem? prior = null,
        IEnumerable<MarketSummaryItem>? history = null)
    {
        var targetSnapshot = VerifiedFinancialData.Snapshot(target);
        var family = SectorFinancialAnalyzer.Family(targetSnapshot);

        var historyList = history != null
            ? history.Where(x => string.Equals(x.Ticker, target.Ticker, StringComparison.OrdinalIgnoreCase)).ToList()
            : [target];

        if (!historyList.Any(x => x.Year == target.Year && x.Quarter == target.Quarter))
            historyList.Add(target);

        // Sort descending
        var trajectory = historyList
            .OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey)
            .Take(8)
            .Select(BuildBreakdown)
            .Where(b => b != null)
            .Select(b => b!)
            .ToList();

        var currentBreakdown = BuildBreakdown(targetSnapshot)
            ?? throw new InvalidOperationException($"Không đủ dữ liệu lập mô hình DuPont cho {target.Ticker} {target.PeriodLabel}");

        DuPontPeriodBreakdown? priorBreakdown = null;
        if (prior != null)
            priorBreakdown = BuildBreakdown(VerifiedFinancialData.Snapshot(prior));
        else if (trajectory.Count > 1)
            priorBreakdown = trajectory.FirstOrDefault(t => t.PeriodLabel != currentBreakdown.PeriodLabel);

        var verdict = EvaluateQuality(currentBreakdown, priorBreakdown);
        string markdown = BuildMarkdownReport(target.Ticker, target.CompanyName ?? target.Ticker, family, currentBreakdown, priorBreakdown, trajectory, verdict);

        return new DuPontAnalysisResult(
            target.Ticker,
            target.CompanyName ?? target.Ticker,
            family,
            currentBreakdown,
            priorBreakdown,
            trajectory,
            verdict,
            markdown
        );
    }

    private static DuPontPeriodBreakdown? BuildBreakdown(MarketSummaryItem m)
    {
        decimal rev = ToBillion(m.NetRevenue, m.IncomeEvidence);
        decimal pat = ToBillion(m.ProfitAfterTax, m.IncomeEvidence);
        decimal pbt = ToBillion(m.ProfitBeforeTax, m.IncomeEvidence);
        decimal op = ToBillion(m.OperatingProfit, m.IncomeEvidence);
        decimal assets = ToBillion(m.TotalAssets, m.BalanceEvidence);
        decimal equity = ToBillion(m.Equity, m.BalanceEvidence);
        decimal cfo = ToBillion(m.OperatingCashFlow, m.CashFlowEvidence);

        if (assets <= 0 || equity <= 0) return null;

        decimal netMargin = rev > 0 ? Math.Round(pat / rev * 100m, 2) : 0m;
        decimal assetTurnover = assets > 0 ? Math.Round(rev / assets, 3) : 0m;
        decimal leverage = equity > 0 ? Math.Round(assets / equity, 2) : 1m;
        decimal roe = equity > 0 ? Math.Round(pat / equity * 100m, 2) : 0m;

        decimal? taxBurden = pbt > 0 && pat > 0 ? Math.Round(pat / pbt, 3) : null;
        decimal? interestBurden = op > 0 && pbt > 0 ? Math.Round(pbt / op, 3) : null;
        decimal? opMargin = rev > 0 && op > 0 ? Math.Round(op / rev * 100m, 2) : null;
        decimal? cashConversion = pat > 0 ? Math.Round(cfo / pat, 2) : null;

        return new DuPontPeriodBreakdown(
            m.PeriodLabel,
            m.Year,
            m.Quarter,
            rev,
            pat,
            assets,
            equity,
            cfo,
            netMargin,
            assetTurnover,
            leverage,
            roe,
            taxBurden,
            interestBurden,
            opMargin,
            cashConversion
        );
    }

    private static DuPontQualityVerdict EvaluateQuality(DuPontPeriodBreakdown current, DuPontPeriodBreakdown? prior)
    {
        // 1. Cash flow quality assessment
        string cashAssessment;
        if (!current.CashConversionRatio.HasValue || current.ProfitBillions <= 0)
        {
            cashAssessment = "CFO âm hoặc doanh nghiệp lỗ thuần; cần theo dõi thanh khoản.";
        }
        else if (current.CashConversionRatio.Value >= 1.0m)
        {
            cashAssessment = $"Xuất sắc (CFO/LNST = {current.CashConversionRatio.Value:N2}x $\\ge$ 1.0). Lợi nhuận có tiền thực thu bảo đảm vững chắc.";
        }
        else if (current.CashConversionRatio.Value >= 0.6m)
        {
            cashAssessment = $"Chấp nhận được (CFO/LNST = {current.CashConversionRatio.Value:N2}x). Có độ trễ chuyển hóa tiền mặt do vốn lưu động.";
        }
        else
        {
            cashAssessment = $"Cảnh báo tích tụ dồn tích (CFO/LNST = {current.CashConversionRatio.Value:N2}x < 0.6). Doanh thu ghi nhận nhưng tiền chưa về tài khoản.";
        }

        // 2. Core driver of ROE change
        string coreDriver;
        string rating;
        if (prior == null)
        {
            coreDriver = $"ROE hiện hành đạt {current.RoePercent:N2}% cấu thành từ Biên LN {current.NetMarginPercent:N2}% x Vòng quay TS {current.AssetTurnover:N3}x x Đòn bẩy {current.FinancialLeverage:N2}x.";
            rating = current.RoePercent >= 15m ? "Hiệu quả cao" : current.RoePercent >= 8m ? "Trung bình" : "Thấp";
        }
        else
        {
            decimal dRoe = current.RoePercent - prior.RoePercent;
            decimal dMargin = current.NetMarginPercent - prior.NetMarginPercent;
            decimal dTurnover = current.AssetTurnover - prior.AssetTurnover;
            decimal dLeverage = current.FinancialLeverage - prior.FinancialLeverage;

            if (dRoe > 0)
            {
                if (dMargin > 0 && dTurnover >= 0)
                {
                    coreDriver = "🟢 Tăng trưởng ROE lành mạnh nhờ cải thiện Biên lợi nhuận & Hiệu suất sử dụng tài sản.";
                    rating = "Chất lượng cao";
                }
                else if (dLeverage > 0.3m && dMargin <= 0)
                {
                    coreDriver = "🟡 Tăng trưởng ROE chủ yếu do gia tăng Đòn bẩy nợ vay (Financial Leverage), biên sinh lời không đổi/giảm.";
                    rating = "Cần thận trọng đòn bẩy";
                }
                else
                {
                    coreDriver = "🟢 ROE tăng trưởng tổng hợp giữa mở rộng doanh thu và tối ưu hóa tài sản.";
                    rating = "Tích cực";
                }
            }
            else
            {
                if (dMargin < 0)
                {
                    coreDriver = "🔴 ROE suy giảm chủ yếu do Biên lợi nhuận ròng thu hẹp.";
                    rating = "Biên lợi nhuận thu hẹp";
                }
                else if (dTurnover < 0)
                {
                    coreDriver = "🟡 ROE giảm do Vòng quay tài sản chậm lại, tài sản mở rộng nhanh hơn tăng trưởng doanh số.";
                    rating = "Hiệu suất tài sản chậm";
                }
                else
                {
                    coreDriver = "🔴 Hiệu quả sinh lời suy giảm so với kỳ trước.";
                    rating = "Suy giảm";
                }
            }
        }

        string commentary = $"Mô hình DuPont 3 nhân tố bóc tách bản chất sinh lời: ROE ({current.RoePercent:N2}%) = Biên ròng ({current.NetMarginPercent:N2}%) x Vòng quay TS ({current.AssetTurnover:N3}x) x Đòn bẩy ({current.FinancialLeverage:N2}x). " + cashAssessment;

        return new DuPontQualityVerdict(rating, coreDriver, cashAssessment, commentary);
    }

    private static string BuildMarkdownReport(
        string ticker,
        string companyName,
        FinancialReportingFamily family,
        DuPontPeriodBreakdown current,
        DuPontPeriodBreakdown? prior,
        IReadOnlyList<DuPontPeriodBreakdown> trajectory,
        DuPontQualityVerdict verdict)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# PHÂN TÍCH CHẤT LƯỢNG LỢI NHUẬN & MÔ HÌNH DUPONT (/dupont)");
        sb.AppendLine($"**Mã chứng khoán:** `{ticker}` — {companyName} | **Kỳ phân tích:** {current.PeriodLabel}");
        sb.AppendLine($"*Mô hình bóc tách nguồn gốc ROE 3 nhân tố & kiểm định dòng tiền thực thu CFO theo chuẩn CFA/Anthropic FSI.*\n");

        sb.AppendLine("### 1. Phương trình DuPont 3 nhân tố (3-Way Identity)");
        sb.AppendLine("$$\\text{ROE} = \\underbrace{\\frac{\\text{LNST}}{\\text{Doanh thu}}}_{\\text{Biên LN ròng}} \\times \\underbrace{\\frac{\\text{Doanh thu}}{\\text{Tổng tài sản}}}_{\\text{Vòng quay tài sản}} \\times \\underbrace{\\frac{\\text{Tổng tài sản}}{\\text{VCSH}}}_{\\text{Đòn bẩy tài chính}}$$");
        sb.AppendLine();
        sb.AppendLine($"- **Biên lợi nhuận ròng (Net Profit Margin):** `{current.NetMarginPercent:N2}%` (Hiệu quả kiểm soát chi phí & định giá sản phẩm)");
        sb.AppendLine($"- **Vòng quay tổng tài sản (Asset Turnover):** `{current.AssetTurnover:N3} lần` (Hiệu quả tạo doanh thu trên quy mô tài sản)");
        sb.AppendLine($"- **Đòn bẩy tài chính (Equity Multiplier):** `{current.FinancialLeverage:N2} lần` (Mức độ tài trợ bằng nợ phải trả)");
        sb.AppendLine($"- **👉 ROE hiện hành:** **`{current.RoePercent:N2}%`**");
        sb.AppendLine();

        sb.AppendLine("### 2. Kiểm định chất lượng dòng tiền (Quality of Earnings)");
        sb.AppendLine("$$\\text{Hệ số chuyển đổi tiền mặt (Cash Conversion)} = \\frac{\\text{Dòng tiền HĐKD (CFO)}}{\\text{LNST}} = \\frac{" + $"{current.CfoBillions:N2}" + "}{" + $"{current.ProfitBillions:N2}" + "} = " + (current.CashConversionRatio.HasValue ? $"\\mathbf{{{current.CashConversionRatio.Value:N2}\\times}}" : "\\text{N/A}") + "$$");
        sb.AppendLine($"- **Đánh giá dòng tiền:** {verdict.CashQualityAssessment}");
        sb.AppendLine($"- **Động lực cốt lõi:** {verdict.CoreDriver}");
        sb.AppendLine($"- **Xếp hạng chất lượng:** `{verdict.Rating}`");
        sb.AppendLine();

        sb.AppendLine("### 3. Diễn biến cấu trúc DuPont qua các kỳ (Trajectory)");
        sb.AppendLine("| Kỳ BCTC | Doanh thu (Tỷ) | LNST (Tỷ) | CFO (Tỷ) | Biên ròng (%) | Vòng quay TS | Đòn bẩy (x) | ROE (%) | CFO/LNST |");
        sb.AppendLine("|:---|---:|---:|---:|---:|---:|---:|---:|:---:|");

        foreach (var t in trajectory)
        {
            string highlight = t.PeriodLabel == current.PeriodLabel ? "**" : "";
            sb.AppendLine($"| {highlight}{t.PeriodLabel}{highlight} | {t.RevenueBillions:N2} | {t.ProfitBillions:N2} | {t.CfoBillions:N2} | {t.NetMarginPercent:N2}% | {t.AssetTurnover:N3}x | {t.FinancialLeverage:N2}x | {highlight}{t.RoePercent:N2}%{highlight} | {(t.CashConversionRatio.HasValue ? t.CashConversionRatio.Value.ToString("N2") + "x" : "-")} |");
        }
        sb.AppendLine();

        if (current.TaxBurden.HasValue && current.InterestBurden.HasValue && current.OperatingMarginPercent.HasValue)
        {
            sb.AppendLine("### 4. Bóc tách mở rộng 5 nhân tố (5-Way DuPont)");
            sb.AppendLine("| Nhân tố | Chỉ số | Ý nghĩa tài chính |");
            sb.AppendLine("|:---|---:|:---|");
            sb.AppendLine($"| Gánh nặng thuế (Tax Burden: LNST/LNTT) | {current.TaxBurden.Value:N3} | Tỷ lệ lợi nhuận giữ lại sau thuế thu nhập DN |");
            sb.AppendLine($"| Gánh nặng lãi vay (Interest Burden: LNTT/EBIT) | {current.InterestBurden.Value:N3} | Tác động bào mòn của chi phí lãi vay đến EBIT |");
            sb.AppendLine($"| Biên hoạt động (Operating Margin: EBIT/Doanh thu) | {current.OperatingMarginPercent.Value:N2}% | Khả năng sinh lời cốt lõi trước chi phí tài chính |");
            sb.AppendLine($"| Vòng quay tài sản (Asset Turnover: Doanh thu/TTS) | {current.AssetTurnover:N3}x | Năng suất khai thác tài sản |");
            sb.AppendLine($"| Đòn bẩy tài chính (Equity Multiplier: TTS/VCSH) | {current.FinancialLeverage:N2}x | Đòn bẩy khuếch đại ROE |");
            sb.AppendLine();
        }

        return sb.ToString();
    }
}
