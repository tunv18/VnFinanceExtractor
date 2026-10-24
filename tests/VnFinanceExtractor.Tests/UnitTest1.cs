using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;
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
        await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(samplePdf, "FPT", 2023);

        var parser = new PdfFinancialParser();
        var result = parser.Parse(samplePdf);

        var expectedBs = SeedDataHelper.GetSampleBalanceSheet("FPT", 2023, 0);

        Assert.NotNull(result);
        Assert.False(result.IsScannedPdf);
        Assert.NotNull(result.BalanceSheet);
        Assert.Equal(expectedBs.ShortTermAssets, result.BalanceSheet.ShortTermAssets);
        Assert.Equal(expectedBs.CashAndEquivalents, result.BalanceSheet.CashAndEquivalents);
        Assert.Equal(expectedBs.TotalAssets, result.BalanceSheet.TotalAssets);
        Assert.Equal(expectedBs.TotalResources, result.BalanceSheet.TotalResources);

        Assert.NotNull(result.AuditReport);
        Assert.True(result.AuditReport.IsPassed);

        if (File.Exists(samplePdf)) File.Delete(samplePdf);
    }

    [Fact]
    public async Task Pdf_Parser_Should_Extract_Auditor_Opinion()
    {
        string samplePdf = "test_fpt_auditor_opinion.pdf";
        await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(samplePdf, "FPT", 2023);

        var parser = new PdfFinancialParser();
        var result = parser.Parse(samplePdf);

        Assert.NotNull(result);
        Assert.NotNull(result.AuditorOpinion);
        Assert.Contains("PwC", result.AuditorOpinion.AuditFirm);
        Assert.Equal(AuditorOpinionType.Unmodified, result.AuditorOpinion.OpinionType);
        Assert.Contains("Chấp nhận toàn phần", result.AuditorOpinion.OpinionTitle);
        Assert.Contains("trung thuc va hop ly", result.AuditorOpinion.OpinionExcerpt, StringComparison.OrdinalIgnoreCase);

        if (File.Exists(samplePdf)) File.Delete(samplePdf);
    }

    [Fact]
    public void StorageConfig_Should_Resolve_And_Create_Standard_Directories()
    {
        string tempBase = Path.Combine(Path.GetTempPath(), "vnfinance_test_" + Guid.NewGuid().ToString("N"));
        var config = new StorageConfig(tempBase);
        config.EnsureDirectoriesCreated();

        Assert.True(Directory.Exists(config.BaseDirectory));
        Assert.True(Directory.Exists(config.DownloadsDirectory));
        Assert.True(Directory.Exists(config.ExtractedDirectory));
        Assert.True(Directory.Exists(config.ExportsDirectory));
        Assert.Contains("vnfinance_data.db", config.DatabasePath);

        // Dọn dẹp
        if (Directory.Exists(tempBase)) Directory.Delete(tempBase, recursive: true);
    }

    [Fact]
    public async Task MultiThreaded_BatchProcessor_Should_Process_Files_Concurrently()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "batch_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        string f1 = Path.Combine(tempDir, "FPT_2023.pdf");
        string f2 = Path.Combine(tempDir, "VNM_2023.pdf");
        string f3 = Path.Combine(tempDir, "HPG_2023.pdf");

        await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(f1, "FPT", 2023);
        await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(f2, "VNM", 2023);
        await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(f3, "HPG", 2023);

        string testDbPath = Path.Combine(tempDir, "test_batch.db");
        var db = new SqliteDatabase(testDbPath);
        await db.InitializeSchemaAsync();

        var batchProcessor = new BatchPdfProcessor(new PdfFinancialParser(), db);
        var summary = await batchProcessor.ProcessFolderAsync(tempDir, maxDegreeOfParallelism: 4);

        Assert.Equal(3, summary.TotalFilesFound);
        Assert.Equal(3, summary.NewlyProcessedCount);
        Assert.Equal(0, summary.FailedFiles);
        Assert.Equal(3, summary.BalancedCount);
        Assert.True(summary.DegreeOfParallelism >= 2);

        // Chạy lại lần 2 kiểm tra Deduplication Checkpoint bỏ qua file cũ
        var secondRun = await batchProcessor.ProcessFolderAsync(tempDir, maxDegreeOfParallelism: 4);
        Assert.Equal(3, secondRun.TotalFilesFound);
        Assert.Equal(3, secondRun.SkippedAlreadyProcessedCount);
        Assert.Equal(0, secondRun.NewlyProcessedCount);

        // Dọn dẹp
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        if (Directory.Exists(tempDir))
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Export_Ticker_Workbook_Should_Generate_MultiSheet_Vertical_Bilingual_Excel()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "export_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string excelPath = Path.Combine(tempDir, "FPT_BCTC_2023.xlsx");

        var bs = SeedDataHelper.GetSampleBalanceSheet("FPT", 2023, 0);
        var inc = SeedDataHelper.GetSampleIncomeStatement("FPT", 2023, 0);
        var cf = SeedDataHelper.GetSampleCashFlow("FPT", 2023, 0);
        var opinion = new AuditorOpinion
        {
            Ticker = "FPT",
            Year = 2023,
            Quarter = 0,
            AuditFirm = "PwC Việt Nam",
            OpinionType = AuditorOpinionType.Unmodified,
            OpinionTitle = "Chấp nhận toàn phần",
            OpinionExcerpt = "Báo cáo tài chính phản ánh trung thực và hợp lý...",
            AuditDate = "28/03/2024"
        };
        var audit = AccountingValidator.Audit(bs, inc, cf);

        await DataExporter.ExportTickerWorkbookAsync("FPT", 2023, bs, inc, cf, null, opinion, audit, excelPath);

        Assert.True(File.Exists(excelPath));
        var sheetNames = MiniExcelLibs.MiniExcel.GetSheetNames(excelPath);
        Assert.Equal(4, sheetNames.Count);
        Assert.Contains("Cân Đối Kế Toán", sheetNames);
        Assert.Contains("Kết Quả Kinh Doanh", sheetNames);
        Assert.Contains("Lưu Chuyển Tiền Tệ", sheetNames);
        Assert.Contains("Ý Kiến Kiểm Toán", sheetNames);

        // Đọc dữ liệu sheet Cân Đối Kế Toán
        var rows = MiniExcelLibs.MiniExcel.Query(excelPath, sheetName: "Cân Đối Kế Toán").ToList();
        Assert.NotEmpty(rows);

        // Dọn dẹp
        if (Directory.Exists(tempDir))
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Export_Market_Summary_Should_Generate_One_Line_Per_Ticker_Excel()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "market_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string excelPath = Path.Combine(tempDir, "BCTC_TongHop_ToanThiTruong.xlsx");

        var items = new List<MarketSummaryItem>
        {
            new() { Ticker = "FPT", CompanyName = "FPT Corporation", Year = 2023, TotalAssets = 60000, Liabilities = 25000, Equity = 35000, NetRevenue = 52000, ProfitAfterTax = 7700, BalanceStatus = "CÂN ĐỐI" },
            new() { Ticker = "VNM", CompanyName = "Vinamilk", Year = 2023, TotalAssets = 52000, Liabilities = 17000, Equity = 35000, NetRevenue = 60000, ProfitAfterTax = 9000, BalanceStatus = "CÂN ĐỐI" },
            new() { Ticker = "HPG", CompanyName = "Hoa Phat Group", Year = 2023, TotalAssets = 187000, Liabilities = 85000, Equity = 102000, NetRevenue = 120000, ProfitAfterTax = 6800, BalanceStatus = "CÂN ĐỐI" }
        };

        await DataExporter.ExportMarketSummaryWorkbookAsync(items, excelPath);

        Assert.True(File.Exists(excelPath));
        var sheetNames = MiniExcelLibs.MiniExcel.GetSheetNames(excelPath);
        Assert.Contains("Tổng Hợp Thị Trường BCTC", sheetNames);

        var rows = MiniExcelLibs.MiniExcel.Query(excelPath, sheetName: "Tổng Hợp Thị Trường BCTC").ToList();
        // Gồm 1 hàng tiêu đề + 3 dòng dữ liệu (mỗi mã 1 dòng)
        Assert.True(rows.Count >= 3);

        // Dọn dẹp
        if (Directory.Exists(tempDir))
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Comprehensive_Financial_Analysis_Should_Compute_And_Export_Reference_Workbook()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ref_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string excelPath = Path.Combine(tempDir, "VIC_PhanTich_BCTC_ChuyenSau.xlsx");

        var bs = SeedDataHelper.GetSampleBalanceSheet("VIC", 2020, 2);
        var inc = SeedDataHelper.GetSampleIncomeStatement("VIC", 2020, 2);
        var cf = SeedDataHelper.GetSampleCashFlow("VIC", 2020, 2);

        var a = FinancialRatioCalculator.ComputeComprehensive(
            bs, inc, cf,
            marketPrice: 92700m,
            sharesOutstanding: 3382430590m,
            dividendPerShare: 1500m,
            employees: 65325
        );

        // Kiểm tra tính toán các chỉ số theo chuẩn mẫu VIC
        Assert.True(a.CurrentRatio > 0.9m && a.CurrentRatio < 1.1m); // ~0.98x
        Assert.True(a.GrossMargin > 15m); // ~15.74%
        Assert.True(a.NetMargin > 3m); // ~3.66%
        Assert.True(a.ROA > 0);
        Assert.True(a.ROE > 0);
        Assert.True(a.DebtToAssets > 65m); // ~71.21%
        Assert.True(a.DuPontROE > 0);

        // Xuất file theo mẫu tham khảo
        await DataExporter.ExportReferenceAnalysisWorkbookAsync("VIC", 2020, bs, inc, cf, a, excelPath);

        Assert.True(File.Exists(excelPath));
        var sheetNames = MiniExcelLibs.MiniExcel.GetSheetNames(excelPath);
        Assert.Equal(3, sheetNames.Count);
        Assert.Contains("Bảng Cân Đối Kế Toán", sheetNames);
        Assert.Contains("Kết Quả Kinh Doanh", sheetNames);
        Assert.Contains("Phân Tích BCTC Chuyên Sâu", sheetNames);

        var dashboardRows = MiniExcelLibs.MiniExcel.Query(excelPath, sheetName: "Phân Tích BCTC Chuyên Sâu").ToList();
        Assert.NotEmpty(dashboardRows);

        // Dọn dẹp
        if (Directory.Exists(tempDir))
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
