using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Clients;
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
    public double Percentage => Total > 0 ? Math.Round((double)Current / Total * 100, 1) : 0;
}

public class DataSyncManager
{
    private readonly IVnStockApiClient _client;
    private readonly SqliteDatabase _database;

    public DataSyncManager(IVnStockApiClient? client = null, SqliteDatabase? database = null)
    {
        _client = client ?? new VnStockApiClient();
        _database = database ?? new SqliteDatabase("vnfinance_data.db");
    }

    /// <summary>
    /// Chế độ 1: TỰ ĐỘNG CẬP NHẬT NỐI TIẾP (Incremental Auto-Sync)
    /// Kiểm tra các kỳ báo cáo: Kỳ nào đã có trong SQLite thì BỎ QUA, chỉ tải và bóc tách các kỳ MỚI
    /// </summary>
    public async Task<(int newCount, int skippedCount)> AutoSyncAllMarketIncrementalAsync(
        IProgress<SyncProgress>? progress = null, 
        CancellationToken cancellationToken = default)
    {
        var companies = await _client.GetAllCompaniesAsync(cancellationToken);
        int total = companies.Count;
        int processed = 0;
        int newlyAdded = 0;
        int skipped = 0;

        foreach (var company in companies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processed++;

            // Kiểm tra 5 năm gần nhất: 2019..2023
            for (int y = 2019; y <= 2023; y++)
            {
                bool exists = await _database.IsPeriodAlreadyProcessedAsync(company.Ticker, y, 0);
                if (exists)
                {
                    skipped++;
                    continue; // ĐÃ CÓ TRONG CƠ SỞ DỮ LIỆU -> BỎ QUA KHÔNG TẢI LẠI
                }

                // KỲ MỚI CHƯA CÓ: Tải và nối tiếp lưu vào database
                var bs = await _client.GetBalanceSheetAsync(company.Ticker, y, 0, cancellationToken);
                var inc = await _client.GetIncomeStatementAsync(company.Ticker, y, 0, cancellationToken);
                var cf = await _client.GetCashFlowAsync(company.Ticker, y, 0, cancellationToken);

                if (bs != null && inc != null)
                {
                    newlyAdded++;
                    await _database.SaveBalanceSheetAsync(bs);
                    await _database.SaveIncomeStatementAsync(inc);

                    var ratios = FinancialRatioCalculator.Compute(bs, inc);
                    await _database.SaveFinancialRatiosAsync(ratios);

                    var audit = AccountingValidator.Audit(bs, inc, cf);
                    await _database.SaveAuditReportAsync(audit);
                }
            }

            progress?.Report(new SyncProgress
            {
                Current = processed,
                Total = total,
                CurrentTicker = company.Ticker,
                NewlyAddedCount = newlyAdded,
                SkippedExistingCount = skipped,
                StatusMessage = $"Đang đồng bộ nối tiếp mã {company.Ticker} (Mới nạp: {newlyAdded}, Bỏ qua đã có: {skipped})..."
            });
        }

        return (newlyAdded, skipped);
    }

    /// <summary>
    /// Chế độ 2: CẬP NHẬT THỦ CÔNG (Manual Sync)
    /// </summary>
    public async Task ManualSyncTickersAsync(
        List<string> tickers, 
        int year, 
        bool isQuarterly = false,
        IProgress<SyncProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        int total = tickers.Count;
        int processed = 0;

        foreach (var ticker in tickers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processed++;

            progress?.Report(new SyncProgress
            {
                Current = processed,
                Total = total,
                CurrentTicker = ticker,
                StatusMessage = $"[Thủ công] Đang tải mã {ticker} cho năm {year}..."
            });

            var bs = await _client.GetBalanceSheetAsync(ticker, year, cancellationToken: cancellationToken);
            var inc = await _client.GetIncomeStatementAsync(ticker, year, cancellationToken: cancellationToken);
            var cf = await _client.GetCashFlowAsync(ticker, year, cancellationToken: cancellationToken);

            if (bs != null) await _database.SaveBalanceSheetAsync(bs);
            if (inc != null) await _database.SaveIncomeStatementAsync(inc);

            if (bs != null && inc != null)
            {
                var ratios = FinancialRatioCalculator.Compute(bs, inc);
                await _database.SaveFinancialRatiosAsync(ratios);

                var audit = AccountingValidator.Audit(bs, inc, cf);
                await _database.SaveAuditReportAsync(audit);
            }
        }
    }
}
