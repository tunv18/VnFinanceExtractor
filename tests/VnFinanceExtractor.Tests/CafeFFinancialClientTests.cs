using System.Diagnostics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Tests;

public class CafeFFinancialClientTests
{
    [Fact]
    public async Task FetchTickerFinancialsAsync_Combines_All_Reports_For_VIC()
    {
        var client = new CafeFFinancialClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var tickerData = await client.FetchTickerFinancialsAsync("VIC", fullHistory: false, cts.Token);

        Assert.NotNull(tickerData);
        Assert.NotEmpty(tickerData.Periods);
        Assert.NotEmpty(tickerData.BalanceSheets);
        Assert.NotEmpty(tickerData.IncomeStatements);
        Assert.NotEmpty(tickerData.CashFlows);

        // Verify that BS has detailed items mapped
        var latestBs = tickerData.BalanceSheets.OrderByDescending(b => b.Year).ThenByDescending(b => b.Quarter).First();
        Assert.True(latestBs.TotalAssets > 0);
        Assert.True(latestBs.ShortTermAssets > 0);
        Assert.True(latestBs.Liabilities > 0);
        Assert.True(latestBs.Equity > 0);
    }

    [Fact]
    public async Task AutomaticReportService_RunAsync_ForHAH_SavesDbAndGeneratesWorkbook()
    {
        var storage = StorageConfig.Default;
        var db = new SqliteDatabase(storage.DatabasePath);
        var parser = new PdfFinancialParser();
        var digitalizer = new PdfDigitalizer(parser, db, storage);
        using var http = new HttpClient();
        var source = new PublicReportPdfSource(http);
        var autoService = new AutomaticReportService(storage, db, digitalizer, source);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var result = await autoService.RunAsync(DateTime.Now, DownloadPreset.Recent8QAnd5Y, new[] { "HAH" }, null, cts.Token);

        Assert.Equal(1, result.CheckedTickers);
        Assert.Equal(1, result.CompleteFiles);
        Assert.True(result.ConvertedFiles >= 8, $"Expected >= 8 periods, got {result.ConvertedFiles}");

        // Check SQLite has records
        var reportBatch = await db.GetReportBatchAsync("HAH");
        Assert.True(reportBatch.Periods.Count >= 8, $"SQLite expected >= 8 periods for HAH, got {reportBatch.Periods.Count}");

        // Check Excel series file exists
        string excelPath = Path.Combine(storage.ExtractedDirectory, "HAH_BCTC_ToanBoKy.xlsx");
        Assert.True(File.Exists(excelPath), $"Excel file should exist at {excelPath}");
    }

    [Fact]
    public async Task AutomaticReportService_RunAsync_ForVIC_GeneratesSeparateQuyAndNamWorkbooks()
    {
        var storage = StorageConfig.Default;
        var db = new SqliteDatabase(storage.DatabasePath);
        var parser = new PdfFinancialParser();
        var digitalizer = new PdfDigitalizer(parser, db, storage);
        using var http = new HttpClient();
        var source = new PublicReportPdfSource(http);
        var autoService = new AutomaticReportService(storage, db, digitalizer, source);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var result = await autoService.RunAsync(DateTime.Now, DownloadPreset.Recent8QAnd5Y, new[] { "VIC" }, null, cts.Token);

        Assert.Equal(1, result.CheckedTickers);
        Assert.Equal(1, result.CompleteFiles);

        string quyPath = Path.Combine(storage.ExtractedDirectory, "BCTC_Theo_Quy", "VIC_BCTC_TheoQuy.xlsx");
        string namPath = Path.Combine(storage.ExtractedDirectory, "BCTC_Theo_Nam", "VIC_BCTC_TheoNam.xlsx");
        Assert.True(File.Exists(quyPath), $"Quy file must exist at {quyPath}");
        Assert.True(File.Exists(namPath), $"Nam file must exist at {namPath}");
    }

    [Theory]
    [InlineData("Q3-2026", 2026, 3)]
    [InlineData("Q1-2024", 2024, 1)]
    [InlineData("2023", 2023, 0)]
    public void TryParsePeriod_ParsesCorrectly(string input, int expectedYear, int expectedQuarter)
    {
        bool ok = CafeFFinancialClient.TryParsePeriod(input, out int year, out int quarter);
        Assert.True(ok);
        Assert.Equal(expectedYear, year);
        Assert.Equal(expectedQuarter, quarter);
    }
}
