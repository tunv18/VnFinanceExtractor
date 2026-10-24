using System.Security.Cryptography;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Parsers;

public class BatchProcessingSummary
{
    public int TotalFilesFound { get; set; }
    public int NewlyProcessedCount { get; set; }        // Số file mới được bóc tách trong đợt này
    public int SkippedAlreadyProcessedCount { get; set; } // Số file đã xử lý trước đó, tự động bỏ qua
    public int FailedFiles { get; set; }
    public int BalancedCount { get; set; }
    public int ImbalanceWarningCount { get; set; }
    public List<PdfExtractionResult> Results { get; set; } = [];
}

/// <summary>
/// Động cơ bóc tách tự động hàng loạt file PDF có cơ chế Checkpointing & Deduplication:
/// - File đã xử lý thành công sẽ TỰ ĐỘNG BỎ QUA không tốn tài nguyên xử lý lại.
/// - Tự động phát hiện và nối tiếp xử lý khi có file BCTC mới xuất hiện.
/// </summary>
public class BatchPdfProcessor
{
    private readonly PdfFinancialParser _parser;
    private readonly SqliteDatabase _database;

    public BatchPdfProcessor(PdfFinancialParser? parser = null, SqliteDatabase? database = null)
    {
        _parser = parser ?? new PdfFinancialParser();
        _database = database ?? new SqliteDatabase("vnfinance_data.db");
    }

    public async Task<BatchProcessingSummary> ProcessFolderAsync(
        string folderPath, 
        IProgress<(int current, int total, string currentFile, bool isSkipped)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var summary = new BatchProcessingSummary();

        if (!Directory.Exists(folderPath))
        {
            Directory.CreateDirectory(folderPath);
            return summary;
        }

        var pdfFiles = Directory.GetFiles(folderPath, "*.pdf", SearchOption.TopDirectoryOnly).ToList();
        summary.TotalFilesFound = pdfFiles.Count;

        for (int i = 0; i < pdfFiles.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = pdfFiles[i];
            string fileName = Path.GetFileName(file);
            var fileInfo = new FileInfo(file);

            // 1. Tính toán mã băm SHA-256 duy nhất của file PDF
            string fileHash = ComputeSha256(file);

            // 2. KIỂM TRA CHECKPOINT: Nếu file này đã từng được bóc tách thành công -> BỎ QUA
            bool alreadyProcessed = await _database.IsFileAlreadyProcessedAsync(fileHash);
            if (alreadyProcessed)
            {
                summary.SkippedAlreadyProcessedCount++;
                progress?.Report((i + 1, pdfFiles.Count, $"{fileName} (Đã có trong DB - Bỏ qua)", true));
                continue;
            }

            // 3. FILE MỚI: Tiến hành bóc tách và nối tiếp lưu vào cơ sở dữ liệu
            progress?.Report((i + 1, pdfFiles.Count, $"{fileName} (Tệp mới - Đang bóc tách...)", false));
            var result = _parser.Parse(file);
            summary.Results.Add(result);

            if (result.BalanceSheet != null)
            {
                summary.NewlyProcessedCount++;

                if (result.AuditReport?.Status == IntegrityStatus.Balanced)
                    summary.BalancedCount++;
                else
                    summary.ImbalanceWarningCount++;

                // Lưu dữ liệu kế toán vào SQLite
                await _database.SaveBalanceSheetAsync(result.BalanceSheet);
                if (result.IncomeStatement != null) await _database.SaveIncomeStatementAsync(result.IncomeStatement);
                if (result.AuditReport != null) await _database.SaveAuditReportAsync(result.AuditReport);

                // Ghi nhận Checkpoint để các lần chạy sau không bao giờ xử lý lại file này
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
                summary.FailedFiles++;
            }
        }

        return summary;
    }

    private static string ComputeSha256(string filePath)
    {
        using var sha256 = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        byte[] hash = sha256.ComputeHash(stream);
        return Convert.ToHexString(hash);
    }
}
