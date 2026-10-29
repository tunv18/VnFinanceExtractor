using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Services;

public sealed record StructuredIngestionResult(IReadOnlySet<ReportPeriod> Covered, IReadOnlyList<string> Messages, bool DiscoveryComplete, IReadOnlySet<ReportPeriod>? Received = null);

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
            var existing = await db.GetReportBatchAsync(ticker, pdfOnly: false, exactPeriod: report.Period);
            var bs = existing.BalanceSheets.FirstOrDefault(x => x.Year == report.Period.Year && x.Quarter == report.Period.Quarter);
            var income = existing.IncomeStatements.FirstOrDefault(x => x.Year == report.Period.Year && x.Quarter == report.Period.Quarter);
            var cash = existing.CashFlows.FirstOrDefault(x => x.Year == report.Period.Year && x.Quarter == report.Period.Quarter);
            async Task BackupLegacyAsync(object? model, StatementEvidence? proof, string statement)
            {
                if (model == null || proof == null || !(proof.ExtractionVersion.StartsWith("pdf-", StringComparison.Ordinal) || proof.ExtractionVersion is "legacy" or "cafef-v1")) return;
                string json = System.Text.Json.JsonSerializer.Serialize(model, FinancialJsonOptions.Snapshot);
                string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)))[..16];
                string directory = Path.Combine(storage.ExtractedDirectory, "sources", ticker, "before_table_update"); Directory.CreateDirectory(directory);
                string backup = Path.Combine(directory, $"{ticker}_{report.Period.FileSuffix}_{statement}_{hash}.json");
                string backupBin = Path.Combine(directory, $"{ticker}_{report.Period.FileSuffix}_{statement}_{hash}.bin");
                if (!File.Exists(backup)) { 
                    byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json);
                    try { await BinaryStorage.WritePayloadBinaryAsync(backupBin, bytes, ct); } catch { }
                    await File.WriteAllTextAsync(backup + ".tmp", json, ct); File.Move(backup + ".tmp", backup, true); 
                }
                messages.Add($"{report.Period.Label}/{statement}: đã giữ bản dữ liệu cũ tại {backup}; dùng bảng nguồn mới.");
            }
            digitalizer.MarkMasterDirty();
            BinaryStorage.InvalidateTickerCache(storage, ticker);
            // A failure on an older page must not throw away valid, already received periods.
            if (report.Data.BalanceSheet != null && CanReplace(bs?.Evidence, report.Data.BalanceSheet.Evidence)) { await BackupLegacyAsync(bs, bs?.Evidence, "BS"); bs = report.Data.BalanceSheet; await db.SaveBalanceSheetAsync(bs, bs.Evidence.SourcePath.Length > 0 ? bs.Evidence.SourcePath : report.SourceFile); }
            if (report.Data.IncomeStatement != null && CanReplace(income?.Evidence, report.Data.IncomeStatement.Evidence)) { await BackupLegacyAsync(income, income?.Evidence, "IS"); income = report.Data.IncomeStatement; await db.SaveIncomeStatementAsync(income, income.Evidence.SourcePath.Length > 0 ? income.Evidence.SourcePath : report.SourceFile); }
            if (report.Data.CashFlowStatement != null && CanReplace(cash?.Evidence, report.Data.CashFlowStatement.Evidence)) { await BackupLegacyAsync(cash, cash?.Evidence, "CF"); cash = report.Data.CashFlowStatement; await db.SaveCashFlowAsync(cash, cash.Evidence.SourcePath.Length > 0 ? cash.Evidence.SourcePath : report.SourceFile); }
            var merged = new ReportBatch { Ticker = ticker };
            if (bs != null) merged.BalanceSheets.Add(bs); if (income != null) merged.IncomeStatements.Add(income); if (cash != null) merged.CashFlows.Add(cash);
            FinancialSupplementMerger.ApplyToBatch(merged, (await db.GetSupplementsAsync(ticker)).Where(x => x.Year == report.Period.Year && x.Quarter == report.Period.Quarter));
            bool Has(StatementEvidence? proof, params string[] fields) => proof != null && fields.All(f => proof.Fields.Contains(f) && proof.Values.ContainsKey(f));
            bool corePresent = Has(report.Data.BalanceSheet?.Evidence, "TotalAssets", "TotalResources", "Liabilities", "Equity")
                && Has(report.Data.IncomeStatement?.Evidence, "ProfitBeforeTax", "ProfitAfterTax")
                && Has(report.Data.CashFlowStatement?.Evidence, "OperatingCashFlow", "InvestingCashFlow", "FinancingCashFlow", "NetCashFlow", "EndingCash")
                && report.Data.BalanceSheet?.TotalAssets > 0 && report.Data.BalanceSheet.TotalResources > 0
                && Has(report.Data.IncomeStatement?.Evidence, "NetRevenue");
            if (corePresent && periods.Contains(report.Period)) covered.Add(report.Period);
        }
        if (received.Reports.Count > 0)
        {
            try
            {
                var batch = await db.GetReportBatchAsync(ticker, pdfOnly: false);
                await DataExporter.ExportQuarterlySeriesWorkbookAsync(ticker, batch, Path.Combine(storage.ExtractedQuarterlyDirectory, $"{ticker}_BCTC_TheoQuy.xlsx"));
                await DataExporter.ExportAnnualSeriesWorkbookAsync(ticker, batch, Path.Combine(storage.ExtractedAnnualDirectory, $"{ticker}_BCTC_TheoNam.xlsx"));
                await DataExporter.ExportPeriodSeriesWorkbookAsync(ticker, batch, storage.GetTickerAllPeriodsWorkbookPath(ticker));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { messages.Add("Bảng nguồn đã lưu; file chuỗi kỳ chưa ghi được (có thể đang mở trong Excel): " + ex.Message); }
        }
        return new(covered, messages, received.CompleteDiscovery, received.Reports.Select(r => r.Period).ToHashSet());
    }

    public static bool CanReplace(StatementEvidence? existing, StatementEvidence incoming)
    {
        if (incoming.Rows.Count == 0 || !incoming.Rows.Any(r => r.CurrentPeriod.HasValue)) return false;
        if (existing == null) return true;
        // Confirmed/manual data remains authoritative, even if its raw source table is empty.
        if (existing.Rows.Any(r => r.ConfirmedValue.HasValue || r.SourceText.StartsWith("MANUAL:", StringComparison.Ordinal))) return false;
        if (existing.SupplementarySources.Values.Any(v => v.Contains("Manual", StringComparison.OrdinalIgnoreCase) || v.Contains("Thủ công", StringComparison.OrdinalIgnoreCase))) return false;
        if (incoming.ExtractionVersion is "cafef-v2" or "cafef-v3" && (existing.ExtractionVersion.StartsWith("pdf-", StringComparison.Ordinal) || existing.ExtractionVersion == "legacy"))
            return existing.Scope != "Hợp nhất" || incoming.Scope == "Hợp nhất";
        if (existing.Rows.Count == 0 || existing.ExtractionVersion.StartsWith("cafef-", StringComparison.OrdinalIgnoreCase)) return true;
        if (existing.Fields.Any(f => !existing.UnverifiedFields.Contains(f))) return false;
        if (existing.ExtractionVersion is not ("structured-v1" or "cafef-v1" or "cafef-v2" or "cafef-v3") && !existing.ExtractionVersion.StartsWith("cafef-", StringComparison.OrdinalIgnoreCase)) return false;
        if (existing.Scope is "Hợp nhất" or "Riêng lẻ" && incoming.Scope != existing.Scope) return false;
        if (existing.ReportingFamily != FinancialReportingFamily.Unknown && incoming.ReportingFamily != existing.ReportingFamily
            && !(existing.ReportingFamily == FinancialReportingFamily.Corporate && FinancialReportingClassifier.IsSpecialized(incoming.ReportingFamily)))
            return false;
        if (existing.UnitMultiplier > 0 && incoming.UnitMultiplier != existing.UnitMultiplier) return false;
        if (existing.PeriodBasis != "Chưa xác minh" && incoming.PeriodBasis != existing.PeriodBasis
            // Correct the old CafeF annual BS label without altering its year or scope.
            && !(existing.ExtractionVersion == "cafef-v2" && existing.PeriodBasis == "Năm" && incoming.PeriodBasis == "Cuối kỳ" && incoming.Rows.All(r => r.ReportType == "BS"))) return false;
        var receivedRows = incoming.Rows.Where(r => r.CurrentPeriod.HasValue).ToArray();
        var available = receivedRows.GroupBy(r => (r.ReportType, r.ItemCode, Label: FinancialStatementMapping.NormalizeLabel(r.ItemName)))
            .ToDictionary(g => g.Key, g => g.Count());
        var availableCodes = receivedRows.GroupBy(r => (r.ReportType, r.ItemCode)).ToDictionary(g => g.Key, g => g.Count());
        var storedRows = existing.Rows.Where(r => r.CurrentPeriod.HasValue).ToArray();
        if (storedRows.GroupBy(r => (r.ReportType, r.ItemCode)).Any(g => !availableCodes.TryGetValue(g.Key, out int count) || count < g.Count())) return false;
        // Unlabelled rows may gain a source label in the new template; their raw code still has to survive.
        return storedRows.Where(r => !r.ItemName.StartsWith("Chỉ tiêu nguồn chưa có nhãn", StringComparison.Ordinal))
            .GroupBy(r => (r.ReportType, r.ItemCode, Label: FinancialStatementMapping.NormalizeLabel(r.ItemName)))
            .All(g => available.TryGetValue(g.Key, out int count) && count >= g.Count());
    }
}
