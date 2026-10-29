using System.Collections.Concurrent;
using System.Text.Json;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Runtime;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Services;

// Legacy field names remain for source compatibility; file/OCR counters are always zero in this table updater.
public sealed record AutomaticReportProgress(long Sequence, int Existing, int FoundFiles, int AvailableFiles, int Downloaded,
    int Digitized, int LocalProcessed, int LocalTotal, int FailedTickers, int TargetPeriods, bool DiscoveryComplete, string Status,
    int StructuredPeriods = 0, bool Finished = false, int ReceivedPeriods = 0);
public sealed record ReportAcquisitionItem(string Ticker, int Year, int Quarter, string Period, string Status, string Source, string Detail, DateTime UpdatedAt);
public sealed class AutomaticReportResult
{
    public int CheckedTickers { get; set; }
    public int StructuredPeriods { get; set; }
    public int ReceivedPeriods { get; set; }
    public int AvailablePeriods { get; set; }
    public int TargetPeriods { get; set; }
    public int MissingPeriods { get; set; }
    public int FailedTickers { get; set; }
    public bool DiscoveryComplete { get; set; }
    public List<ReportAcquisitionItem> AcquisitionItems { get; } = [];
    public List<string> Messages { get; } = [];
    public int DownloadedFiles { get; set; }
    public int ConvertedFiles { get; set; }
    public int CompleteFiles { get; set; }
    public int PartialFiles { get; set; }
    public int PendingPdfFiles { get; set; }
    public int PendingManualPdfFiles { get; set; }
    public PdfDigitalizeResult LocalFiles { get; set; } = new();
}

/// <summary>Table-only CafeF/VNDIRECT updates. Document acquisition and OCR belong to the user's separate manual workflow.</summary>
public sealed class AutomaticReportService
{
    public IProgress<AutomaticReportProgress>? LiveProgress { get; set; }
    public IProgress<ReportAcquisitionItem>? PeriodProgress { get; set; }
    public StructuredStatementService? StructuredStatements { get; set; }
    public string AcquisitionReportPath => Path.Combine(_storage.BaseDirectory, "last_report_acquisition.json");
    public string AcquisitionReportBinPath => Path.Combine(_storage.BaseDirectory, "last_report_acquisition.bin");
    public DateTime? NextScheduledCheck { get; private set; }
    private readonly StorageConfig _storage;
    private readonly SqliteDatabase _db;
    // This existing coordinator supplies period locks and master-workbook export only. No digitization method is called.
    private readonly PdfDigitalizer _exports;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _sequence;
    private sealed record RetryState(string Targets, int Misses, DateTime NextCheckAt);
    private string RetryPath => Path.Combine(_storage.BaseDirectory, "table_scan_state.json");
    private string RetryBinPath => Path.Combine(_storage.BaseDirectory, "table_scan_state.bin");

    public AutomaticReportService(StorageConfig storage, SqliteDatabase db, PdfDigitalizer exports)
        => (_storage, _db, _exports) = (storage, db, exports);
    [Obsolete("Document source is ignored. Updates now acquire financial tables only.")]
    public AutomaticReportService(StorageConfig storage, SqliteDatabase db, PdfDigitalizer exports, IReportPdfSource source) : this(storage, db, exports) { }

    public async Task<AutomaticReportResult> RunAsync(DateTime asOf, DownloadPreset? manualPreset = null,
        IEnumerable<string>? customTickers = null, IProgress<(int Downloaded, int Total, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        var acquisition = new ConcurrentDictionary<(string Ticker, ReportPeriod Period), ReportAcquisitionItem>();
        void Track(string ticker, ReportPeriod period, string status, string detail = "")
        {
            var row = new ReportAcquisitionItem(ticker, period.Year, period.Quarter, period.Label, status, "CafeF / VNDIRECT", detail, DateTime.UtcNow);
            acquisition[(ticker, period)] = row; PeriodProgress?.Report(row);
        }
        try
        {
            var result = new AutomaticReportResult();
            var expected = manualPreset.HasValue ? ReportBatchDownloader.BuildPlan(manualPreset.Value, asOf).Periods : AdaptiveReportPlanner.CurrentTargets(asOf);
            var expectedSet = expected.ToHashSet();
            var tickers = (customTickers ?? SymbolUniverse.Load(_storage).Tickers).Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim().ToUpperInvariant()).Distinct().ToArray();
            result.TargetPeriods = checked(expected.Count * tickers.Length);
            if (tickers.Length == 0) { result.DiscoveryComplete = true; return result; }
            if (StructuredStatements == null) throw new InvalidOperationException("Chưa cấu hình nguồn bảng CafeF/VNDIRECT.");
            var tickerSet = tickers.ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Read stored financial metadata once. Never enumerate downloaded documents or archive receipts here.
            var existing = (await _db.GetMarketSummaryItemsAsync(pdfOnly: false)).Where(r => tickerSet.Contains(r.Ticker)
                && expectedSet.Contains(new(r.Year, r.Quarter)) && AdaptiveReportPlanner.HasSourceData(r))
                .Select(r => (r.Ticker.ToUpperInvariant(), new ReportPeriod(r.Year, r.Quarter))).ToHashSet();
            Dictionary<string, RetryState> retries = [];
            if (File.Exists(RetryBinPath))
            {
                var binRetries = await BinaryStorage.LoadTableScanStateBinaryAsync(RetryBinPath, ct);
                if (binRetries != null)
                {
                    retries = binRetries.ToDictionary(k => k.Key, v => new RetryState(v.Value.Targets, v.Value.Misses, v.Value.NextCheckAt));
                }
            }
            if (retries.Count == 0 && File.Exists(RetryPath))
            {
                try { retries = JsonSerializer.Deserialize<Dictionary<string, RetryState>>(await File.ReadAllTextAsync(RetryPath, ct)) ?? []; }
                catch (Exception ex) when (ex is IOException or JsonException) { retries = []; }
            }
            string signature = string.Join(',', expected.Select(p => p.Code));
            var scheduleLock = new object();
            void Schedule(string ticker, bool complete, bool failed = false)
            {
                lock (scheduleLock)
                {
                    int misses = complete ? 0 : retries.TryGetValue(ticker, out var previous) && previous.Targets == signature ? previous.Misses + 1 : 1;
                    retries[ticker] = new(signature, misses, complete ? AdaptiveReportPlanner.NextReportingWindow(asOf)
                        : asOf.Add(AdaptiveReportPlanner.RetryDelay(asOf, misses, failed)));
                }
            }
            var plan = new List<(string Ticker, ReportPeriod[] Periods)>();
            foreach (string ticker in tickers)
            {
                ct.ThrowIfCancellationRequested();
                var missing = expected.Where(p => manualPreset.HasValue || !existing.Contains((ticker, p))).ToArray();
                foreach (var period in expected) Track(ticker, period, missing.Contains(period) ? "Chờ lấy bảng dữ liệu" : "Đã có ba bảng — chờ kỳ tiếp theo");
                if (missing.Length == 0) { Schedule(ticker, true); continue; }
                if (!manualPreset.HasValue && retries.TryGetValue(ticker, out var state) && state.Targets == signature && state.NextCheckAt > asOf)
                {
                    foreach (var period in missing) Track(ticker, period, "Chờ lịch kiểm tra nguồn bảng", $"Kiểm tra lại sau {state.NextCheckAt:dd/MM/yyyy HH:mm}; cập nhật thủ công để thử ngay.");
                    continue;
                }
                plan.Add((ticker, missing));
            }
            var available = new ConcurrentDictionary<(string Ticker, ReportPeriod Period), byte>(existing.Select(p => new KeyValuePair<(string, ReportPeriod), byte>(p, 0)));
            var received = new ConcurrentDictionary<(string Ticker, ReportPeriod Period), byte>();
            var failures = new ConcurrentDictionary<string, byte>();
            var messages = new ConcurrentQueue<string>();
            int checkedTickers = 0, completePeriods = 0, incompleteDiscoveries = 0;
            void Publish(string status, bool finished = false)
            {
                LiveProgress?.Report(new(Interlocked.Increment(ref _sequence), existing.Count, received.Keys.Count(key => !existing.Contains(key)),
                    available.Count - existing.Count, 0, 0, 0, 0, failures.Count, result.TargetPeriods,
                    Volatile.Read(ref incompleteDiscoveries) == 0 && finished && !ct.IsCancellationRequested, status, Volatile.Read(ref completePeriods), finished, received.Count));
                progress?.Report((received.Count, result.TargetPeriods, status));
            }
            Publish("Đang cập nhật bảng BCTC CafeF và đối chiếu VNDIRECT…");
            try
            {
                await Parallel.ForEachAsync(plan, new ParallelOptions { MaxDegreeOfParallelism = ProcessingParallelism.Current.SourceWorkers, CancellationToken = ct }, async (item, token) =>
                {
                    Interlocked.Increment(ref checkedTickers);
                    foreach (var period in item.Periods) Track(item.Ticker, period, "Đang lấy bảng dữ liệu");
                    try
                    {
                        var data = await StructuredStatements.UpdateAsync(item.Ticker, item.Periods, token);
                        foreach (string message in data.Messages) messages.Enqueue($"[{item.Ticker}] {message}");
                        var receivedPeriods = data.Received ?? data.Covered;
                        foreach (var period in receivedPeriods.Where(expectedSet.Contains)) received.TryAdd((item.Ticker, period), 0);
                        foreach (var period in data.Covered.Where(expectedSet.Contains)) available.TryAdd((item.Ticker, period), 0);
                        Interlocked.Add(ref completePeriods, data.Covered.Count);
                        foreach (var period in item.Periods)
                            Track(item.Ticker, period, data.Covered.Contains(period) ? "Đã có đủ ba bảng nguồn"
                                : receivedPeriods.Contains(period) ? "Đã nhận bảng — còn thiếu chỉ tiêu/bảng" : "Chưa có bảng nguồn — chờ bổ sung",
                                "Dữ liệu nguồn đã nhận được giữ để đối chiếu; đầu vào chưa xác minh chưa dùng tính chỉ số.");
                        if (!data.DiscoveryComplete) { failures.TryAdd(item.Ticker, 0); Interlocked.Increment(ref incompleteDiscoveries); }
                        Schedule(item.Ticker, data.DiscoveryComplete && item.Periods.All(data.Covered.Contains), !data.DiscoveryComplete);
                        Publish($"[{item.Ticker}] Đã nhận {receivedPeriods.Count} kỳ; đủ ba bảng {data.Covered.Count}/{item.Periods.Length} kỳ yêu cầu.");
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException or TaskCanceledException)
                    {
                        failures.TryAdd(item.Ticker, 0); Interlocked.Increment(ref incompleteDiscoveries);
                        messages.Enqueue($"[{item.Ticker}] Lỗi nguồn bảng: {ex.Message}; giữ dữ liệu đã lưu để thử tiếp.");
                        foreach (var period in item.Periods) Track(item.Ticker, period, "Lỗi nguồn bảng — chờ thử lại", ex.Message);
                        Schedule(item.Ticker, false, true); Publish($"[{item.Ticker}] Chưa lấy đủ bảng; giữ dữ liệu đã lưu.");
                    }
                });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { Publish("Đã dừng cập nhật bảng; các kỳ đã lưu được giữ nguyên.", true); throw; }
            result.CheckedTickers = checkedTickers; result.StructuredPeriods = completePeriods; result.ReceivedPeriods = received.Count;
            result.AvailablePeriods = available.Count; result.MissingPeriods = Math.Max(0, result.TargetPeriods - available.Count);
            result.FailedTickers = failures.Count; result.DiscoveryComplete = incompleteDiscoveries == 0;
            result.Messages.AddRange(messages);
            result.AcquisitionItems.AddRange(acquisition.Values.OrderBy(x => x.Ticker).ThenByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey));
            NextScheduledCheck = retries.Where(x => tickerSet.Contains(x.Key) && x.Value.Targets == signature).Select(x => (DateTime?)x.Value.NextCheckAt).Min()
                ?? AdaptiveReportPlanner.NextReportingWindow(asOf);
            Directory.CreateDirectory(_storage.BaseDirectory);

            try
            {
                var binRetries = retries.ToDictionary(k => k.Key, v => new BinaryStorage.RetryStateItem(v.Value.Targets, v.Value.Misses, v.Value.NextCheckAt));
                await BinaryStorage.SaveTableScanStateBinaryAsync(RetryBinPath, binRetries, ct);
            }
            catch { }

            await File.WriteAllTextAsync(RetryPath + ".tmp", JsonSerializer.Serialize(retries), ct); File.Move(RetryPath + ".tmp", RetryPath, true);
            if (received.Count > 0 || File.Exists(Path.Combine(_storage.ExtractedDirectory, "master_refresh_pending.txt")))
                if (!await _exports.RefreshMasterWorkbookAsync(ct)) result.Messages.Add("Bảng đã lưu; Excel tổng hợp đang khóa, sẽ thử đồng bộ lại.");
            Publish($"Hoàn tất: có ba bảng {available.Count}/{result.TargetPeriods} kỳ; còn {result.MissingPeriods} kỳ cần bổ sung nguồn bảng.", true);
            return result;
        }
        finally
        {
            try
            {
                if (acquisition.Count > 0)
                {
                    foreach (var row in acquisition.Values.Where(x => x.Status is "Chờ lấy bảng dữ liệu" or "Đang lấy bảng dữ liệu"))
                        Track(row.Ticker, new(row.Year, row.Quarter), ct.IsCancellationRequested ? "Đã dừng — cần tiếp tục bảng" : "Chưa hoàn tất bảng", row.Detail);
                    Directory.CreateDirectory(_storage.BaseDirectory);
                    var sorted = acquisition.Values.OrderBy(x => x.Ticker)
                        .ThenByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey).ToList();

                    try
                    {
                        await BinaryStorage.SaveAcquisitionItemsBinaryAsync(AcquisitionReportBinPath, sorted, CancellationToken.None);
                    }
                    catch { }

                    await File.WriteAllTextAsync(AcquisitionReportPath + ".tmp", JsonSerializer.Serialize(sorted, new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(AcquisitionReportPath + ".tmp", AcquisitionReportPath, true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { progress?.Report((0, 0, "Không ghi được lịch sử cập nhật bảng: " + ex.Message)); }
            finally { _gate.Release(); }
        }
    }
}
