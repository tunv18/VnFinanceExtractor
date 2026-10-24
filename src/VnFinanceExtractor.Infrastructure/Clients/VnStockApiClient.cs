using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Storage;
using VnFinanceExtractor.Infrastructure.Services;

namespace VnFinanceExtractor.Infrastructure.Clients;

public interface IVnStockApiClient
{
    Task<List<Company>> GetAllCompaniesAsync(CancellationToken cancellationToken = default);
    Task<BalanceSheet?> GetBalanceSheetAsync(string ticker, int year, int quarter = 0, CancellationToken cancellationToken = default);
    Task<IncomeStatement?> GetIncomeStatementAsync(string ticker, int year, int quarter = 0, CancellationToken cancellationToken = default);
    Task<CashFlowStatement?> GetCashFlowAsync(string ticker, int year, int quarter = 0, CancellationToken cancellationToken = default);
    Task<List<BalanceSheet>> GetBalanceSheets5YearsAsync(string ticker, bool isQuarterly = false, CancellationToken cancellationToken = default);
    Task<List<IncomeStatement>> GetIncomeStatements5YearsAsync(string ticker, bool isQuarterly = false, CancellationToken cancellationToken = default);
    Task<List<CashFlowStatement>> GetCashFlows5YearsAsync(string ticker, bool isQuarterly = false, CancellationToken cancellationToken = default);

    /// <summary>Chuỗi thời gian đầy đủ (mọi năm, mỗi năm 5 mốc: Q1..Q4 + cả năm) để phát hiện nộp bù/chậm.</summary>
    Task<List<BalanceSheet>> GetBalanceSheetHistoryAsync(string ticker, int fromYear, int toYear, CancellationToken cancellationToken = default);
    Task<List<IncomeStatement>> GetIncomeStatementHistoryAsync(string ticker, int fromYear, int toYear, CancellationToken cancellationToken = default);
    Task<List<CashFlowStatement>> GetCashFlowHistoryAsync(string ticker, int fromYear, int toYear, CancellationToken cancellationToken = default);
}

/// <summary>Compatibility reader for real reports already digitalized from PDF. Missing data stays missing.</summary>
public class VnStockApiClient : IVnStockApiClient
{
    private readonly SqliteDatabase _database;
    public VnStockApiClient(SqliteDatabase? database = null) => _database = database ?? new SqliteDatabase();

    private async Task<ReportBatch> ReadAsync(string ticker, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var batch = await _database.GetReportBatchAsync(ticker.Trim().ToUpperInvariant(), pdfOnly: false);
        ct.ThrowIfCancellationRequested();
        return batch;
    }

    public Task<List<Company>> GetAllCompaniesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var universe = SymbolUniverse.Load();
        return Task.FromResult(SymbolUniverse.ToCompanies(universe.Tickers));
    }

    public async Task<BalanceSheet?> GetBalanceSheetAsync(string ticker, int year, int quarter = 0, CancellationToken cancellationToken = default)
        => (await ReadAsync(ticker, cancellationToken)).BalanceSheets.FirstOrDefault(b => b.Year == year && b.Quarter == quarter);
    public async Task<IncomeStatement?> GetIncomeStatementAsync(string ticker, int year, int quarter = 0, CancellationToken cancellationToken = default)
        => (await ReadAsync(ticker, cancellationToken)).IncomeStatements.FirstOrDefault(b => b.Year == year && b.Quarter == quarter);
    public async Task<CashFlowStatement?> GetCashFlowAsync(string ticker, int year, int quarter = 0, CancellationToken cancellationToken = default)
        => (await ReadAsync(ticker, cancellationToken)).CashFlows.FirstOrDefault(b => b.Year == year && b.Quarter == quarter);

    private static HashSet<ReportPeriod> DefaultPeriods(bool quarterly)
        => ReportBatchDownloader.BuildPlan(quarterly ? DownloadPreset.Latest8Quarters : DownloadPreset.Latest5Years,
            FilingCalendar.VietnamNow).Periods.ToHashSet();

    public async Task<List<BalanceSheet>> GetBalanceSheets5YearsAsync(string ticker, bool isQuarterly = false, CancellationToken cancellationToken = default)
    {
        var periods = DefaultPeriods(isQuarterly);
        return (await ReadAsync(ticker, cancellationToken)).BalanceSheets.Where(b => periods.Contains(new ReportPeriod(b.Year, b.Quarter))).ToList();
    }
    public async Task<List<IncomeStatement>> GetIncomeStatements5YearsAsync(string ticker, bool isQuarterly = false, CancellationToken cancellationToken = default)
    {
        var periods = DefaultPeriods(isQuarterly);
        return (await ReadAsync(ticker, cancellationToken)).IncomeStatements.Where(b => periods.Contains(new ReportPeriod(b.Year, b.Quarter))).ToList();
    }
    public async Task<List<CashFlowStatement>> GetCashFlows5YearsAsync(string ticker, bool isQuarterly = false, CancellationToken cancellationToken = default)
    {
        var periods = DefaultPeriods(isQuarterly);
        return (await ReadAsync(ticker, cancellationToken)).CashFlows.Where(b => periods.Contains(new ReportPeriod(b.Year, b.Quarter))).ToList();
    }
    public async Task<List<BalanceSheet>> GetBalanceSheetHistoryAsync(string ticker, int fromYear, int toYear, CancellationToken cancellationToken = default)
        => (await ReadAsync(ticker, cancellationToken)).BalanceSheets.Where(b => b.Year >= fromYear && b.Year <= toYear).ToList();
    public async Task<List<IncomeStatement>> GetIncomeStatementHistoryAsync(string ticker, int fromYear, int toYear, CancellationToken cancellationToken = default)
        => (await ReadAsync(ticker, cancellationToken)).IncomeStatements.Where(b => b.Year >= fromYear && b.Year <= toYear).ToList();
    public async Task<List<CashFlowStatement>> GetCashFlowHistoryAsync(string ticker, int fromYear, int toYear, CancellationToken cancellationToken = default)
        => (await ReadAsync(ticker, cancellationToken)).CashFlows.Where(b => b.Year >= fromYear && b.Year <= toYear).ToList();
}
