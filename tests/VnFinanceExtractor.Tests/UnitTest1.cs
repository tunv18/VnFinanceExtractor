using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Tests;

public sealed class RealPdfFactAttribute : FactAttribute
{
    public RealPdfFactAttribute()
    {
        string? path = Environment.GetEnvironmentVariable("VNFINANCE_TEST_PDF");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            Skip = "Cần PDF BCTC thật: đặt VNFINANCE_TEST_PDF tới tệp đã tải từ nguồn công bố. Không sinh dữ liệu thay thế.";
    }
}

public class FinancialAccountingTests
{
    [Theory]
    [InlineData(2026, 10, 24, 2025)]
    [InlineData(2026, 1, 1, 2025)]
    [InlineData(2026, 12, 31, 2026)]
    public void Annual_Plan_Should_Only_Include_Completed_Years(int year, int month, int day, int lastYear)
    {
        var date = new DateTime(year, month, day);
        var plan = ReportBatchDownloader.BuildPlan(DownloadPreset.Latest5Years, date);
        Assert.Equal(5, plan.Periods.Count);
        Assert.All(plan.Periods, p => Assert.True(p.IsAnnual && p.EndOfPeriodDate <= date));
        Assert.Equal(lastYear, plan.Periods[^1].Year);
    }

    [Fact]
    public async Task Empty_Database_Should_Never_Return_Manufactured_Financial_Data()
    {
        string dir = Path.Combine(Path.GetTempPath(), "empty-finance-" + Guid.NewGuid().ToString("N"));
        var db = new SqliteDatabase(Path.Combine(dir, "reports.db"));
        try
        {
            await db.InitializeSchemaAsync();
            var client = new VnStockApiClient(db);
            Assert.Null(await client.GetBalanceSheetAsync("FPT", 2025));
            Assert.Null(await client.GetIncomeStatementAsync("FPT", 2025));
            Assert.Null(await client.GetCashFlowAsync("FPT", 2025));
            Assert.Empty(await client.GetBalanceSheets5YearsAsync("FPT"));
            Assert.Empty(await client.GetBalanceSheetHistoryAsync("FPT", 2009, 2026));
            Assert.Empty(await db.GetMarketSummaryItemsAsync());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }

    [RealPdfFact]
    public void Actual_Disclosure_Pdf_Should_Extract_BalanceSheet()
    {
        string path = Environment.GetEnvironmentVariable("VNFINANCE_TEST_PDF")!;
        var result = new PdfFinancialParser().Parse(path);
        Assert.True(result.TotalPages > 0);
        Assert.False(result.IsScannedPdf);
        Assert.NotNull(result.BalanceSheet);
        Assert.True(result.BalanceSheet.TotalAssets > 0);
        Assert.True(result.BalanceSheet.TotalResources > 0);
        Assert.NotNull(result.AuditReport);
    }

    [RealPdfFact]
    public async Task Actual_Disclosure_Pdf_Should_Convert_Export_And_Skip_Second_Run()
    {
        string path = Environment.GetEnvironmentVariable("VNFINANCE_TEST_PDF")!;
        string dir = Path.Combine(Path.GetTempPath(), "real-finance-" + Guid.NewGuid().ToString("N"));
        var config = new StorageConfig(dir);
        config.EnsureDirectoriesCreated();
        var db = new SqliteDatabase(config.DatabasePath);
        try
        {
            await db.InitializeSchemaAsync();
            var converter = new PdfDigitalizer(database: db, storageConfig: config);
            var result = await converter.DigitalizeFileAsync(path);
            Assert.True(result.IsDigitalized, result.Message);
            Assert.NotNull(result.BalanceSheet);
            var saved = await new VnStockApiClient(db).GetBalanceSheetAsync(result.Ticker, result.Period.Year, result.Period.Quarter);
            Assert.NotNull(saved);
            Assert.Equal(result.BalanceSheet.TotalAssets, saved.TotalAssets);
            string export = Path.Combine(config.GetTickerExportsDirectory(result.Ticker, !result.Period.IsAnnual), $"{result.Ticker}_BCTC_{result.Period.FileSuffix}.xlsx");
            Assert.True(File.Exists(export));
            Assert.NotEmpty(MiniExcelLibs.MiniExcel.GetSheetNames(export));
            var masterRows = await db.GetMarketSummaryItemsAsync();
            var masterRow = Assert.Single(masterRows);
            Assert.Equal(result.BalanceSheet.TotalAssets, masterRow.TotalAssets);
            string masterPath = Path.Combine(config.ExtractedDirectory, "BCTC_TongHop_ToanDanhMuc.xlsx");
            Assert.True(await converter.RefreshMasterWorkbookAsync());
            Assert.Equal(8, MiniExcelLibs.MiniExcel.GetSheetNames(masterPath).Count);
            Assert.True((await converter.DigitalizeFileAsync(path)).IsCached);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }
}
