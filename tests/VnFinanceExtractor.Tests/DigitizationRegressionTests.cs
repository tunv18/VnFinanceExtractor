using System.Text.Json;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Tests;

public class DigitizationRegressionTests
{
    [Fact]
    public void Periods_Must_Include_Income_And_Cash_Without_Balance_Sheet()
    {
        var batch = new ReportBatch();
        batch.IncomeStatements.Add(new() { Year = 2025, Quarter = 1 });
        batch.CashFlows.Add(new() { Year = 2025, Quarter = 2 });
        Assert.Equal(new[] { new ReportPeriod(2025, 1), new ReportPeriod(2025, 2) }, batch.Periods);
        Assert.Equal(2, batch.PeriodCount);
    }

    [Fact]
    public void Geometric_Line_Clustering_Must_Not_Split_One_Row_At_A_Fixed_Bucket_Boundary()
    {
        // Geometry only, no manufactured financial figures.
        var rows = TableLineLayout.Read([new("Doanh thu", 0, 99, 70, 20), new("thuần", 75, 101, 40, 20)]);
        Assert.Single(rows);
        Assert.Contains("Doanh thu thuần", rows[0]);
    }

    [Fact]
    public void Unmapped_Source_Ratios_Must_Not_Be_Imported_As_Statement_Amounts()
    {
        using var document = JsonDocument.Parse("{\"data\":[{\"yearReport\":2025,\"lengthReport\":5,\"revenue\":null,\"profit\":null}]}");
        Assert.Empty(VerifiedSourceAdapter.Read(document.RootElement, "FPT", "SSI", "https://iboard-api.ssi.com.vn"));
    }

    [Fact]
    public async Task Period_Query_Must_Keep_Income_And_Cash_From_Separate_Source_Paths()
    {
        string dir = Path.Combine(Path.GetTempPath(), "statement-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var db = new SqliteDatabase(Path.Combine(dir, "identity.sqlite"));
        try
        {
            await db.InitializeSchemaAsync();
            // Identity/provenance guard only. No sample financial values.
            await db.SaveIncomeStatementAsync(new() { Ticker = "FPT", Year = 2025, Quarter = 1 }, "income.pdf");
            await db.SaveCashFlowAsync(new() { Ticker = "FPT", Year = 2025, Quarter = 1 }, "cash.pdf");
            var row = Assert.Single(await db.GetMarketSummaryItemsAsync(ticker: "FPT"));
            Assert.Equal("income.pdf", row.IncomeStatementSource);
            Assert.Equal("cash.pdf", row.CashFlowSource);
            Assert.Null(row.NetRevenue);
            Assert.Null(row.OperatingCashFlow);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    }

    [RealOcrCaptureFact]
    public async Task Real_Page_Text_Must_Survive_Remap_Without_Recognizing_The_Pdf_Again()
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("VNFINANCE_TEST_OCR_CAPTURE")!));
        string pdf = document.RootElement.GetProperty("SourcePdf").GetString()!;
        var pages = JsonSerializer.Deserialize<List<OcrPdfPage>>(document.RootElement.GetProperty("Pages").GetRawText())!;
        var parsed = new PdfFinancialParser().ParseOcrPages(pdf, pages);
        Assert.NotEmpty(parsed.SourcePages);
        Assert.True(parsed.SourcePages.Count <= pages.Count);
        var restored = JsonSerializer.Deserialize<PdfExtractionResult>(JsonSerializer.Serialize(parsed))!;
        var replay = new PdfFinancialParser().ParseOcrPages(pdf, restored.SourcePages);
        Assert.Equal(parsed.BalanceSheet?.TotalAssets, replay.BalanceSheet?.TotalAssets);
        Assert.Equal(parsed.BalanceSheet?.StandardRows.Count, replay.BalanceSheet?.StandardRows.Count);
    }
}

public sealed class RealAaaCaptureFactAttribute : FactAttribute
{
    public RealAaaCaptureFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("VNFINANCE_TEST_AAA_OCR_CAPTURE")))
            Skip = "Cần bản OCR trang 3–10 từ PDF AAA Q1/2026 thật; trang 6–7 đã xoay về hướng đọc.";
    }
}

public class AaaTableRegressionTests
{
    [RealAaaCaptureFact]
    public async Task Rotated_Aaa_Capture_Must_Produce_All_Three_Tables_And_Keep_Four_Income_Columns()
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("VNFINANCE_TEST_AAA_OCR_CAPTURE")!));
        string path = document.RootElement.GetProperty("SourcePdf").GetString()!;
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path))).ToLowerInvariant();
        Assert.Equal(document.RootElement.GetProperty("Sha256").GetString(), hash);
        var pages = JsonSerializer.Deserialize<List<OcrPdfPage>>(document.RootElement.GetProperty("Pages").GetRawText())!;
        var parsed = new PdfFinancialParser().ParseOcrPages(path, pages);
        Assert.NotNull(parsed.BalanceSheet);
        Assert.NotNull(parsed.IncomeStatement);
        Assert.NotNull(parsed.CashFlowStatement);
        Assert.Contains(parsed.IncomeStatement.StandardRows, row => row.SourceColumns.Count == 4);
        Assert.Contains(parsed.SourcePages, page => page.PageNumber == 6);
        Assert.Contains(parsed.SourcePages, page => page.PageNumber == 7);
        Assert.All(parsed.SourcePages, page => Assert.InRange(page.PageNumber, 3, 10));
        // Preservation is independent of whether every noisy OCR label is mapped/verified.
        Assert.Contains(parsed.SourcePages.SelectMany(p => p.Lines), line => line.Contains("13.002.582.935.821"));
        Assert.True(parsed.IsOcrDerived);
    }
}
