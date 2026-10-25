using System.Diagnostics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Tests;

public sealed class LiveCafeFSourceFactAttribute : FactAttribute
{
    public LiveCafeFSourceFactAttribute()
    { if (Environment.GetEnvironmentVariable("VNFINANCE_TEST_LIVE_SOURCES") != "1") Skip = "Live provider test is opt-in; does not use the user's data directory."; }
}

public class CafeFFinancialClientTests
{
    [LiveCafeFSourceFact]
    public async Task FetchTickerFinancialsAsync_Combines_All_Reports_For_VIC()
    {
        var client = new CafeFFinancialClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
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

public class CafeFValueIntegrityTests
{
    [Theory]
    [InlineData("0", "0")]
    [InlineData("null", null)]
    [InlineData("\"-\"", null)]
    [InlineData("\"1,23\"", null)]
    [InlineData("\"123.45\"", "123.45")]
    public void Missing_And_Ambiguous_Formatting_Are_Not_Silently_Turned_Into_Zero_Or_Different_Numbers(string raw, string? expected)
    {
        var fact = System.Text.Json.JsonSerializer.Deserialize<CafeFItemValue>("{\"value\":" + raw + "}")!;
        Assert.Equal(expected, fact.Value?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(raw, fact.RawValue.GetRawText());
    }
}
