using VnFinanceExtractor.Core.Runtime;
using System.Collections.Concurrent;
using System.Text.Json;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Services;

public sealed record AutomaticReportProgress(long Sequence, int Existing, int FoundFiles, int AvailableFiles, int Downloaded,
    int Digitized, int LocalProcessed, int LocalTotal, int FailedTickers, int TargetPeriods, bool DiscoveryComplete, string Status, int StructuredPeriods = 0);

public sealed record ReportAcquisitionItem(string Ticker, int Year, int Quarter, string Period, string Status, string Source, string Detail, DateTime UpdatedAt);

public sealed class AutomaticReportResult
{
    public int CheckedTickers { get; set; }
    public int DownloadedFiles { get; set; }
    public int ConvertedFiles { get; set; }
    public int CompleteFiles { get; set; }
    public int PartialFiles { get; set; }
    public int PendingPdfFiles { get; set; }
    public int FailedTickers { get; set; }
    public int MissingPeriods { get; set; }
    public int StructuredPeriods { get; set; }
    public int PendingManualPdfFiles { get; set; }
    public List<ReportAcquisitionItem> AcquisitionItems { get; } = [];
    public PdfDigitalizeResult LocalFiles { get; set; } = new();
    public List<string> Messages { get; } = [];
}

/// <summary>
/// Cập nhật bảng BCTC thông minh; PDF chỉ tải bù và chờ số hóa thủ công:
/// - Kiểm tra file PDF thực tế trên đĩa (tránh tải lại file đã có).
/// - Hỗ trợ TẢI NỐI TIẾP: khi tắt đi bật lại, tự động bỏ qua toàn bộ file đã tải và chỉ tải tiếp các file còn thiếu.
/// - Tải stream có giới hạn đồng thời; không giữ toàn bộ PDF trong RAM.
/// - Lưu bảng nguồn vào SQLite/Excel; không tự khởi chạy PDF/OCR.
/// </summary>
public sealed class AutomaticReportService
{
    private sealed class CallbackProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
    public IProgress<AutomaticReportProgress>? LiveProgress { get; set; }
    public IProgress<ReportAcquisitionItem>? PeriodProgress { get; set; }
    public StructuredStatementService? StructuredStatements { get; set; }
    public string AcquisitionReportPath => Path.Combine(_storage.BaseDirectory, "last_report_acquisition.json");
    private long _progressSequence;
    private readonly StorageConfig _storage;
    private readonly SqliteDatabase _db;
    private readonly PdfDigitalizer _digitalizer;
    private readonly IReportPdfSource _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private sealed record RetryState(string Targets, int Misses, DateTime NextCheckAt);
    public DateTime? NextScheduledCheck { get; private set; }
    private string RetryPath => Path.Combine(_storage.BaseDirectory, "smart_scan_state.json");
    private string StampPath => Path.Combine(_storage.BaseDirectory, "pdf_scan_state.json");

    public AutomaticReportService(StorageConfig storage, SqliteDatabase db, PdfDigitalizer digitalizer, IReportPdfSource source)
        => (_storage, _db, _digitalizer, _source) = (storage, db, digitalizer, source);

    public async Task<AutomaticReportResult> RunAsync(
        DateTime asOf,
        DownloadPreset? manualPreset = null,
        IEnumerable<string>? customTickers = null,
        IProgress<(int Downloaded, int Total, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        using var pipeline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ct = pipeline.Token;
        Action<DownloadTransfer>? transferHandler = null;
        var acquisition = new ConcurrentDictionary<(string Ticker, ReportPeriod Period), ReportAcquisitionItem>();
        void Track(string ticker, ReportPeriod period, string status, string source = "", string detail = "")
        {
            var row = new ReportAcquisitionItem(ticker, period.Year, period.Quarter, period.Label, status, source, detail, DateTime.UtcNow);
            acquisition[(ticker, period)] = row;
            PeriodProgress?.Report(row);
        }
        try
        {
            var result = new AutomaticReportResult();
            var expected = manualPreset.HasValue
                ? ReportBatchDownloader.BuildPlan(manualPreset.Value, asOf).Periods
                : AdaptiveReportPlanner.CurrentTargets(asOf);
            var stamps = ReadStamps();
            Dictionary<string, RetryState> retryStates;
            try { retryStates = File.Exists(RetryPath) ? JsonSerializer.Deserialize<Dictionary<string, RetryState>>(await File.ReadAllTextAsync(RetryPath, ct)) ?? [] : []; }
            catch (Exception ex) when (ex is IOException or JsonException) { retryStates = []; }
            string targetSignature = string.Join(',', expected.Select(p => p.Code));
            var scheduleGate = new object();
            void Schedule(string ticker, string key, bool complete, bool failed = false)
            {
                lock (scheduleGate)
                {
                    int misses = complete ? 0 : (retryStates.TryGetValue(ticker, out var old) && old.Targets == targetSignature ? old.Misses + 1 : 1);
                    DateTime next = complete ? AdaptiveReportPlanner.NextReportingWindow(asOf) : asOf.Add(AdaptiveReportPlanner.RetryDelay(asOf, misses, failed));
                    retryStates[ticker] = new(targetSignature, misses, next); stamps[key] = next;
                }
            }
            var tickersList = customTickers == null ? SymbolUniverse.Load(_storage).Tickers
                : customTickers.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim().ToUpperInvariant()).Distinct().ToList();
            // Index names once for this run instead of enumerating each directory for every period.
            var expectedSet = expected.ToHashSet(); var tickerSet = tickersList.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var localPaths = new List<string>();
            var archived = await _db.GetArchivedPeriodsAsync(ct).ConfigureAwait(false);
            _ = await Task.Run(() => IndexLocalPdfs(ct, tickerSet, expectedSet, localPaths, archived), ct).ConfigureAwait(false);
            var local = new HashSet<(string Ticker, ReportPeriod Period)>(archived);
            var localPdfPaths = new Dictionary<(string Ticker, ReportPeriod Period), string>();
            foreach (string path in localPaths)
            {
                var metadata = new PdfExtractionResult(); PdfFinancialParser.DetectMetadataFromFileName(path, metadata);
                localPdfPaths.TryAdd((metadata.DetectedTicker, new(metadata.DetectedYear, metadata.DetectedQuarter)), path);
            }
            foreach (string ticker in tickersList)
                foreach (var row in await _db.GetMarketSummaryItemsAsync(ticker: ticker))
                    if (AdaptiveReportPlanner.HasSourceData(row)) local.Add((ticker, new(row.Year, row.Quarter)));
            var readyData = new HashSet<(string Ticker, ReportPeriod Period)>(local);
            if (!manualPreset.HasValue) local.UnionWith(localPdfPaths.Keys);
            int alreadyDownloaded = 0, totalEstimated = 0;
            var planItems = new List<(string Ticker, ReportPeriod[] Missing, string Key)>();
            foreach (string ticker in tickersList)
            {
                ct.ThrowIfCancellationRequested();
                var missing = expected.Where(p => manualPreset.HasValue || !local.Contains((ticker, p))).ToArray();
                alreadyDownloaded += expected.Count - missing.Length;
                foreach (var period in expected)
                    Track(ticker, period, missing.Contains(period) ? "Chờ tìm nguồn" : readyData.Contains((ticker, period)) ? "Đã có BCTC — chờ kỳ tiếp theo" : "PDF có sẵn — chờ số hóa thủ công",
                        detail: missing.Contains(period) ? "Chưa có PDF hoặc lưu trữ đủ điều kiện; chưa xác nhận nguồn đã công bố." : "Bỏ qua tải lại; theo dõi số hóa riêng.");
                if (missing.Length == 0)
                {
                    if (!manualPreset.HasValue) Schedule(ticker, ticker + ":ready", complete: true);
                    continue;
                }
                string key = ticker + ":" + string.Join(',', missing.Select(p => p.Code));
                if (!manualPreset.HasValue && retryStates.TryGetValue(ticker, out var state) && state.Targets == targetSignature && state.NextCheckAt > asOf)
                {
                    foreach (var period in missing) Track(ticker, period, "Chờ lịch quét", detail: $"Quét lại sau {state.NextCheckAt:dd/MM/yyyy HH:mm} (giờ Việt Nam); Cập nhật thủ công để kiểm tra ngay.");
                    continue;
                }
                planItems.Add((ticker, missing, key));
                totalEstimated += missing.Length;
            }

            int checkedTickers = 0, downloadedFiles = 0, convertedFiles = 0, completeFiles = 0, partialFiles = 0, availableFiles = 0;
            var messages = new ConcurrentQueue<string>();
            var failedTickers = new ConcurrentDictionary<string, byte>();
            int foundFiles = 0, localProcessed = 0, localDigitized = 0, structuredPeriods = 0;
            bool discoveryComplete = false;
            void Publish(string status)
            {
                LiveProgress?.Report(new(Interlocked.Increment(ref _progressSequence), alreadyDownloaded,
                    Volatile.Read(ref foundFiles), Volatile.Read(ref availableFiles), Volatile.Read(ref downloadedFiles),
                    Volatile.Read(ref convertedFiles) + Volatile.Read(ref localDigitized), Volatile.Read(ref localProcessed), localPaths.Count, failedTickers.Count,
                    expected.Count * tickersList.Count, discoveryComplete, status, Volatile.Read(ref structuredPeriods)));
            }
            transferHandler = transfer => Publish($"{(transfer.Resuming ? "Tải tiếp" : "Đang tải")} {transfer.Ticker}: {transfer.Bytes / 1048576d:N1}/{(transfer.TotalBytes.HasValue ? (transfer.TotalBytes.Value / 1048576d).ToString("N1") : "?")} MiB");
            if (_source is IDownloadProgressSource transfers) transfers.TransferProgress += transferHandler;
            Publish("Đang rà danh sách PDF từ nguồn…");
            var localConversion = Task.FromResult(new PdfDigitalizeResult { Message = "Số hóa PDF chạy thủ công trên tab Số hóa PDF." });
            Task<ReportPeriod[]> QueueExistingPdfs(string ticker, ReportPeriod[] missing, CancellationToken token)
            {
                var queued = new HashSet<ReportPeriod>();
                foreach (var period in missing)
                    if (localPdfPaths.TryGetValue((ticker, period), out string? path))
                    {
                        token.ThrowIfCancellationRequested();
                        Interlocked.Increment(ref foundFiles); Interlocked.Increment(ref availableFiles);
                        Track(ticker, period, "PDF có sẵn — chờ số hóa thủ công", path, "Mở tab Số hóa PDF để đọc ba bảng, thuyết minh và ý kiến kiểm toán.");
                        queued.Add(period);
                    }
                return Task.FromResult(missing.Except(queued).ToArray());
            }
            var producer = ProduceAsync();
            await producer;
            result.LocalFiles = await localConversion;
            Interlocked.Exchange(ref localDigitized, result.LocalFiles.DigitalizedCount);
            Publish($"Hoàn tất lượt chạy: còn {Math.Max(0, expected.Count * tickersList.Count - alreadyDownloaded - availableFiles)} kỳ chưa có đủ bảng dữ liệu/PDF/lưu trữ.");
            result.CheckedTickers = checkedTickers;
            result.DownloadedFiles = downloadedFiles;
            result.ConvertedFiles = convertedFiles + result.LocalFiles.DigitalizedCount;
            result.CompleteFiles = completeFiles + result.LocalFiles.CompleteCount;
            result.PartialFiles = partialFiles + result.LocalFiles.PartialCount;
            result.PendingPdfFiles = Math.Max(0, expected.Count * tickersList.Count - alreadyDownloaded - availableFiles);
            result.PendingManualPdfFiles = acquisition.Values.Count(x => x.Status.Contains("số hóa thủ công"));
            result.MissingPeriods = result.PendingPdfFiles + result.PendingManualPdfFiles;
            result.StructuredPeriods = structuredPeriods;
            result.AcquisitionItems.AddRange(acquisition.Values.OrderBy(x => x.Ticker).ThenByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey));
            result.FailedTickers = failedTickers.Count;
            result.Messages.AddRange(messages);
            SaveStamps(stamps);
            NextScheduledCheck = retryStates.Keys.Any(tickerSet.Contains) ? retryStates.Where(x => tickerSet.Contains(x.Key)).Min(x => x.Value.NextCheckAt) : AdaptiveReportPlanner.NextReportingWindow(asOf);
            Directory.CreateDirectory(_storage.BaseDirectory);
            string retryTemporary = RetryPath + ".tmp";
            await File.WriteAllTextAsync(retryTemporary, JsonSerializer.Serialize(retryStates), ct); File.Move(retryTemporary, RetryPath, true);
            if (result.StructuredPeriods > 0 || result.ConvertedFiles + result.LocalFiles.DigitalizedCount > 0
                || File.Exists(Path.Combine(_storage.ExtractedDirectory, "master_refresh_pending.txt")))
                if (!await _digitalizer.RefreshMasterWorkbookAsync(ct))
                    result.Messages.Add("File tổng hợp chưa ghi được; sẽ thử lại ở lượt quét sau.");
            if (planItems.Count == 0)
                progress?.Report((alreadyDownloaded, alreadyDownloaded,
                    $"Đã có {alreadyDownloaded:N0} kỳ bằng PDF hoặc bản số hóa đủ điều kiện; không tải lại. {result.LocalFiles.Message}"));

            async Task ProduceAsync()
            {
                try
                {
                    await Parallel.ForEachAsync(planItems, new ParallelOptions
                    { MaxDegreeOfParallelism = ProcessingParallelism.Current.DownloadWorkers, CancellationToken = ct }, async (item, token) =>
                    {
                        var (ticker, missing, key) = item;
                        int currentChecked = Interlocked.Increment(ref checkedTickers);
                        try
                        {
                            progress?.Report((Volatile.Read(ref downloadedFiles), Math.Max(1, totalEstimated),
                                $"[{ticker}] Tìm {missing.Length} kỳ còn thiếu ({currentChecked}/{planItems.Count} mã)…"));
                            foreach (var period in missing) Track(ticker, period, "Đang lấy bảng dữ liệu");
                            if (StructuredStatements != null)
                            {
                                try
                                {
                                    var data = await StructuredStatements.UpdateAsync(ticker, missing, token);
                                    foreach (var message in data.Messages) messages.Enqueue($"[{ticker}] {message}");
                                    Interlocked.Add(ref structuredPeriods, data.Covered.Count);
                                    Interlocked.Add(ref foundFiles, data.Covered.Count); Interlocked.Add(ref availableFiles, data.Covered.Count);
                                    foreach (var period in data.Covered) Track(ticker, period, "Đã có 3 bảng nguồn — kiểm định theo ô", "CafeF / VNDIRECT", "Đã lưu đủ ba bảng nguồn. Không tải PDF lại; đầu vào chưa xác minh không dùng tính chỉ số.");
                                    missing = missing.Except(data.Covered).ToArray();
                                    if (!data.DiscoveryComplete)
                                    {
                                        failedTickers.TryAdd(ticker, 0);
                                        missing = await QueueExistingPdfs(ticker, missing, token);
                                        foreach (var period in missing) Track(ticker, period, "Nguồn bảng chưa quét xong", detail: "Đã giữ phần nhận được; chưa tự chuyển lịch sử chưa xác minh sang tải hàng loạt PDF. Thử cập nhật lại để tải tiếp.");
                                        Schedule(ticker, key, complete: false, failed: true);
                                        return;
                                    }
                                    Publish($"[{ticker}] Đã lấy {data.Covered.Count} kỳ từ bảng dữ liệu; chỉ tìm PDF cho {missing.Length} kỳ còn thiếu bảng.");
                                    if (missing.Length == 0) { Schedule(ticker, key, complete: true); return; }
                                }
                                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException or TaskCanceledException)
                                {
                                    messages.Enqueue($"[{ticker}] Nguồn bảng: {ex.Message}; chưa xác minh kỳ thiếu, giữ trạng thái lỗi để thử lại, không tự tải hàng loạt PDF.");
                                    failedTickers.TryAdd(ticker, 0);
                                    missing = await QueueExistingPdfs(ticker, missing, token);
                                    foreach (var period in missing) Track(ticker, period, "Lỗi nguồn bảng — chờ thử lại", detail: ex.Message);
                                    Schedule(ticker, key, complete: false, failed: true);
                                    return;
                                }
                            }
                            var alreadyStored = missing.Where(p => local.Contains((ticker, p))).ToArray();
                            foreach (var period in alreadyStored)
                            {
                                Interlocked.Increment(ref foundFiles); Interlocked.Increment(ref availableFiles);
                                Track(ticker, period, "Đã có dữ liệu/lưu trữ — giữ bản hiện có", detail: "Nguồn chưa có bảng thay thế đáng tin cậy; giữ dữ liệu đã lưu, không tải PDF lại.");
                            }
                            missing = missing.Except(alreadyStored).ToArray();
                            missing = await QueueExistingPdfs(ticker, missing, token);
                            if (missing.Length == 0) { Schedule(ticker, key, complete: false); return; }
                            foreach (var period in missing) Track(ticker, period, "Đang tìm PDF bù bảng thiếu");
                            var reports = await _source.FindAsync(ticker, missing, token);
                            var discoveryWarnings = _source is IReportDiscoveryDiagnostics diagnostics ? diagnostics.GetDiscoveryWarnings(ticker) : [];
                            foreach (var warning in discoveryWarnings) messages.Enqueue($"[{ticker}] {warning}");
                            var selected = reports.Where(r => r.Ticker.Equals(ticker, StringComparison.OrdinalIgnoreCase) && missing.Contains(r.Period))
                                .GroupBy(r => r.Period).Select(g => g.OrderByDescending(r => r.Priority).ThenByDescending(r => r.PublishedAt).First()).ToArray();
                            foreach (var period in missing.Where(p => !selected.Any(r => r.Period == p)))
                                Track(ticker, period, discoveryWarnings.Count > 0 ? "Chưa xác minh — lỗi nguồn" : "Chưa tìm thấy trên nguồn", detail:
                                    discoveryWarnings.Count > 0 ? string.Join("; ", discoveryWarnings) : "CafeF chưa trả PDF phù hợp kỳ yêu cầu; không thay bằng số 0, không đổi thành kỳ khác.");
                            Interlocked.Add(ref foundFiles, selected.Length);
                            Publish($"[{ticker}] Tìm được {selected.Length}/{missing.Length} PDF còn thiếu.");
                            foreach (var report in selected)
                            {
                                token.ThrowIfCancellationRequested();
                                string dir = _storage.GetTickerDownloadsDirectory(ticker, !report.Period.IsAnnual);
                                string typeLabel = report.ReportType switch
                                {
                                    "HK" => "HopNhat_KiemToan", "HS" => "HopNhat_SoatXet", "H" => "HopNhat",
                                    "MK" => "CongTyMe_KiemToan", "MS" => "CongTyMe_SoatXet", "M" => "CongTyMe", _ => "ChuaXacMinh"
                                };
                                string path = Path.Combine(dir, $"{ticker}_BCTC_{report.Period.FileSuffix}_{typeLabel}.pdf");
                                try
                                {
                                    if (!PdfFileValidation.IsComplete(path))
                                    {
                                        Track(ticker, report.Period, "Đang tải PDF", report.Url.ToString());
                                        await _source.DownloadAsync(report, path, token);
                                        Interlocked.Increment(ref downloadedFiles);
                                        messages.Enqueue($"[Tải BCTC] {ticker}: Đã tải {report.Period.Label} ({Path.GetFileName(path)})");
                                    }
                                    Track(ticker, report.Period, "PDF đã tải — chờ số hóa thủ công", report.Url.ToString(), path);
                                    Interlocked.Increment(ref availableFiles);
                                    Publish($"[{ticker}] Đã nhận đủ PDF {report.Period.Label}; chờ số hóa thủ công trên tab PDF.");
                                    progress?.Report((Volatile.Read(ref downloadedFiles), Math.Max(1, totalEstimated),
                                        $"[{ticker}] Đã tải {report.Period.Label}; đang tiếp tục tải các kỳ khác."));
                                }
                                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                                catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException)
                                {
                                    failedTickers.TryAdd(ticker, 0);
                                    Track(ticker, report.Period, "Lỗi tải", report.Url.ToString(), ex.Message);
                                    if (messages.Count < 200) messages.Enqueue($"[{ticker}] {report.Period.Label}: {ex.Message}");
                                }
                            }
                            if (reports.Count == 0 && messages.Count < 200) messages.Enqueue($"[{ticker}] Chưa tìm thấy PDF cho {missing.Length} kỳ yêu cầu; không kết luận đã đủ BCTC.");
                            Schedule(ticker, key, complete: false, failed: failedTickers.ContainsKey(ticker));
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
                        {
                            failedTickers.TryAdd(ticker, 0);
                            foreach (var period in missing.Where(p => !reportsAvailable(p))) Track(ticker, period, "Lỗi tìm nguồn", detail: ex.Message);
                            bool reportsAvailable(ReportPeriod p) => acquisition.TryGetValue((ticker, p), out var row) && row.Status.StartsWith("Đã");
                            if (messages.Count < 200) messages.Enqueue($"[{ticker}] {ex.Message}");
                            Schedule(ticker, key, complete: false, failed: true);
                        }
                    });
                }
                finally { discoveryComplete = true; Publish("Đã kết thúc cập nhật nguồn; PDF chờ người dùng chạy số hóa.");  }
            }
            return result;
        }
        finally
        {
            if (transferHandler != null && _source is IDownloadProgressSource transfers) transfers.TransferProgress -= transferHandler;
            try
            {
                if (acquisition.Count > 0)
                {
                    foreach (var row in acquisition.Values.Where(x => x.Status is "Chờ tìm nguồn" or "Đang tìm nguồn" or "Đang lấy bảng dữ liệu" or "Đang tìm PDF bù bảng thiếu" or "Đang tải PDF" or "Đã tải — chờ số hóa"))
                        Track(row.Ticker, new(row.Year, row.Quarter), ct.IsCancellationRequested ? "Đã dừng — cần tiếp tục" : "Chưa hoàn tất", row.Source, row.Status + "; " + row.Detail);
                    string temporary = AcquisitionReportPath + ".tmp";
                    Directory.CreateDirectory(Path.GetDirectoryName(AcquisitionReportPath)!);
                    await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(acquisition.Values.OrderBy(x => x.Ticker)
                        .ThenByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey), new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(temporary, AcquisitionReportPath, true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { progress?.Report((0, 0, "Không ghi được lịch sử kỳ tải: " + ex.Message)); }
            finally { _gate.Release(); }
        }
    }

    private HashSet<(string Ticker, ReportPeriod Period)> IndexLocalPdfs(CancellationToken ct, HashSet<string> tickers, HashSet<ReportPeriod> periods, List<string> paths, HashSet<(string Ticker, ReportPeriod Period)> archived)
    {
        var index = new HashSet<(string, ReportPeriod)>();
        foreach (string pdf in _storage.EnumeratePdfFiles())
        {
            ct.ThrowIfCancellationRequested();
            var metadata = new PdfExtractionResult();
            PdfFinancialParser.DetectMetadataFromFileName(pdf, metadata);
            if (metadata.DetectedYear < 2000 || !tickers.Contains(metadata.DetectedTicker)) continue;
            var period = new ReportPeriod(metadata.DetectedYear, metadata.DetectedQuarter);
            if (!periods.Contains(period)) continue;
            if (archived.Contains((metadata.DetectedTicker, period))) { index.Add((metadata.DetectedTicker, period)); continue; }
            string name = PdfFinancialParser.RemoveDiacritics(Path.GetFileName(pdf)).ToUpperInvariant().Replace('_', ' ');
            if (!name.Contains("BCTC") && !name.Contains("BAO CAO TAI CHINH")) continue;
            if (PdfFileValidation.IsComplete(pdf)) { index.Add((metadata.DetectedTicker, period)); paths.Add(pdf); }
        }
        return index;
    }

    private Dictionary<string, DateTime> ReadStamps()
    {
        try { return File.Exists(StampPath) ? JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(StampPath)) ?? [] : []; }
        catch (JsonException) { return []; }
    }

    private void SaveStamps(Dictionary<string, DateTime> stamps)
    {
        try
        {
            Directory.CreateDirectory(_storage.BaseDirectory);
            string temp = StampPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(stamps));
            File.Move(temp, StampPath, true);
        }
        catch
        {
            // Bỏ qua lỗi ghi stamp nếu đang bận
        }
    }
}
