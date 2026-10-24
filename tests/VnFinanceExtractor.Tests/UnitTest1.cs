using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Parsers;
using Xunit;

namespace VnFinanceExtractor.Tests;

public class FinancialAccountingTests
{
    [Fact]
    public void Balanced_BalanceSheet_Should_Pass_Audit()
    {
        var bs = SeedDataHelper.GetSampleBalanceSheet("FPT", 2023, 0);
        var audit = AccountingValidator.Audit(bs);

        Assert.True(audit.IsPassed);
        Assert.Equal(IntegrityStatus.Balanced, audit.Status);
        Assert.Equal(0m, audit.BalanceDiscrepancy);
    }

    [Fact]
    public void Imbalanced_BalanceSheet_Should_Fail_Audit_With_Critical_Status()
    {
        var bs = SeedDataHelper.GetSampleBalanceSheet("FPT", 2023, 0);
        bs.TotalAssets += 50_000_000_000m; // Tạo sai lệch 50 tỷ VNĐ

        var audit = AccountingValidator.Audit(bs);

        Assert.False(audit.IsPassed);
        Assert.Equal(IntegrityStatus.CriticalDiscrepancy, audit.Status);
        Assert.Equal(50_000_000_000m, audit.BalanceDiscrepancy);
        Assert.Contains(audit.Findings, f => f.Contains("LỖI CÂN ĐỐI"));
    }

    [Fact]
    public void Financial_Ratios_Should_Compute_Accurately()
    {
        var bs = SeedDataHelper.GetSampleBalanceSheet("FPT", 2023, 0);
        var inc = SeedDataHelper.GetSampleIncomeStatement("FPT", 2023, 0);

        var ratios = FinancialRatioCalculator.Compute(bs, inc);

        Assert.True(ratios.GrossMargin > 0);
        Assert.True(ratios.NetMargin > 0);
        Assert.True(ratios.ROE > 0);
        Assert.True(ratios.CurrentRatio > 0);
        Assert.True(ratios.AltmanZScore > 0);
    }

    [Fact]
    public async Task Pdf_Parser_Should_Extract_Circular_200_Statements()
    {
        string samplePdf = "test_fpt_sample.pdf";
        await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(samplePdf);

        var parser = new PdfFinancialParser();
        var result = parser.Parse(samplePdf);

        Assert.NotNull(result);
        Assert.False(result.IsScannedPdf);
        Assert.NotNull(result.BalanceSheet);
        Assert.Equal(42_920_000_000_000m, result.BalanceSheet.ShortTermAssets);
        Assert.Equal(24_380_000_000_000m, result.BalanceSheet.CashAndEquivalents);
        Assert.Equal(62_900_000_000_000m, result.BalanceSheet.TotalAssets);
        Assert.Equal(62_900_000_000_000m, result.BalanceSheet.TotalResources);

        Assert.NotNull(result.AuditReport);
        Assert.True(result.AuditReport.IsPassed);

        if (File.Exists(samplePdf)) File.Delete(samplePdf);
    }
}
