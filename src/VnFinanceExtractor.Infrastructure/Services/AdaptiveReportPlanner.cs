using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Services;

public static class AdaptiveReportPlanner
{
    public static bool HasSourceData(MarketSummaryItem item)
    {
        bool Has(StatementEvidence proof, params string[] fields) => proof.ExtractionVersion is "cafef-v2" or "cafef-v3" or "structured-v1" or "manual-v1"
            && fields.All(f => proof.Fields.Contains(f) && proof.Values.ContainsKey(f));
        return Has(item.BalanceEvidence, "TotalAssets", "TotalResources", "Liabilities", "Equity")
            && item.BalanceEvidence.Values["TotalAssets"] > 0
            && Has(item.IncomeEvidence, "ProfitBeforeTax", "ProfitAfterTax")
            && Has(item.CashFlowEvidence, "OperatingCashFlow", "InvestingCashFlow", "FinancingCashFlow", "EndingCash");
    }
    public static List<ReportPeriod> CurrentTargets(DateTime asOf)
    {
        var quarter = ReportBatchDownloader.BuildPlan(DownloadPreset.Latest8Quarters, asOf).Periods
            .Where(p => FilingCalendar.GetWindow(p).Opens <= asOf).OrderByDescending(p => p.SortKey).Take(1);
        var annual = ReportBatchDownloader.BuildPlan(DownloadPreset.Latest5Years, asOf).Periods
            .Where(p => FilingCalendar.GetWindow(p).Opens <= asOf).OrderByDescending(p => p.SortKey).Take(1);
        return quarter.Concat(annual).OrderBy(p => p.SortKey).ToList();
    }
    public static DateTime NextReportingWindow(DateTime asOf)
        => Enumerable.Range(asOf.Year - 1, 3).SelectMany(y => Enumerable.Range(0, 5).Select(q => FilingCalendar.GetWindow(new ReportPeriod(y, q)).Opens.Date.AddHours(8)))
            .Where(date => date > asOf).Min();
    public static TimeSpan RetryDelay(DateTime asOf, int unchangedChecks, bool failed)
    {
        // Backoff applies only to missing/late reports. Completed tickers sleep to the next reporting window.
        double hours = (failed ? 1 : FilingCalendar.IsInSeason(asOf) ? 2 : 6) * Math.Pow(2, Math.Clamp(unchangedChecks - 1, 0, 4));
        return TimeSpan.FromHours(Math.Min(48, hours));
    }
}
