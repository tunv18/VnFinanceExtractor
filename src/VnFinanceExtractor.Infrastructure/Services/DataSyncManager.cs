using VnFinanceExtractor.Core.Runtime;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Services;

public class SyncProgress
{
    public int Current { get; set; }
    public int Total { get; set; }
    public string CurrentTicker { get; set; } = string.Empty;
    public string StatusMessage { get; set; } = string.Empty;
    public int NewlyAddedCount { get; set; }
    public int SkippedExistingCount { get; set; }
    public int ThreadId { get; set; }
    public double Percentage => Total > 0 ? Math.Round((double)Current / Total * 100, 1) : 0;
}

/// <summary>
/// Quản lý đồng bộ và nạp dữ liệu BCTC:
/// - Hỗ trợ chạy đa luồng đồng thời (Parallel.ForEachAsync) đạt tốc độ tối đa
/// - Cơ chế kiểm tra nối tiếp (Incremental Checkpoint) bỏ qua kỳ đã có
/// - Đọc dữ liệu công bố đã lưu; không tạo PDF hay số liệu mẫu
/// </summary>
public class DataSyncManager
{
    private readonly IVnStockApiClient _client;
    private readonly SqliteDatabase _database;
    private readonly StorageConfig _storageConfig;

    public DataSyncManager(IVnStockApiClient? client = null, SqliteDatabase? database = null, StorageConfig? storageConfig = null)
    {
        _storageConfig = storageConfig ?? StorageConfig.Default;
        _client = client ?? new VnStockApiClient();
        _database = database ?? new SqliteDatabase(_storageConfig.DatabasePath);
    }

    /// <summary>
    /// Chế độ 1: TỰ ĐỘNG CẬP NHẬT NỐI TIẾP ĐA LUỒNG (Incremental Parallel Auto-Sync)
    /// </summary>
    public async Task<(int newCount, int skippedCount)> AutoSyncAllMarketIncrementalAsync(
        int maxDegreeOfParallelism = -1,
        IProgress<SyncProgress>? progress = null, 
        CancellationToken cancellationToken = default)
    {
        var companies = await _client.GetAllCompaniesAsync(cancellationToken);
        int total = companies.Count;
        int processed = 0;
        int newlyAdded = 0;
        int skipped = 0;

        int threads = maxDegreeOfParallelism > 0 ? maxDegreeOfParallelism : ProcessingParallelism.Current.DownloadWorkers;
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = threads,
            CancellationToken = cancellationToken
        };

        await Parallel.ForEachAsync(companies, parallelOptions, async (company, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            int threadId = Environment.CurrentManagedThreadId;

            foreach (int y in ReportBatchDownloader.BuildPlan(DownloadPreset.Latest5Years, FilingCalendar.VietnamNow).Periods.Select(p => p.Year))
            {
                bool exists = await _database.IsPeriodAlreadyProcessedAsync(company.Ticker, y, 0);
                if (exists)
                {
                    Interlocked.Increment(ref skipped);
                    continue;
                }

                // Tải dữ liệu tài chính
                var bs = await _client.GetBalanceSheetAsync(company.Ticker, y, 0, ct);
                var inc = await _client.GetIncomeStatementAsync(company.Ticker, y, 0, ct);
                var cf = await _client.GetCashFlowAsync(company.Ticker, y, 0, ct);

                if (bs != null && inc != null)
                {
                    Interlocked.Increment(ref newlyAdded);
                    if (_client is not VnStockApiClient)
                    {
                        await _database.SaveBalanceSheetAsync(bs);
                        await _database.SaveIncomeStatementAsync(inc);
                        if (cf != null) await _database.SaveCashFlowAsync(cf);
                    }

                    var audit = AccountingValidator.Audit(bs, inc, cf);
                    await _database.SaveAuditReportAsync(audit);
                }
            }

            int currentProcessed = Interlocked.Increment(ref processed);
            progress?.Report(new SyncProgress
            {
                Current = currentProcessed,
                Total = total,
                CurrentTicker = company.Ticker,
                NewlyAddedCount = newlyAdded,
                SkippedExistingCount = skipped,
                ThreadId = threadId,
                StatusMessage = $"[Luồng #{threadId}] Đã đồng bộ mã {company.Ticker} (Mới: {newlyAdded}, Bỏ qua: {skipped})..."
            });
        });

        return (newlyAdded, skipped);
    }

    /// <summary>
    /// Chế độ 2: CẬP NHẬT THỦ CÔNG ĐA LUỒNG (Manual Parallel Sync)
    /// </summary>
    public async Task ManualSyncTickersAsync(
        List<string> tickers, 
        int year, 
        bool isQuarterly = false,
        bool downloadPdf = true,
        int maxDegreeOfParallelism = -1,
        IProgress<SyncProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        int total = tickers.Count;
        int processed = 0;

        int threads = maxDegreeOfParallelism > 0 ? maxDegreeOfParallelism : ProcessingParallelism.Current.DownloadWorkers;
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = threads,
            CancellationToken = cancellationToken
        };

        await Parallel.ForEachAsync(tickers, parallelOptions, async (ticker, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            int threadId = Environment.CurrentManagedThreadId;

            // 1. Tải / lưu file PDF vào thư mục data/downloads/
            // 1. Kiểm tra tài liệu PDF nếu đã có sẵn trong downloads (không tự tạo file mẫu giả lập)
            string pdfPath = Path.Combine(_storageConfig.DownloadsDirectory, $"{ticker.ToUpperInvariant()}_BCTC_{year}.pdf");
            if (!File.Exists(pdfPath))
            {
                var matching = Directory.GetFiles(_storageConfig.DownloadsDirectory, $"*{ticker}*.pdf").FirstOrDefault();
                if (matching != null) pdfPath = matching;
            }

            // 2. Tải và bóc tách dữ liệu
            var bs = await _client.GetBalanceSheetAsync(ticker, year, cancellationToken: ct);
            var inc = await _client.GetIncomeStatementAsync(ticker, year, cancellationToken: ct);
            var cf = await _client.GetCashFlowAsync(ticker, year, cancellationToken: ct);

            if (_client is not VnStockApiClient)
            {
                if (bs != null) await _database.SaveBalanceSheetAsync(bs);
                if (inc != null) await _database.SaveIncomeStatementAsync(inc);
                if (cf != null) await _database.SaveCashFlowAsync(cf);
            }

            if (bs != null && inc != null)
            {
                var audit = AccountingValidator.Audit(bs, inc, cf);
                await _database.SaveAuditReportAsync(audit);
            }

            int currentProcessed = Interlocked.Increment(ref processed);
            progress?.Report(new SyncProgress
            {
                Current = currentProcessed,
                Total = total,
                CurrentTicker = ticker,
                ThreadId = threadId,
                StatusMessage = $"[Luồng #{threadId}] Hoàn tất tải mã {ticker} cho năm {year}."
            });
        });
    }
}
