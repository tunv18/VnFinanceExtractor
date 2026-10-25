using VnFinanceExtractor.Core.Runtime;
using System.Collections.Concurrent;
using System.Diagnostics;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Storage;
using VnFinanceExtractor.Infrastructure.Clients;

namespace VnFinanceExtractor.Infrastructure.Parsers;

/// <summary>Kết quả số hóa một tệp PDF BCTC đã tải về.</summary>
public class PdfDigitalizeResult
{
    public FinancialDocument? Document { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string Ticker { get; set; } = string.Empty;
    public ReportPeriod Period { get; set; }
    public bool IsDigitalized { get; set; }
    public int TotalPages { get; set; }
    public bool IsOcrDerived { get; set; }
    public bool IsComplete { get; set; }
    public ExtractionCompleteness? Completeness { get; set; }
    public bool IsScanned { get; set; }
    public string Message { get; set; } = string.Empty;

    public bool IsCached { get; set; }
    public int CompleteCount { get; set; }
    public int PartialCount { get; set; }
    public int DigitalizedCount { get; set; }
    public int ScannedCount { get; set; }
    public int CachedCount { get; set; }
    public int FailedCount { get; set; }
    public long ElapsedMilliseconds { get; set; }
    public int WorkerCount { get; set; }
    public List<string> Warnings { get; } = [];
    public BalanceSheet? BalanceSheet { get; set; }
    public IncomeStatement? IncomeStatement { get; set; }
    public CashFlowStatement? CashFlowStatement { get; set; }
    public AuditorOpinion? AuditorOpinion { get; set; }
    public AuditReport? AuditReport { get; set; }
}

/// <summary>
/// Số hóa tự động mọi tệp PDF BCTC nằm trong thư mục tải về (data/downloads/bctc_nam, bctc_quy):
/// - Đọc tên tệp để xác định Mã cổ phiếu + Kỳ (Quý/Năm) chuẩn xác.
/// - Giữ số liệu/mã dòng nguồn; không ép báo cáo sang mã TT200.
/// - Kiểm định cân đối kế toán, tính bộ chỉ số tài chính.
/// - Ghi ngay vào SQLite + xuất Excel để dùng tiếp cho bảng 8 quý / 5 năm.
/// Tệp PDF dạng scan (không có text layer) được báo rõ là KHÔNG số hóa được, không sinh số liệu thay thế.
/// </summary>
public class PdfDigitalizer
{
    private readonly int _workers = ProcessingParallelism.Current.PdfWorkers;
    private readonly SemaphoreSlim _gate = new(ProcessingParallelism.Current.PdfWorkers);
    private readonly SemaphoreSlim _sweepGate = new(1, 1);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _fileGates = new(StringComparer.OrdinalIgnoreCase);
    private const string CacheVersion = "evidence-v9:";
    private readonly IPdfOcrEngine? _ocr;
    public Func<string, CancellationToken, Task<SourceCheckResult>>? CollectSourcesAsync { get; set; }
    private readonly SemaphoreSlim _sourceGate = new(ProcessingParallelism.Current.SourceWorkers, ProcessingParallelism.Current.SourceWorkers);
    private readonly ConcurrentDictionary<string, Lazy<Task<SourceCheckResult>>> _sourceTasks = new(StringComparer.OrdinalIgnoreCase);
    private Task<SourceCheckResult>? BeginSources(string ticker, CancellationToken ct)
    {
        if (CollectSourcesAsync == null || !System.Text.RegularExpressions.Regex.IsMatch(ticker, "^[A-Z0-9]{2,10}$")) return null;
        return _sourceTasks.GetOrAdd(ticker, key => new Lazy<Task<SourceCheckResult>>(async () =>
        {
            await _sourceGate.WaitAsync(ct);
            try { return await CollectSourcesAsync(key, ct).ConfigureAwait(false); }
            finally { _sourceGate.Release(); }
        })).Value;
    }
    public IProgress<string>? OcrProgress { get; set; }
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _periodGates = new(StringComparer.OrdinalIgnoreCase);
    private int _dataRevision;
    private readonly SemaphoreSlim _masterGate = new(1, 1);
    private readonly PdfFinancialParser _parser;
    private readonly Lazy<Task<string>> _databaseIdentity;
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

    public PdfDigitalizer(PdfFinancialParser? parser = null, SqliteDatabase? database = null, StorageConfig? storageConfig = null, IPdfOcrEngine? ocrEngine = null)
    {
        _ocr = ocrEngine;
        _storageConfig = storageConfig ?? StorageConfig.Default;
        _parser = parser ?? new PdfFinancialParser();
        _database = database ?? new SqliteDatabase(_storageConfig.DatabasePath);
        _databaseIdentity = new(() => _database.GetDatabaseIdentityAsync());
    }

    public async Task<IReadOnlyList<OcrPdfPage>?> ReadSavedSourcePagesAsync(string ticker, ReportPeriod period, MarketSummaryItem? summary, CancellationToken ct = default)
    {
        if (summary == null) return null;
        var sources = new[] { summary.BalanceSheetSource, summary.IncomeStatementSource, summary.CashFlowSource }.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (sources.Length != 1 || !sources[0].EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return null;
        string path = Path.Combine(_storageConfig.GetTickerExportsDirectory(ticker, !period.IsAnnual), Path.GetFileNameWithoutExtension(sources[0]) + ".trichxuat.json");
        if (!File.Exists(path)) return null;
        using var snapshot = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path, ct));
        var capture = System.Text.Json.JsonSerializer.Deserialize<PdfExtractionResult>(snapshot.RootElement.GetProperty("Data").GetRawText());
        if (capture == null || capture.DetectedTicker != ticker || capture.DetectedYear != period.Year || capture.DetectedQuarter != period.Quarter)
            throw new InvalidDataException("Bản lưu trang nguồn không khớp mã/kỳ; giữ workbook hiện có.");
        return capture.SourcePages;
    }

    public async Task RefreshSupplementedPeriodExportsAsync(string ticker, CancellationToken ct = default)
    {
        var batch = await _database.GetReportBatchAsync(ticker);
        var summaries = await _database.GetMarketSummaryItemsAsync(ticker: ticker);
        foreach (var period in batch.Periods)
        {
            var summary = summaries.FirstOrDefault(x => x.Year == period.Year && x.Quarter == period.Quarter);
            if (summary == null || summary.BalanceEvidence.SupplementarySources.Count + summary.IncomeEvidence.SupplementarySources.Count + summary.CashFlowEvidence.SupplementarySources.Count == 0) continue;
            using var lease = await LockPeriodAsync(ticker, period, ct);
            ct.ThrowIfCancellationRequested();
            var bs = batch.BalanceSheets.FirstOrDefault(x => x.Year == period.Year && x.Quarter == period.Quarter);
            var income = batch.IncomeStatements.FirstOrDefault(x => x.Year == period.Year && x.Quarter == period.Quarter);
            var cash = batch.CashFlows.FirstOrDefault(x => x.Year == period.Year && x.Quarter == period.Quarter);
            string directory = _storageConfig.GetTickerExportsDirectory(ticker, !period.IsAnnual);
            Directory.CreateDirectory(directory);
            string prefix = Path.Combine(directory, $"{ticker}_BCTC_{period.FileSuffix}");
            var sourcePages = await ReadSavedSourcePagesAsync(ticker, period, summary, ct);
            var opinion = await _database.GetAuditorOpinionAsync(ticker, period.Year, period.Quarter);
            var document = await _database.GetFinancialDocumentAsync(ticker, period.Year, period.Quarter, ct: ct);
            var audit = AccountingValidator.Audit(bs, income, cash);
            await DataExporter.ExportTickerWorkbookAsync(ticker, period.Year, bs, income, cash, null, opinion, audit, prefix + ".xlsx",
                summary, summaries.FirstOrDefault(x => x.Year == period.Year - 1 && x.Quarter == period.Quarter), sourcePages, document);
            string temporary = prefix + ".bosung.json.tmp";
            await File.WriteAllTextAsync(temporary, System.Text.Json.JsonSerializer.Serialize(new { BalanceSheet = bs, IncomeStatement = income, CashFlow = cash,
                Sources = (await _database.GetSupplementsAsync(ticker)).Where(x => x.Year == period.Year && x.Quarter == period.Quarter) }, FinancialJsonOptions.Snapshot), ct);
            File.Move(temporary, prefix + ".bosung.json", true);
        }
    }

    public async Task<IDisposable> LockPeriodAsync(string ticker, ReportPeriod period, CancellationToken ct = default)
    {
        var gate = _periodGates.GetOrAdd(ticker.ToUpperInvariant() + ":" + period.Code, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct); return new PeriodLease(gate);
    }
    private sealed class PeriodLease(SemaphoreSlim gate) : IDisposable
    {
        private int _disposed;
        public void Dispose() { if (Interlocked.Exchange(ref _disposed, 1) == 0) gate.Release(); }
    }

    private string ManifestPath => Path.Combine(_storageConfig.ExtractedDirectory, "pdf_digitalize_manifest.json");

    /// <summary>Quét toàn bộ thư mục tải về và số hóa các PDF chưa được xử lý.</summary>
    public async Task<PdfDigitalizeResult> ProcessAllDownloadsAsync(CancellationToken cancellationToken = default,
        bool refreshMaster = true, IProgress<(int Processed, string Status)>? progress = null, IEnumerable<string>? files = null, IProgress<PdfDigitalizeResult>? fileProgress = null)
    {
        await _sweepGate.WaitAsync(cancellationToken);
        var watch = Stopwatch.StartNew();
        int digitalized = 0, complete = 0, partial = 0, scanned = 0, cached = 0, failed = 0, processed = 0;
        var warnings = new ConcurrentQueue<string>();
        try
        {
            await Parallel.ForEachAsync(files ?? _storageConfig.EnumeratePdfFiles(), new ParallelOptions
            { MaxDegreeOfParallelism = _workers, CancellationToken = cancellationToken }, async (pdf, token) =>
            {
                try
                {
                    var result = await DigitalizeFileInternalAsync(pdf, token, saveManifest: false);
                    fileProgress?.Report(result);
                    if (result.IsCached) Interlocked.Increment(ref cached);
                    else if (result.IsDigitalized)
                    { Interlocked.Increment(ref digitalized); if (result.IsComplete) Interlocked.Increment(ref complete); else Interlocked.Increment(ref partial); }
                    else if (result.IsScanned) Interlocked.Increment(ref scanned);
                    else Interlocked.Increment(ref failed);
                    if (!result.IsCached && !result.IsDigitalized && warnings.Count < 50) warnings.Enqueue(result.Message);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    Interlocked.Increment(ref failed);
                    if (warnings.Count < 50) warnings.Enqueue($"{Path.GetFileName(pdf)}: {ex.Message}");
                }
                finally
                {
                    int done = Interlocked.Increment(ref processed);
                    // Save once per checkpoint, not once per file (avoids quadratic manifest writes).
                    if (done % 50 == 0) SaveManifest();
                    progress?.Report((done, $"Đã kiểm tra {done:N0} PDF: {digitalized:N0} số hóa, {cached:N0} đã có, {failed:N0} lỗi."));
                }
            });
            bool refreshed = true;
            if (refreshMaster && (digitalized > 0 || File.Exists(Path.Combine(_storageConfig.ExtractedDirectory, "master_refresh_pending.txt"))))
                refreshed = await RefreshMasterWorkbookAsync(cancellationToken);
            var aggregate = new PdfDigitalizeResult
            {
                IsDigitalized = digitalized > 0, DigitalizedCount = digitalized, CompleteCount = complete, PartialCount = partial, CachedCount = cached,
                ScannedCount = scanned, FailedCount = failed, WorkerCount = _workers,
                ElapsedMilliseconds = watch.ElapsedMilliseconds,
                Message = $"Số hóa PDF: {digitalized} tệp mới ({complete} đủ trường mô hình, {partial} cần bổ sung/đối chiếu) | {cached} đã xử lý | {scanned} scan cần OCR | {failed} không đọc được. {_workers} luồng; {watch.Elapsed.TotalSeconds:N1} giây."
            };
            aggregate.Warnings.AddRange(warnings);
            if (!refreshed) aggregate.Message += " File tổng hợp chưa ghi được; sẽ thử lại.";
            return aggregate;
        }
        finally { SaveManifest(); _sweepGate.Release(); }
    }

    public Task<PdfDigitalizeResult> DigitalizeFileAsync(string pdfPath, CancellationToken cancellationToken = default)
        => DigitalizeFileInternalAsync(pdfPath, cancellationToken, saveManifest: true);

    public Task<PdfDigitalizeResult> RepairPagesAsync(string pdfPath, IReadOnlySet<int> pages, CancellationToken ct = default)
    {
        if (pages.Count == 0 || pages.Any(p => p < 1)) throw new ArgumentException("Chọn số trang PDF cần đọc bổ sung.");
        return DigitalizeFileInternalAsync(pdfPath, ct, true, pages);
    }

    private async Task<PdfDigitalizeResult> DigitalizeFileInternalAsync(string pdfPath, CancellationToken cancellationToken, bool saveManifest, IReadOnlySet<int>? retryPages = null)
    {
        string key = Path.GetFullPath(pdfPath);
        var fileGate = _fileGates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await fileGate.WaitAsync(cancellationToken);
        try
        {
            var manifest = GetManifest();
            string meta = CacheVersion + (_ocr == null ? "text:" : "ocr:") + await _databaseIdentity.Value + ":" + FileMetadata(pdfPath);
            if (retryPages == null && File.Exists(_storageConfig.DatabasePath) && manifest.TryGetValue(key, out var known) && known == meta)
                return new PdfDigitalizeResult { FilePath = pdfPath, IsCached = true, Message = "PDF không đổi, bỏ qua số hóa lại." };
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var result = await DigitalizeCoreAsync(pdfPath, cancellationToken, retryPages);
                // OCR failures are also checkpointed until the file or parser version changes.
                if (result.IsDigitalized || result.IsScanned && _ocr == null)
                {
                    manifest[key] = meta;
                    if (saveManifest) SaveManifest();
                }
                return result;
            }
            finally { _gate.Release(); }
        }
        finally { fileGate.Release(); }
    }

    private async Task<PdfDigitalizeResult> DigitalizeCoreAsync(string pdfPath, CancellationToken cancellationToken, IReadOnlySet<int>? retryPages = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string sourceSha256;
        await using var stream = new FileStream(pdfPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        {
            if (stream.Length < 8) throw new InvalidDataException("PDF chưa tải xong.");
            stream.Seek(Math.Max(0, stream.Length - 1024), SeekOrigin.Begin);
            byte[] tail = new byte[stream.Length - stream.Position];
            await stream.ReadExactlyAsync(tail, cancellationToken);
            if (!System.Text.Encoding.ASCII.GetString(tail).Contains("%%EOF", StringComparison.Ordinal))
                throw new InvalidDataException("PDF chưa tải xong hoặc thiếu phần kết thúc; sẽ thử lại.");
            stream.Seek(0, SeekOrigin.Begin);
            sourceSha256 = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken)).ToLowerInvariant();
        }
        var nameMetadata = new PdfExtractionResult(); PdfFinancialParser.DetectMetadataFromFileName(pdfPath, nameMetadata);
        var sourceTask = BeginSources(nameMetadata.DetectedTicker, cancellationToken);
        var parsed = await Task.Run(() => _parser.Parse(pdfPath, cancellationToken), cancellationToken).ConfigureAwait(false);
        bool missingCore = parsed.BalanceSheet?.Evidence.Fields.Contains(nameof(BalanceSheet.TotalAssets)) != true
            || parsed.IncomeStatement?.Evidence.Fields.Contains(nameof(IncomeStatement.ProfitAfterTax)) != true
            || parsed.CashFlowStatement?.Evidence.Fields.Contains(nameof(CashFlowStatement.EndingCash)) != true;
        if (_ocr != null && (retryPages != null || parsed.IsScannedPdf || parsed.PageIssues.Count > 0 || missingCore))
        {
            var targets = retryPages?.ToHashSet() ?? parsed.PageIssues.Select(p => p.Page).ToHashSet();
            if (missingCore) targets.UnionWith(PdfFinancialParser.PrimaryTablePages(parsed.SourcePages).Select(p => p.PageNumber));
            bool selective = !parsed.IsScannedPdf && parsed.SourcePages.Count == parsed.TotalPages && targets.Count > 0;
            var recognizedPages = selective
                ? await _ocr.ReadSelectedAsync(pdfPath, OcrProgress, cancellationToken, targets, force: retryPages != null).ConfigureAwait(false)
                : await (retryPages == null ? _ocr.ReadAsync(pdfPath, OcrProgress, cancellationToken) : _ocr.ReadAsync(pdfPath, OcrProgress, cancellationToken, retryPages)).ConfigureAwait(false);
            var replaced = recognizedPages.Select(p => p.PageNumber).ToHashSet();
            var pages = selective ? parsed.SourcePages.Where(p => !replaced.Contains(p.PageNumber)).Concat(recognizedPages).OrderBy(p => p.PageNumber).ToArray() : recognizedPages;
            var recognized = _parser.ParseOcrPages(pdfPath, pages);
            recognized.OcrPageNumbers = replaced.ToList();
            recognized.OriginalTextLayerPages = parsed.SourcePages.Where(p => replaced.Contains(p.PageNumber)).ToList();
            bool ReplacedTable(StatementEvidence? proof) => proof?.Rows.Any(r => replaced.Contains(r.SourcePage)) == true;
            // Keep digital cells only when their source pages were not replaced because of broken fonts/layout.
            if (!ReplacedTable(parsed.BalanceSheet?.Evidence) && parsed.BalanceSheet?.Evidence.UnitMultiplier > 0 && parsed.BalanceSheet.Evidence.Fields.Count >= 12
                && parsed.BalanceSheet.Evidence.Fields.Contains(nameof(BalanceSheet.TotalAssets)) && parsed.BalanceSheet.Evidence.Fields.Contains(nameof(BalanceSheet.TotalResources))) recognized.BalanceSheet = parsed.BalanceSheet;
            if (!ReplacedTable(parsed.IncomeStatement?.Evidence) && parsed.IncomeStatement?.Evidence.UnitMultiplier > 0 && parsed.IncomeStatement.Evidence.Fields.Count >= 10
                && parsed.IncomeStatement.Evidence.Fields.Contains(nameof(IncomeStatement.NetRevenue)) && parsed.IncomeStatement.Evidence.Fields.Contains(nameof(IncomeStatement.ProfitAfterTax))) recognized.IncomeStatement = parsed.IncomeStatement;
            if (!ReplacedTable(parsed.CashFlowStatement?.Evidence) && parsed.CashFlowStatement?.Evidence.UnitMultiplier > 0 && parsed.CashFlowStatement.Evidence.Fields.Count >= 5
                && parsed.CashFlowStatement.Evidence.Fields.Contains(nameof(CashFlowStatement.EndingCash))) recognized.CashFlowStatement = parsed.CashFlowStatement;
            recognized.TotalPages = parsed.TotalPages;
            parsed = recognized;
        }
        var result = new PdfDigitalizeResult
        {
            FilePath = pdfPath,
            Ticker = parsed.DetectedTicker,
            Period = new ReportPeriod(parsed.DetectedYear, parsed.DetectedQuarter),
            IsScanned = parsed.IsScannedPdf, TotalPages = parsed.TotalPages, IsOcrDerived = parsed.IsOcrDerived,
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

        if (parsed.BalanceSheet == null && parsed.IncomeStatement == null && parsed.CashFlowStatement == null && parsed.SourcePages.Count == 0)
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

        var documentPages = parsed.SourcePages.Select(p => new FinancialDocumentPage(p.PageNumber, p.Lines,
            parsed.OcrPageNumbers.Contains(p.PageNumber) ? "OCR — cần đối chiếu" : "Lớp văn bản PDF")).ToArray();
        var warnings = parsed.PageIssues.Select(i => $"Trang {i.Page}: {i.Reason}").ToList();
        if (parsed.SourcePages.Any(p => parsed.OcrPageNumbers.Contains(p.PageNumber) && !p.RecognizerLanguage.StartsWith("vi", StringComparison.OrdinalIgnoreCase)))
            warnings.Add("Có trang OCR chưa xác nhận dùng ngôn ngữ tiếng Việt; cần đối chiếu dấu chữ và số.");
        var document = new FinancialDocument(parsed.DetectedTicker, parsed.DetectedYear, parsed.DetectedQuarter,
            parsed.BalanceSheet?.Evidence.Scope ?? parsed.IncomeStatement?.Evidence.Scope ?? "Chưa xác minh", Path.GetFullPath(pdfPath), sourceSha256, parsed.TotalPages,
            parsed.SourcePages.Select(p => p.PageNumber).Distinct().Count() == parsed.TotalPages && warnings.Count == 0, documentPages,
            FinancialDocumentAnalyzer.Analyze(documentPages), warnings);
        parsed.Document = document; result.Document = document;
        await _database.SaveFinancialDocumentAsync(document, cancellationToken);

        SourceCheckResult? sourceResult = null;
        string? sourceError = null;
        if (sourceTask != null)
            try { sourceResult = await sourceTask.ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { _sourceTasks.TryRemove(nameMetadata.DetectedTicker, out _); throw; }
            catch (Exception ex) { _sourceTasks.TryRemove(nameMetadata.DetectedTicker, out _); sourceError = ex.Message; }
        string sourceFile = Path.GetFullPath(pdfPath);
        var periodGate = _periodGates.GetOrAdd(result.Ticker + ":" + result.Period.Code, _ => new SemaphoreSlim(1, 1));
        await periodGate.WaitAsync(cancellationToken);
        try
        {
            var existing = await _database.GetPreferredPdfAsync(result.Ticker, result.Period);
            string incomingScope = parsed.BalanceSheet?.Evidence.Scope ?? parsed.IncomeStatement?.Evidence.Scope ?? "Chưa xác minh";
            int rank = SourceRank(incomingScope, sourceFile), previousRank = SourceRank(existing.Scope, existing.Source);
            int incomingVerified = parsed.BalanceSheet?.Evidence.Fields.Except(parsed.BalanceSheet.Evidence.UnverifiedFields).Count() ?? 0;
            bool preferred = existing.Source.Length == 0 || rank > previousRank || rank == previousRank
                && (incomingVerified > existing.FieldCount
                    || incomingVerified == existing.FieldCount && string.Compare(sourceFile, existing.Source, StringComparison.OrdinalIgnoreCase) >= 0);
            if (existing.FieldCount > 0 && incomingVerified == 0) preferred = false;
            if (existing.Source.Equals(sourceFile, StringComparison.OrdinalIgnoreCase)) preferred = true;
            if (preferred)
            {
                MarkMasterDirty();
                if (parsed.BalanceSheet != null) await _database.SaveBalanceSheetAsync(parsed.BalanceSheet, sourceFile);
                if (parsed.IncomeStatement != null) await _database.SaveIncomeStatementAsync(parsed.IncomeStatement, sourceFile);
                if (parsed.CashFlowStatement != null) await _database.SaveCashFlowAsync(parsed.CashFlowStatement, sourceFile);

                if (parsed.AuditReport != null) await _database.SaveAuditReportAsync(parsed.AuditReport);
                if (parsed.AuditorOpinion != null) await _database.SaveAuditorOpinionAsync(parsed.AuditorOpinion, sourceFile);

                await _database.UpsertPeriodStateAsync(
                    result.Ticker,
                    result.Period.Year,
                    result.Period.Quarter,
                    "PDF",
                    result.Period.ShortLabel,
                    isNew: true);

            }
            // A PDF containing only IS/CF must still be saved when the preferred balance PDF lacks those tables.
            if (!preferred && incomingScope == existing.Scope && incomingScope is "Hợp nhất" or "Riêng lẻ")
            {
                MarkMasterDirty();
                var saved = await _database.GetReportBatchAsync(result.Ticker);
                if (parsed.IncomeStatement?.Evidence.Fields.Count > 0 && !saved.IncomeStatements.Any(x => x.Year == result.Period.Year && x.Quarter == result.Period.Quarter && x.Evidence.Fields.Count > 0))
                    await _database.SaveIncomeStatementAsync(parsed.IncomeStatement, sourceFile);
                if (parsed.CashFlowStatement?.Evidence.Fields.Count > 0 && !saved.CashFlows.Any(x => x.Year == result.Period.Year && x.Quarter == result.Period.Quarter && x.Evidence.Fields.Count > 0))
                    await _database.SaveCashFlowAsync(parsed.CashFlowStatement, sourceFile);
            }
            var accepted = new List<FinancialSupplement>();
            var sourceContext = FinancialStatementSnapshot.Create(result.Ticker, result.Period.Year, result.Period.Quarter,
                parsed.BalanceSheet, parsed.IncomeStatement, parsed.CashFlowStatement, sourceFile);
            // Validation must not mutate the PDF's evidence before the database accepts the supplement.
            sourceContext.BalanceEvidence = System.Text.Json.JsonSerializer.Deserialize<StatementEvidence>(System.Text.Json.JsonSerializer.Serialize(sourceContext.BalanceEvidence))!;
            sourceContext.IncomeEvidence = System.Text.Json.JsonSerializer.Deserialize<StatementEvidence>(System.Text.Json.JsonSerializer.Serialize(sourceContext.IncomeEvidence))!;
            sourceContext.CashFlowEvidence = System.Text.Json.JsonSerializer.Deserialize<StatementEvidence>(System.Text.Json.JsonSerializer.Serialize(sourceContext.CashFlowEvidence))!;
            if (sourceResult != null)
                foreach (var candidate in sourceResult.VerifiedValues.Where(x => x.Ticker.Equals(result.Ticker, StringComparison.OrdinalIgnoreCase)
                    && x.Year == result.Period.Year && x.Quarter == result.Period.Quarter))
                {
                    if (FinancialSupplementMerger.Apply(sourceContext, candidate) != null) continue;
                    if (preferred)
                        try { await _database.SaveSupplementsAsync([candidate]); }
                        catch (ArgumentException) { continue; } // Conflict with another already verified source.
                    accepted.Add(candidate);
                }
            // Persisted manual confirmations also survive re-mapping the original PDF.
            accepted.AddRange((await _database.GetSupplementsAsync(result.Ticker)).Where(x => x.Year == result.Period.Year && x.Quarter == result.Period.Quarter));
            var merged = new ReportBatch { Ticker = result.Ticker };
            if (parsed.BalanceSheet != null) merged.BalanceSheets.Add(parsed.BalanceSheet);
            if (parsed.IncomeStatement != null) merged.IncomeStatements.Add(parsed.IncomeStatement);
            if (parsed.CashFlowStatement != null) merged.CashFlows.Add(parsed.CashFlowStatement);
            FinancialSupplementMerger.ApplyToBatch(merged, accepted);
            parsed.BalanceSheet = merged.BalanceSheets.FirstOrDefault();
            parsed.IncomeStatement = merged.IncomeStatements.FirstOrDefault();
            parsed.CashFlowStatement = merged.CashFlows.FirstOrDefault();
            result.BalanceSheet = parsed.BalanceSheet; result.IncomeStatement = parsed.IncomeStatement; result.CashFlowStatement = parsed.CashFlowStatement;
            var exportDir = _storageConfig.GetTickerExportsDirectory(result.Ticker, !result.Period.IsAnnual);
            Directory.CreateDirectory(exportDir);
            string excelPath = Path.Combine(exportDir, Path.GetFileNameWithoutExtension(pdfPath) + ".xlsx");
            var financialContext = FinancialStatementSnapshot.Create(result.Ticker, result.Period.Year, result.Period.Quarter,
                parsed.BalanceSheet, parsed.IncomeStatement, parsed.CashFlowStatement, sourceFile);
            var priorContext = (await _database.GetMarketSummaryItemsAsync(year: result.Period.Year - 1, ticker: result.Ticker))
                .FirstOrDefault(m => m.Quarter == result.Period.Quarter);
            await DataExporter.ExportTickerWorkbookAsync(result.Ticker, result.Period.Year,
                parsed.BalanceSheet, parsed.IncomeStatement, parsed.CashFlowStatement, null,
                parsed.AuditorOpinion, parsed.AuditReport, excelPath, financialContext, priorContext, parsed.SourcePages, document);

            if (preferred)
            {
                string canonical = Path.Combine(exportDir, $"{result.Ticker}_BCTC_{result.Period.FileSuffix}.xlsx");
                if (!canonical.Equals(excelPath, StringComparison.OrdinalIgnoreCase))
                { string staging = canonical + ".tmp"; File.Copy(excelPath, staging, true); File.Move(staging, canonical, true); }
            }
            result.Completeness = ExtractionCompleteness.Assess(parsed.BalanceSheet, parsed.IncomeStatement, parsed.CashFlowStatement);
            result.IsComplete = result.Completeness.IsComplete && document.CaptureComplete;
            // Keep a lossless source snapshot independently of the PDF so deletion never erases the evidence.
            string snapshot = Path.Combine(exportDir, Path.GetFileNameWithoutExtension(pdfPath) + ".trichxuat.json");
            string temporary = snapshot + ".tmp";
            await File.WriteAllTextAsync(temporary, System.Text.Json.JsonSerializer.Serialize(new
            {
                ParserVersion = CacheVersion, SourcePdf = sourceFile, SourceSha256 = sourceSha256, ExtractedAtUtc = DateTime.UtcNow,
                Completeness = result.Completeness, SourceChecks = sourceResult?.Messages, SourceError = sourceError, Data = parsed
            }, FinancialJsonOptions.Snapshot), cancellationToken);
            File.Move(temporary, snapshot, true);
            await _database.SaveDigitalizationArchiveAsync(sourceFile, result.Ticker, result.Period, result.IsComplete, excelPath, snapshot, CacheVersion);
            result.IsDigitalized = true;
            result.Message = $"Đã số hóa {result.Ticker} {result.Period.Label} từ {sourceFile}. {result.Completeness.Status}.";
            if (sourceResult != null) result.Message += $" Đối chiếu song song: {accepted.Count} ô bổ sung/xác nhận; " + string.Join("; ", sourceResult.Messages);
            if (sourceError != null) result.Message += " Nguồn ngoài chưa hoàn tất: " + sourceError;
            if (!preferred) result.Message += " Đã giữ nguồn ưu tiên trong dữ liệu tổng hợp; bản này lưu riêng để đối chiếu.";
            return result;
        }
        finally { periodGate.Release(); }
    }

    private static int SourceRank(string scope, string path)
    {
        int rank = scope == "Hợp nhất" ? 100 : scope == "Riêng lẻ" ? 50 : 0;
        string name = Path.GetFileName(path).ToUpperInvariant();
        if (name.Contains("KIEMTOAN")) rank += 20;
        else if (name.Contains("SOATXET")) rank += 10;
        return rank;
    }

    public void MarkMasterDirty()
    {
        Interlocked.Increment(ref _dataRevision);
        lock (_manifestLock)
        {
            Directory.CreateDirectory(_storageConfig.ExtractedDirectory);
            File.WriteAllText(Path.Combine(_storageConfig.ExtractedDirectory, "master_refresh_pending.txt"), "master|" + DateTime.UtcNow.ToString("O"));
        }
    }

    public async Task<bool> RefreshMasterWorkbookAsync(CancellationToken ct = default, bool retryPendingOnly = false)
    {
        await _masterGate.WaitAsync(ct);
        string pending = Path.Combine(_storageConfig.ExtractedDirectory, "master_refresh_pending.txt");
        string sourceFile = Path.Combine(_storageConfig.ExtractedDirectory, "BCTC_TongHop_ToanDanhMuc.xlsx");
        string stage = "master";
        int revision = Volatile.Read(ref _dataRevision);
        try
        {
            ct.ThrowIfCancellationRequested();
            bool desktopOnly = retryPendingOnly && File.Exists(pending) && File.Exists(sourceFile)
                && File.ReadAllText(pending).StartsWith("desktop|", StringComparison.Ordinal);
            if (!desktopOnly)
            {
                EnsureWritable(sourceFile);
                var rows = await Task.Run(() => _database.GetMarketSummaryItemsAsync(), ct).ConfigureAwait(false);
                await Task.Run(() => DataExporter.ExportMarketSummaryWorkbookAsync(rows, sourceFile), ct).ConfigureAwait(false);
            }
            stage = "desktop";
            if (!string.IsNullOrWhiteSpace(_storageConfig.DesktopExportDirectory))
            {
                Directory.CreateDirectory(_storageConfig.DesktopExportDirectory);
                string desktopFile = Path.Combine(_storageConfig.DesktopExportDirectory, Path.GetFileName(sourceFile));
                if (!Path.GetFullPath(desktopFile).Equals(Path.GetFullPath(sourceFile), StringComparison.OrdinalIgnoreCase))
                {
                    EnsureWritable(desktopFile);
                    string staging = desktopFile + ".tmp";
                    File.Copy(sourceFile, staging, true); File.Move(staging, desktopFile, true);
                }
            }
            lock (_manifestLock)
            {
                if (revision == Volatile.Read(ref _dataRevision)) { if (File.Exists(pending)) File.Delete(pending); }
                else File.WriteAllText(pending, "master|" + DateTime.UtcNow.ToString("O"));
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { Directory.CreateDirectory(_storageConfig.ExtractedDirectory); File.WriteAllText(pending, stage + "|" + DateTime.UtcNow.ToString("O")); }
            catch (Exception saveError) when (saveError is IOException or UnauthorizedAccessException) { }
            return false;
        }
        finally { _masterGate.Release(); }
    }

    private static void EnsureWritable(string path)
    {
        if (File.Exists(path)) { using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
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
