using System.IO.Compression;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Tests;

public sealed class RealAnnualPdfPairFactAttribute : FactAttribute
{
    public RealAnnualPdfPairFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("VNFINANCE_TEST_PDF"))
            || !File.Exists(Environment.GetEnvironmentVariable("VNFINANCE_TEST_PRIOR_PDF")))
            Skip = "Cần hai PDF BCTC năm thật liền kề qua VNFINANCE_TEST_PDF và VNFINANCE_TEST_PRIOR_PDF. Không sinh số liệu thay thế.";
    }
}

public class GrowthAnalysisTests
{
    [Fact]
    public void Missing_Reports_Should_Never_Qualify_For_Growth()
    {
        var results = FinancialGrowthAnalyzer.Screen([], ["FPT", "VNM"], 2025, new(), new DateTime(2026, 10, 24));
        Assert.Equal(2, results.Count);
        Assert.All(results, row =>
        {
            Assert.False(row.Passed);
            Assert.Equal("Thiếu dữ liệu", row.Status);
            Assert.Null(row.RevenueGrowth);
            Assert.Null(row.ProfitGrowth);
            Assert.NotEmpty(row.Missing);
            Assert.DoesNotContain(row.Observations, f => f.Group == "Tăng trưởng");
        });
    }

    [Fact]
    public void Default_Criteria_Should_Not_Impose_An_Arbitrary_Percentage_Or_Quality_Claim()
    {
        var criteria = new GrowthCriteria();
        Assert.Equal(0m, criteria.MinRevenueGrowth);
        Assert.Equal(0m, criteria.MinProfitGrowth);
        Assert.False(criteria.RequirePositiveCfo);
        Assert.Null(criteria.MinRoe);
        var result = FinancialGrowthAnalyzer.Analyze("FPT", 2025, null, null, criteria, new DateTime(2026, 10, 24));
        Assert.Equal("Chưa đủ cơ sở so sánh", result.GrowthBasis);
        Assert.Equal("Chưa đủ cơ sở CFO/LNST", result.CashAssessment);
        Assert.Contains(result.Observations, x => x.Group == "Giới hạn kết luận");
    }

    [Fact]
    public void Empty_Watchlist_Should_Not_Expand_Into_An_Unknown_Universe()
        => Assert.Empty(FinancialGrowthAnalyzer.Screen([], [], 2025, new(), new DateTime(2026, 10, 24)));

    [Fact]
    public void Quarter_Metadata_Should_Not_Be_Used_As_An_Annual_Report()
    {
        // Metadata only; no fabricated financial values.
        var quarter = new MarketSummaryItem { Ticker = "FPT", Year = 2025, Quarter = 3 };
        var result = Assert.Single(FinancialGrowthAnalyzer.Screen([quarter], ["FPT"], 2025,
            new GrowthCriteria(0, 0, false), new DateTime(2026, 10, 24)));
        Assert.Null(result.Current);
        Assert.False(result.Passed);
        Assert.Null(result.RevenueGrowth);
    }

    [Fact]
    public void Invalid_Filter_Threshold_Should_Not_Silently_Fall_Back_To_A_Passing_Rule()
        => Assert.Throws<ArgumentOutOfRangeException>(() => new GrowthCriteria(-.01m).Validate());

    [Fact]
    public async Task Export_Without_Financial_Data_Should_Only_Have_Headers_And_Criteria()
    {
        string path = Path.Combine(Path.GetTempPath(), "growth-empty-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            await DataExporter.ExportGrowthAnalysisWorkbookAsync([], path, new(), 2025);
            Assert.Equal(new[] { "Loc tang truong", "Phan tich BCTC", "Tieu chi va nguon" }, MiniExcelLibs.MiniExcel.GetSheetNames(path));
            using var zip = ZipFile.OpenRead(path);
            Assert.NotNull(zip.GetEntry("xl/worksheets/sheet3.xml"));
        }
        finally { File.Delete(path); }
    }

    [RealAnnualPdfPairFact]
    public async Task Growth_Should_Be_Checked_Against_Two_Actual_Annual_Pdfs()
    {
        string currentPath = Environment.GetEnvironmentVariable("VNFINANCE_TEST_PDF")!;
        string priorPath = Environment.GetEnvironmentVariable("VNFINANCE_TEST_PRIOR_PDF")!;
        var parser = new PdfFinancialParser();
        var currentParsed = parser.Parse(currentPath);
        var priorParsed = parser.Parse(priorPath);
        Assert.Equal(0, currentParsed.DetectedQuarter);
        Assert.Equal(0, priorParsed.DetectedQuarter);
        Assert.Equal(currentParsed.DetectedTicker, priorParsed.DetectedTicker);
        Assert.Equal(currentParsed.DetectedYear - 1, priorParsed.DetectedYear);
        string dir = Path.Combine(Path.GetTempPath(), "growth-real-" + Guid.NewGuid().ToString("N"));
        var config = new StorageConfig(dir); config.EnsureDirectoriesCreated();
        var db = new SqliteDatabase(config.DatabasePath);
        try
        {
            await db.InitializeSchemaAsync();
            var converter = new PdfDigitalizer(parser, db, config);
            Assert.True((await converter.DigitalizeFileAsync(currentPath)).IsDigitalized);
            Assert.True((await converter.DigitalizeFileAsync(priorPath)).IsDigitalized);
            var reports = await db.GetMarketSummaryItemsAsync(ticker: currentParsed.DetectedTicker);
            var result = Assert.Single(FinancialGrowthAnalyzer.Screen(reports, [currentParsed.DetectedTicker], currentParsed.DetectedYear,
                new GrowthCriteria(0, 0, false), new DateTime(currentParsed.DetectedYear + 1, 12, 31)));
            Assert.NotNull(result.Current);
            Assert.NotNull(result.Prior);
            Assert.NotNull(result.RevenueGrowth);
            decimal actual = result.Current.NetRevenue!.Value * result.Current.IncomeEvidence.UnitMultiplier!.Value;
            decimal previous = result.Prior.NetRevenue!.Value * result.Prior.IncomeEvidence.UnitMultiplier!.Value;
            Assert.True(previous > 0);
            Assert.Equal(actual / previous - 1, result.RevenueGrowth);
            if (result.Prior.ProfitAfterTax > 0)
            {
                decimal profit = result.Current.ProfitAfterTax!.Value * result.Current.IncomeEvidence.UnitMultiplier.Value;
                decimal priorProfit = result.Prior.ProfitAfterTax.Value * result.Prior.IncomeEvidence.UnitMultiplier.Value;
                Assert.Equal(profit / priorProfit - 1, result.ProfitGrowth);
            }
            else Assert.Null(result.ProfitGrowth);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }
}
