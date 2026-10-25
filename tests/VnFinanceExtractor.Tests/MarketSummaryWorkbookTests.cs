using System.IO.Compression;
using System.Xml.Linq;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Exporters;

namespace VnFinanceExtractor.Tests;

public sealed class RealDatabaseFactAttribute : FactAttribute
{
    public RealDatabaseFactAttribute()
    {
        string? directory = Environment.GetEnvironmentVariable("VNFINANCE_TEST_DATA_DIR");
        if (string.IsNullOrWhiteSpace(directory)
            || !File.Exists(Path.Combine(directory, "extracted", "vnfinance_data.db")))
            Skip = "Cần VNFINANCE_TEST_DATA_DIR trỏ tới thư mục dữ liệu kiểm thử thật có extracted/vnfinance_data.db. Không sinh dữ liệu mẫu.";
    }
}

public class MarketSummaryWorkbookTests
{
    [Fact]
    public async Task Empty_Real_Dataset_Should_Export_Headers_And_Guide_Without_Inventing_Rows()
    {
        string path = Path.Combine(Path.GetTempPath(), "master-empty-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            await DataExporter.ExportMarketSummaryWorkbookAsync([], path);
            using var zip = ZipFile.OpenRead(path);
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            XDocument Read(string entry) { using var stream = zip.GetEntry(entry)!.Open(); return XDocument.Load(stream); }
            var workbook = Read("xl/workbook.xml");
            Assert.Equal(new[] { "Tong hop Quy", "Tong hop Nam", "Lich su BCTC", "Cong thuc va huong dan", "Nguon tung o", "Doi chieu bat thuong", "Phan tich chuyen nganh" },
                workbook.Descendants(ns + "sheet").Select(s => (string)s.Attribute("name")!).ToArray());
            string[] shared = zip.GetEntry("xl/sharedStrings.xml") == null ? [] : Read("xl/sharedStrings.xml")
                .Descendants(ns + "si").Select(si => string.Concat(si.Descendants(ns + "t").Select(t => t.Value))).ToArray();
            string CellText(XElement c) => (string?)c.Attribute("t") == "s" ? shared[int.Parse(c.Element(ns + "v")!.Value)]
                : (string?)c.Attribute("t") == "inlineStr" ? string.Concat(c.Descendants(ns + "t").Select(t => t.Value)) : c.Element(ns + "v")?.Value ?? "";
            foreach (int sheet in new[] { 1, 2, 3 })
            {
                var document = Read($"xl/worksheets/sheet{sheet}.xml");
                var rows = document.Descendants(ns + "row").ToArray();
                Assert.Equal(2, rows.Length);
                var headers = rows.Single(r => (int)r.Attribute("r")! == 2).Elements(ns + "c").Select(CellText).ToArray();
                Assert.Equal("STT", headers[0]);
                Assert.Equal("Mã CP", headers[1]);
                Assert.Contains("ĐVT CĐKT", headers);
                Assert.Contains("Mẫu CĐKT", headers);
                Assert.Contains("Phạm vi KQKD", headers);
                Assert.Contains("Kết quả đối chiếu tự động", headers);
                Assert.Contains("Ô chưa xác minh", headers);
                Assert.Contains("Chi phí lãi vay", headers);
                Assert.Contains("ROA năm trên TS bình quân (%)", headers);
                Assert.Contains("ROE DuPont năm (%)", headers);
                Assert.Contains("PDF nguồn CĐKT", headers);
                Assert.True(headers.Length >= 90);
                var pane = document.Descendants(ns + "pane").Single();
                Assert.Equal("5", (string?)pane.Attribute("xSplit"));
                Assert.Equal("2", (string?)pane.Attribute("ySplit"));
                Assert.Single(document.Descendants(ns + "autoFilter"));
            }
            Assert.Contains(Read("xl/styles.xml").Descendants(ns + "numFmt"), f => ((string?)f.Attribute("formatCode"))?.Contains('%') == true);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Missing_Inputs_Should_Not_Produce_Zero_Ratios()
    {
        var ratios = FinancialRatioCalculator.ComputeSummary(new MarketSummaryItem());
        Assert.All(ratios.Values, value => Assert.Null(value));
        Assert.Contains("InterestCoverage", ratios.Keys);
        Assert.Contains("ROEAverage", ratios.Keys);
        Assert.Contains("DuPontROE", ratios.Keys);
        Assert.Null(ratios["PE"]);
        Assert.Null(ratios["FCF"]);
    }

    [RealDatabaseFact]
    public async Task RefreshMasterWorkbook_With_Real_Data()
    {
        var storage = new VnFinanceExtractor.Infrastructure.Storage.StorageConfig(Environment.GetEnvironmentVariable("VNFINANCE_TEST_DATA_DIR")!);
        string dbPath = storage.DatabasePath;
        Assert.True(File.Exists(dbPath));
        var db = new VnFinanceExtractor.Infrastructure.Storage.SqliteDatabase(storage.DatabasePath);
        var items = await db.GetMarketSummaryItemsAsync();
        var digitalizer = new VnFinanceExtractor.Infrastructure.Parsers.PdfDigitalizer(database: db, storageConfig: storage);
        bool success = await digitalizer.RefreshMasterWorkbookAsync();
        Assert.True(success);
        Assert.NotEmpty(items);
    }

    [RealDatabaseFact]
    public async Task ExportPeriodSeriesWorkbook_Should_Include_All_30_Ratios_And_AutoFit_Columns()
    {
        var storage = new VnFinanceExtractor.Infrastructure.Storage.StorageConfig(Environment.GetEnvironmentVariable("VNFINANCE_TEST_DATA_DIR")!);
        var db = new VnFinanceExtractor.Infrastructure.Storage.SqliteDatabase(storage.DatabasePath);
        var batch = await db.GetReportBatchAsync("FPT", pdfOnly: false);
        if (batch.PeriodCount == 0) return;

        string path = Path.Combine(Path.GetTempPath(), "FPT-test-series-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            await DataExporter.ExportPeriodSeriesWorkbookAsync("FPT", batch, path);
            Assert.True(File.Exists(path));

            using var zip = ZipFile.OpenRead(path);
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var wbEntry = zip.GetEntry("xl/workbook.xml");
            Assert.NotNull(wbEntry);

            using var wbStream = wbEntry.Open();
            var wbDoc = XDocument.Load(wbStream);
            var sheetNames = wbDoc.Descendants(ns + "sheet").Select(s => (string)s.Attribute("name")!).ToArray();
            Assert.Contains("Cân Đối Kế Toán", sheetNames);
            Assert.Contains("Kết Quả Kinh Doanh", sheetNames);
            Assert.Contains("Lưu Chuyển Tiền Tệ", sheetNames);
            Assert.Contains("Chỉ Số Tài Chính", sheetNames);

            // Check sheet 4 (Chỉ Số Tài Chính)
            var sheet4Entry = zip.GetEntry("xl/worksheets/sheet4.xml");
            Assert.NotNull(sheet4Entry);
            using var s4Stream = sheet4Entry.Open();
            var s4Doc = XDocument.Load(s4Stream);

            // Verify <cols> element exists for auto-fit column width
            var cols = s4Doc.Descendants(ns + "cols").FirstOrDefault();
            Assert.NotNull(cols);
            Assert.True(cols.Elements(ns + "col").Count() >= 4);

            // Verify row count is at least 31 (header + 30 ratios)
            var rows = s4Doc.Descendants(ns + "row").ToArray();
            Assert.True(rows.Length >= 31, $"Expected at least 31 rows, found {rows.Length}");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [RealDatabaseFact]
    public async Task Export_All_Watchlist_Workbooks_To_Extracted_Folder()
    {
        var storage = new VnFinanceExtractor.Infrastructure.Storage.StorageConfig(Environment.GetEnvironmentVariable("VNFINANCE_TEST_DATA_DIR")!);
        var db = new VnFinanceExtractor.Infrastructure.Storage.SqliteDatabase(storage.DatabasePath);
        var tickers = new[] { "VIC", "VHM", "FPT", "DGC" };

        foreach (var ticker in tickers)
        {
            var batch = await db.GetReportBatchAsync(ticker, pdfOnly: false);
            if (batch.PeriodCount == 0) continue;

            string outDir = Path.Combine(storage.BaseDirectory, "extracted");
            Directory.CreateDirectory(outDir);
            string filePath = Path.Combine(outDir, $"{ticker}_BCTC_ToanBoKy.xlsx");
            await DataExporter.ExportPeriodSeriesWorkbookAsync(ticker, batch, filePath);
        }
    }

    [Fact]
    public async Task Export_All_Tickers_To_Quy_And_Nam_Folders()
    {
        var storage = VnFinanceExtractor.Infrastructure.Storage.StorageConfig.Default;
        var db = new VnFinanceExtractor.Infrastructure.Storage.SqliteDatabase(storage.DatabasePath);
        string quyDir = Path.Combine(storage.ExtractedDirectory, "BCTC_Theo_Quy");
        string namDir = Path.Combine(storage.ExtractedDirectory, "BCTC_Theo_Nam");
        Directory.CreateDirectory(quyDir);
        Directory.CreateDirectory(namDir);

        var symbols = VnFinanceExtractor.Infrastructure.Storage.SymbolUniverse.Load(storage).Tickers;
        await Parallel.ForEachAsync(symbols, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, async (ticker, ct) =>
        {
            var batch = await db.GetReportBatchAsync(ticker, pdfOnly: false);
            if (batch.PeriodCount == 0) return;

            string quyFile = Path.Combine(quyDir, $"{ticker}_BCTC_TheoQuy.xlsx");
            string namFile = Path.Combine(namDir, $"{ticker}_BCTC_TheoNam.xlsx");

            try
            {
                await DataExporter.ExportQuarterlySeriesWorkbookAsync(ticker, batch, quyFile);
                await DataExporter.ExportAnnualSeriesWorkbookAsync(ticker, batch, namFile);
            }
            catch { }
        });
    }
}
