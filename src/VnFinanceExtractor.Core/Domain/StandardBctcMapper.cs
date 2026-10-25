namespace VnFinanceExtractor.Core.Domain;

/// <summary>Maps only evidenced values. Missing details/comparatives are never estimated.</summary>
public static class StandardBctcMapper
{
    public static List<BctcStandardRow> MapBalanceSheetRows(BalanceSheet current, BalanceSheet? prior = null, bool isSecuritiesCompany = false)
    {
        if (current.StandardRows.Count > 0) return current.StandardRows;
        return Build(current, prior, current.Evidence, prior?.Evidence, "BS", [
            ("100", "Tài sản ngắn hạn", nameof(BalanceSheet.ShortTermAssets)),
            ("110", "Tiền và tương đương tiền", nameof(BalanceSheet.CashAndEquivalents)),
            ("120", "Đầu tư tài chính ngắn hạn", nameof(BalanceSheet.ShortTermInvestments)),
            ("130", "Phải thu ngắn hạn", nameof(BalanceSheet.ShortTermReceivables)),
            ("140", "Hàng tồn kho", nameof(BalanceSheet.Inventories)),
            ("150", "Tài sản ngắn hạn khác", nameof(BalanceSheet.OtherShortTermAssets)),
            ("200", "Tài sản dài hạn", nameof(BalanceSheet.LongTermAssets)),
            ("210", "Phải thu dài hạn", nameof(BalanceSheet.LongTermReceivables)),
            ("220", "Tài sản cố định", nameof(BalanceSheet.FixedAssets)),
            ("230", "Bất động sản đầu tư", nameof(BalanceSheet.InvestmentProperty)),
            ("240", "Tài sản dở dang dài hạn", nameof(BalanceSheet.LongTermInProgressAssets)),
            ("250", "Đầu tư tài chính dài hạn", nameof(BalanceSheet.LongTermInvestments)),
            ("260", "Tài sản dài hạn khác", nameof(BalanceSheet.OtherLongTermAssets)),
            ("270", "Tổng cộng tài sản", nameof(BalanceSheet.TotalAssets)),
            ("300", "Nợ phải trả", nameof(BalanceSheet.Liabilities)),
            ("310", "Nợ ngắn hạn", nameof(BalanceSheet.ShortTermLiabilities)),
            ("319", "Vay và nợ thuê tài chính ngắn hạn", nameof(BalanceSheet.ShortTermDebt)),
            ("330", "Nợ dài hạn", nameof(BalanceSheet.LongTermLiabilities)),
            ("338", "Vay và nợ thuê tài chính dài hạn", nameof(BalanceSheet.LongTermDebt)),
            ("400", "Vốn chủ sở hữu", nameof(BalanceSheet.Equity)),
            ("411", "Vốn góp của chủ sở hữu", nameof(BalanceSheet.ShareCapital)),
            ("412", "Thặng dư vốn cổ phần", nameof(BalanceSheet.SharePremium)),
            ("421", "Lợi nhuận sau thuế chưa phân phối", nameof(BalanceSheet.UndistributedEarnings)),
            ("440", "Tổng cộng nguồn vốn", nameof(BalanceSheet.TotalResources))
        ]);
    }

    public static List<BctcStandardRow> MapIncomeStatementRows(IncomeStatement current, IncomeStatement? prior = null, bool isSecuritiesCompany = false)
    {
        if (current.StandardRows.Count > 0) return current.StandardRows;
        return Build(current, prior, current.Evidence, prior?.Evidence, "IS", [
            ("01", "Doanh thu bán hàng và cung cấp dịch vụ", nameof(IncomeStatement.GrossRevenue)),
            ("02", "Các khoản giảm trừ doanh thu", nameof(IncomeStatement.RevenueDeductions)),
            ("10", "Doanh thu thuần", nameof(IncomeStatement.NetRevenue)),
            ("11", "Giá vốn hàng bán", nameof(IncomeStatement.CostOfGoodsSold)),
            ("20", "Lợi nhuận gộp", nameof(IncomeStatement.GrossProfit)),
            ("21", "Doanh thu hoạt động tài chính", nameof(IncomeStatement.FinancialIncome)),
            ("22", "Chi phí tài chính", nameof(IncomeStatement.FinancialExpenses)),
            ("23", "Chi phí lãi vay", nameof(IncomeStatement.InterestExpense)),
            ("25", "Chi phí bán hàng", nameof(IncomeStatement.SellingExpenses)),
            ("26", "Chi phí quản lý doanh nghiệp", nameof(IncomeStatement.GeneralAdminExpenses)),
            ("30", "Lợi nhuận thuần từ HĐKD", nameof(IncomeStatement.OperatingProfit)),
            ("31", "Thu nhập khác", nameof(IncomeStatement.OtherIncome)),
            ("32", "Chi phí khác", nameof(IncomeStatement.OtherExpenses)),
            ("40", "Lợi nhuận khác", nameof(IncomeStatement.OtherProfit)),
            ("50", "Tổng lợi nhuận kế toán trước thuế", nameof(IncomeStatement.ProfitBeforeTax)),
            ("51", "Chi phí thuế TNDN hiện hành", nameof(IncomeStatement.CurrentTaxExpense)),
            ("52", "Chi phí thuế TNDN hoãn lại", nameof(IncomeStatement.DeferredTaxExpense)),
            ("60", "Lợi nhuận sau thuế", nameof(IncomeStatement.ProfitAfterTax)),
            ("70", "Lãi cơ bản trên cổ phiếu", nameof(IncomeStatement.BasicEarningsPerShare))
        ]);
    }

    public static List<BctcStandardRow> MapCashFlowRows(CashFlowStatement current, CashFlowStatement? prior = null, bool isSecuritiesCompany = false)
    {
        if (current.StandardRows.Count > 0) return current.StandardRows;
        return Build(current, prior, current.Evidence, prior?.Evidence, "CF", [
            ("21", "Chi mua sắm/xây dựng TSCĐ và tài sản dài hạn", nameof(CashFlowStatement.CapitalExpenditure)),
            ("20", "Lưu chuyển tiền thuần từ hoạt động kinh doanh", nameof(CashFlowStatement.OperatingCashFlow)),
            ("30", "Lưu chuyển tiền thuần từ hoạt động đầu tư", nameof(CashFlowStatement.InvestingCashFlow)),
            ("40", "Lưu chuyển tiền thuần từ hoạt động tài chính", nameof(CashFlowStatement.FinancingCashFlow)),
            ("50", "Lưu chuyển tiền thuần trong kỳ", nameof(CashFlowStatement.NetCashFlow)),
            ("60", "Tiền và tương đương tiền đầu kỳ", nameof(CashFlowStatement.BeginningCash)),
            ("70", "Tiền và tương đương tiền cuối kỳ", nameof(CashFlowStatement.EndingCash))
        ]);
    }

    private static List<BctcStandardRow> Build<T>(T current, T? prior, StatementEvidence evidence,
        StatementEvidence? priorEvidence, string report, (string Code, string Name, string Field)[] definitions) where T : class
    {
        decimal? Value(T? model, StatementEvidence? proof, string field)
        {
            if (model == null) return null;
            var prop = typeof(T).GetProperty(field);
            if (prop == null) return null;
            decimal? val = (decimal?)prop.GetValue(model);
            if (proof?.Fields.Contains(field) == true && !proof.UnverifiedFields.Contains(field)) return val;
            return null;
        }
        return definitions.Select((d, index) => new BctcStandardRow
        {
            RowIndex = index + 1,
            ItemCode = evidence.FieldCodes.TryGetValue(d.Field, out string? sourceCode) && !string.IsNullOrWhiteSpace(sourceCode)
                ? sourceCode : "FIELD:" + d.Field,
            ItemName = d.Name, ReportType = report,
            CurrentPeriod = Value(current, evidence, d.Field), PreviousPeriod = Value(prior, priorEvidence, d.Field),
            IsBold = d.Code is "100" or "200" or "270" or "300" or "400" or "440" or "10" or "20" or "30" or "40" or "50" or "60"
        }).ToList();
    }
}
