using System.Text.RegularExpressions;

namespace VnFinanceExtractor.Core.Domain;

public sealed record SectorField(string Key, FinancialReportingFamily Family, string Statement, string Label, params string[] SourceLabels);

/// <summary>Explicit labels only. Gross loans, earned premiums and regulatory capital are not inferred from similar totals.</summary>
public static class SectorFinancialCatalog
{
    public static IReadOnlyList<SectorField> Fields { get; } = [
        new("Bank.LoansGross", FinancialReportingFamily.CreditInstitution, "BS", "Dư nợ cho vay khách hàng trước dự phòng", "Dư nợ cho vay khách hàng trước dự phòng", "Cho vay khách hàng trước dự phòng"),
        new("Bank.CustomerDeposits", FinancialReportingFamily.CreditInstitution, "BS", "Tiền gửi khách hàng", "Tiền gửi của khách hàng"),
        new("Bank.DemandDeposits", FinancialReportingFamily.CreditInstitution, "BS", "Tiền gửi không kỳ hạn của khách hàng", "Tiền gửi không kỳ hạn của khách hàng", "Tiền gửi khách hàng không kỳ hạn"),
        new("Bank.LoanLossExpense", FinancialReportingFamily.CreditInstitution, "IS", "Chi phí dự phòng rủi ro cho vay khách hàng", "Chi phí dự phòng rủi ro cho vay khách hàng"),
        new("Bank.NonPerformingLoans", FinancialReportingFamily.CreditInstitution, "BS", "Nợ xấu nhóm 3–5", "Tổng nợ xấu", "Nợ xấu nhóm 3-5"),
        new("Bank.LoanLossReserves", FinancialReportingFamily.CreditInstitution, "BS", "Dự phòng rủi ro cho vay khách hàng", "Dự phòng rủi ro cho vay khách hàng"),
        new("Bank.EarningAssets", FinancialReportingFamily.CreditInstitution, "BS", "Tài sản sinh lãi", "Tài sản sinh lãi", "Tổng tài sản sinh lãi"),
        new("Bank.EligibleCapital", FinancialReportingFamily.CreditInstitution, "BS", "Vốn tự có đủ điều kiện", "Vốn tự có đủ điều kiện"),
        new("Bank.RiskWeightedAssets", FinancialReportingFamily.CreditInstitution, "BS", "Tổng tài sản có rủi ro", "Tổng tài sản có rủi ro"),
        new("Bank.NetInterestIncome", FinancialReportingFamily.CreditInstitution, "IS", "Thu nhập lãi thuần", "Thu nhập lãi thuần"),
        new("Bank.OperatingIncome", FinancialReportingFamily.CreditInstitution, "IS", "Tổng thu nhập hoạt động", "Tổng thu nhập hoạt động"),
        new("Bank.OperatingExpenses", FinancialReportingFamily.CreditInstitution, "IS", "Chi phí hoạt động", "Chi phí hoạt động"),
        new("Corporate.TradeReceivables", FinancialReportingFamily.Corporate, "BS", "Phải thu khách hàng ngắn hạn", "Phải thu ngắn hạn của khách hàng"),
        new("Corporate.TradePayables", FinancialReportingFamily.Corporate, "BS", "Phải trả người bán ngắn hạn", "Phải trả người bán ngắn hạn"),
        new("Corporate.Purchases", FinancialReportingFamily.Corporate, "IS", "Giá trị mua hàng dùng tính chu kỳ thanh toán", "Giá trị mua hàng trong kỳ"),
        new("Corporate.CreditSales", FinancialReportingFamily.Corporate, "IS", "Doanh thu bán chịu thuần", "Doanh thu bán chịu thuần"),
        new("Corporate.OperatingEbit", FinancialReportingFamily.Corporate, "IS", "EBIT hoạt động đã chuẩn hóa", "EBIT hoạt động đã chuẩn hóa"),
        new("Corporate.OperatingTax", FinancialReportingFamily.Corporate, "IS", "Thuế thu nhập phân bổ cho hoạt động đã chuẩn hóa", "Thuế thu nhập phân bổ cho hoạt động đã chuẩn hóa"),
        new("Corporate.NonOperatingCash", FinancialReportingFamily.Corporate, "BS", "Tiền ngoài hoạt động khi tính vốn đầu tư", "Tiền ngoài hoạt động khi tính vốn đầu tư"),
        new("Corporate.NonOperatingAssets", FinancialReportingFamily.Corporate, "BS", "Tài sản ngoài hoạt động loại trừ tiền khi tính vốn đầu tư", "Tài sản ngoài hoạt động loại trừ tiền khi tính vốn đầu tư"),
        new("Corporate.Nopat", FinancialReportingFamily.Corporate, "IS", "Lợi nhuận hoạt động sau thuế NOPAT", "Lợi nhuận hoạt động sau thuế NOPAT"),
        new("Corporate.InvestedCapital", FinancialReportingFamily.Corporate, "BS", "Vốn đầu tư vào hoạt động đã điều chỉnh", "Vốn đầu tư vào hoạt động đã điều chỉnh"),
        new("Securities.MarginLoans", FinancialReportingFamily.Securities, "BS", "Dư nợ cho vay ký quỹ", "Dư nợ cho vay ký quỹ", "Cho vay giao dịch ký quỹ"),
        new("Securities.FvtplAssets", FinancialReportingFamily.Securities, "BS", "Tài sản tài chính FVTPL", "Tài sản tài chính ghi nhận thông qua lãi/lỗ FVTPL", "Các tài sản tài chính ghi nhận thông qua lãi/lỗ FVTPL"),
        new("Securities.AvailableCapital", FinancialReportingFamily.Securities, "BS", "Vốn khả dụng", "Vốn khả dụng"),
        new("Securities.TotalRisk", FinancialReportingFamily.Securities, "BS", "Tổng giá trị rủi ro", "Tổng giá trị rủi ro"),
        new("Securities.BrokerageRevenue", FinancialReportingFamily.Securities, "IS", "Doanh thu môi giới", "Doanh thu nghiệp vụ môi giới chứng khoán"),
        new("Securities.MarginIncome", FinancialReportingFamily.Securities, "IS", "Thu nhập cho vay ký quỹ", "Thu nhập từ cho vay ký quỹ"),
        new("Securities.OperatingRevenue", FinancialReportingFamily.Securities, "IS", "Tổng doanh thu hoạt động", "Tổng doanh thu hoạt động", "Cộng doanh thu hoạt động", "Doanh thu hoạt động"),
        new("Insurance.NetEarnedPremiums", FinancialReportingFamily.Insurance, "IS", "Phí bảo hiểm thuần được hưởng", "Phí bảo hiểm thuần được hưởng"),
        new("Insurance.NetIncurredClaims", FinancialReportingFamily.Insurance, "IS", "Chi phí bồi thường phát sinh thuần", "Chi phí bồi thường phát sinh thuần", "Tổn thất phát sinh thuần"),
        new("Insurance.UnderwritingExpenses", FinancialReportingFamily.Insurance, "IS", "Chi phí khai thác và quản lý bảo hiểm", "Chi phí khai thác và quản lý bảo hiểm"),
        new("Insurance.AvailableMargin", FinancialReportingFamily.Insurance, "BS", "Biên khả năng thanh toán thực có", "Biên khả năng thanh toán thực có"),
        new("Insurance.RequiredMargin", FinancialReportingFamily.Insurance, "BS", "Biên khả năng thanh toán tối thiểu theo báo cáo", "Biên khả năng thanh toán tối thiểu")
    ];

    public static string NormalizeLabel(string text)
    {
        text = (text ?? "").Normalize(System.Text.NormalizationForm.FormD);
        text = new string(text.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray())
            .Replace('đ', 'd').Replace('Đ', 'D').ToUpperInvariant();
        text = Regex.Replace(text, @"^\s*(?:(?:[IVXLCDM]+|\d+(?:\.\d+)*|[A-Z])(?:\.|\s+|-|\))\s*)+", "");
        return Regex.Replace(Regex.Replace(text, @"[^A-Z0-9]+", " "), @"\s+", " ").Trim();
    }
}
