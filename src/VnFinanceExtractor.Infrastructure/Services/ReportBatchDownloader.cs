using VnFinanceExtractor.Core.Runtime;
using System.Diagnostics;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Services;

/// <summary>
/// Động cơ tải BCTC theo preset:
/// - Chỉ tải các mã nằm trong symbols_whatlists.txt (danh sách rỗng => hủy, không tải gì).
/// - BCTC Quý: 8 quý gần nhất; BCTC Năm: 5 năm gần nhất; hoặc quét toàn bộ lịch sử.
/// - Thư viện PDF chỉ được xử lý khi bên gọi yêu cầu tường minh; cập nhật Desktop/CLI dùng AutomaticReportService chỉ lấy bảng.
/// - Chạy đa luồng, ghi nhận trạng thái từng kỳ để phát hiện nộp chậm / nộp bù.
/// </summary>
public class ReportBatchDownloader
{
    public const int EarliestHistoryYear = 2009;   // Giai đoạn BCTC điện tử đáng tin cậy trên thị trường
    public const int DefaultHistoryLookbackYears = 0; // 0 = full history from EarliestHistoryYear, only on explicit request.

    private readonly IVnStockApiClient _client;
    private readonly SqliteDatabase _database;
    private readonly StorageConfig _storageConfig;
    private readonly PdfDigitalizer _digitalizer;

    public string LastPlanDescription { get; private set; } = string.Empty;

    public ReportBatchDownloader(
        IVnStockApiClient? client = null,
        SqliteDatabase? database = null,
        StorageConfig? storageConfig = null,
        PdfDigitalizer? digitalizer = null)
    {
        _storageConfig = storageConfig ?? StorageConfig.Default;
        _client = client ?? new VnStockApiClient();
        _database = database ?? new SqliteDatabase(_storageConfig.DatabasePath);
        _digitalizer = digitalizer ?? new PdfDigitalizer(database: _database, storageConfig: _storageConfig);
    }

    public static string PresetTitle(DownloadPreset preset) => preset switch
    {
        DownloadPreset.Latest8Quarters => "BCTC Quý — 8 quý gần nhất (khuyên dùng)",
        DownloadPreset.Latest5Years => "BCTC Năm — 5 năm gần nhất",
        DownloadPreset.FullHistory => "Toàn bộ lịch sử BCTC (Quý + Năm)",
        DownloadPreset.Recent8QAnd5Y => "BCTC Gần Nhất — 8 quý & 5 năm",
        _ => "Kỳ mới nhất theo mùa báo cáo"
    };

    public static string PresetCode(DownloadPreset preset) => preset switch
    {
        DownloadPreset.Latest8Quarters => "8Q",
        DownloadPreset.Latest5Years => "5Y",
        DownloadPreset.FullHistory => "FULL",
        DownloadPreset.Recent8QAnd5Y => "RECENT",
        _ => "SEASON"
    };

    /// <summary>
    /// Xác định danh sách kỳ cần tải.
    /// Quy ước: dữ liệu Quý và dữ liệu Năm không trộn lẫn trong cùng một lần tải.
    /// </summary>
    public static PeriodPlan BuildPlan(DownloadPreset preset, DateTime asOf, int historyLookbackYears = DefaultHistoryLookbackYears)
    {
        int currentYear = asOf.Year;
        switch (preset)
        {
            case DownloadPreset.Recent8QAnd5Y:
            {
                var p1 = BuildPlan(DownloadPreset.Latest8Quarters, asOf, historyLookbackYears);
                var p2 = BuildPlan(DownloadPreset.Latest5Years, asOf, historyLookbackYears);
                var combined = p1.Periods.Concat(p2.Periods).Distinct().OrderBy(p => p.SortKey).ToList();
                return new PeriodPlan(PeriodType.Year, combined, $"{combined.Count} kỳ gồm 8 quý & 5 năm gần nhất");
            }
            case DownloadPreset.Latest8Quarters:
            {
                var periods = new List<ReportPeriod>();
                int year = currentYear;
                int quarter = 4;
                // Bỏ các quý chưa kết thúc
                while (periods.Count < 8)
                {
                    if (quarter == 0)
                    {
                        year--;
                        quarter = 4;
                        continue;
                    }

                    var period = new ReportPeriod(year, quarter);
                    if (period.EndOfPeriodDate <= asOf.Date)
                    {
                        periods.Insert(0, period);
                    }
                    quarter--;
                }
                return new PeriodPlan(PeriodType.Quarter, periods, $"8 quý gần nhất ({periods[0].ShortLabel} → {periods[^1].ShortLabel})");
            }

            case DownloadPreset.Latest5Years:
            {
                var periods = new List<ReportPeriod>();
                for (int y = currentYear; periods.Count < 5 && y >= EarliestHistoryYear; y--)
                {
                    var period = new ReportPeriod(y, 0);
                    if (period.EndOfPeriodDate <= asOf.Date) periods.Insert(0, period);
                }
                string description = periods.Count == 0
                    ? "Chưa có năm tài chính hoàn tất trong phạm vi lịch sử"
                    : $"{periods.Count} năm gần nhất ({periods[0].Year} → {periods[^1].Year})";
                return new PeriodPlan(PeriodType.Year, periods, description);
            }

            case DownloadPreset.FullHistory:
            {
                int fromYear = historyLookbackYears > 0 ? Math.Max(EarliestHistoryYear, currentYear - historyLookbackYears + 1) : EarliestHistoryYear;
                var periods = new List<ReportPeriod>();
                for (int y = fromYear; y <= currentYear; y++)
                {
                    for (int q = 1; q <= 4; q++)
                    {
                        var period = new ReportPeriod(y, q);
                        if (period.EndOfPeriodDate <= asOf.Date) periods.Add(period);
                    }

                    var annual = new ReportPeriod(y, 0);
                    if (annual.EndOfPeriodDate <= asOf.Date) periods.Add(annual);
                }
                return new PeriodPlan(PeriodType.Quarter, periods, $"Toàn bộ lịch sử {fromYear} → {currentYear} (4 quý + cả năm mỗi năm, {periods.Count} kỳ)");
            }

            default:
            {
                var latest = FilingCalendar.LatestPublished(asOf);
                return new PeriodPlan(PeriodType.Quarter, [latest], $"Kỳ mới nhất đã tới hạn: {latest.Label}");
            }
        }
    }

    /// <summary>
    /// Tải BCTC cho danh sách mã theo preset.
    /// </summary>
    public async Task<BatchDownloadSummary> DownloadAsync(
        DownloadPreset preset,
        IEnumerable<string> tickers,
        DateTime asOf,
        int maxDegreeOfParallelism = -1,
        int historyLookbackYears = DefaultHistoryLookbackYears,
        string mode = "MANUAL",
        bool includePdfLibrary = false,
        IProgress<BatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();
        var summary = new BatchDownloadSummary();

        // 1. Lọc theo danh sách mã chuẩn symbols_whatlists.txt
        // 1. Lọc theo danh sách mã hợp lệ trên thị trường (symbols_stocks.txt hoặc symbols_whatlists.txt)
        var allMarketTickers = SymbolUniverse.LoadAllTickers(_storageConfig);
        var allowed = new HashSet<string>(allMarketTickers.Count > 0 ? allMarketTickers : SymbolUniverse.Load(_storageConfig).Tickers, StringComparer.OrdinalIgnoreCase);
        var selected = tickers
            .Select(t => t.Trim().ToUpperInvariant())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (allowed.Count == 0)
        {
            summary.Errors.Add("symbols_whatlists.txt đang trống: không có mã nào để tải.");
            stopwatch.Stop();
            summary.ElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
            return summary;
        }

        var skippedByList = selected.Where(t => !allowed.Contains(t)).ToList();
        if (skippedByList.Count > 0)
        {
            summary.Errors.Add($"Bỏ qua {skippedByList.Count} mã không có trong symbols_whatlists.txt.");
        }

        var universe = selected.Where(allowed.Contains).ToList();
        if (selected.Count == 0) universe = allowed.OrderBy(t => t, StringComparer.Ordinal).ToList();
        if (universe.Count == 0)
        {
            stopwatch.Stop();
            summary.ElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
            return summary;
        }

        var plan = BuildPlan(preset, asOf, historyLookbackYears);
        LastPlanDescription = plan.Description;

        summary.TotalTickers = universe.Count;

        var companies = SymbolUniverse.ToCompanies(universe, _storageConfig);

        // 2. Tự động số hóa toàn bộ PDF đã tải về trước khi tải dữ liệu mới
        if (includePdfLibrary)
        {
            try
            {
                var pdfResult = await _digitalizer.ProcessAllDownloadsAsync(cancellationToken);
                if (pdfResult.DigitalizedCount > 0 || pdfResult.ScannedCount > 0 || pdfResult.FailedCount > 0)
                {
                    summary.Errors.Add(pdfResult.Message);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                summary.Errors.Add($"Số hóa PDF thất bại: {ex.Message}");
            }
        }

        int threads = maxDegreeOfParallelism > 0 ? maxDegreeOfParallelism : ProcessingParallelism.Current.DownloadWorkers;
        int completed = 0, saved = 0, skippedExisting = 0, exported = 0, failed = 0, withData = 0, withoutData = 0, quarterlyCount = 0, annualCount = 0;

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = threads,
            CancellationToken = cancellationToken
        };

        string latestLabel = FilingCalendar.LatestPublished(asOf).ShortLabel;

        await Parallel.ForEachAsync(companies, parallelOptions, async (company, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            int threadId = Environment.CurrentManagedThreadId;
            int tickerSaved = 0, tickerSkipped = 0;

            try
            {
                var existing = await _database.GetStoredPeriodsAsync(company.Ticker);

                foreach (var period in plan.Periods)
                {
                    ct.ThrowIfCancellationRequested();

                    // Incremental: kỳ đã có trong SQLite thì bỏ qua
                    if (existing.Contains(period))
                    {
                        tickerSkipped++;
                        Interlocked.Increment(ref skippedExisting);
                        continue;
                    }

                    int quarter = period.Quarter;
                    var bs = await _client.GetBalanceSheetAsync(company.Ticker, period.Year, quarter, ct);
                    if (bs == null) continue;

                    var inc = await _client.GetIncomeStatementAsync(company.Ticker, period.Year, quarter, ct);
                    var cf = await _client.GetCashFlowAsync(company.Ticker, period.Year, quarter, ct);

                    // The compatibility client reads this same database. Re-saving without a source would erase PDF provenance.
                    if (_client is not VnStockApiClient)
                    {
                        await _database.SaveBalanceSheetAsync(bs);
                        if (inc != null) await _database.SaveIncomeStatementAsync(inc);
                        if (cf != null) await _database.SaveCashFlowAsync(cf);
                    }
                    // Nullable ratios are calculated from verified evidence when reading/exporting, never persisted as default zeroes.

                    var audit = AccountingValidator.Audit(bs, inc, cf);
                    await _database.SaveAuditReportAsync(audit);

                    await _database.UpsertPeriodStateAsync(company.Ticker, period.Year, quarter, mode, latestLabel, isNew: true);

                    tickerSaved++;
                    Interlocked.Increment(ref saved);
                    if (period.IsAnnual) Interlocked.Increment(ref annualCount);
                    else Interlocked.Increment(ref quarterlyCount);
                }

                // Xuất Excel tổng hợp chuỗi kỳ cho mã (tách thư mục bctc_quy / bctc_nam)
                try
                {
                    string exportDir = _storageConfig.GetTickerExportsDirectory(company.Ticker, plan.Kind == PeriodType.Quarter);
                    Directory.CreateDirectory(exportDir);
                    string fileName = $"{company.Ticker}_BCTC_DayDu_{(plan.Kind == PeriodType.Quarter ? "Quy" : "Nam")}.xlsx";
                    string path = Path.Combine(exportDir, fileName);

                    var abs = await _database.GetReportBatchAsync(company.Ticker);
                    if (abs.PeriodCount > 0)
                    {
                        await DataExporter.ExportPeriodSeriesWorkbookAsync(company.Ticker, abs, path);
                        Interlocked.Increment(ref exported);
                    }
                }
                catch (Exception ex)
                {
                    lock (summary.Errors)
                    {
                        summary.Errors.Add($"[{company.Ticker}] Xuất Excel: {ex}");
                    }
                }

                bool hasData = tickerSaved > 0 || tickerSkipped > 0;
                if (hasData) Interlocked.Increment(ref withData); else Interlocked.Increment(ref withoutData);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failed);
                lock (summary.Errors)
                {
                    summary.Errors.Add($"[{company.Ticker}] {ex.Message}");
                }
            }

            int done = Interlocked.Increment(ref completed);
            progress?.Report(new BatchProgress
            {
                CompletedTickers = done,
                TotalTickers = universe.Count,
                TotalPeriods = plan.Periods.Count,
                Ticker = company.Ticker,
                NewlySavedPeriods = saved,
                SkippedExistingPeriods = skippedExisting,
                ExportedTickers = exported,
                FailedTickers = failed,
                ThreadId = threadId,
                StatusMessage = $"[Luồng #{threadId}] {company.Ticker}: +{tickerSaved} kỳ, bỏ qua {tickerSkipped} kỳ ({done}/{universe.Count})"
            });
        });

        stopwatch.Stop();

        summary.TickersWithData = withData;
        summary.TickersWithoutData = withoutData;
        summary.NewlySavedPeriods = saved;
        summary.SkippedExistingPeriods = skippedExisting;
        summary.QuarterlyPeriods = quarterlyCount;
        summary.AnnualPeriods = annualCount;
        summary.ExportedWorkbooks = exported;
        summary.FailedTickers = failed;
        summary.DegreeOfParallelism = threads;
        summary.ElapsedMilliseconds = stopwatch.ElapsedMilliseconds;

        await _database.LogSyncJobAsync(
            PresetCode(preset),
            mode,
            FilingCalendar.LatestPublished(asOf).Code,
            DateTime.UtcNow.Subtract(TimeSpan.FromMilliseconds(stopwatch.ElapsedMilliseconds)),
            universe.Count,
            saved,
            $"OK={withData}, rỗng={withoutData}, lỗi={failed}");

        return summary;
    }

    /// <summary>
    /// Cập nhật bảng BCTC CafeF trong mùa công bố; ngoài mùa chỉ kiểm tra các mã/kỳ quá hạn còn thiếu.
    /// </summary>
    public async Task<(BatchDownloadSummary? Summary, string Message)> RunSeasonalAutoSyncAsync(
        DateTime asOf,
        int maxDegreeOfParallelism = -1,
        IProgress<BatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VnFinanceExtractor/1.0");
        var service = new AutomaticReportService(_storageConfig, _database, _digitalizer)
        { StructuredStatements = new StructuredStatementService(new PreferredStructuredStatementSource(new CafeFFinancialClient(http), new VndirectStatementSource(http, _storageConfig), _storageConfig), _database, _storageConfig, _digitalizer) };
        var result = await service.RunAsync(asOf, ct: cancellationToken);
        var summary = new BatchDownloadSummary { TotalTickers = result.CheckedTickers, FailedTickers = result.FailedTickers };
        summary.Errors.AddRange(result.Messages);
        return (summary, $"Đã kiểm tra {result.CheckedTickers} mã còn thiếu, nhận bảng {result.ReceivedPeriods} kỳ, đủ ba bảng {result.StructuredPeriods} kỳ.");
    }

    /// <summary>
    /// Rà soát mã nộp chậm / nộp bù: kỳ mới nhất đã tới hạn nhưng mã chưa có số liệu,
    /// hoặc số liệu kỳ đã tới hạn chỉ được phát hiện sau hạn công bố.
    /// </summary>
    public async Task<List<ReportLag>> DetectLateFilingsAsync(DateTime asOf, IEnumerable<string>? tickers = null, CancellationToken cancellationToken = default)
    {
        // 1. Lọc theo danh sách mã hợp lệ trên thị trường (symbols_stocks.txt hoặc symbols_whatlists.txt)
        var allMarketTickers = SymbolUniverse.LoadAllTickers(_storageConfig);
        var allowed = new HashSet<string>(allMarketTickers.Count > 0 ? allMarketTickers : SymbolUniverse.Load(_storageConfig).Tickers, StringComparer.OrdinalIgnoreCase);
        var scope = (tickers?.Select(t => t.ToUpperInvariant()).Where(allowed.Contains).ToList()) ?? allowed.ToList();

        var lags = new List<ReportLag>();
        foreach (var ticker in scope)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var periods = await _database.GetStoredPeriodsAsync(ticker);
            var lag = FilingCalendar.EvaluateLag(ticker, periods, asOf);
            if (lag != null) lags.Add(lag);
        }

        return lags.OrderByDescending(l => l.IsLate).ThenByDescending(l => l.DaysLate).ThenBy(l => l.Ticker).ToList();
    }

    /// <summary>
    /// Nạp lại Excel + danh sách kỳ cho các mã đã có dữ liệu (dùng khi mở phần mềm).
    /// </summary>
    public async Task<int> RebuildExportsAsync(IEnumerable<string> tickers, CancellationToken cancellationToken = default)
    {
        int exported = 0;
        // 1. Lọc theo danh sách mã hợp lệ trên thị trường (symbols_stocks.txt hoặc symbols_whatlists.txt)
        var allMarketTickers = SymbolUniverse.LoadAllTickers(_storageConfig);
        var allowed = new HashSet<string>(allMarketTickers.Count > 0 ? allMarketTickers : SymbolUniverse.Load(_storageConfig).Tickers, StringComparer.OrdinalIgnoreCase);

        foreach (var ticker in tickers.Select(t => t.ToUpperInvariant()).Where(allowed.Contains))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = await _database.GetReportBatchAsync(ticker);
            if (batch.PeriodCount == 0) continue;

            string path = _storageConfig.GetTickerAllPeriodsWorkbookPath(ticker);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await DataExporter.ExportPeriodSeriesWorkbookAsync(ticker, batch, path);
            exported++;
        }

        return exported;
    }
}
