namespace VnFinanceExtractor.Core.Domain;

public sealed record FinancialFieldDefinition(string Field, string Statement, string Code, string Label);

public static class FinancialFieldCatalog
{
    public static FinancialFieldDefinition? Find(string key)
        => Fields.FirstOrDefault(f => f.Field == key) ?? SectorFinancialCatalog.Fields.Where(f => f.Key == key)
            .Select(f => new FinancialFieldDefinition(f.Key, f.Statement, "", f.Label)).FirstOrDefault();

    public static IEnumerable<FinancialFieldDefinition> EditableFields(FinancialReportingFamily family)
    {
        if (family == FinancialReportingFamily.Corporate) return Fields.Concat(SectorFinancialCatalog.Fields.Where(f => f.Family == family)
            .Select(f => new FinancialFieldDefinition(f.Key, f.Statement, "", f.Label)));
        string[] common = ["TotalAssets", "TotalResources", "Liabilities", "Equity", "CashAndEquivalents", "NetRevenue", "OperatingProfit", "ProfitBeforeTax", "ProfitAfterTax", "OperatingCashFlow", "InvestingCashFlow", "FinancingCashFlow", "NetCashFlow", "BeginningCash", "EndingCash"];
        return Fields.Where(f => common.Contains(f.Field)).Concat(SectorFinancialCatalog.Fields.Where(f => f.Family == family)
            .Select(f => new FinancialFieldDefinition(f.Key, f.Statement, "", f.Label)));
    }

    public static IReadOnlyList<FinancialFieldDefinition> Fields { get; } = [
        new("ShortTermAssets", "BS", "100", "Tài sản ngắn hạn"),
        new("CashAndEquivalents", "BS", "110", "Tiền và tương đương tiền"),
        new("ShortTermInvestments", "BS", "120", "Đầu tư tài chính ngắn hạn"),
        new("ShortTermReceivables", "BS", "130", "Phải thu ngắn hạn"),
        new("Inventories", "BS", "140", "Hàng tồn kho"),
        new("OtherShortTermAssets", "BS", "150", "Tài sản ngắn hạn khác"),
        new("LongTermAssets", "BS", "200", "Tài sản dài hạn"),
        new("LongTermReceivables", "BS", "210", "Phải thu dài hạn"),
        new("FixedAssets", "BS", "220", "Tài sản cố định"),
        new("InvestmentProperty", "BS", "230", "Bất động sản đầu tư"),
        new("LongTermInProgressAssets", "BS", "240", "Tài sản dở dang dài hạn"),
        new("LongTermInvestments", "BS", "250", "Đầu tư tài chính dài hạn"),
        new("OtherLongTermAssets", "BS", "260", "Tài sản dài hạn khác"),
        new("TotalAssets", "BS", "270", "Tổng cộng tài sản"),
        new("Liabilities", "BS", "300", "Nợ phải trả"),
        new("ShortTermLiabilities", "BS", "310", "Nợ ngắn hạn"),
        new("ShortTermDebt", "BS", "319", "Vay và nợ thuê tài chính ngắn hạn"),
        new("LongTermLiabilities", "BS", "330", "Nợ dài hạn"),
        new("LongTermDebt", "BS", "338", "Vay và nợ thuê tài chính dài hạn"),
        new("Equity", "BS", "400", "Vốn chủ sở hữu"),
        new("ShareCapital", "BS", "411", "Vốn góp của chủ sở hữu"),
        new("SharePremium", "BS", "412", "Thặng dư vốn cổ phần"),
        new("UndistributedEarnings", "BS", "421", "Lợi nhuận sau thuế chưa phân phối"),
        new("TotalResources", "BS", "440", "Tổng cộng nguồn vốn"),
        new("GrossRevenue", "IS", "01", "Doanh thu bán hàng và cung cấp dịch vụ"),
        new("RevenueDeductions", "IS", "02", "Các khoản giảm trừ doanh thu"),
        new("NetRevenue", "IS", "10", "Doanh thu thuần"),
        new("CostOfGoodsSold", "IS", "11", "Giá vốn hàng bán"),
        new("GrossProfit", "IS", "20", "Lợi nhuận gộp"),
        new("FinancialIncome", "IS", "21", "Doanh thu hoạt động tài chính"),
        new("FinancialExpenses", "IS", "22", "Chi phí tài chính"),
        new("InterestExpense", "IS", "23", "Chi phí lãi vay"),
        new("SellingExpenses", "IS", "25", "Chi phí bán hàng"),
        new("GeneralAdminExpenses", "IS", "26", "Chi phí quản lý doanh nghiệp"),
        new("OperatingProfit", "IS", "30", "Lợi nhuận thuần từ HĐKD"),
        new("OtherIncome", "IS", "31", "Thu nhập khác"),
        new("OtherExpenses", "IS", "32", "Chi phí khác"),
        new("OtherProfit", "IS", "40", "Lợi nhuận khác"),
        new("ProfitBeforeTax", "IS", "50", "Tổng lợi nhuận kế toán trước thuế"),
        new("CurrentTaxExpense", "IS", "51", "Chi phí thuế TNDN hiện hành"),
        new("DeferredTaxExpense", "IS", "52", "Chi phí thuế TNDN hoãn lại"),
        new("ProfitAfterTax", "IS", "60", "Lợi nhuận sau thuế"),
        new("BasicEarningsPerShare", "IS", "70", "Lãi cơ bản trên cổ phiếu"),
        new("CapitalExpenditure", "CF", "21", "Chi mua sắm/xây dựng TSCĐ và tài sản dài hạn"),
        new("OperatingCashFlow", "CF", "20", "Lưu chuyển tiền thuần từ hoạt động kinh doanh"),
        new("InvestingCashFlow", "CF", "30", "Lưu chuyển tiền thuần từ hoạt động đầu tư"),
        new("FinancingCashFlow", "CF", "40", "Lưu chuyển tiền thuần từ hoạt động tài chính"),
        new("NetCashFlow", "CF", "50", "Lưu chuyển tiền thuần trong kỳ"),
        new("BeginningCash", "CF", "60", "Tiền và tương đương tiền đầu kỳ"),
        new("EndingCash", "CF", "70", "Tiền và tương đương tiền cuối kỳ")
    ];
}
