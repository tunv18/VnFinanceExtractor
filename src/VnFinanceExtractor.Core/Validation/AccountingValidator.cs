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

        return report;
    }

    private static void AuditBalanceSheet(BalanceSheet bs, AuditReport report)
    {
        // 1. Kiểm tra Cân đối cốt lõi: TỔNG TÀI SẢN == TỔNG NGUỒN VỐN (Mã 270 == Mã 440)
        decimal diff = Math.Abs(bs.TotalAssets - bs.TotalResources);
        report.BalanceDiscrepancy = diff;

        if (diff > RoundingTolerance)
        {
            report.Status = IntegrityStatus.CriticalDiscrepancy;
            report.Findings.Add($"[LỖI CÂN ĐỐI] Tổng Tài sản ({bs.TotalAssets:N0}) != Tổng Nguồn vốn ({bs.TotalResources:N0}). Chênh lệch: {diff:N0} VNĐ");
        }
        else if (diff > 0)
        {
            if (report.Status == IntegrityStatus.Balanced)
                report.Status = IntegrityStatus.ImbalanceWarning;
            report.Findings.Add($"[CẢNH BÁO LÀM TRÒN] Chênh lệch nhỏ giữa Tài sản và Nguồn vốn: {diff:N0} VNĐ");
        }

        // 2. Kiểm tra Cấu trúc Tài sản: TS Ngắn hạn + TS Dài hạn == Tổng Tài sản (100 + 200 == 270)
        decimal sumAssets = bs.ShortTermAssets + bs.LongTermAssets;
        if (bs.TotalAssets > 0 && Math.Abs(sumAssets - bs.TotalAssets) > RoundingTolerance)
        {
            report.Findings.Add($"[BẤT THƯỜNG TÀI SẢN] Tổng (TSNH + TSDH) = {sumAssets:N0} != Tổng Tài sản ghi nhận = {bs.TotalAssets:N0}");
        }

        // 3. Kiểm tra Cấu trúc Nguồn vốn: Nợ phải trả + Vốn CSH == Tổng Nguồn vốn (300 + 400 == 440)
        decimal sumResources = bs.Liabilities + bs.Equity;
        if (bs.TotalResources > 0 && Math.Abs(sumResources - bs.TotalResources) > RoundingTolerance)
        {
            report.Findings.Add($"[BẤT THƯỜNG NGUỒN VỐN] Tổng (Nợ + Vốn CSH) = {sumResources:N0} != Tổng Nguồn vốn ghi nhận = {bs.TotalResources:N0}");
        }
    }

    private static void AuditIncomeStatement(IncomeStatement inc, AuditReport report)
    {
        // 1. Doanh thu thuần == Doanh thu gộp - Giảm trừ (10 == 01 - 02)
        if (inc.GrossRevenue > 0)
        {
            decimal expectedNet = inc.GrossRevenue - inc.RevenueDeductions;
            if (Math.Abs(expectedNet - inc.NetRevenue) > RoundingTolerance)
            {
                report.Findings.Add($"[KQKD] Doanh thu thuần ({inc.NetRevenue:N0}) không khớp với DT gộp trừ giảm trừ ({expectedNet:N0})");
            }
        }

        // 2. Lợi nhuận gộp == Doanh thu thuần - Giá vốn (20 == 10 - 11)
        if (inc.NetRevenue > 0 && inc.CostOfGoodsSold > 0)
        {
            decimal expectedGrossProfit = inc.NetRevenue - inc.CostOfGoodsSold;
            if (Math.Abs(expectedGrossProfit - inc.GrossProfit) > RoundingTolerance)
            {
                report.Findings.Add($"[KQKD] Lợi nhuận gộp ({inc.GrossProfit:N0}) lệch so với (DTT - Giá vốn) = {expectedGrossProfit:N0}");
            }
        }

        // 3. Lợi nhuận sau thuế == LN trước thuế - Thuế TNDN (60 == 50 - 51 - 52)
        if (inc.ProfitBeforeTax != 0 && (inc.CurrentTaxExpense != 0 || inc.DeferredTaxExpense != 0))
        {
            decimal expectedPat = inc.ProfitBeforeTax - inc.CurrentTaxExpense - inc.DeferredTaxExpense;
            if (Math.Abs(expectedPat - inc.ProfitAfterTax) > RoundingTolerance)
            {
                report.Findings.Add($"[KQKD] Lợi nhuận sau thuế ({inc.ProfitAfterTax:N0}) lệch so với (LNTT - Chi phí thuế) = {expectedPat:N0}");
            }
        }
    }

    private static void AuditCashFlow(CashFlowStatement cf, AuditReport report)
    {
        // 1. LCTT Thuần == HĐKD + HĐĐT + HĐTC (50 == 20 + 30 + 40)
        decimal sumCf = cf.OperatingCashFlow + cf.InvestingCashFlow + cf.FinancingCashFlow;
        if (Math.Abs(sumCf - cf.NetCashFlow) > RoundingTolerance)
        {
            report.Findings.Add($"[LƯU CHUYỂN TIỀN] LCTT thuần trong kỳ ({cf.NetCashFlow:N0}) lệch tổng 3 dòng tiền ({sumCf:N0})");
        }

        // 2. Tiền cuối kỳ == Tiền đầu kỳ + LCTT thuần (70 == 60 + 50)
        if (cf.BeginningCash != 0 || cf.EndingCash != 0)
        {
            decimal expectedEnd = cf.BeginningCash + cf.NetCashFlow;
            if (Math.Abs(expectedEnd - cf.EndingCash) > RoundingTolerance)
            {
                report.Findings.Add($"[LƯU CHUYỂN TIỀN] Tiền cuối kỳ ({cf.EndingCash:N0}) lệch so với (Tiền đầu kỳ + Tiền thuần) = {expectedEnd:N0}");
            }
        }
    }

    private static void AuditCrossCheck(BalanceSheet bs, CashFlowStatement cf, AuditReport report)
    {
        // Đối chiếu chéo: Tiền và tương đương tiền cuối kỳ trên Báo cáo LCTT phải khớp với Tiền trên CĐKT (Mã 70 LCTT == Mã 110 CĐKT)
        if (cf.EndingCash > 0 && bs.CashAndEquivalents > 0)
        {
            decimal diff = Math.Abs(cf.EndingCash - bs.CashAndEquivalents);
            if (diff > RoundingTolerance)
            {
                report.Findings.Add($"[ĐỐI CHIẾU CHÉO] Tiền cuối kỳ trên LCTT ({cf.EndingCash:N0}) lệch với Tiền & Tương đương tiền trên CĐKT ({bs.CashAndEquivalents:N0}) - Chênh lệch: {diff:N0} VNĐ");
            }
        }
    }
}
