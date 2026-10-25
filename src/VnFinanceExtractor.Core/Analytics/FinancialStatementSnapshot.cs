using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

/// <summary>One source of nullable financial values for on-screen ratios and all workbooks.</summary>
public static class FinancialStatementSnapshot
{
    public static MarketSummaryItem Create(string ticker, int year, int quarter, BalanceSheet? bs, IncomeStatement? income,
        CashFlowStatement? cash, string source = "")
    {
        var result = new MarketSummaryItem
        {
            Ticker = ticker, Year = year, Quarter = quarter, ReportScope = bs?.Evidence.Scope ?? "Chưa xác minh",
            BalanceEvidence = bs?.Evidence ?? new(), IncomeEvidence = income?.Evidence ?? new(), CashFlowEvidence = cash?.Evidence ?? new(),
            BalanceSheetSource = bs == null ? "" : source.Length > 0 ? source : bs.Evidence.SourcePath, IncomeStatementSource = income == null ? "" : source.Length > 0 ? source : income.Evidence.SourcePath, CashFlowSource = cash == null ? "" : source.Length > 0 ? source : cash.Evidence.SourcePath
        };
        void Copy<T>(T? model, StatementEvidence? evidence) where T : class
        {
            if (model == null || evidence == null) return;
            foreach (var property in typeof(T).GetProperties().Where(p => p.PropertyType == typeof(decimal)))
                if (evidence.Fields.Contains(property.Name) && !evidence.UnverifiedFields.Contains(property.Name)) typeof(MarketSummaryItem).GetProperty(property.Name)?.SetValue(result, property.GetValue(model));
        }
        Copy(bs, bs?.Evidence); Copy(income, income?.Evidence); Copy(cash, cash?.Evidence);
        return result;
    }
}
