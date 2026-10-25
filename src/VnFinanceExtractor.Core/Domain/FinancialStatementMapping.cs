using System.Text.RegularExpressions;

namespace VnFinanceExtractor.Core.Domain;

/// <summary>Semantic identities across forms. Source row codes are retained, never equated across reporting families.</summary>
public static class FinancialStatementMapping
{
    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["TotalAssets"] = ["Tổng tài sản"], ["TotalResources"] = ["Tổng nguồn vốn"],
        ["ShortTermReceivables"] = ["Các khoản phải thu ngắn hạn"], ["LongTermReceivables"] = ["Các khoản phải thu dài hạn"],
        ["ShortTermInvestments"] = ["Các khoản đầu tư tài chính ngắn hạn"],
        ["LongTermInvestments"] = ["Các khoản đầu tư tài chính dài hạn"],
        ["CashAndEquivalents"] = ["Tiền và các khoản tương đương tiền"],
        ["LongTermInProgressAssets"] = ["Tài sản dài hạn dở dang", "Chi phí xây dựng cơ bản dở dang"],
        ["NetRevenue"] = ["Doanh thu thuần về bán hàng và cung cấp dịch vụ"],
        ["GrossProfit"] = ["Lợi nhuận gộp về bán hàng và cung cấp dịch vụ"],
        ["OperatingProfit"] = ["Lợi nhuận thuần từ hoạt động kinh doanh", "Lợi nhuận từ hoạt động kinh doanh"],
        ["ProfitBeforeTax"] = ["Lợi nhuận kế toán trước thuế", "Lợi nhuận trước thuế", "Tổng lợi nhuận trước thuế"],
        ["ProfitAfterTax"] = ["Lợi nhuận sau thuế thu nhập doanh nghiệp", "Lợi nhuận sau thuế TNDN"],
        ["CurrentTaxExpense"] = ["Chi phí thuế thu nhập doanh nghiệp hiện hành"],
        ["DeferredTaxExpense"] = ["Chi phí thuế thu nhập doanh nghiệp hoãn lại"],
        ["CapitalExpenditure"] = ["Tiền chi để mua sắm, xây dựng TSCĐ và các tài sản dài hạn khác", "Tiền chi mua sắm, xây dựng TSCĐ và tài sản dài hạn khác"],
        ["OperatingCashFlow"] = ["Lưu chuyển tiền thuần từ hoạt động sản xuất kinh doanh"],
        ["NetCashFlow"] = ["Lưu chuyển tiền thuần trong kỳ báo cáo"],
        ["BeginningCash"] = ["Tiền và tương đương tiền đầu năm"],
        ["BasicEarningsPerShare"] = ["Lãi cơ bản trên cổ phiếu thường", "Lãi cơ bản trên mỗi cổ phiếu", "Thu nhập cơ bản trên cổ phiếu"]
    };

    public static string NormalizeLabel(string label)
    {
        // Strip only arithmetic references, not semantic qualifications such as "công ty mẹ" or "lũy kế".
        label = Regex.Replace(label, @"\(\s*\d+(?:\s*[=+−-]\s*\d+)*\s*\)", " ");
        label = Regex.Replace(label, @"\([^)]*[=+][^)]*\)", " ");
        label = Regex.Replace(label, @"^\s*[-–]?\s*(?:Trong đó\s*:)?\s*", "", RegexOptions.IgnoreCase);
        label = Regex.Replace(label, @"\((?:Đồng|VNĐ|VND)\s*/\s*(?:1\s*)?cổ phiếu\)", "", RegexOptions.IgnoreCase);
        label = SectorFinancialCatalog.NormalizeLabel(label).Replace("HDKD", "HOAT DONG KINH DOANH").Replace("TNDN", "THU NHAP DOANH NGHIEP");
        return Regex.Replace(label, @"\s+", " ").Trim();
    }

    public static FinancialFieldDefinition? Find(string statement, string label, FinancialReportingFamily family)
    {
        string normalized = NormalizeLabel(label);
        var matches = FinancialFieldCatalog.EditableFields(family).Where(f => f.Statement == statement &&
            (NormalizeLabel(f.Label) == normalized || Aliases.TryGetValue(f.Field, out var aliases) && aliases.Any(a => NormalizeLabel(a) == normalized)
             || SectorFinancialCatalog.Fields.Any(s => s.Key == f.Field && s.SourceLabels.Any(a => NormalizeLabel(a) == normalized)))).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}
