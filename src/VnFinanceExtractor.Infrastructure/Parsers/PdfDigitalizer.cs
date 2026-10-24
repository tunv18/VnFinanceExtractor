using VnFinanceExtractor.Core.Analytics;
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
    private readonly PdfFinancialParser _parser;
    private readonly SqliteDatabase _database;
    private readonly StorageConfig _storageConfig;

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
        var manifest = LoadManifest();
        int digitalized = 0, scanned = 0, cached = 0, failed = 0;

        foreach (var dir in new[] { _storageConfig.DownloadsDirectory, _storageConfig.DownloadsAnnualDirectory, _storageConfig.DownloadsQuarterlyDirectory })
        {
            if (!Directory.Exists(dir)) continue;

            foreach (var pdf in Directory.GetFiles(dir, "*.pdf", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var flat = FileFingerprint(pdf);
                if (manifest.TryGetValue(Path.GetFileName(pdf), out var known) && known == flat)
                {
                    cached++;
                    continue;
                }

                var result = await DigitalizeFileAsync(pdf, cancellationToken);
                if (result.IsDigitalized)
                {
                    digitalized++;
                    manifest[Path.GetFileName(pdf)] = flat;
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
        }

        SaveManifest(manifest);

        aggregate.Message = $"Số hóa PDF: {digitalized} tệp mới | {cached} tệp đã xử lý trước đó | {scanned} tệp scan cần OCR | {failed} tệp không đọc được.";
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
        var parsed = _parser.Parse(pdfPath);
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

        string sourceFile = Path.GetFileName(pdfPath);
        if (parsed.BalanceSheet != null) await _database.SaveBalanceSheetAsync(parsed.BalanceSheet, sourceFile);
        if (parsed.IncomeStatement != null) await _database.SaveIncomeStatementAsync(parsed.IncomeStatement, sourceFile);
        if (parsed.CashFlowStatement != null) await _database.SaveCashFlowAsync(parsed.CashFlowStatement, sourceFile);

        if (parsed.BalanceSheet != null && parsed.IncomeStatement != null)
        {
            var ratios = FinancialRatioCalculator.Compute(parsed.BalanceSheet, parsed.IncomeStatement);
            await _database.SaveFinancialRatiosAsync(ratios);
        }

        if (parsed.AuditReport != null) await _database.SaveAuditReportAsync(parsed.AuditReport);
        if (parsed.AuditorOpinion != null) await _database.SaveAuditorOpinionAsync(parsed.AuditorOpinion);

        await _database.UpsertPeriodStateAsync(
            result.Ticker,
            result.Period.Year,
            result.Period.Quarter,
            "PDF",
            result.Period.ShortLabel,
            isNew: true);

        result.IsDigitalized = true;
        result.Message = $"Đã số hóa {result.Ticker} {result.Period.Label} từ {sourceFile}.";
        return result;
    }

    private static string FileFingerprint(string path)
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

    private void SaveManifest(Dictionary<string, string> manifest)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ManifestPath)!);
            File.WriteAllText(ManifestPath, System.Text.Json.JsonSerializer.Serialize(manifest, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Không chặn luồng chính nếu manifest không ghi được.
        }
    }
}
