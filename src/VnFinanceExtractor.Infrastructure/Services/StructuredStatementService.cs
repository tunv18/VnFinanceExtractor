using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Services;

public sealed record StructuredIngestionResult(IReadOnlySet<ReportPeriod> Covered, IReadOnlyList<string> Messages, bool DiscoveryComplete);

public sealed class StructuredStatementService(IStructuredStatementSource source, SqliteDatabase db, StorageConfig storage, PdfDigitalizer digitalizer)
{
    public async Task<StructuredIngestionResult> UpdateAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct)
    {
        var received = await source.ReadAsync(ticker, periods, ct);
        var covered = new HashSet<ReportPeriod>();
        foreach (var report in received.Reports)
        {
            ct.ThrowIfCancellationRequested();
            using var lease = await digitalizer.LockPeriodAsync(ticker, report.Period, ct);
            var existing = await db.GetReportBatchAsync(ticker);
            var bs = existing.BalanceSheets.FirstOrDefault(x => x.Year == report.Period.Year && x.Quarter == report.Period.Quarter);
            var income = existing.IncomeStatements.FirstOrDefault(x => x.Year == report.Period.Year && x.Quarter == report.Period.Quarter);
            var cash = existing.CashFlows.FirstOrDefault(x => x.Year == report.Period.Year && x.Quarter == report.Period.Quarter);
            bool Replace(StatementEvidence? proof) => proof == null || proof.Rows.Count == 0 || proof.ExtractionVersion == "structured-v1"
                && proof.Fields.All(proof.UnverifiedFields.Contains) && proof.SupplementarySources.Count == 0;
            digitalizer.MarkMasterDirty();
            if (received.CompleteDiscovery && report.Data.BalanceSheet != null && Replace(bs?.Evidence)) { bs = report.Data.BalanceSheet; await db.SaveBalanceSheetAsync(bs, report.SourceFile); }
            if (received.CompleteDiscovery && report.Data.IncomeStatement != null && Replace(income?.Evidence)) { income = report.Data.IncomeStatement; await db.SaveIncomeStatementAsync(income, report.SourceFile); }
            if (received.CompleteDiscovery && report.Data.CashFlowStatement != null && Replace(cash?.Evidence)) { cash = report.Data.CashFlowStatement; await db.SaveCashFlowAsync(cash, report.SourceFile); }
            var merged = new ReportBatch { Ticker = ticker };
            if (bs != null) merged.BalanceSheets.Add(bs); if (income != null) merged.IncomeStatements.Add(income); if (cash != null) merged.CashFlows.Add(cash);
            FinancialSupplementMerger.ApplyToBatch(merged, (await db.GetSupplementsAsync(ticker)).Where(x => x.Year == report.Period.Year && x.Quarter == report.Period.Quarter));
            string directory = storage.GetTickerExportsDirectory(ticker, !report.Period.IsAnnual); Directory.CreateDirectory(directory);
            string prefix = Path.Combine(directory, $"{ticker}_BCTC_{report.Period.FileSuffix}");
            // Keep the complete provider table separately from the preferred verified/PDF/manual model.
            await DataExporter.ExportTickerWorkbookAsync(ticker, report.Period.Year, report.Data.BalanceSheet, report.Data.IncomeStatement, report.Data.CashFlowStatement,
                null, null, null, prefix + (received.CompleteDiscovery ? "_NguonBang.xlsx" : "_NguonBang_ChuaDayDu.xlsx"));
            bool Has(StatementEvidence? proof, params string[] fields) => proof != null && fields.All(f => proof.Fields.Contains(f) && proof.Values.ContainsKey(f));
            bool corePresent = Has(report.Data.BalanceSheet?.Evidence, "TotalAssets", "TotalResources", "Liabilities", "Equity")
                && Has(report.Data.IncomeStatement?.Evidence, "ProfitBeforeTax", "ProfitAfterTax")
                && Has(report.Data.CashFlowStatement?.Evidence, "OperatingCashFlow", "InvestingCashFlow", "FinancingCashFlow", "NetCashFlow", "EndingCash")
                && report.Data.BalanceSheet?.TotalAssets > 0 && report.Data.BalanceSheet.TotalResources > 0
                && (report.Data.BalanceSheet.Evidence.ReportingFamily != FinancialReportingFamily.Corporate || Has(report.Data.IncomeStatement?.Evidence, "NetRevenue"));
            if (received.CompleteDiscovery && corePresent) covered.Add(report.Period);
        }
        return new(covered, received.Messages, received.CompleteDiscovery);
    }
}
