using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;

namespace VnFinanceExtractor.Tests;

public class ReportingFamilyAndAnomalyTests
{
    [Theory]
    [InlineData("NGÂN HÀNG TMCP Á CHÂU", FinancialReportingFamily.CreditInstitution)]
    [InlineData("CÔNG TY TÀI CHÍNH", FinancialReportingFamily.CreditInstitution)]
    [InlineData("CÔNG TY CỔ PHẦN CHỨNG KHOÁN", FinancialReportingFamily.Securities)]
    [InlineData("CÔNG TY TNHH BẢO HIỂM", FinancialReportingFamily.Insurance)]
    [InlineData("Mẫu số B 01A - DN/HN", FinancialReportingFamily.Corporate)]
    [InlineData("Chứng khoán kinh doanh", FinancialReportingFamily.Unknown)]
    [InlineData("Tiền gửi tại ngân hàng", FinancialReportingFamily.Unknown)]
    public void Classifier_Uses_Issuer_And_Form_Identity_Not_A_Single_Investment_Row(string header, FinancialReportingFamily expected)
        => Assert.Equal(expected, FinancialReportingClassifier.Detect(header));

    [Fact]
    public void Empty_Financial_Data_Is_Not_A_Clean_Bill_Of_Health()
    {
        var review = FinancialAnomalyAnalyzer.Analyze(new());
        Assert.Equal(0, review.ChecksPerformed);
        Assert.True(review.ChecksSkipped > 0);
        Assert.Equal(0, review.Alerts);
        Assert.Contains("chưa đủ cơ sở", review.Summary);
    }

    [Fact]
    public void Bank_Form_Is_Not_Scored_Against_Corporate_Inventory_And_Cost_Of_Goods_Fields()
    {
        var balance = new BalanceSheet();
        balance.Evidence.ReportingFamily = FinancialReportingFamily.CreditInstitution;
        var quality = ExtractionCompleteness.Assess(balance, null, null);
        Assert.False(quality.IsComplete);
        Assert.Equal(0, quality.SupportedFields);
        Assert.DoesNotContain(quality.Missing, x => x.Contains("Inventories"));
    }

    [Fact]
    public void Evidence_Alone_Marks_Financial_Sector_Without_A_Company_Name()
    {
        var item = new MarketSummaryItem();
        item.IncomeEvidence.ReportingFamily = FinancialReportingFamily.Securities;
        Assert.True(FinancialRatioCalculator.UsesSpecialFinancialStatements(item));
        Assert.Contains(FinancialAnomalyAnalyzer.Analyze(item).Findings, f => f.Code == "SECTOR_MODEL");
    }

    [RealOcrCaptureFact]
    public async Task Actual_Unverified_Ocr_Must_Not_Generate_Financial_Anomaly_Conclusions()
    {
        using var capture = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("VNFINANCE_TEST_OCR_CAPTURE")!));
        var pages = System.Text.Json.JsonSerializer.Deserialize<List<VnFinanceExtractor.Infrastructure.Parsers.OcrPdfPage>>(capture.RootElement.GetProperty("Pages").GetRawText())!;
        var parsed = new VnFinanceExtractor.Infrastructure.Parsers.PdfFinancialParser().ParseOcrPages(capture.RootElement.GetProperty("SourcePdf").GetString()!, pages);
        var item = FinancialStatementSnapshot.Create(parsed.DetectedTicker, parsed.DetectedYear, parsed.DetectedQuarter,
            parsed.BalanceSheet, parsed.IncomeStatement, parsed.CashFlowStatement, parsed.FilePath);
        // Simulate a caller supplying raw recognized amounts; the analysis boundary must still honor review flags.
        item.TotalAssets = parsed.BalanceSheet?.TotalAssets;
        item.Equity = parsed.BalanceSheet?.Equity;
        var review = FinancialAnomalyAnalyzer.Analyze(item);
        Assert.Equal(0, review.ChecksPerformed);
        Assert.Contains(review.Findings, f => f.Code == "UNVERIFIED_INPUTS");
        Assert.DoesNotContain(review.Findings, f => f.Severity == "Sai lệch cần đối chiếu");
        Assert.All(FinancialRatioCalculator.ComputeSummary(item).Values, value => Assert.Null(value));
    }
}

public class SectorAssessmentTests
{
    [Theory]
    [InlineData(FinancialReportingFamily.CreditInstitution, "BANK_NPL", "BANK_CAR")]
    [InlineData(FinancialReportingFamily.Securities, "SEC_MARGIN", "SEC_CAPITAL")]
    [InlineData(FinancialReportingFamily.Insurance, "INS_LOSS", "INS_SOLVENCY")]
    public void Sector_Rules_Show_Missing_Inputs_Without_Inventing_Results(FinancialReportingFamily family, string first, string second)
    {
        var report = new MarketSummaryItem();
        report.BalanceEvidence.ReportingFamily = report.IncomeEvidence.ReportingFamily = report.CashFlowEvidence.ReportingFamily = family;
        var metrics = SectorFinancialAnalyzer.Evaluate(report);
        Assert.Contains(metrics, m => m.Key == first);
        Assert.Contains(metrics, m => m.Key == second);
        Assert.All(metrics, m => { Assert.Null(m.Value); Assert.NotEmpty(m.Missing); Assert.DoesNotContain("Đạt", m.Status); });
        Assert.DoesNotContain(metrics, m => m.Key == "GrossMargin");
    }

    [Fact]
    public void Sector_Entry_Forms_Do_Not_Ask_Banks_For_Corporate_Inventory_And_Gross_Margin_Inputs()
    {
        var fields = FinancialFieldCatalog.EditableFields(FinancialReportingFamily.CreditInstitution).ToArray();
        Assert.Contains(fields, f => f.Field == "Bank.LoansGross");
        Assert.Contains(fields, f => f.Field == "Bank.EligibleCapital");
        Assert.DoesNotContain(fields, f => f.Field == "Inventories");
        Assert.DoesNotContain(fields, f => f.Field == "CostOfGoodsSold");
        Assert.Contains(FinancialFieldCatalog.EditableFields(FinancialReportingFamily.Corporate), f => f.Field == "Inventories");
    }

    [Fact]
    public void All_Sector_Input_Fields_Have_A_Unique_Form_And_Explicit_Source_Label()
    {
        Assert.Equal(SectorFinancialCatalog.Fields.Count, SectorFinancialCatalog.Fields.Select(f => f.Key).Distinct().Count());
        Assert.All(SectorFinancialCatalog.Fields, f =>
        {
            Assert.True(FinancialReportingClassifier.IsSpecialized(f.Family) || f.Family == FinancialReportingFamily.Corporate);
            Assert.Contains(f.Statement, new[] { "BS", "IS" });
            Assert.NotEmpty(f.SourceLabels);
            Assert.Equal(f.Statement, FinancialFieldCatalog.Find(f.Key)!.Statement);
        });
    }
}
