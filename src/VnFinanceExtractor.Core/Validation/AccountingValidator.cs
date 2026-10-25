using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Validation;

/// <summary>
/// Bộ kiểm định tính toàn vẹn và cân đối kế toán theo Chuẩn mực Kế toán VN (Thông tư 200/2014/TT-BTC)
/// </summary>
public static class AccountingValidator
{
    private const decimal RoundingTolerance = 1000m; // Dung sai do làm tròn số học (1.000 VNĐ)

    public static AuditReport Audit(BalanceSheet? bs, IncomeStatement? inc = null, CashFlowStatement? cf = null)
    {
        var report = new AuditReport
        {
            Ticker = bs?.Ticker ?? inc?.Ticker ?? cf?.Ticker ?? "UNKNOWN",
            Year = bs?.Year ?? inc?.Year ?? cf?.Year ?? 0,
            Quarter = bs?.Quarter ?? inc?.Quarter ?? cf?.Quarter ?? 0,
            Status = IntegrityStatus.Balanced
        };

        var completeness = ExtractionCompleteness.Assess(bs, inc, cf);
        if (!completeness.IsComplete)
        {
            report.Status = IntegrityStatus.InsufficientData;
            report.Findings.Add(completeness.Status);
        }
        if (bs != null)
        {
            AuditBalanceSheet(bs, report);
        }

        if (inc != null)
        {
            AuditIncomeStatement(inc, report);
        }

        if (cf != null)
        {
            AuditCashFlow(cf, report);
        }

        if (bs != null && cf != null)
        {
            AuditCrossCheck(bs, cf, report);
        }

        if (report.Findings.Any(f => f.StartsWith("[KQKD]") || f.StartsWith("[BẤT THƯỜNG")
            || f.StartsWith("[LƯU CHUYỂN TIỀN]") || f.StartsWith("[ĐỐI CHIẾU CHÉO]")))
            report.Status = IntegrityStatus.CriticalDiscrepancy;

        return report;
    }

    private static bool Has(StatementEvidence evidence, params string[] fields) => fields.All(f => evidence.Fields.Contains(f) && !evidence.UnverifiedFields.Contains(f));
    private static decimal Tolerance(StatementEvidence evidence) => evidence.UnitMultiplier is > 0 ? RoundingTolerance / evidence.UnitMultiplier.Value : 0m;

    private static void AuditBalanceSheet(BalanceSheet bs, AuditReport report)
    {
        // 1. Kiểm tra Cân đối cốt lõi: TỔNG TÀI SẢN == TỔNG NGUỒN VỐN (Mã 270 == Mã 440)
        if (!Has(bs.Evidence, nameof(bs.TotalAssets), nameof(bs.TotalResources)))
        { report.Findings.Add("Thiếu tổng tài sản/nguồn vốn; chưa kiểm định cân đối."); return; }
        decimal diff = Math.Abs(bs.TotalAssets - bs.TotalResources);
        report.BalanceDiscrepancy = diff;

        if (diff > Tolerance(bs.Evidence))
        {
            report.Status = IntegrityStatus.CriticalDiscrepancy;
            report.Findings.Add($"[LỖI CÂN ĐỐI] Tổng Tài sản ({bs.TotalAssets:N0}) != Tổng Nguồn vốn ({bs.TotalResources:N0}). Chênh lệch: {diff:N0} (đơn vị gốc BCTC)");
        }
        else if (diff > 0)
        {
            if (report.Status == IntegrityStatus.Balanced)
                report.Status = IntegrityStatus.ImbalanceWarning;
            report.Findings.Add($"[CẢNH BÁO LÀM TRÒN] Chênh lệch nhỏ giữa Tài sản và Nguồn vốn: {diff:N0} (đơn vị gốc BCTC)");
        }

        // 2. Kiểm tra Cấu trúc Tài sản: TS Ngắn hạn + TS Dài hạn == Tổng Tài sản (100 + 200 == 270)
        decimal sumAssets = bs.ShortTermAssets + bs.LongTermAssets;
        if (Has(bs.Evidence, nameof(bs.ShortTermAssets), nameof(bs.LongTermAssets)) && bs.TotalAssets > 0 && Math.Abs(sumAssets - bs.TotalAssets) > Tolerance(bs.Evidence))
        {
            report.Findings.Add($"[BẤT THƯỜNG TÀI SẢN] Tổng (TSNH + TSDH) = {sumAssets:N0} != Tổng Tài sản ghi nhận = {bs.TotalAssets:N0}");
        }

        // 3. Kiểm tra Cấu trúc Nguồn vốn: Nợ phải trả + Vốn CSH == Tổng Nguồn vốn (300 + 400 == 440)
        decimal sumResources = bs.Liabilities + bs.Equity;
        if (Has(bs.Evidence, nameof(bs.Liabilities), nameof(bs.Equity)) && bs.TotalResources > 0 && Math.Abs(sumResources - bs.TotalResources) > Tolerance(bs.Evidence))
        {
            report.Findings.Add($"[BẤT THƯỜNG NGUỒN VỐN] Tổng (Nợ + Vốn CSH) = {sumResources:N0} != Tổng Nguồn vốn ghi nhận = {bs.TotalResources:N0}");
        }
    }

    private static void AuditIncomeStatement(IncomeStatement inc, AuditReport report)
    {
        // 1. Doanh thu thuần == Doanh thu gộp - Giảm trừ (10 == 01 - 02)
        if (Has(inc.Evidence, nameof(inc.GrossRevenue), nameof(inc.RevenueDeductions), nameof(inc.NetRevenue)))
        {
            decimal expectedNet = inc.GrossRevenue - inc.RevenueDeductions;
            if (Math.Abs(expectedNet - inc.NetRevenue) > Tolerance(inc.Evidence))
            {
                report.Findings.Add($"[KQKD] Doanh thu thuần ({inc.NetRevenue:N0}) không khớp với DT gộp trừ giảm trừ ({expectedNet:N0})");
            }
        }

        // 2. Lợi nhuận gộp == Doanh thu thuần - Giá vốn (20 == 10 - 11)
        if (Has(inc.Evidence, nameof(inc.NetRevenue), nameof(inc.CostOfGoodsSold), nameof(inc.GrossProfit)))
        {
            decimal expectedGrossProfit = inc.NetRevenue - inc.CostOfGoodsSold;
            if (Math.Abs(expectedGrossProfit - inc.GrossProfit) > Tolerance(inc.Evidence))
            {
                report.Findings.Add($"[KQKD] Lợi nhuận gộp ({inc.GrossProfit:N0}) lệch so với (DTT - Giá vốn) = {expectedGrossProfit:N0}");
            }
        }

        // 3. Lợi nhuận sau thuế == LN trước thuế - Thuế TNDN (60 == 50 - 51 - 52)
        if (Has(inc.Evidence, nameof(inc.ProfitBeforeTax), nameof(inc.CurrentTaxExpense), nameof(inc.DeferredTaxExpense), nameof(inc.ProfitAfterTax)))
        {
            decimal expectedPat = inc.ProfitBeforeTax - inc.CurrentTaxExpense - inc.DeferredTaxExpense;
            if (Math.Abs(expectedPat - inc.ProfitAfterTax) > Tolerance(inc.Evidence))
            {
                report.Findings.Add($"[KQKD] Lợi nhuận sau thuế ({inc.ProfitAfterTax:N0}) lệch so với (LNTT - Chi phí thuế) = {expectedPat:N0}");
            }
        }
    }

    private static void AuditCashFlow(CashFlowStatement cf, AuditReport report)
    {
        // 1. LCTT Thuần == HĐKD + HĐĐT + HĐTC (50 == 20 + 30 + 40)
        if (!Has(cf.Evidence, nameof(cf.OperatingCashFlow), nameof(cf.InvestingCashFlow), nameof(cf.FinancingCashFlow), nameof(cf.NetCashFlow))) return;
        decimal sumCf = cf.OperatingCashFlow + cf.InvestingCashFlow + cf.FinancingCashFlow;
        if (Math.Abs(sumCf - cf.NetCashFlow) > Tolerance(cf.Evidence))
        {
            report.Findings.Add($"[LƯU CHUYỂN TIỀN] LCTT thuần trong kỳ ({cf.NetCashFlow:N0}) lệch tổng 3 dòng tiền ({sumCf:N0})");
        }

        report.Findings.Add("Đối chiếu tiền đầu/cuối kỳ cần cả ảnh hưởng tỷ giá (mã 61); chưa kết luận khi thiếu trường này.");
    }

    private static void AuditCrossCheck(BalanceSheet bs, CashFlowStatement cf, AuditReport report)
    {
        // Đối chiếu chéo: Tiền và tương đương tiền cuối kỳ trên Báo cáo LCTT phải khớp với Tiền trên CĐKT (Mã 70 LCTT == Mã 110 CĐKT)
        if (Has(cf.Evidence, nameof(cf.EndingCash)) && Has(bs.Evidence, nameof(bs.CashAndEquivalents))
            && cf.Evidence.UnitMultiplier is > 0 && bs.Evidence.UnitMultiplier is > 0
            && cf.Evidence.Scope == bs.Evidence.Scope && bs.Evidence.Scope is "Hợp nhất" or "Riêng lẻ")
        {
            decimal diff = Math.Abs(cf.EndingCash * cf.Evidence.UnitMultiplier!.Value - bs.CashAndEquivalents * bs.Evidence.UnitMultiplier!.Value);
            if (diff > RoundingTolerance)
            {
                report.Findings.Add($"[ĐỐI CHIẾU CHÉO] Tiền cuối kỳ trên LCTT ({cf.EndingCash:N0}) lệch với Tiền & Tương đương tiền trên CĐKT ({bs.CashAndEquivalents:N0}) - Chênh lệch: {diff:N0} (đơn vị gốc BCTC)");
            }
        }
    }
}
