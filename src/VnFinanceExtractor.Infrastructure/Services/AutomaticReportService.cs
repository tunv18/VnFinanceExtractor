using VnFinanceExtractor.Core.Runtime;
using System.Collections.Concurrent;
using System.Threading.Channels;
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
    public List<ReportAcquisitionItem> AcquisitionItems { get; } = [];
    public PdfDigitalizeResult LocalFiles { get; set; } = new();
    public List<string> Messages { get; } = [];
}

/// <summary>
/// Pipeline tải và bóc tách BCTC tự động:
/// - Kiểm tra file PDF thực tế trên đĩa (tránh tải lại file đã có).
/// - Hỗ trợ TẢI NỐI TIẾP: khi tắt đi bật lại, tự động bỏ qua toàn bộ file đã tải và chỉ tải tiếp các file còn thiếu.
/// - Tải và số hóa độc lập với hàng đợi giới hạn; không giữ toàn bộ PDF trong RAM.
/// - Tự động số hóa và lưu trữ vào SQLite + tệp Excel tổng hợp.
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
                : FilingCalendar.AutomaticPeriods(asOf);
            var stamps = ReadStamps();
            var tickersList = customTickers == null ? SymbolUniverse.Load(_storage).Tickers
                : customTickers.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim().ToUpperInvariant()).Distinct().ToList();
            // Index names once for this run instead of enumerating each directory for every period.
            var expectedSet = expected.ToHashSet(); var tickerSet = tickersList.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var localPaths = new List<string>();
            var archived = await _db.GetArchivedPeriodsAsync(ct).ConfigureAwait(false);
            var local = await Task.Run(() => IndexLocalPdfs(ct, tickerSet, expectedSet, localPaths, archived), ct).ConfigureAwait(false);
            local.UnionWith(archived);
            int alreadyDownloaded = 0, totalEstimated = 0;
            var planItems = new List<(string Ticker, ReportPeriod[] Missing, string Key)>();
            foreach (string ticker in tickersList)
            {
                ct.ThrowIfCancellationRequested();
                var missing = expected.Where(p => !local.Contains((ticker, p))).ToArray();
                alreadyDownloaded += expected.Count - missing.Length;
                foreach (var period in expected)
                    Track(ticker, period, missing.Contains(period) ? "Chờ tìm nguồn" : archived.Contains((ticker, period)) ? "Đã lưu trữ số hóa" : "PDF đã có — chờ kiểm tra",
                        detail: missing.Contains(period) ? "Chưa có PDF hoặc lưu trữ đủ điều kiện; chưa xác nhận nguồn đã công bố." : "Bỏ qua tải lại; theo dõi số hóa riêng.");
                if (missing.Length == 0) continue;
                string key = ticker + ":" + string.Join(',', missing.Select(p => p.Code));
                if (!manualPreset.HasValue && stamps.TryGetValue(key, out var next) && next > asOf)
                {
                    foreach (var period in missing) Track(ticker, period, "Chờ lịch quét", detail: $"Quét lại sau {next:dd/MM/yyyy HH:mm} (giờ Việt Nam); Cập nhật thủ công để kiểm tra ngay.");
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
            var localProgress = new CallbackProgress<(int Processed, string Status)>(p => { Interlocked.Exchange(ref localProcessed, p.Processed); Publish(p.Status); });
            var localFileProgress = new CallbackProgress<PdfDigitalizeResult>(file =>
            {
                if (file.IsDigitalized) Interlocked.Increment(ref localDigitized);
                var metadata = new PdfExtractionResult(); PdfFinancialParser.DetectMetadataFromFileName(file.FilePath, metadata);
                if (metadata.DetectedYear >= 2000 && tickerSet.Contains(metadata.DetectedTicker))
                    Track(metadata.DetectedTicker, new(metadata.DetectedYear, metadata.DetectedQuarter), file.IsCached ? "Đã số hóa (bộ nhớ đệm)" : file.IsComplete ? "Số hóa — đủ mô hình" : file.IsDigitalized ? "Số hóa — cần đối chiếu" : "Lỗi số hóa", file.FilePath, file.Message);
                Publish(file.Message);
            });
            var stampsLock = new object();
            var queue = Channel.CreateBounded<(string Ticker, ReportPeriod Period, string Path)>(new BoundedChannelOptions(Math.Clamp(totalEstimated, 8, 100000))
            { FullMode = BoundedChannelFullMode.Wait, SingleWriter = false, SingleReader = false });
            // Queue contains paths, never PDF bytes. Capacity covers the finite download plan so slow OCR
            // does not stall the network after the first eight downloaded files.
            // Local 20 GB archives cannot delay discovery/download of missing reports.
            var localConversion = manualPreset.HasValue
                ? Task.Run(() => _digitalizer.ProcessAllDownloadsAsync(ct, refreshMaster: false, files: localPaths, progress: localProgress, fileProgress: localFileProgress), ct)
                : Task.FromResult(new PdfDigitalizeResult { Message = "Lượt tự động chỉ số hóa PDF tải mới; PDF cũ dùng Quét thư mục khi cần." });
            var consumers = Enumerable.Range(0, ProcessingParallelism.Current.PdfWorkers).Select(async _ =>
            {
                await foreach (var item in queue.Reader.ReadAllAsync(ct))
                {
                    try
                    {
                        var converted = await _digitalizer.DigitalizeFileAsync(item.Path, ct);
                        Track(item.Ticker, item.Period, converted.IsCached ? "Đã số hóa (bộ nhớ đệm)" : converted.IsComplete ? "Số hóa — đủ mô hình" : converted.IsDigitalized ? "Số hóa — cần đối chiếu" : "Lỗi số hóa",
                                item.Path, converted.Message);
                        if (converted.IsDigitalized)
                        { Interlocked.Increment(ref convertedFiles); if (converted.IsComplete) Interlocked.Increment(ref completeFiles); else Interlocked.Increment(ref partialFiles); }
                        if (!converted.IsCached && messages.Count < 200) messages.Enqueue(converted.Message);
                        if (!converted.IsDigitalized && !converted.IsCached && !converted.IsScanned)
                            failedTickers.TryAdd(item.Ticker, 0);
                        Publish($"[{item.Ticker}] Số hóa xong; tiếp tục xử lý các file còn lại.");
                        progress?.Report((Volatile.Read(ref downloadedFiles), Math.Max(1, totalEstimated),
                            $"[{item.Ticker}] Đã tải {downloadedFiles}, số hóa mới {convertedFiles} PDF; tải và số hóa chạy song song."));
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
                    {
                        failedTickers.TryAdd(item.Ticker, 0);
                        Track(item.Ticker, item.Period, "Lỗi số hóa", item.Path, ex.Message);
                        if (messages.Count < 200) messages.Enqueue($"[{item.Ticker}] Số hóa: {ex.Message}");
                    }
                }
            }).ToArray();
            var producer = ProduceAsync();
            await Task.WhenAll(consumers.Append(producer).Append(localConversion).Select(GuardAsync));
            async Task GuardAsync(Task work)
            {
                try { await work; }
                catch { pipeline.Cancel(); throw; }
            }
            result.LocalFiles = await localConversion;
            Interlocked.Exchange(ref localDigitized, result.LocalFiles.DigitalizedCount);
            Publish($"Hoàn tất lượt chạy: còn {Math.Max(0, expected.Count * tickersList.Count - alreadyDownloaded - availableFiles)} kỳ chưa có đủ bảng dữ liệu/PDF/lưu trữ.");
            result.CheckedTickers = checkedTickers;
            result.DownloadedFiles = downloadedFiles;
            result.ConvertedFiles = convertedFiles + result.LocalFiles.DigitalizedCount;
            result.CompleteFiles = completeFiles + result.LocalFiles.CompleteCount;
            result.PartialFiles = partialFiles + result.LocalFiles.PartialCount;
            result.PendingPdfFiles = Math.Max(0, expected.Count * tickersList.Count - alreadyDownloaded - availableFiles);
            result.MissingPeriods = result.PendingPdfFiles;
            result.StructuredPeriods = structuredPeriods;
            result.AcquisitionItems.AddRange(acquisition.Values.OrderBy(x => x.Ticker).ThenByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey));
            result.FailedTickers = failedTickers.Count;
            result.Messages.AddRange(messages);
            SaveStamps(stamps);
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
                                    foreach (var period in data.Covered) Track(ticker, period, "Đã có 3 bảng nguồn — cần xác minh", "VNDIRECT", "Đã lưu đủ ba bảng nguồn. Không tải PDF lại; đầu vào chưa xác minh không dùng tính chỉ số.");
                                    missing = missing.Except(data.Covered).ToArray();
                                    if (!data.DiscoveryComplete)
                                    {
                                        failedTickers.TryAdd(ticker, 0);
                                        foreach (var period in missing) Track(ticker, period, "Nguồn bảng chưa quét xong", detail: "Đã giữ phần nhận được; chưa tự chuyển lịch sử chưa xác minh sang tải hàng loạt PDF. Thử cập nhật lại để tải tiếp.");
                                        lock (stampsLock) stamps[key] = asOf.AddHours(1);
                                        return;
                                    }
                                    Publish($"[{ticker}] Đã lấy {data.Covered.Count} kỳ từ bảng dữ liệu; chỉ tìm PDF cho {missing.Length} kỳ còn thiếu bảng.");
                                    if (missing.Length == 0) { lock (stampsLock) stamps[key] = asOf.Add(FilingCalendar.AutoScanInterval(asOf)); return; }
                                }
                                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException or TaskCanceledException)
                                {
                                    messages.Enqueue($"[{ticker}] Nguồn bảng: {ex.Message}; chưa xác minh kỳ thiếu, giữ trạng thái lỗi để thử lại, không tự tải hàng loạt PDF.");
                                    failedTickers.TryAdd(ticker, 0);
                                    foreach (var period in missing) Track(ticker, period, "Lỗi nguồn bảng — chờ thử lại", detail: ex.Message);
                                    lock (stampsLock) stamps[key] = asOf.AddHours(1);
                                    return;
                                }
                            }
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
                                    Track(ticker, report.Period, "Đã tải — chờ số hóa", report.Url.ToString(), path);
                                    Interlocked.Increment(ref availableFiles);
                                    Publish($"[{ticker}] Đã nhận đủ PDF {report.Period.Label}; đang chờ số hóa.");
                                    await queue.Writer.WriteAsync((ticker, report.Period, path), token);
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
                            lock (stampsLock) stamps[key] = asOf.Add(failedTickers.ContainsKey(ticker)
                                ? TimeSpan.FromHours(1) : FilingCalendar.AutoScanInterval(asOf));
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
                        {
                            failedTickers.TryAdd(ticker, 0);
                            foreach (var period in missing.Where(p => !reportsAvailable(p))) Track(ticker, period, "Lỗi tìm nguồn", detail: ex.Message);
                            bool reportsAvailable(ReportPeriod p) => acquisition.TryGetValue((ticker, p), out var row) && row.Status.StartsWith("Đã");
                            if (messages.Count < 200) messages.Enqueue($"[{ticker}] {ex.Message}");
                            lock (stampsLock) stamps[key] = asOf.AddHours(1);
                        }
                    });
                }
                finally { discoveryComplete = true; Publish("Đã kết thúc lượt rà/tải; đang hoàn tất hàng đợi số hóa."); queue.Writer.TryComplete(); }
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
                    foreach (var row in acquisition.Values.Where(x => x.Status is "Chờ tìm nguồn" or "Đang tìm nguồn" or "Đang tải PDF" or "Đã tải — chờ số hóa"))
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
