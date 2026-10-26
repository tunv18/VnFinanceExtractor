using System.Text.Json;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;

namespace VnFinanceExtractor.Tests;

public class VnStockWorkbookLinkTests
{
    [Fact]
    public void Empty_Contract_Has_Stable_Headers_And_No_Manufactured_Company_Rows()
    {
        var table = VnStockWorkbookLink.Build([]);
        Assert.Equal(new[] { "SchemaVersion", "Symbol", "Year", "Quarter", "PayloadJson" }, table.Columns.Cast<System.Data.DataColumn>().Select(c => c.ColumnName));
        Assert.Empty(table.Rows.Cast<System.Data.DataRow>());
        Assert.Equal("vnfinance-vnstock-excel-v1", VnStockWorkbookLink.Schema);
    }

    [RealCafeFTablesFact]
    public void Real_Cafef_Tables_Without_Declared_Units_Must_Not_Become_Verified_Native_Financials()
    {
        string directory = Environment.GetEnvironmentVariable("VNFINANCE_TEST_CAFEF_TABLES_DIR")!;
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")));
        string ticker = manifest.RootElement.GetProperty("Ticker").GetString()!;
        List<object> Read(string statement)
        {
            var entry = manifest.RootElement.GetProperty("Pages").EnumerateArray().Single(p => p.GetProperty("Statement").GetString() == statement
                && p.GetProperty("TimeType").GetString() == "QUY" && p.GetProperty("Page").GetInt32() == 1);
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, entry.GetProperty("File").GetString()!)));
            return CafeFFinancialClient.ParseTable(ticker, statement, "QUY", json.RootElement.GetProperty("value"), entry.GetProperty("Url").GetString()!);
        }
        var bs = Read("BS").Cast<BalanceSheet>().First();
        var income = Read("IS").Cast<IncomeStatement>().Single(x => x.Year == bs.Year && x.Quarter == bs.Quarter);
        var cash = Read("CF").Cast<CashFlowStatement>().Single(x => x.Year == bs.Year && x.Quarter == bs.Quarter);
        Assert.Null(bs.Evidence.UnitMultiplier); Assert.True(bs.StandardRows.Any(r => r.CurrentPeriod > 0));
        var snapshot = FinancialStatementSnapshot.Create(ticker, bs.Year, bs.Quarter, bs, income, cash);
        using var payload = JsonDocument.Parse(VnStockWorkbookLink.BuildPayload(snapshot, new[] { snapshot }));
        Assert.Equal(ticker, payload.RootElement.GetProperty("Symbol").GetString());
        Assert.Equal("Q" + bs.Quarter, payload.RootElement.GetProperty("Quarter").GetString());
        foreach (string field in new[] { "RevenueBillion", "NetProfitBillion", "TotalAssetsBillion", "OperatingCashFlowBillion", "Eps", "Roe", "Roa", "Pe", "Pb", "SharesOutstanding", "Beta", "FScore" })
            Assert.Equal(JsonValueKind.Null, payload.RootElement.GetProperty(field).ValueKind);
        Assert.All(payload.RootElement.GetProperty("StatementHistory").EnumerateArray(), period =>
            Assert.All(period.GetProperty("Lines").EnumerateArray(), line => Assert.Equal(JsonValueKind.Null, line.GetProperty("Value").ValueKind)));
    }
}
