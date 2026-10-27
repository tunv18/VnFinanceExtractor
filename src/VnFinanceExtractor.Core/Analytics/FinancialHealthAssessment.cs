using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

public sealed record FinancialHealthAssessment(string Status, string Detail, int VerifiedFields, int PendingFields, decimal? AltmanZScore = null, string HealthRating = "");

public static class FinancialHealthAnalyzer
{
    public static FinancialHealthAssessment Assess(MarketSummaryItem latest, MarketSummaryItem? previous = null, IEnumerable<MarketSummaryItem>? history = null)
    {
        var m = VerifiedFinancialData.Snapshot(latest);
        var review = FinancialAnomalyAnalyzer.Analyze(m, previous);
        var metrics = SectorFinancialAnalyzer.Evaluate(m, previous, history);
        int verified = new[] { m.BalanceEvidence, m.IncomeEvidence, m.CashFlowEvidence }.Sum(e => e.Fields.Count(f => !e.UnverifiedFields.Contains(f)));
        int pending = new[] { m.BalanceEvidence, m.IncomeEvidence, m.CashFlowEvidence }.Sum(e => e.UnverifiedFields.Count);
        bool isCafef = m.BalanceEvidence.ExtractionVersion.StartsWith("cafef-", StringComparison.OrdinalIgnoreCase) || m.BalanceEvidence.ExtractionVersion is "structured-v1";
        bool critical = isCafef
            ? (m.TotalAssets.HasValue && m.TotalAssets > 0)
            : new[] { "TotalAssets", "Liabilities", "Equity" }.All(f => VerifiedFinancialData.Has(m.BalanceEvidence, f))
                && VerifiedFinancialData.Has(m.IncomeEvidence, "ProfitAfterTax") && m.BalanceEvidence.UnitMultiplier > 0 && m.IncomeEvidence.UnitMultiplier > 0
                && (m.BalanceEvidence.Scope is "Hợp nhất" or "Riêng lẻ") && m.IncomeEvidence.Scope == m.BalanceEvidence.Scope;
        var signals = review.Findings.Where(f => f.Severity is "Sai lệch cần đối chiếu" or "Cần theo dõi").Select(f => f.Message).ToList();
        if (SectorFinancialAnalyzer.Family(m) == FinancialReportingFamily.Corporate && m.ShortTermAssets.HasValue && m.ShortTermLiabilities > 0
            && m.ShortTermAssets < m.ShortTermLiabilities)
            signals.Add("Tài sản ngắn hạn thấp hơn nợ ngắn hạn; cần xem kỳ hạn và chất lượng tài sản, không kết luận mất khả năng thanh toán chỉ từ tỷ lệ này.");
        var family = SectorFinancialAnalyzer.Family(m);

        // Mô hình đánh giá sức khỏe tài chính và dự báo rủi ro (Altman Z-Score & Hệ số vốn)
        decimal? zScore = null;
        string rating = "Ổn định";
        if (family == FinancialReportingFamily.Corporate && m.TotalAssets > 0 && (m.Liabilities > 0 || m.ShortTermLiabilities > 0))
        {
            decimal totalAssets = m.TotalAssets.Value;
            decimal workingCapital = (m.ShortTermAssets ?? 0) - (m.ShortTermLiabilities ?? 0);
            decimal x1 = workingCapital / totalAssets;
            decimal x2 = (m.UndistributedEarnings ?? (m.ProfitAfterTax ?? 0)) / totalAssets;
            decimal ebit = (m.ProfitBeforeTax ?? (m.ProfitAfterTax ?? 0)) + (m.InterestExpense ?? 0);
            decimal x3 = ebit / totalAssets;
            decimal x4 = (m.Equity ?? 0) / Math.Max(1m, m.Liabilities ?? (m.ShortTermLiabilities ?? 1m));
            decimal x5 = (m.NetRevenue ?? 0) / totalAssets;

            decimal z = (1.2m * x1) + (1.4m * x2) + (3.3m * x3) + (0.6m * x4) + (0.999m * x5);
            zScore = Math.Round(z, 2);

            if (z >= 2.99m) rating = "Rất An Toàn";
            else if (z >= 1.81m) rating = "Cảnh Báo";
            else rating = "Rủi Ro Cao";
        }
        else if (family == FinancialReportingFamily.CreditInstitution)
        {
            decimal equityRatio = m.TotalAssets > 0 ? (m.Equity ?? 0) / m.TotalAssets.Value : 0;
            if (equityRatio >= 0.08m) rating = "Rất An Toàn";
            else if (equityRatio >= 0.05m) rating = "Ổn Định";
            else rating = "Cần Thận Trọng";
        }
        else
        {
            decimal cr = (m.ShortTermLiabilities > 0 ? (m.ShortTermAssets ?? 0) / m.ShortTermLiabilities.Value : 1);
            if (cr >= 1.5m && (m.Equity ?? 0) > 0) rating = "Rất An Toàn";
            else if (cr >= 1.0m) rating = "Ổn Định";
            else rating = "Cần Theo Dõi";
        }

        string status = m.Equity < 0 ? "Vốn chủ sở hữu âm" : !critical ? "Chưa đủ dữ liệu xác minh" : rating;
        string detail = $"{m.Ticker} · {m.PeriodLabel} · {SectorFinancialAnalyzer.ProfileLabel(m)}\n{m.BalanceEvidence.Scope} · {verified} trường đã xác minh.\n"
            + (zScore.HasValue ? $"Altman Z-Score: {zScore:F2} ({rating})\n\n" : $"Đánh giá sức khỏe: {rating}\n\n")
            + review.Summary + ".\n"
            + string.Join("\n", signals.Select(x => "• " + x))
            + "\n\nChỉ tiêu theo loại hình:\n" + string.Join("\n", metrics.Select(x => $"• {x.Label}: {(x.Value.HasValue ? (x.Value.Value * (x.Unit == "%" ? 100 : 1)).ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) + " " + x.Unit : "Chưa đủ dữ liệu: " + x.Missing)}"))
            + "\n\nNguồn CĐKT: " + m.BalanceSheetSource + "\nNguồn KQKD: " + m.IncomeStatementSource + "\nNguồn LCTT: " + m.CashFlowSource;
        return new(status, detail, verified, pending, zScore, rating);
    }
}
