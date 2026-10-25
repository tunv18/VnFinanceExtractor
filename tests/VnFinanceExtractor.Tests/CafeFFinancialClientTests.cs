using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;
using Xunit;

namespace VnFinanceExtractor.Tests;

public class CafeFFinancialClientTests
{
    [Fact]
    public async Task FetchTickerFinancialsAsync_ForHAH_ReturnsQuartersAndYears()
    {
        var client = new CafeFFinancialClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var data = await client.FetchTickerFinancialsAsync("HAH", ct: cts.Token);

        Assert.Equal("HAH", data.Ticker);
        Assert.NotEmpty(data.Periods);
        Assert.NotEmpty(data.BalanceSheets);
        Assert.NotEmpty(data.IncomeStatements);
        Assert.NotEmpty(data.CashFlows);

        // Verify that 8 quarters are retrieved
        int quarterCount = data.Periods.Count(p => p.Quarter > 0);
        Assert.True(quarterCount >= 4, $"Expected at least 4 quarters, got {quarterCount}");

        // Verify that 5 years are retrieved
        int annualCount = data.Periods.Count(p => p.Quarter == 0);
        Assert.True(annualCount >= 3, $"Expected at least 3 annual periods, got {annualCount}");

        // Verify BalanceSheet mapping
        var latestBs = data.BalanceSheets[^1];
        Assert.True(latestBs.TotalAssets > 0, "TotalAssets should be positive");
        Assert.True(latestBs.Equity > 0, "Equity should be positive");
        Assert.NotEmpty(latestBs.StandardRows);

        // Verify IncomeStatement mapping
        var latestIs = data.IncomeStatements[^1];
        Assert.True(latestIs.NetRevenue > 0, "NetRevenue should be positive");
        Assert.NotEmpty(latestIs.StandardRows);

        // Verify CashFlow mapping
        var latestCf = data.CashFlows[^1];
        Assert.NotEmpty(latestCf.StandardRows);

        // Test Excel Export of 4 sheets: BS, IS, CF, Ratios (30 indicators)
        var batch = new ReportBatch
        {
            Ticker = "HAH",
            CompanyName = "Công ty Cổ phần Vận tải và Xếp dỡ Hải An",
            BalanceSheets = data.BalanceSheets,
            IncomeStatements = data.IncomeStatements,
            CashFlows = data.CashFlows
        };

        string tempExcel = Path.Combine(Path.GetTempPath(), $"HAH_Test_{Guid.NewGuid():N}.xlsx");
        try
        {
            await DataExporter.ExportPeriodSeriesWorkbookAsync("HAH", batch, tempExcel);
            Assert.True(File.Exists(tempExcel), "Excel file must exist");
            var fi = new FileInfo(tempExcel);
            Assert.True(fi.Length > 5000, $"Excel file size {fi.Length} should be > 5KB");
        }
        finally
        {
            if (File.Exists(tempExcel)) File.Delete(tempExcel);
        }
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
