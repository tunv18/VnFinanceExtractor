using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;

namespace VnFinanceExtractor.Tests;

// Pure equation identities use dimensionless units; no invented issuer statements/prices are generated.
public class ValuationEquationTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(20)]
    public void Constant_Roe_And_Clean_Surplus_Make_Residual_Income_Equal_Stable_Pb(int years)
    {
        decimal stable = ValuationMath.StableCommonEquity(1, .12m, .10m, .03m);
        decimal residual = ValuationMath.ResidualIncome(1, .12m, .12m, .03m, .03m, .10m, years);
        Assert.InRange(Math.Abs(stable - residual), 0, .00000000000000000000001m);
    }
    [Fact]
    public void Flat_Perpetual_Fcff_Is_Invariant_To_Number_Of_Explicit_Years()
    {
        Assert.InRange(Math.Abs(10 - ValuationMath.DiscountedFcff([1], .10m, 0)), 0, .00000000000000000000001m);
        Assert.InRange(Math.Abs(10 - ValuationMath.DiscountedFcff(Enumerable.Repeat(1m, 20).ToArray(), .10m, 0)), 0, .00000000000000000000001m);
    }
    [Fact]
    public void Negative_Investment_Years_Are_Discounted_With_Their_Actual_Sign()
    {
        decimal withInvestment = ValuationMath.DiscountedFcff([-1, 2], .10m, .02m);
        decimal withoutInvestment = ValuationMath.DiscountedFcff([1, 2], .10m, .02m);
        Assert.InRange(Math.Abs((withoutInvestment - withInvestment) - 2m / 1.1m), 0, .00000000000000000000001m);
        Assert.Throws<ArgumentException>(() => ValuationMath.DiscountedFcff([1, -1], .10m, .02m));
        Assert.Throws<ArgumentOutOfRangeException>(() => ValuationMath.StableCommonEquity(1, .12m, .10m, .10m));
        Assert.Throws<ArgumentOutOfRangeException>(() => ValuationMath.ResidualIncome(1, .12m, .12m, .15m, .03m, .10m, 5));
    }
    [Fact]
    public void Missing_Prices_Do_Not_Default_To_Beta_One_Or_A_Discount_Rate()
    {
        var result = CostOfCapital.Calculate(new() { Ticker = "FPT" }, false);
        Assert.Null(result.Beta.Beta); Assert.Null(result.Ke); Assert.Null(result.Wacc); Assert.NotEmpty(result.Missing);
    }
    [Fact]
    public void New_Operating_Metrics_Show_Missing_Data_And_Respect_Sector_Identity()
    {
        var bank = new MarketSummaryItem();
        bank.BalanceEvidence.ReportingFamily = bank.IncomeEvidence.ReportingFamily = bank.CashFlowEvidence.ReportingFamily = FinancialReportingFamily.CreditInstitution;
        var metrics = SectorFinancialAnalyzer.Evaluate(bank);
        Assert.Contains(metrics, m => m.Key == "BANK_CASA" && m.Value == null);
        Assert.Contains(metrics, m => m.Key == "BANK_COR" && m.Value == null);
        Assert.DoesNotContain(metrics, m => m.Key == "CORP_ROIC");
        var fields = FinancialFieldCatalog.EditableFields(FinancialReportingFamily.Corporate).ToArray();
        Assert.Contains(fields, f => f.Field == "Corporate.Nopat");
        Assert.Contains(fields, f => f.Field == "Corporate.Purchases");
    }
}

public sealed class ActualPriceCsvFactAttribute : FactAttribute
{
    public ActualPriceCsvFactAttribute()
    { if (!File.Exists(Environment.GetEnvironmentVariable("VNFINANCE_TEST_PRICE_PAIR_CSV"))) Skip = "Provide actual aligned price CSV, at least 53 complete weeks; no generated market-price fixtures."; }
}
public class ActualMarketRiskTests
{
    private static async Task<(MarketRiskHistory History, DateOnly AsOf)> Load()
    {
        string path = Environment.GetEnvironmentVariable("VNFINANCE_TEST_PRICE_PAIR_CSV")!;
        byte[] raw = await File.ReadAllBytesAsync(path);
        string ticker = Environment.GetEnvironmentVariable("VNFINANCE_TEST_PRICE_TICKER") ?? "FPT";
        string benchmark = Environment.GetEnvironmentVariable("VNFINANCE_TEST_PRICE_BENCHMARK") ?? "VNINDEX";
        var prices = MarketPriceCsv.ReadPaired(System.Text.Encoding.UTF8.GetString(raw), ticker, benchmark);
        var history = new MarketRiskHistory { Ticker = ticker, Benchmark = benchmark, Source = path,
            SourceSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)), AdjustmentConfirmed = true, Prices = prices };
        return (history, prices.Max(p => p.Date).AddDays(8));
    }
    [ActualPriceCsvFact]
    public async Task Actual_Return_Beta_Is_Invariant_To_Price_Units_And_Does_Not_Read_Future_Data()
    {
        var (history, asOf) = await Load();
        var baseline = MarketRiskCalculator.Calculate(history, history.Ticker, asOf);
        Assert.NotNull(baseline.Beta); Assert.True(baseline.Observations >= 52);
        history.Prices = history.Prices.Select(p => p with { StockAdjustedClose = p.StockAdjustedClose * 10, BenchmarkAdjustedClose = p.BenchmarkAdjustedClose / 10 }).ToList();
        var scaled = MarketRiskCalculator.Calculate(history, history.Ticker, asOf);
        Assert.InRange(Math.Abs(baseline.Beta!.Value - scaled.Beta!.Value), 0, .000000001m);
        Assert.Null(MarketRiskCalculator.Calculate(history, history.Ticker, history.Prices.Max(p => p.Date).AddDays(-1)).Beta);
        history.AdjustmentConfirmed = false;
        Assert.Null(MarketRiskCalculator.Calculate(history, history.Ticker, asOf).Beta);
    }
}
