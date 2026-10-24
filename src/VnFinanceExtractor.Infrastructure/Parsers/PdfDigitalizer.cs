using System.Security.Cryptography;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Parsers;

/// <summary>Kết quả số hóa một tệp PDF BCTC đã tải về.</summary>
public class PdfDigitalizeResult
{
    public string FilePath { get; set; } = string.Empty;
    public string Ticker { get; set; } = string.Empty;
    public ReportPeriod Period { get; set; }
    public bool IsDigitalized { get; set; }
    public bool IsScanned { get; set; }
    public string Message { get; set; } = string.Empty;

    public bool IsCached { get; set; }
    public int DigitalizedCount { get; set; }
    public int ScannedCount { get; set; }
    public int CachedCount { get; set; }
    public int FailedCount { get; set; }
    public BalanceSheet? BalanceSheet { get; set; }
    public IncomeStatement? IncomeStatement { get; set; }
    public CashFlowStatement? CashFlowStatement { get; set; }
    public AuditorOpinion? AuditorOpinion { get; set; }
    public AuditReport? AuditReport { get; set; }
}

/// <summary>
/// Số hóa tự động mọi tệp PDF BCTC nằm trong thư mục tải về (data/downloads/bctc_nam, bctc_quy):
/// - Đọc tên tệp để xác định Mã cổ phiếu + Kỳ (Quý/Năm) chuẩn xác.
/// - Bóc tách số liệu theo Thông tư 200/2014/TT-BTC.
/// - Kiểm định cân đối kế toán, tính bộ chỉ số tài chính.
/// - Ghi ngay vào SQLite + xuất Excel để dùng tiếp cho bảng 8 quý / 5 năm.
/// Tệp PDF dạng scan (không có text layer) được báo rõ là KHÔNG số hóa được, không sinh số liệu thay thế.
/// </summary>
public class PdfDigitalizer
{
    private readonly SemaphoreSlim _gate = new(Math.Max(4, Environment.ProcessorCount));
    private readonly SemaphoreSlim _masterGate = new(1, 1);
    private readonly PdfFinancialParser _parser;
    private readonly SqliteDatabase _database;
    private readonly StorageConfig _storageConfig;
    private System.Collections.Concurrent.ConcurrentDictionary<string, string>? _manifestCache;
    private readonly object _manifestLock = new();

    private System.Collections.Concurrent.ConcurrentDictionary<string, string> GetManifest()
    {
        if (_manifestCache != null) return _manifestCache;
        lock (_manifestLock)
        {
            if (_manifestCache != null) return _manifestCache;
            _manifestCache = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(LoadManifest(), StringComparer.OrdinalIgnoreCase);
            return _manifestCache;
        }
    }

    public PdfDigitalizer(PdfFinancialParser? parser = null, SqliteDatabase? database = null, StorageConfig? storageConfig = null)
    {
        _storageConfig = storageConfig ?? StorageConfig.Default;
        _parser = parser ?? new PdfFinancialParser();
        _database = database ?? new SqliteDatabase(_storageConfig.DatabasePath);
    }

    private string ManifestPath => Path.Combine(_storageConfig.ExtractedDirectory, "pdf_digitalize_manifest.json");

    /// <summary>Quét toàn bộ thư mục tải về và số hóa các PDF chưa được xử lý.</summary>
    public async Task<PdfDigitalizeResult> ProcessAllDownloadsAsync(CancellationToken cancellationToken = default)
    {
        var aggregate = new PdfDigitalizeResult();
        int digitalized = 0, scanned = 0, cached = 0, failed = 0;
        var manifest = LoadManifest();

        foreach (var pdf in _storageConfig.EnumeratePdfFiles())
        {
                cancellationToken.ThrowIfCancellationRequested();

                string metadata = "evidence-v1:" + FileMetadata(pdf) + ":";
                if (manifest.TryGetValue(Path.GetFullPath(pdf), out var previous) && previous.StartsWith(metadata, StringComparison.Ordinal))
                {
                    cached++;
                    continue;
                }
                PdfDigitalizeResult result;
                try { result = await DigitalizeFileAsync(pdf, cancellationToken); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    continue; // A browser may still be writing the file. Retry on the next sweep.
                }
                if (result.IsCached) { cached++; continue; }
                if (result.IsDigitalized)
                {
                    digitalized++;
                }
                else if (result.IsScanned)
                {
                    scanned++;
                }
                else
                {
                    failed++;
                }
        }

        bool refreshed = true;
        if (digitalized > 0 || File.Exists(Path.Combine(_storageConfig.ExtractedDirectory, "master_refresh_pending.txt")))
            refreshed = await RefreshMasterWorkbookAsync(cancellationToken);
        aggregate.Message = $"Số hóa PDF: {digitalized} tệp mới | {cached} tệp đã xử lý trước đó | {scanned} tệp scan cần OCR | {failed} tệp không đọc được.";
        if (!refreshed) aggregate.Message += " File tổng hợp đang khóa/không ghi được, sẽ thử lại ở lượt quét sau.";
        aggregate.IsDigitalized = digitalized > 0;
        aggregate.DigitalizedCount = digitalized;
        aggregate.CachedCount = cached;
        aggregate.ScannedCount = scanned;
        aggregate.FailedCount = failed;
        return aggregate;
    }

    /// <summary>Số hóa một tệp PDF cụ thể (dùng cho Tab bóc tách và khi tải PDF về).</summary>
    public async Task<PdfDigitalizeResult> DigitalizeFileAsync(string pdfPath, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            string key = Path.GetFullPath(pdfPath);
            var manifest = GetManifest();
            string meta = FileMetadata(pdfPath);

            // Fast cache check: bỏ qua ngay nếu metadata (dung lượng + LastWriteTime) đã khớp
            if (manifest.TryGetValue(key, out var known) && (known.StartsWith("v2:" + meta, StringComparison.Ordinal) || known.StartsWith("evidence-v1:" + meta, StringComparison.Ordinal)))
                return new PdfDigitalizeResult { FilePath = pdfPath, IsCached = true, Message = "PDF đã được xử lý, bỏ qua." };

            var result = await DigitalizeCoreAsync(pdfPath, cancellationToken);
            if (result.IsDigitalized || result.IsScanned)
            {
                manifest[key] = "v2:" + meta;
                SaveManifest();
            }
            return result;
        }
        finally { _gate.Release(); }
    }

    private async Task<PdfDigitalizeResult> DigitalizeCoreAsync(string pdfPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using (var stream = new FileStream(pdfPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true))
        {
            if (stream.Length < 8) throw new InvalidDataException("PDF chưa tải xong.");
            stream.Seek(Math.Max(0, stream.Length - 1024), SeekOrigin.Begin);
            byte[] tail = new byte[stream.Length - stream.Position];
            await stream.ReadExactlyAsync(tail, cancellationToken);
            if (!System.Text.Encoding.ASCII.GetString(tail).Contains("%%EOF", StringComparison.Ordinal))
                throw new InvalidDataException("PDF chưa tải xong hoặc thiếu phần kết thúc; sẽ thử lại.");
        }
        var parsed = await Task.Run(() => _parser.Parse(pdfPath), cancellationToken);
        var result = new PdfDigitalizeResult
        {
            FilePath = pdfPath,
            Ticker = parsed.DetectedTicker,
            Period = new ReportPeriod(parsed.DetectedYear, parsed.DetectedQuarter),
            IsScanned = parsed.IsScannedPdf,
            BalanceSheet = parsed.BalanceSheet,
            IncomeStatement = parsed.IncomeStatement,
            CashFlowStatement = parsed.CashFlowStatement,
            AuditorOpinion = parsed.AuditorOpinion,
            AuditReport = parsed.AuditReport
        };

        if (parsed.IsScannedPdf)
        {
            result.Message = $"Tệp scan (không có text layer): {Path.GetFileName(pdfPath)} — cần OCR, chưa số hóa.";
            return result;
        }

        if (parsed.BalanceSheet == null && parsed.IncomeStatement == null && parsed.CashFlowStatement == null)
        {
            result.Message = $"Không tìm thấy bảng BCTC trong tệp: {Path.GetFileName(pdfPath)}";
            return result;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (parsed.DetectedYear < 2000 || parsed.DetectedYear > 2100
            || !System.Text.RegularExpressions.Regex.IsMatch(parsed.DetectedTicker, "^[A-Z0-9]{2,10}$"))
        {
            result.Message = "Chưa xác định được mã/kỳ từ PDF thật; không ghi số liệu vào SQLite.";
            return result;
        }

        string sourceFile = Path.GetFullPath(pdfPath);
        if (parsed.BalanceSheet != null) await _database.SaveBalanceSheetAsync(parsed.BalanceSheet, sourceFile);
        if (parsed.IncomeStatement != null) await _database.SaveIncomeStatementAsync(parsed.IncomeStatement, sourceFile);
        if (parsed.CashFlowStatement != null) await _database.SaveCashFlowAsync(parsed.CashFlowStatement, sourceFile);

        if (parsed.BalanceSheet != null && parsed.IncomeStatement != null)
        {
            var ratios = FinancialRatioCalculator.Compute(parsed.BalanceSheet, parsed.IncomeStatement);
            await _database.SaveFinancialRatiosAsync(ratios);
        }

        if (parsed.AuditReport != null) await _database.SaveAuditReportAsync(parsed.AuditReport);
        if (parsed.AuditorOpinion != null) await _database.SaveAuditorOpinionAsync(parsed.AuditorOpinion, sourceFile);

        await _database.UpsertPeriodStateAsync(
            result.Ticker,
            result.Period.Year,
            result.Period.Quarter,
            "PDF",
            result.Period.ShortLabel,
            isNew: true);

        var exportDir = _storageConfig.GetTickerExportsDirectory(result.Ticker, !result.Period.IsAnnual);
        Directory.CreateDirectory(exportDir);
        string excelPath = Path.Combine(exportDir, $"{result.Ticker}_BCTC_{result.Period.FileSuffix}.xlsx");
        await DataExporter.ExportTickerWorkbookAsync(result.Ticker, result.Period.Year,
            parsed.BalanceSheet, parsed.IncomeStatement, parsed.CashFlowStatement, null,
            parsed.AuditorOpinion, parsed.AuditReport, excelPath);

        result.IsDigitalized = true;
        result.Message = $"Đã số hóa {result.Ticker} {result.Period.Label} từ {sourceFile}.";
        return result;
    }

    public async Task<bool> RefreshMasterWorkbookAsync(CancellationToken ct = default)
    {
        await _masterGate.WaitAsync(ct);
        string pending = Path.Combine(_storageConfig.ExtractedDirectory, "master_refresh_pending.txt");
        try
        {
            ct.ThrowIfCancellationRequested();
            var rows = await _database.GetMarketSummaryItemsAsync();
            await DataExporter.ExportMarketSummaryWorkbookAsync(rows, Path.Combine(_storageConfig.ExtractedDirectory, "BCTC_TongHop_ToanDanhMuc.xlsx"));
            if (File.Exists(pending)) File.Delete(pending);
            return true;
        }
        catch (IOException)
        {
            Directory.CreateDirectory(_storageConfig.ExtractedDirectory);
            File.WriteAllText(pending, DateTime.UtcNow.ToString("o"));
            return false;
        }
        finally { _masterGate.Release(); }
    }

    private static string FileMetadata(string path)
    {
        var info = new FileInfo(path);
        return $"{info.Length}:{info.LastWriteTimeUtc.Ticks}";
    }

    private Dictionary<string, string> LoadManifest()
    {
        try
        {
            if (!File.Exists(ManifestPath)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string json = File.ReadAllText(ManifestPath);
            var loaded = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            return loaded != null
                ? new Dictionary<string, string>(loaded, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveManifest()
    {
        lock (_manifestLock)
        {
            if (_manifestCache == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ManifestPath)!);
                string temporary = ManifestPath + ".tmp";
                File.WriteAllText(temporary, System.Text.Json.JsonSerializer.Serialize(_manifestCache));
                File.Move(temporary, ManifestPath, overwrite: true);
            }
            catch
            {
                // Không chặn luồng chính nếu manifest không ghi được.
            }
        }
    }
}
