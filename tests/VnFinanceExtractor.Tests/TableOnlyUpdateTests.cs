using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Tests;

public class TableOnlyUpdateTests
{
    [Fact]
    public async Task An_Empty_Table_Response_Must_Not_Fall_Back_To_Document_Acquisition()
    {
        string directory = Path.Combine(Path.GetTempPath(), "table-only-" + Guid.NewGuid().ToString("N"));
        var storage = new StorageConfig(directory) { DesktopExportDirectory = "" }; storage.EnsureDirectoriesCreated();
        var db = new SqliteDatabase(storage.DatabasePath); var documents = new ForbiddenDocumentSource(); var tables = new EmptyTableSource();
        try
        {
            await db.InitializeSchemaAsync();
            var coordinator = new PdfDigitalizer(database: db, storageConfig: storage);
#pragma warning disable CS0618 // Exercise legacy clients too: supplying a document source must not activate it.
            var update = new AutomaticReportService(storage, db, coordinator, documents)
#pragma warning restore CS0618
            { StructuredStatements = new(tables, db, storage, coordinator) };
            var result = await update.RunAsync(new DateTime(2026, 10, 26), DownloadPreset.Recent8QAnd5Y, new[] { "AAA" });
            Assert.Equal(1, tables.Calls); Assert.Equal(0, documents.Calls);
            Assert.Equal(13, result.TargetPeriods); Assert.Equal(13, result.MissingPeriods);
            Assert.Equal(0, result.DownloadedFiles); Assert.Equal(0, result.ConvertedFiles); Assert.Equal(0, result.PendingManualPdfFiles);
            Assert.All(result.AcquisitionItems, row => Assert.DoesNotContain("PDF", row.Status));
            Assert.Empty(await db.GetStoredPeriodsAsync("AAA"));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }
    private sealed class EmptyTableSource : IStructuredStatementSource
    {
        public int Calls { get; private set; }
        public Task<StructuredStatementResult> ReadAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct)
        { Calls++; return Task.FromResult(new StructuredStatementResult([], [])); }
    }
    private sealed class ForbiddenDocumentSource : IReportPdfSource
    {
        public int Calls { get; private set; }
        public Task<IReadOnlyList<ReportPdf>> FindAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct)
        { Calls++; throw new InvalidOperationException("Document acquisition is forbidden in a table update."); }
        public Task DownloadAsync(ReportPdf report, string targetPath, CancellationToken ct)
        { Calls++; throw new InvalidOperationException("Document download is forbidden in a table update."); }
    }
}
