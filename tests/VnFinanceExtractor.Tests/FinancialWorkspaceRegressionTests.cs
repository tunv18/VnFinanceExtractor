using System.Text.Json;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Parsers;

namespace VnFinanceExtractor.Tests;

public sealed class RealProviderCaptureFactAttribute : FactAttribute
{
    public RealProviderCaptureFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("VNFINANCE_TEST_VND_STATEMENTS"))
            || !File.Exists(Environment.GetEnvironmentVariable("VNFINANCE_TEST_VND_MODELS")))
            Skip = "Cần hai phản hồi VNDIRECT thật: financial_statements AAA Q1/2026 và financial_models. Không tạo dữ liệu tài chính mẫu.";
    }
}
public sealed class RealCafefCaptureFactAttribute : FactAttribute
{
    public RealCafefCaptureFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("VNFINANCE_TEST_CAFEF_CAPTURE")))
            Skip = "Cần phản hồi CafeF CBTT thật qua VNFINANCE_TEST_CAFEF_CAPTURE.";
    }
}

public class FinancialWorkspaceRegressionTests
{
    [Theory]
    [InlineData("TỔNG CỘNG TÀI SẢN (280 = 100 + 200)", "TotalAssets")]
    [InlineData("Doanh thu thuần về bán hàng và cung cấp dịch vụ", "NetRevenue")]
    [InlineData("Lợi nhuận sau thuế thu nhập doanh nghiệp", "ProfitAfterTax")]
    [InlineData("Tài sản dài hạn khác", "OtherLongTermAssets")]
    public void Semantic_Mapping_Must_Preserve_Meaning_Across_Changed_Form_Codes(string label, string field)
    {
        string statement = field is "NetRevenue" or "ProfitAfterTax" ? "IS" : "BS";
        Assert.Equal(field, FinancialStatementMapping.Find(statement, label, FinancialReportingFamily.Corporate)?.Field);
    }

    [Theory]
    [InlineData("Lợi nhuận sau thuế của công ty mẹ")]
    [InlineData("Lợi nhuận sau thuế của cổ đông không kiểm soát")]
    [InlineData("Lợi nhuận sau thuế chưa phân phối")]
    public void Profit_Attributable_To_Parents_Or_Retained_Earnings_Must_Not_Be_Total_Pat(string label)
        => Assert.NotEqual("ProfitAfterTax", FinancialStatementMapping.Find("IS", label, FinancialReportingFamily.Corporate)?.Field);

    [Fact]
    public void Industrial_Margins_Must_Not_Be_Applied_To_Bank_Forms()
        => Assert.Null(FinancialStatementMapping.Find("IS", "Doanh thu thuần", FinancialReportingFamily.CreditInstitution));

    [Fact]
    public void Missing_Data_Must_Not_Produce_A_Valuation_Or_A_Healthy_Rating()
    {
        var m = new MarketSummaryItem();
        Assert.Null(EnterpriseValuation.Calculate(m, null).PriceVnd);
        Assert.Equal("Chưa đủ dữ liệu xác minh", FinancialHealthAnalyzer.Assess(m).Status);
        Assert.Contains("Chưa có BCTC", FinancialResearchBrief.Build([], "Tổng quan", "Phân tích").LocalReport);
    }

    [RealProviderCaptureFact]
    public async Task Real_Vndirect_Tables_Must_Keep_All_Primary_Rows_And_Separate_Parent_Pat()
    {
        using var statements = JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("VNFINANCE_TEST_VND_STATEMENTS")!));
        using var models = JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("VNFINANCE_TEST_VND_MODELS")!));
        var raw = statements.RootElement.GetProperty("data").EnumerateArray().ToArray();
        var report = Assert.Single(VndirectStatementSource.Parse("AAA", [new(2026, 1)], raw,
            models.RootElement.GetProperty("data").EnumerateArray(), "VNDIRECT capture"));
        Assert.NotNull(report.BalanceSheet); Assert.NotNull(report.IncomeStatement); Assert.NotNull(report.CashFlowStatement);
        Assert.Equal(13_002_582_935_821m, report.BalanceSheet.TotalAssets);
        Assert.Equal(2_224_065_397_921m, report.IncomeStatement.NetRevenue);
        Assert.Equal(162_598_707_868m, report.IncomeStatement.ProfitAfterTax);
        Assert.NotEqual(153_668_061_513m, report.IncomeStatement.ProfitAfterTax); // Separate disclosed parent-attributable result, not total PAT.
        Assert.Equal(raw.Count(r => r.GetProperty("reportType").GetString() == "QUARTER" && r.GetProperty("modelType").GetDecimal() is 1 or 2 or 3),
            report.BalanceSheet.StandardRows.Count + report.IncomeStatement.StandardRows.Count + report.CashFlowStatement.StandardRows.Count);
        Assert.Null(report.IncomeStatement.Evidence.UnitMultiplier);
        Assert.Contains("ProfitAfterTax", report.IncomeStatement.Evidence.UnverifiedFields);
        var snapshot = FinancialStatementSnapshot.Create("AAA", 2026, 1, report.BalanceSheet, report.IncomeStatement, report.CashFlowStatement);
        Assert.Null(snapshot.NetRevenue); Assert.Null(snapshot.ProfitAfterTax);
        Assert.All(FinancialRatioCalculator.ComputeSummary(snapshot).Values, amount => Assert.Null(amount));
    }

    [RealCafefCaptureFact]
    public async Task Real_Cafef_Metadata_Must_Accept_String_Integers_Without_Using_Disclosure_Profit_Zeroes()
    {
        string actual = await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("VNFINANCE_TEST_CAFEF_CAPTURE")!);
        var original = PublicReportPdfSource.ParseCafefPage(actual, "AAA");
        var root = System.Text.Json.Nodes.JsonNode.Parse(actual)!;
        foreach (var row in root["Data"]!["BctcList"]!.AsArray())
        {
            if (row?["Year"] != null) row["Year"] = row["Year"]!.ToString();
            if (row?["Quarter"] != null) row["Quarter"] = row["Quarter"]!.ToString();
        }
        root["Data"]!["Count"] = root["Data"]!["Count"]!.ToString();
        var decoded = PublicReportPdfSource.ParseCafefPage(root.ToJsonString(), "AAA");
        Assert.Equal(original.EntryCount, decoded.EntryCount);
        Assert.Equal(original.TotalCount, decoded.TotalCount);
        Assert.Equal(original.Reports.Select(r => (r.Period, r.Url)), decoded.Reports.Select(r => (r.Period, r.Url)));
    }

    [RealAaaCaptureFact]
    public async Task Every_Nonempty_Real_Primary_Page_Line_Must_Remain_In_The_Three_Tables()
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("VNFINANCE_TEST_AAA_OCR_CAPTURE")!));
        var pages = JsonSerializer.Deserialize<List<OcrPdfPage>>(document.RootElement.GetProperty("Pages").GetRawText())!;
        var parsed = new PdfFinancialParser().ParseOcrPages(document.RootElement.GetProperty("SourcePdf").GetString()!, pages);
        var rows = (parsed.BalanceSheet?.StandardRows ?? []).Concat(parsed.IncomeStatement?.StandardRows ?? []).Concat(parsed.CashFlowStatement?.StandardRows ?? []).ToArray();
        foreach (var page in PdfFinancialParser.PrimaryTablePages(pages))
            for (int line = 0; line < page.Lines.Count; line++)
                if (!string.IsNullOrWhiteSpace(page.Lines[line]))
                    Assert.Contains(rows, row => row.SourcePage == page.PageNumber && row.SourceLineNumber == line + 1 && row.SourceText == page.Lines[line]);
        Assert.Contains(rows, r => r.IsSourceOnly);
    }
}

public class SourceFormCodeIntegrityTests
{
    [Theory]
    [InlineData("270")]
    [InlineData("280")]
    public void Summary_Without_Raw_Rows_Preserves_Actual_Source_Code(string sourceCode)
    {
        var model = new BalanceSheet();
        model.Evidence.FieldCodes["TotalAssets"] = sourceCode;
        var rows = StandardBctcMapper.MapBalanceSheetRows(model);
        Assert.Equal(sourceCode, Assert.Single(rows.Where(r => r.ItemName == "Tổng cộng tài sản")).ItemCode);
        Assert.All(rows.Where(r => r.ItemName != "Tổng cộng tài sản"), r => Assert.StartsWith("FIELD:", r.ItemCode));
        Assert.All(rows, r => Assert.Null(r.CurrentPeriod));
    }
}

public class FinancialPositionHeaderTests
{
    [Theory]
    [InlineData("BÁO CÁO TÌNH HÌNH TÀI CHÍNH HỢP NHẤT", "Hợp nhất")]
    [InlineData("BÁO CÁO TÌNH HÌNH TÀI CHÍNH RIÊNG LẺ", "Riêng lẻ")]
    public void Financial_Position_Title_Declares_Scope_Without_A_Fixed_Form_Code(string title, string scope)
    {
        var parsed = new PdfFinancialParser().ParseOcrPages("AAA_BCTC_Q1_2026.pdf", [new OcrPdfPage(1, [title, "Đơn vị tính: Đồng"]) ]);
        Assert.NotNull(parsed.BalanceSheet);
        Assert.Equal(scope, parsed.BalanceSheet.Evidence.Scope);
        Assert.Empty(parsed.BalanceSheet.Evidence.Fields);
    }
}
