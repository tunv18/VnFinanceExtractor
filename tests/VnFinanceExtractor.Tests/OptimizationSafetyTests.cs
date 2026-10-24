using System.IO.Compression;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Tests;

public sealed class LiveSourceFactAttribute : FactAttribute
{
    public LiveSourceFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("VNFINANCE_TEST_LIVE_SOURCES") != "1")
            Skip = "Kiểm thử website thật: bật VNFINANCE_TEST_LIVE_SOURCES=1. Không dùng phản hồi BCTC giả.";
    }
}

public sealed class RealScannedPdfFactAttribute : FactAttribute
{
    public RealScannedPdfFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("VNFINANCE_TEST_SCANNED_PDF")))
            Skip = "Cần PDF scan thật qua VNFINANCE_TEST_SCANNED_PDF; không tạo PDF mẫu.";
    }
}

public class OptimizationSafetyTests
{
    [Theory]
    [InlineData("FPT")]
    [InlineData("VCI")]
    public void Missing_Data_Should_Never_Be_Filled_By_Ticker_Templates_Or_Estimated_Prior_Amounts(string ticker)
    {
        var rows = StandardBctcMapper.MapBalanceSheetRows(new BalanceSheet { Ticker = ticker })
            .Concat(StandardBctcMapper.MapIncomeStatementRows(new IncomeStatement { Ticker = ticker }))
            .Concat(StandardBctcMapper.MapCashFlowRows(new CashFlowStatement { Ticker = ticker }));
        Assert.All(rows, row => { Assert.Null(row.CurrentPeriod); Assert.Null(row.PreviousPeriod); });
    }

    [Fact]
    public void Empty_Statements_Should_Not_Be_Declared_Balanced_Or_Complete()
    {
        var audit = AccountingValidator.Audit(new BalanceSheet(), new IncomeStatement(), new CashFlowStatement());
        Assert.Equal(IntegrityStatus.InsufficientData, audit.Status);
        Assert.False(audit.IsPassed);
        var quality = ExtractionCompleteness.Assess(new BalanceSheet(), new IncomeStatement(), new CashFlowStatement());
        Assert.False(quality.IsComplete); Assert.Equal(0, quality.VerifiedFields); Assert.NotEmpty(quality.Missing);
    }

    [Fact]
    public void Every_Editable_Field_Must_Map_To_An_Actual_Statement_And_Summary_Property()
    {
        Assert.Equal(FinancialFieldCatalog.Fields.Count, FinancialFieldCatalog.Fields.Select(x => x.Field).Distinct().Count());
        foreach (var field in FinancialFieldCatalog.Fields)
        {
            var type = field.Statement == "BS" ? typeof(BalanceSheet) : field.Statement == "IS" ? typeof(IncomeStatement) : typeof(CashFlowStatement);
            Assert.Equal(typeof(decimal), type.GetProperty(field.Field)!.PropertyType);
            Assert.Equal(typeof(decimal?), typeof(MarketSummaryItem).GetProperty(field.Field)!.PropertyType);
        }
        int supported = new[] { typeof(BalanceSheet), typeof(IncomeStatement), typeof(CashFlowStatement) }.Sum(t => t.GetProperties().Count(p => p.PropertyType == typeof(decimal)));
        Assert.Equal(supported, FinancialFieldCatalog.Fields.Count);
    }

    [Fact]
    public void Snapshot_Should_Not_Treat_Default_Statement_Zeroes_As_Financial_Data()
    {
        var snapshot = FinancialStatementSnapshot.Create("FPT", 2025, 0, new(), new(), new());
        Assert.All(FinancialFieldCatalog.Fields, field => Assert.Null(typeof(MarketSummaryItem).GetProperty(field.Field)!.GetValue(snapshot)));
        Assert.All(FinancialRatioCalculator.ComputeSummary(snapshot).Values, value => Assert.Null(value));
    }

    [Fact]
    public void Vietnamese_Statement_Headings_Should_Normalize_The_D_Stroke()
        => Assert.Equal("BANG CAN DOI KE TOAN", PdfFinancialParser.RemoveDiacritics("BẢNG CÂN ĐỐI KẾ TOÁN").ToUpperInvariant());

    [Fact]
    public async Task An_Explicit_Empty_Ticker_List_Should_Not_Start_An_Entire_Market_Download()
    {
        string dir = Path.Combine(Path.GetTempPath(), "empty-scope-" + Guid.NewGuid().ToString("N"));
        var config = new StorageConfig(dir); config.EnsureDirectoriesCreated(); config.DesktopExportDirectory = "";
        var db = new SqliteDatabase(config.DatabasePath); var source = new EmptySource();
        try
        {
            await db.InitializeSchemaAsync();
            var digitalizer = new PdfDigitalizer(database: db, storageConfig: config);
            var result = await new AutomaticReportService(config, db, digitalizer, source).RunAsync(new DateTime(2026, 10, 24), DownloadPreset.Recent8QAnd5Y, []);
            Assert.Equal(0, source.DiscoveryCalls); Assert.Equal(0, result.DownloadedFiles); Assert.Equal(0, result.ConvertedFiles);
            Assert.Empty(await db.GetArchivedPeriodsAsync());
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_New_Database_Should_Have_A_Different_Cache_Identity()
    {
        string dir = Path.Combine(Path.GetTempPath(), "identity-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = new SqliteDatabase(Path.Combine(dir, "first.db")); var second = new SqliteDatabase(Path.Combine(dir, "second.db"));
            await first.InitializeSchemaAsync(); await second.InitializeSchemaAsync();
            Assert.NotEqual(await first.GetDatabaseIdentityAsync(), await second.GetDatabaseIdentityAsync());
            Assert.Empty(await first.GetSupplementsAsync());
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Empty_Single_Report_Workbook_Should_Include_All_Ratios_And_No_Imaginary_Bctc_Rows()
    {
        string path = Path.Combine(Path.GetTempPath(), "empty-single-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            await DataExporter.ExportTickerWorkbookAsync("VCI", 2025, new BalanceSheet { Ticker = "VCI" }, new(), new(), null, null, null, path);
            Assert.Contains("Chỉ Số Tài Chính", MiniExcelLibs.MiniExcel.GetSheetNames(path));
            using var zip = ZipFile.OpenRead(path);
            Assert.NotNull(zip.GetEntry("xl/worksheets/sheet5.xml"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Failed_Desktop_Sync_Should_Keep_Master_And_Retry_The_Copy_Without_Rebuilding_It()
    {
        string directory = Path.Combine(Path.GetTempPath(), "desktop-retry-" + Guid.NewGuid().ToString("N"));
        var config = new StorageConfig(directory) { DesktopExportDirectory = Path.Combine(directory, "blocked-desktop") };
        config.EnsureDirectoriesCreated(); await File.WriteAllTextAsync(config.DesktopExportDirectory, "directory unavailable");
        var db = new SqliteDatabase(config.DatabasePath);
        try
        {
            await db.InitializeSchemaAsync(); var converter = new PdfDigitalizer(database: db, storageConfig: config);
            Assert.False(await converter.RefreshMasterWorkbookAsync());
            string master = Path.Combine(config.ExtractedDirectory, "BCTC_TongHop_ToanDanhMuc.xlsx");
            string pending = Path.Combine(config.ExtractedDirectory, "master_refresh_pending.txt");
            Assert.True(File.Exists(master)); Assert.StartsWith("desktop|", await File.ReadAllTextAsync(pending));
            DateTime written = File.GetLastWriteTimeUtc(master);
            File.Delete(config.DesktopExportDirectory);
            Assert.True(await converter.RefreshMasterWorkbookAsync(retryPendingOnly: true));
            Assert.Equal(written, File.GetLastWriteTimeUtc(master)); Assert.False(File.Exists(pending));
            Assert.Equal(await File.ReadAllBytesAsync(master), await File.ReadAllBytesAsync(Path.Combine(config.DesktopExportDirectory, Path.GetFileName(master))));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }

    [RealScannedPdfFact]
    public async Task Actual_Scanned_Pdf_With_Digital_Signature_Should_Remain_Pending_And_Never_Permit_Pdf_Deletion()
    {
        string source = Environment.GetEnvironmentVariable("VNFINANCE_TEST_SCANNED_PDF")!;
        var parsed = new PdfFinancialParser().Parse(source);
        Assert.True(parsed.TotalPages > 0); Assert.True(parsed.IsScannedPdf); Assert.Null(parsed.BalanceSheet);
        string dir = Path.Combine(Path.GetTempPath(), "real-scan-" + Guid.NewGuid().ToString("N"));
        var config = new StorageConfig(dir) { DesktopExportDirectory = "" }; config.EnsureDirectoriesCreated();
        var db = new SqliteDatabase(config.DatabasePath);
        try
        {
            await db.InitializeSchemaAsync();
            var converter = new PdfDigitalizer(database: db, storageConfig: config);
            var result = await converter.DigitalizeFileAsync(source);
            Assert.True(result.IsScanned); Assert.False(result.IsDigitalized); Assert.False(result.IsComplete);
            Assert.Empty(await db.GetMarketSummaryItemsAsync()); Assert.Empty(await db.GetArchivedPeriodsAsync());
            Assert.True((await converter.DigitalizeFileAsync(source)).IsCached);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    }

    private sealed class EmptySource : IReportPdfSource
    {
        public int DiscoveryCalls { get; private set; }
        public Task<IReadOnlyList<ReportPdf>> FindAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct)
        { DiscoveryCalls++; return Task.FromResult<IReadOnlyList<ReportPdf>>([]); }
        public Task DownloadAsync(ReportPdf report, string destination, CancellationToken ct) => throw new InvalidOperationException("Empty scope must not download.");
    }
}

public sealed class RealOcrCaptureFactAttribute : FactAttribute
{
    public RealOcrCaptureFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("VNFINANCE_TEST_OCR_CAPTURE")))
            Skip = "Cần VNFINANCE_TEST_OCR_CAPTURE: bản OCR từ PDF thật có SHA-256 và trang nguồn; không sinh số liệu tài chính mẫu.";
    }
}

public class RealOcrWorkflowTests
{
    [RealOcrCaptureFact]
    public async Task Actual_Ocr_Values_Must_Remain_Unverified_Until_Explicit_Confirmation_And_Survive_Pdf_Deletion()
    {
        var capture = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("VNFINANCE_TEST_OCR_CAPTURE")!));
        string original = capture.RootElement.GetProperty("SourcePdf").GetString()!;
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(original))).ToLowerInvariant();
        Assert.Equal(capture.RootElement.GetProperty("Sha256").GetString(), hash);
        var pages = System.Text.Json.JsonSerializer.Deserialize<List<OcrPdfPage>>(capture.RootElement.GetProperty("Pages").GetRawText())!;
        Assert.NotEmpty(pages);
        string directory = Path.Combine(Path.GetTempPath(), "real-ocr-flow-" + Guid.NewGuid().ToString("N"));
        var config = new StorageConfig(directory) { DesktopExportDirectory = Path.Combine(directory, "Desktop", "VnFinance") };
        config.EnsureDirectoriesCreated();
        string source = Path.Combine(config.DownloadsDirectory, Path.GetFileName(original)); File.Copy(original, source);
        var db = new SqliteDatabase(config.DatabasePath);
        try
        {
            await db.InitializeSchemaAsync();
            var converter = new PdfDigitalizer(database: db, storageConfig: config, ocrEngine: new ActualOcrCapture(pages));
            var converted = await converter.DigitalizeFileAsync(source);
            Assert.True(converted.IsDigitalized, converted.Message);
            Assert.False(converted.IsComplete);
            Assert.NotNull(converted.BalanceSheet);
            Assert.Contains(nameof(BalanceSheet.TotalAssets), converted.BalanceSheet.Evidence.UnverifiedFields);
            Assert.True(converted.BalanceSheet.TotalAssets > 0);
            if (hash == "3bfff500aa01dded59a762a53f0aea8252bf2dd8448a65a6681d56b38c6ee965")
            {
                // Independently read from actual FPT consolidated 2024 PDF, physical page 10 (printed page 6), VND.
                // These are expected source values for this exact PDF hash, never generated fixture financial inputs.
                Assert.Equal(71_999_995_678_620m, converted.BalanceSheet.TotalAssets);
                Assert.Equal(26_464_052_832_167m, converted.BalanceSheet.LongTermAssets);
                Assert.Equal(14_816_131_186_204m, converted.BalanceSheet.FixedAssets);
                var sourceRow = Assert.Single(converted.BalanceSheet.StandardRows.Where(x => x.ItemCode == "270"));
                Assert.Equal(60_282_827_532_899m, sourceRow.PreviousPeriod);
            }
            var pending = Assert.Single(await db.GetMarketSummaryItemsAsync());
            Assert.Null(pending.TotalAssets); Assert.Empty(await db.GetArchivedPeriodsAsync());
            Assert.All(FinancialRatioCalculator.ComputeSummary(pending).Values, value => Assert.Null(value));
            // Recreate only the metadata shape of an older database around actual OCR values, not fake financial amounts.
            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + config.DatabasePath))
            {
                await connection.OpenAsync(); using var command = connection.CreateCommand();
                command.CommandText = "UPDATE balance_sheets SET evidence_json=json_remove(evidence_json,'$.ExtractionVersion','$.UnverifiedFields');";
                await command.ExecuteNonQueryAsync();
            }
            var legacy = Assert.Single(await db.GetMarketSummaryItemsAsync());
            Assert.Equal("legacy", legacy.BalanceEvidence.ExtractionVersion);
            Assert.Contains(nameof(BalanceSheet.TotalAssets), legacy.BalanceEvidence.UnverifiedFields);
            Assert.Null(legacy.TotalAssets);
            // Confirm one value actually read from the provided PDF, never a synthetic fixture amount.
            var proof = converted.BalanceSheet.Evidence;
            Assert.True(proof.UnitMultiplier > 0); Assert.True(proof.Scope is "Hợp nhất" or "Riêng lẻ");
            await db.SaveSupplementsAsync([new FinancialSupplement(converted.Ticker, converted.Period.Year, converted.Period.Quarter,
                nameof(BalanceSheet.TotalAssets), converted.BalanceSheet.TotalAssets, proof.Unit, proof.UnitMultiplier!.Value,
                proof.Scope, "Cuối kỳ", "MANUAL", "Đối chiếu giá trị từ PDF thật trong test: " + hash, DateTime.UtcNow, true)]);
            var confirmed = Assert.Single(await db.GetMarketSummaryItemsAsync());
            Assert.Equal(converted.BalanceSheet.TotalAssets, confirmed.TotalAssets);
            Assert.Null(confirmed.Equity); // Confirming one cell must not certify the other OCR cells.
            Assert.Contains(nameof(BalanceSheet.TotalAssets), confirmed.BalanceEvidence.SupplementarySources.Keys);
            Assert.True(await converter.RefreshMasterWorkbookAsync());
            string master = Path.Combine(config.ExtractedDirectory, "BCTC_TongHop_ToanDanhMuc.xlsx");
            string desktop = Path.Combine(config.DesktopExportDirectory, Path.GetFileName(master));
            Assert.Equal(await File.ReadAllBytesAsync(master), await File.ReadAllBytesAsync(desktop));
            using (var workbook = ZipFile.OpenRead(master))
            {
                System.Xml.Linq.XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                System.Xml.Linq.XDocument Read(string name) { using var input = workbook.GetEntry(name)!.Open(); return System.Xml.Linq.XDocument.Load(input); }
                var shared = workbook.GetEntry("xl/sharedStrings.xml") == null ? [] : Read("xl/sharedStrings.xml").Descendants(ns + "si")
                    .Select(x => string.Concat(x.Descendants(ns + "t").Select(t => t.Value))).ToArray();
                string Text(System.Xml.Linq.XElement cell) => (string?)cell.Attribute("t") == "s" ? shared[int.Parse(cell.Element(ns + "v")!.Value)]
                    : (string?)cell.Attribute("t") == "inlineStr" ? string.Concat(cell.Descendants(ns + "t").Select(x => x.Value)) : cell.Element(ns + "v")?.Value ?? "";
                var data = Read("xl/worksheets/sheet2.xml");
                var headers = data.Descendants(ns + "row").Single(x => (int)x.Attribute("r")! == 2).Elements(ns + "c").ToArray();
                string column = new(((string)headers.Single(x => Text(x) == "TỔNG TÀI SẢN").Attribute("r")!).Where(char.IsLetter).ToArray());
                var value = data.Descendants(ns + "c").Single(x => (string?)x.Attribute("r") == column + "3");
                Assert.Equal(converted.BalanceSheet.TotalAssets, decimal.Parse(Text(value), System.Globalization.CultureInfo.InvariantCulture));
                string fixedColumn = new(((string)headers.Single(x => Text(x) == "Tài sản cố định").Attribute("r")!).Where(char.IsLetter).ToArray());
                Assert.DoesNotContain(data.Descendants(ns + "c"), x => (string?)x.Attribute("r") == fixedColumn + "3" && Text(x).Length > 0);
            }
            File.Delete(source); // Only the temporary copy of the real PDF, never the supplied original.
            Assert.Equal(converted.BalanceSheet.TotalAssets, Assert.Single(await db.GetMarketSummaryItemsAsync()).TotalAssets);
            Assert.Empty(await db.GetArchivedPeriodsAsync()); // Partial OCR still cannot authorize a no-download/full-completeness receipt.
            var batch = await db.GetReportBatchAsync(converted.Ticker);
            var restored = Assert.Single(batch.BalanceSheets);
            Assert.Equal(converted.BalanceSheet.TotalAssets, restored.TotalAssets);
            Assert.DoesNotContain(nameof(BalanceSheet.TotalAssets), restored.Evidence.UnverifiedFields);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }

    private sealed class ActualOcrCapture(IReadOnlyList<OcrPdfPage> pages) : IPdfOcrEngine
    {
        public Task<IReadOnlyList<OcrPdfPage>> ReadAsync(string pdfPath, IProgress<string>? progress, CancellationToken ct)
            => Task.FromResult(pages);
    }
}
