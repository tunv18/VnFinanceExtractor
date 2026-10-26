using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;
using Xunit;

namespace VnFinanceExtractor.Tests;

public class AnthropicFinancialAnalysisTests
{
    private static MarketSummaryItem CreateTestCompany(
        string ticker,
        string industry,
        int year,
        int quarter,
        decimal revenue,
        decimal profit,
        decimal assets,
        decimal equity,
        decimal cfo,
        decimal? eps = null,
        decimal? shareCapital = null)
    {
        var item = new MarketSummaryItem
        {
            Ticker = ticker,
            CompanyName = "Cong ty " + ticker,
            Industry = industry,
            Year = year,
            Quarter = quarter,
            NetRevenue = revenue,
            ProfitAfterTax = profit,
            ProfitBeforeTax = profit * 1.25m,
            OperatingProfit = profit * 1.35m,
            TotalAssets = assets,
            Equity = equity,
            Liabilities = assets - equity,
            ShortTermAssets = assets * 0.6m,
            ShortTermLiabilities = (assets - equity) * 0.7m,
            OperatingCashFlow = cfo,
            BasicEarningsPerShare = eps,
            ShareCapital = shareCapital ?? 1_000_000_000_000m
        };

        item.BalanceEvidence.ReportingFamily = item.IncomeEvidence.ReportingFamily = item.CashFlowEvidence.ReportingFamily = FinancialReportingFamily.Corporate;
        item.BalanceEvidence.UnitMultiplier = item.IncomeEvidence.UnitMultiplier = item.CashFlowEvidence.UnitMultiplier = 1m;
        item.BalanceEvidence.Scope = item.IncomeEvidence.Scope = item.CashFlowEvidence.Scope = "Hợp nhất";
        item.BalanceEvidence.ExtractionVersion = item.IncomeEvidence.ExtractionVersion = item.CashFlowEvidence.ExtractionVersion = "cafef-v2";

        return item;
    }

    [Fact]
    public void DuPont_3Way_Identity_Should_Decompose_Roe_Accurately()
    {
        // Setup company: Revenue = 10,000B, Profit = 1,000B, Assets = 20,000B, Equity = 8,000B, CFO = 1,200B
        var target = CreateTestCompany("HPG", "Thép", 2024, 2,
            revenue: 10_000_000_000_000m,
            profit: 1_000_000_000_000m,
            assets: 20_000_000_000_000m,
            equity: 8_000_000_000_000m,
            cfo: 1_200_000_000_000m);

        var result = DuPontAnalyzer.Analyze(target);

        Assert.NotNull(result);
        Assert.Equal("HPG", result.Ticker);
        Assert.Equal(12.5m, result.CurrentPeriod.RoePercent); // 1,000 / 8,000 = 12.5%
        Assert.Equal(10.0m, result.CurrentPeriod.NetMarginPercent); // 1,000 / 10,000 = 10%
        Assert.Equal(0.5m, result.CurrentPeriod.AssetTurnover); // 10,000 / 20,000 = 0.5x
        Assert.Equal(2.5m, result.CurrentPeriod.FinancialLeverage); // 20,000 / 8,000 = 2.5x

        // Check Mathematical DuPont Identity: Margin x Turnover x Leverage = ROE
        decimal calculatedRoe = (result.CurrentPeriod.NetMarginPercent / 100m) * result.CurrentPeriod.AssetTurnover * result.CurrentPeriod.FinancialLeverage * 100m;
        Assert.InRange(Math.Abs(calculatedRoe - result.CurrentPeriod.RoePercent), 0, 0.05m);

        // Quality of Earnings: CFO / Profit = 1,200 / 1,000 = 1.20x
        Assert.Equal(1.20m, result.CurrentPeriod.CashConversionRatio);
        Assert.Contains("Xuất sắc", result.Verdict.CashQualityAssessment);
        Assert.Contains("# PHÂN TÍCH CHẤT LƯỢNG LỢI NHUẬN & MÔ HÌNH DUPONT", result.MarkdownReport);
        Assert.DoesNotContain("Kiểm định ô", result.MarkdownReport);
    }

    [Fact]
    public void ComparableCompanyAnalyzer_Should_Compute_Peer_Medians_And_Target_Valuation()
    {
        var target = CreateTestCompany("NKG", "Thép", 2024, 2, 5_000_000_000_000m, 300_000_000_000m, 12_000_000_000_000m, 5_000_000_000_000m, 400_000_000_000m, eps: 2000m);
        var peer1 = CreateTestCompany("HPG", "Thép", 2024, 2, 30_000_000_000_000m, 3_000_000_000_000m, 60_000_000_000_000m, 30_000_000_000_000m, 4_000_000_000_000m, eps: 3500m);
        var peer2 = CreateTestCompany("HSG", "Thép", 2024, 2, 8_000_000_000_000m, 400_000_000_000m, 15_000_000_000_000m, 7_000_000_000_000m, 500_000_000_000m, eps: 1800m);
        var peer3 = CreateTestCompany("TLH", "Thép", 2024, 2, 2_000_000_000_000m, 50_000_000_000m, 4_000_000_000_000m, 1_500_000_000_000m, 30_000_000_000m, eps: 800m);

        var all = new[] { target, peer1, peer2, peer3 };

        var assumptions = new ValuationAssumptions { SpotPriceVnd = 24000m };
        var result = ComparableCompanyAnalyzer.Analyze("NKG", all, assumptions);

        Assert.NotNull(result);
        Assert.Equal("NKG", result.TargetTicker);
        Assert.Equal("Thép", result.TargetIndustry);
        Assert.Equal(3, result.Peers.Count);

        // Verify benchmarks exist
        Assert.Contains(result.Benchmarks, b => b.MetricName.Contains("ROE") && b.Median.HasValue);
        Assert.Contains(result.Benchmarks, b => b.MetricName.Contains("Net Margin") && b.Median.HasValue);

        // Verify markdown report
        Assert.Contains("# PHÂN TÍCH SO SÁNH DOANH NGHIỆP CÙNG NGÀNH", result.MarkdownReport);
        Assert.Contains("NKG", result.MarkdownReport);
        Assert.Contains("HPG", result.MarkdownReport);
        Assert.Contains("HSG", result.MarkdownReport);
    }

    [Fact]
    public void ExecutiveTearsheetGenerator_Should_Produce_Institutional_Summary()
    {
        var target = CreateTestCompany("FPT", "Công nghệ thông tin", 2024, 2,
            revenue: 15_000_000_000_000m,
            profit: 2_500_000_000_000m,
            assets: 30_000_000_000_000m,
            equity: 18_000_000_000_000m,
            cfo: 3_000_000_000_000m,
            eps: 4500m);

        var tearsheet = ExecutiveTearsheetGenerator.Generate("FPT", [target]);

        Assert.NotNull(tearsheet);
        Assert.Equal("FPT", tearsheet.Ticker);
        Assert.NotNull(tearsheet.Health);
        Assert.NotNull(tearsheet.DuPont);
        Assert.NotNull(tearsheet.Valuation);

        // Check Markdown output
        Assert.Contains("# EXECUTIVE FINANCIAL TEARSHEET — FPT", tearsheet.MarkdownTearsheet);
        Assert.Contains("Altman Z-Score", tearsheet.MarkdownTearsheet);
        Assert.Contains("DuPont 3 nhân tố", tearsheet.MarkdownTearsheet);
        Assert.Contains("Ma trận định giá", tearsheet.MarkdownTearsheet);
        Assert.Contains("Diễn biến tài chính", tearsheet.MarkdownTearsheet);
    }

    [Fact]
    public void AssistantResearchService_Exposes_Institutional_Analysis_Tools()
    {
        var storage = new StorageConfig("temp_test_db");
        var db = new SqliteDatabase("temp_test_db.db");
        var tables = new PreferredStructuredStatementSource(null!, null!, storage);
        using var http = new System.Net.Http.HttpClient();
        var service = new AssistantResearchService(db, tables, http);

        var tools = service.Tools;
        Assert.Contains(tools, t => t.Name == "run_comparable_analysis");
        Assert.Contains(tools, t => t.Name == "run_dupont_analysis");
        Assert.Contains(tools, t => t.Name == "run_dcf_valuation");
        Assert.Contains(tools, t => t.Name == "generate_executive_tearsheet");
        Assert.Contains(tools, t => t.Name == "lookup_financial_data");
        Assert.Contains(tools, t => t.Name == "search_web");
    }
}
