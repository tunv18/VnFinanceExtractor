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
        var messages = received.Messages.ToList();
        foreach (var report in received.Reports)
        {
            ct.ThrowIfCancellationRequested();
            using var lease = await digitalizer.LockPeriodAsync(ticker, report.Period, ct);
            var existing = await db.GetReportBatchAsync(ticker);
            var bs = existing.BalanceSheets.FirstOrDefault(x => x.Year == report.Period.Year && x.Quarter == report.Period.Quarter);
            var income = existing.IncomeStatements.FirstOrDefault(x => x.Year == report.Period.Year && x.Quarter == report.Period.Quarter);
            var cash = existing.CashFlows.FirstOrDefault(x => x.Year == report.Period.Year && x.Quarter == report.Period.Quarter);
            bool Replace(StatementEvidence? proof) => proof == null || proof.Rows.Count == 0 || proof.ExtractionVersion == "cafef-v1" || (proof.ExtractionVersion is "structured-v1" or "cafef-v2")
                && proof.Fields.All(proof.UnverifiedFields.Contains) && proof.SupplementarySources.Count == 0;
            digitalizer.MarkMasterDirty();
            if (received.CompleteDiscovery && report.Data.BalanceSheet != null && Replace(bs?.Evidence)) { bs = report.Data.BalanceSheet; await db.SaveBalanceSheetAsync(bs, bs.Evidence.SourcePath.Length > 0 ? bs.Evidence.SourcePath : report.SourceFile); }
            if (received.CompleteDiscovery && report.Data.IncomeStatement != null && Replace(income?.Evidence)) { income = report.Data.IncomeStatement; await db.SaveIncomeStatementAsync(income, income.Evidence.SourcePath.Length > 0 ? income.Evidence.SourcePath : report.SourceFile); }
            if (received.CompleteDiscovery && report.Data.CashFlowStatement != null && Replace(cash?.Evidence)) { cash = report.Data.CashFlowStatement; await db.SaveCashFlowAsync(cash, cash.Evidence.SourcePath.Length > 0 ? cash.Evidence.SourcePath : report.SourceFile); }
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
        if (received.Reports.Count > 0 && received.CompleteDiscovery)
        {
            try
            {
                var batch = await db.GetReportBatchAsync(ticker);
                await DataExporter.ExportQuarterlySeriesWorkbookAsync(ticker, batch, Path.Combine(storage.ExtractedQuarterlyDirectory, $"{ticker}_BCTC_TheoQuy.xlsx"));
                await DataExporter.ExportAnnualSeriesWorkbookAsync(ticker, batch, Path.Combine(storage.ExtractedAnnualDirectory, $"{ticker}_BCTC_TheoNam.xlsx"));
                await DataExporter.ExportPeriodSeriesWorkbookAsync(ticker, batch, Path.Combine(storage.ExtractedDirectory, "ToanBoKy", $"{ticker}_BCTC_ToanBoKy.xlsx"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { messages.Add("Bảng nguồn đã lưu; file chuỗi kỳ chưa ghi được (có thể đang mở trong Excel): " + ex.Message); }
        }
        return new(covered, messages, received.CompleteDiscovery);
    }
}
