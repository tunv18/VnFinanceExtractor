using System.Text.RegularExpressions;

namespace VnFinanceExtractor.Core.Domain;

/// <summary>Semantic identities across forms. Source row codes are retained, never equated across reporting families.</summary>
public static class FinancialStatementMapping
{
    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["TotalAssets"] = ["Tổng tài sản", "Tổng cộng tài sản"],
        ["TotalResources"] = ["Tổng nguồn vốn", "Tổng cộng nguồn vốn", "Tổng nợ phải trả và vốn chủ sở hữu", "Tổng cộng nợ phải trả và vốn chủ sở hữu", "Tổng cộng nợ phải trả và vốn chủ sờ hữu", "Tổng nợ và vốn chủ sở hữu"],
        ["Liabilities"] = ["Nợ phải trả", "Tổng nợ phải trả", "Tổng cộng nợ phải trả", "Nợ phải trả ngắn hạn và dài hạn"],
        ["Equity"] = ["Vốn chủ sở hữu", "Tổng vốn chủ sở hữu", "Tổng cộng vốn chủ sở hữu", "Vốn và các quỹ"],
        ["ShortTermReceivables"] = ["Các khoản phải thu ngắn hạn"],
        ["LongTermReceivables"] = ["Các khoản phải thu dài hạn"],
        ["ShortTermInvestments"] = ["Các khoản đầu tư tài chính ngắn hạn"],
        ["LongTermInvestments"] = ["Các khoản đầu tư tài chính dài hạn"],
        ["CashAndEquivalents"] = ["Tiền và các khoản tương đương tiền", "Tiền mặt vàng bạc đá quý"],
        ["LongTermInProgressAssets"] = ["Tài sản dài hạn dở dang", "Chi phí xây dựng cơ bản dở dang"],
        ["GrossProfit"] = ["Lợi nhuận gộp về bán hàng và cung cấp dịch vụ"],
        ["OperatingProfit"] = ["Lợi nhuận thuần từ hoạt động kinh doanh", "Lợi nhuận từ hoạt động kinh doanh", "Kết quả hoạt động", "Lợi nhuận thuần từ hoạt động kinh doanh trước chi phí dự phòng rủi ro tín dụng"],
        ["ProfitBeforeTax"] = ["Lợi nhuận kế toán trước thuế", "Lợi nhuận trước thuế", "Tổng lợi nhuận trước thuế", "Tổng lợi nhuận kế toán trước thuế"],
        ["ProfitAfterTax"] = ["Lợi nhuận sau thuế thu nhập doanh nghiệp", "Lợi nhuận sau thuế TNDN", "Lợi nhuận sau thuế", "Lợi nhuận kế toán sau thuế TNDN", "Lợi nhuận kế toán sau thuế", "Tổng lợi nhuận sau thuế", "Tổng lợi nhuận kế toán sau thuế"],
        ["CurrentTaxExpense"] = ["Chi phí thuế thu nhập doanh nghiệp hiện hành", "Chi phí thuế TNDN hiện hành"],
        ["DeferredTaxExpense"] = ["Chi phí thuế thu nhập doanh nghiệp hoãn lại", "Chi phí thuế TNDN hoãn lại"],
        ["CapitalExpenditure"] = ["Tiền chi để mua sắm, xây dựng TSCĐ và các tài sản dài hạn khác", "Tiền chi mua sắm, xây dựng TSCĐ và tài sản dài hạn khác"],
        ["OperatingCashFlow"] = ["Lưu chuyển tiền thuần từ hoạt động sản xuất kinh doanh", "Lưu chuyển tiền thuần từ hoạt động kinh doanh"],
        ["InvestingCashFlow"] = ["Lưu chuyển tiền thuần từ hoạt động đầu tư"],
        ["FinancingCashFlow"] = ["Lưu chuyển tiền thuần từ hoạt động tài chính"],
        ["NetCashFlow"] = ["Lưu chuyển tiền thuần trong kỳ báo cáo", "Lưu chuyển tiền thuần trong kỳ"],
        ["BeginningCash"] = ["Tiền và tương đương tiền đầu năm", "Tiền và tương đương tiền đầu kỳ"],
        ["EndingCash"] = ["Tiền và tương đương tiền cuối kỳ", "Tiền và tương đương tiền cuối năm"],
        ["BasicEarningsPerShare"] = ["Lãi cơ bản trên cổ phiếu thường", "Lãi cơ bản trên mỗi cổ phiếu", "Thu nhập cơ bản trên cổ phiếu", "Lãi cơ bản trên cổ phiếu"]
    };

    private static readonly Dictionary<FinancialReportingFamily, string[]> RevenueAliases = new()
    {
        [FinancialReportingFamily.Corporate] = ["Doanh thu thuần", "Doanh thu thuần về bán hàng và cung cấp dịch vụ", "Doanh thu thuần bán hàng và cung cấp dịch vụ", "Doanh thu bán hàng và cung cấp dịch vụ"],
        [FinancialReportingFamily.Securities] = ["Doanh thu hoạt động", "Cộng doanh thu hoạt động", "Tổng doanh thu hoạt động", "Tổng doanh thu hoạt động kinh doanh", "Doanh thu hoạt động kinh doanh", "Doanh thu thuần"],
        [FinancialReportingFamily.CreditInstitution] = ["Tổng thu nhập hoạt động", "Thu nhập hoạt động"],
        [FinancialReportingFamily.Insurance] = ["Doanh thu thuần hoạt động kinh doanh bảo hiểm", "Doanh thu phí bảo hiểm thuần", "Doanh thu hoạt động kinh doanh bảo hiểm"]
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
        if (statement == "IS")
        {
            if (RevenueAliases.TryGetValue(family, out var revAliases))
            {
                if (revAliases.Any(a => NormalizeLabel(a) == normalized))
                {
                    return FinancialFieldCatalog.Fields.FirstOrDefault(f => f.Field == "NetRevenue" && f.Statement == "IS");
                }
                if (family != FinancialReportingFamily.Corporate && (normalized == NormalizeLabel("Doanh thu thuần") || normalized == NormalizeLabel("Doanh thu thuần về bán hàng và cung cấp dịch vụ")))
                    return null;
            }
        }

        var matches = FinancialFieldCatalog.EditableFields(family).Where(f => f.Statement == statement &&
            !(family != FinancialReportingFamily.Corporate && f.Field == "NetRevenue") &&
            (NormalizeLabel(f.Label) == normalized || (Aliases.TryGetValue(f.Field, out var aliases) && aliases.Any(a => NormalizeLabel(a) == normalized))
             || SectorFinancialCatalog.Fields.Any(s => s.Key == f.Field && s.SourceLabels.Any(a => NormalizeLabel(a) == normalized)))).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}
