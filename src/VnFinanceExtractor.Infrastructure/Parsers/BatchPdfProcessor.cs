using VnFinanceExtractor.Core.Runtime;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Parsers;

public class BatchProcessingSummary
{
    public int TotalFilesFound { get; set; }
    public int NewlyProcessedCount { get; set; }          // Số file mới được bóc tách
    public int SkippedAlreadyProcessedCount { get; set; } // Số file đã có trước đó (bỏ qua)
    public int FailedFiles { get; set; }
    public int BalancedCount { get; set; }
    public int ImbalanceWarningCount { get; set; }
    public long ElapsedMilliseconds { get; set; }
    public int DegreeOfParallelism { get; set; }
    public List<PdfExtractionResult> Results { get; set; } = [];
}

public record BatchProgressInfo(int Current, int Total, string FileName, bool IsSkipped, int ThreadId, string StatusMessage);

/// <summary>
/// Động cơ bóc tách BCTC hàng loạt ĐA LUỒNG TỐI ƯU TỐC ĐỘ CAO (High-Performance Parallel Engine):
/// - Chạy song song trên toàn bộ logical CPU cores (Parallel.ForEachAsync)
/// - Checkpoint SHA-256 & Bỏ qua file cũ tức thì, không tốn tài nguyên
/// - Bóc tách trọn vẹn Thông tư 200 & Ý kiến kiểm toán viên độc lập (VSA 700 / 705)
/// - Lưu trữ SQLite đa luồng đồng thời cực nhanh qua WAL Mode
/// </summary>
public class BatchPdfProcessor
{
    private readonly PdfFinancialParser _parser;
    private readonly SqliteDatabase _database;
    private readonly StorageConfig _storageConfig;

    public BatchPdfProcessor(PdfFinancialParser? parser = null, SqliteDatabase? database = null, StorageConfig? storageConfig = null)
    {
        _storageConfig = storageConfig ?? StorageConfig.Default;
        _parser = parser ?? new PdfFinancialParser();
        _database = database ?? new SqliteDatabase(_storageConfig.DatabasePath);
    }

    public async Task<BatchProcessingSummary> ProcessFolderAsync(
        string? folderPath = null, 
        int maxDegreeOfParallelism = -1,
        IProgress<BatchProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string targetFolder = !string.IsNullOrWhiteSpace(folderPath) 
            ? folderPath 
            : _storageConfig.DownloadsDirectory;

        if (!Directory.Exists(targetFolder))
        {
            Directory.CreateDirectory(targetFolder);
            return new BatchProcessingSummary { TotalFilesFound = 0 };
        }

        var pdfFiles = Directory.GetFiles(targetFolder, "*.pdf", SearchOption.AllDirectories).ToList();
        return await ProcessFilesParallelAsync(pdfFiles, maxDegreeOfParallelism, progress, cancellationToken);
    }

    public async Task<BatchProcessingSummary> ProcessFilesParallelAsync(
        List<string> pdfFiles,
        int maxDegreeOfParallelism = -1,
        IProgress<BatchProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        int threads = maxDegreeOfParallelism > 0 ? maxDegreeOfParallelism : ProcessingParallelism.Current.PdfWorkers;
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = threads,
            CancellationToken = cancellationToken
        };

        var summary = new BatchProcessingSummary
        {
            TotalFilesFound = pdfFiles.Count,
            DegreeOfParallelism = threads
        };

        if (pdfFiles.Count == 0)
        {
            stopwatch.Stop();
            summary.ElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
            return summary;
        }

        var resultsBag = new ConcurrentBag<PdfExtractionResult>();
        int processedCounter = 0;
        int newlyProcessedCount = 0;
        int skippedCount = 0;
        int failedCount = 0;
        int balancedCount = 0;
        int warningCount = 0;

        await Parallel.ForEachAsync(pdfFiles, parallelOptions, async (filePath, ct) =>
        {
            ct.ThrowIfCancellationRequested();

            string fileName = Path.GetFileName(filePath);
            var fileInfo = new FileInfo(filePath);
            int currentThreadId = Environment.CurrentManagedThreadId;

            // 1. Tính mã Hash SHA-256 cực nhanh
            string fileHash = ComputeSha256(filePath);

            // 2. Kiểm tra Checkpoint trong SQLite
            bool alreadyProcessed = await _database.IsFileAlreadyProcessedAsync(fileHash);
            if (alreadyProcessed)
            {
                Interlocked.Increment(ref skippedCount);
                int current = Interlocked.Increment(ref processedCounter);
                progress?.Report(new BatchProgressInfo(current, pdfFiles.Count, fileName, true, currentThreadId, $"[Luồng #{currentThreadId}] {fileName} (Đã có trong DB - Bỏ qua)"));
                return;
            }

            // 3. File mới: Bóc tách song song độc lập trên luồng riêng
            int currentProgress = Interlocked.Increment(ref processedCounter);
            progress?.Report(new BatchProgressInfo(currentProgress, pdfFiles.Count, fileName, false, currentThreadId, $"[Luồng #{currentThreadId}] Đang bóc tách TT 200 & Ý kiến kiểm toán: {fileName}"));

            var result = _parser.Parse(filePath);
            resultsBag.Add(result);

            if (result.BalanceSheet != null)
            {
                Interlocked.Increment(ref newlyProcessedCount);

                if (result.AuditReport?.Status == IntegrityStatus.Balanced)
                    Interlocked.Increment(ref balancedCount);
                else
                    Interlocked.Increment(ref warningCount);

                // Lưu dữ liệu vào SQLite
                await _database.SaveBalanceSheetAsync(result.BalanceSheet, Path.GetFullPath(filePath));
                if (result.IncomeStatement != null) await _database.SaveIncomeStatementAsync(result.IncomeStatement, Path.GetFullPath(filePath));
                if (result.CashFlowStatement != null) await _database.SaveCashFlowAsync(result.CashFlowStatement, Path.GetFullPath(filePath));
                if (result.AuditReport != null) await _database.SaveAuditReportAsync(result.AuditReport);

                // Lưu ý kiến kiểm toán viên độc lập nếu có
                if (result.AuditorOpinion != null)
                {
                    await _database.SaveAuditorOpinionAsync(result.AuditorOpinion, Path.GetFullPath(filePath));
                }

                // Xuất file Excel duy nhất vào thư mục bctc_quy hoặc bctc_nam tương ứng
                try
                {
                    bool isQuarter = result.DetectedQuarter > 0;
                    string targetExtractedDir = isQuarter ? _storageConfig.ExtractedQuarterlyDirectory : _storageConfig.ExtractedAnnualDirectory;
                    Directory.CreateDirectory(targetExtractedDir);
                    string excelFileName = isQuarter 
                        ? $"{result.DetectedTicker}_BCTC_Q{result.DetectedQuarter}_{result.DetectedYear}.xlsx" 
                        : $"{result.DetectedTicker}_BCTC_{result.DetectedYear}.xlsx";
                    string excelPath = Path.Combine(targetExtractedDir, excelFileName);

                    await DataExporter.ExportTickerWorkbookAsync(
                        result.DetectedTicker,
                        result.DetectedYear,
                        result.BalanceSheet,
                        result.IncomeStatement,
                        result.CashFlowStatement,
                        null,
                        result.AuditorOpinion,
                        result.AuditReport,
                        excelPath);
                }
                catch
                {
                    // Tránh crash batch nếu file excel đang bị mở bởi người dùng
                }

                // Ghi nhận Checkpoint
                await _database.RecordProcessedFileAsync(
                    fileHash,
                    fileName,
                    fileInfo.Length,
                    result.DetectedTicker,
                    result.DetectedYear,
                    result.DetectedQuarter,
                    "SUCCESS");
            }
            else
            {
                Interlocked.Increment(ref failedCount);
            }
        });

        stopwatch.Stop();

        summary.NewlyProcessedCount = newlyProcessedCount;
        summary.SkippedAlreadyProcessedCount = skippedCount;
        summary.FailedFiles = failedCount;
        summary.BalancedCount = balancedCount;
        summary.ImbalanceWarningCount = warningCount;
        summary.ElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
        summary.Results = resultsBag.OrderBy(r => r.DetectedTicker).ThenBy(r => r.DetectedYear).ToList();

        return summary;
    }

    private static string ComputeSha256(string filePath)
    {
        using var sha256 = SHA256.Create();
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024, useAsync: true);
        byte[] hash = sha256.ComputeHash(stream);
        return Convert.ToHexString(hash);
    }
}
