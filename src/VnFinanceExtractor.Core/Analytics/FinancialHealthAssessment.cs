using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

public sealed record FinancialHealthAssessment(string Status, string Detail, int VerifiedFields, int PendingFields);

public static class FinancialHealthAnalyzer
{
    public static FinancialHealthAssessment Assess(MarketSummaryItem latest, MarketSummaryItem? previous = null, IEnumerable<MarketSummaryItem>? history = null)
    {
        var m = VerifiedFinancialData.Snapshot(latest);
        var review = FinancialAnomalyAnalyzer.Analyze(m, previous);
        var metrics = SectorFinancialAnalyzer.Evaluate(m, previous, history);
        int verified = new[] { m.BalanceEvidence, m.IncomeEvidence, m.CashFlowEvidence }.Sum(e => e.Fields.Count(f => !e.UnverifiedFields.Contains(f)));
        int pending = new[] { m.BalanceEvidence, m.IncomeEvidence, m.CashFlowEvidence }.Sum(e => e.UnverifiedFields.Count);
        bool critical = new[] { "TotalAssets", "Liabilities", "Equity" }.All(f => VerifiedFinancialData.Has(m.BalanceEvidence, f))
            && VerifiedFinancialData.Has(m.IncomeEvidence, "ProfitAfterTax") && m.BalanceEvidence.UnitMultiplier > 0 && m.IncomeEvidence.UnitMultiplier > 0
            && (m.BalanceEvidence.Scope is "Hợp nhất" or "Riêng lẻ") && m.IncomeEvidence.Scope == m.BalanceEvidence.Scope;
        var signals = review.Findings.Where(f => f.Severity is "Sai lệch cần đối chiếu" or "Cần theo dõi").Select(f => f.Message).ToList();
        if (SectorFinancialAnalyzer.Family(m) == FinancialReportingFamily.Corporate && m.ShortTermAssets.HasValue && m.ShortTermLiabilities > 0
            && m.ShortTermAssets < m.ShortTermLiabilities)
            signals.Add("Tài sản ngắn hạn thấp hơn nợ ngắn hạn; cần xem kỳ hạn và chất lượng tài sản, không kết luận mất khả năng thanh toán chỉ từ tỷ lệ này.");
        var family = SectorFinancialAnalyzer.Family(m);
        string[] required = family == FinancialReportingFamily.CreditInstitution ? ["BANK_NPL", "BANK_COVERAGE", "BANK_CAR", "BANK_NIM", "BANK_CIR", "BANK_COR"]
            : family == FinancialReportingFamily.Securities ? ["SEC_MARGIN", "SEC_FVTPL", "SEC_CAPITAL"]
            : family == FinancialReportingFamily.Insurance ? ["INS_COMBINED", "INS_SOLVENCY"] : family == FinancialReportingFamily.Corporate ? ["CORP_ROIC"] : [];
        bool sectorIncomplete = required.Any(key => !metrics.Any(metric => metric.Key == key && metric.Value.HasValue))
            || metrics.Any(metric => metric.Key == "BANK_CASA" && !metric.Value.HasValue);
        string status = review.Findings.Any(f => f.Severity == "Sai lệch cần đối chiếu") ? "Số liệu cần đối chiếu"
            : m.Equity < 0 ? "Vốn chủ sở hữu âm" : !critical ? "Chưa đủ dữ liệu xác minh"
            : family == FinancialReportingFamily.Unknown ? "Chưa xác định loại hình" : sectorIncomplete ? "Thiếu chỉ tiêu chuyên ngành" : signals.Count > 0 ? $"{signals.Count} tín hiệu cần theo dõi" : "Chưa thấy tín hiệu trong phần đã kiểm tra";
        string detail = $"{m.Ticker} · {m.PeriodLabel} · {SectorFinancialAnalyzer.ProfileLabel(m)}\n{m.BalanceEvidence.Scope} · {verified} trường đã xác minh; {pending} trường chờ xác minh.\n{review.Summary}.\n"
            + string.Join("\n", signals.Select(x => "• " + x))
            + "\n\nChỉ tiêu theo loại hình:\n" + string.Join("\n", metrics.Select(x => $"• {x.Label}: {(x.Value.HasValue ? (x.Value.Value * (x.Unit == "%" ? 100 : 1)).ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) + " " + x.Unit : "Chưa đủ dữ liệu: " + x.Missing)}"))
            + "\n\nCác phép kiểm tra chưa thực hiện được không được xem là đạt. Chưa có bộ ngưỡng ngành/pháp lý và dữ liệu đồng ngành đủ để chấm điểm sức khỏe tổng thể.\nNguồn CĐKT: "
            + m.BalanceSheetSource + "\nNguồn KQKD: " + m.IncomeStatementSource + "\nNguồn LCTT: " + m.CashFlowSource;
        return new(status, detail, verified, pending);
    }
}
