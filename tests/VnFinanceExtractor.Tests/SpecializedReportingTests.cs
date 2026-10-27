using System.IO;
using System.Text.Json;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Storage;
using Xunit;

namespace VnFinanceExtractor.Tests;

public class SpecializedReportingTests
{
    [Fact]
    public async Task CafeF_Should_Detect_Bank_Family_And_Map_TotalAssets_And_OperatingIncome()
    {
        var client = new CafeFFinancialClient();
        var data = await client.FetchTickerFinancialsAsync("ACB");
        Assert.NotEmpty(data.BalanceSheets);
        var bs = data.BalanceSheets.First();
        Assert.Equal(FinancialReportingFamily.CreditInstitution, bs.Evidence.ReportingFamily);
        Assert.True(bs.TotalAssets > 0, $"TotalAssets was {bs.TotalAssets}, expected > 0");
        Assert.True(bs.TotalResources > 0, $"TotalResources was {bs.TotalResources}, expected > 0");
        Assert.True(bs.Liabilities > 0, $"Liabilities was {bs.Liabilities}, expected > 0");
        Assert.True(bs.Equity > 0, $"Equity was {bs.Equity}, expected > 0");

        Assert.NotEmpty(data.IncomeStatements);
        var @is = data.IncomeStatements.First();
        Assert.Equal(FinancialReportingFamily.CreditInstitution, @is.Evidence.ReportingFamily);
        Assert.True(@is.NetRevenue > 0, $"NetRevenue was {@is.NetRevenue}, expected > 0");
        Assert.True(@is.ProfitAfterTax > 0, $"ProfitAfterTax was {@is.ProfitAfterTax}, expected > 0");
    }

    [Fact]
    public async Task CafeF_Should_Detect_Securities_Family_And_Map_AGR()
    {
        var client = new CafeFFinancialClient();
        var data = await client.FetchTickerFinancialsAsync("AGR");
        Assert.NotEmpty(data.BalanceSheets);
        var bs = data.BalanceSheets.First();
        Assert.Equal(FinancialReportingFamily.Securities, bs.Evidence.ReportingFamily);
        Assert.True(bs.TotalAssets > 0, $"TotalAssets was {bs.TotalAssets}, expected > 0");
        Assert.True(bs.TotalResources > 0, $"TotalResources was {bs.TotalResources}, expected > 0");
        Assert.True(bs.Liabilities > 0, $"Liabilities was {bs.Liabilities}, expected > 0");
        Assert.True(bs.Equity > 0, $"Equity was {bs.Equity}, expected > 0");

        Assert.NotEmpty(data.IncomeStatements);
        var @is = data.IncomeStatements.First();
        Assert.Equal(FinancialReportingFamily.Securities, @is.Evidence.ReportingFamily);
        Assert.True(@is.NetRevenue > 0, $"NetRevenue was {@is.NetRevenue}, expected > 0");
        Assert.True(@is.ProfitAfterTax > 0, $"ProfitAfterTax was {@is.ProfitAfterTax}, expected > 0");
    }

    [Fact]
    public async Task SqliteDatabase_Should_Remediate_Specialized_Tickers_In_Real_Database()
    {
        string dbPath = @"E:\VnFinanceExtractor\data\extracted\vnfinance_data.db";
        if (!File.Exists(dbPath)) return;

        var db = new SqliteDatabase(dbPath);
        await db.InitializeSchemaAsync();

        string[] specialized = ["ACB", "AGR", "APG", "HCM", "HDB"];
        foreach (var ticker in specialized)
        {
            var summaries = await db.GetMarketSummaryItemsAsync(ticker: ticker, pdfOnly: false);
            if (summaries.Count == 0) continue;
            var latest = summaries.Last();
            Assert.True(latest.TotalAssets > 0, $"{ticker} TotalAssets should be > 0 but was {latest.TotalAssets}");
            Assert.True(latest.TotalResources > 0, $"{ticker} TotalResources should be > 0 but was {latest.TotalResources}");
            Assert.True(latest.Liabilities > 0, $"{ticker} Liabilities should be > 0 but was {latest.Liabilities}");
            Assert.True(latest.Equity > 0, $"{ticker} Equity should be > 0 but was {latest.Equity}");
            Assert.True(latest.NetRevenue > 0, $"{ticker} NetRevenue should be > 0 but was {latest.NetRevenue}");
            Assert.NotNull(latest.ProfitAfterTax);
        }
    }

    [Fact]
    public async Task Export_Series_Workbooks_For_AGR_And_Specialized_Tickers()
    {
        string dbPath = @"E:\VnFinanceExtractor\data\extracted\vnfinance_data.db";
        if (!File.Exists(dbPath)) return;

        var db = new SqliteDatabase(dbPath);
        await db.InitializeSchemaAsync();

        var storage = StorageConfig.Default;
        string[] specialized = ["AGR", "ACB", "APG", "HCM", "HDB"];
        foreach (var ticker in specialized)
        {
            var batch = await db.GetReportBatchAsync(ticker, pdfOnly: false);
            if (batch.BalanceSheets.Count == 0 && batch.IncomeStatements.Count == 0) continue;

            string quyPath = Path.Combine(storage.ExtractedQuarterlyDirectory, $"{ticker}_BCTC_TheoQuy.xlsx");
            string namPath = Path.Combine(storage.ExtractedAnnualDirectory, $"{ticker}_BCTC_TheoNam.xlsx");
            string toanBoKyPath = storage.GetTickerAllPeriodsWorkbookPath(ticker);

            await DataExporter.ExportQuarterlySeriesWorkbookAsync(ticker, batch, quyPath);
            await DataExporter.ExportAnnualSeriesWorkbookAsync(ticker, batch, namPath);
            await DataExporter.ExportPeriodSeriesWorkbookAsync(ticker, batch, toanBoKyPath);

            Assert.True(File.Exists(quyPath));
            Assert.True(File.Exists(namPath));
        }
    }
}
