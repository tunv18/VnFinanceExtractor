using Microsoft.Data.Sqlite;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Exporters;

namespace VnFinanceExtractor.Infrastructure.Storage;

/// <summary>
/// Quản lý cơ sở dữ liệu SQLite cục bộ hiệu năng cao:
/// - Kích hoạt WAL Mode (Write-Ahead Logging) cho phép truy cập đa luồng đồng thời cực nhanh
/// - Đồng bộ an toàn đa luồng (Thread-Safe) qua SemaphoreSlim
/// - Hỗ trợ lưu trữ Bảng CĐKT, KQKD, LCTT, Chỉ số tài chính, Checkpoint SHA-256 và Ý kiến kiểm toán viên
/// </summary>
public class SqliteDatabase
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public string DatabasePath { get; }

    public SqliteDatabase(string? dbPath = null)
    {
        DatabasePath = !string.IsNullOrWhiteSpace(dbPath) && dbPath != "vnfinance_data.db"
            ? Path.GetFullPath(dbPath)
            : StorageConfig.Default.DatabasePath;

        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        };

        _connectionString = builder.ToString();
    }

    private async Task<SqliteConnection> CreateOpenConnectionAsync()
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        // Tối ưu hóa hiệu năng tối đa cho SQLite trên NVMe/SSD (.NET 8)
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA cache_size = -64000;
            PRAGMA temp_store = MEMORY;
            PRAGMA busy_timeout = 5000;
        ";
        await cmd.ExecuteNonQueryAsync();

        return connection;
    }

    public async Task InitializeSchemaAsync()
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();

            string sql = @"
                -- Bảng ghi nhận các file đã xử lý để không bao giờ xử lý lại (Checkpoint & Deduplication)
                CREATE TABLE IF NOT EXISTS processed_files (
                    file_hash TEXT PRIMARY KEY,
                    file_name TEXT,
                    file_size INTEGER,
                    ticker TEXT,
                    year INTEGER,
                    quarter INTEGER,
                    processed_at TEXT,
                    status TEXT
                );

                CREATE TABLE IF NOT EXISTS companies (
                    ticker TEXT PRIMARY KEY,
                    name TEXT,
                    exchange TEXT,
                    industry INTEGER,
                    sub_industry TEXT
                );

                CREATE TABLE IF NOT EXISTS balance_sheets (
                    ticker TEXT,
                    year INTEGER,
                    quarter INTEGER,
                    short_term_assets REAL,
                    cash_and_equivalents REAL,
                    inventories REAL,
                    long_term_assets REAL,
                    fixed_assets REAL,
                    total_assets REAL,
                    liabilities REAL,
                    short_term_debt REAL,
                    long_term_debt REAL,
                    equity REAL,
                    total_resources REAL,
                    PRIMARY KEY (ticker, year, quarter)
                );

                CREATE TABLE IF NOT EXISTS income_statements (
                    ticker TEXT,
                    year INTEGER,
                    quarter INTEGER,
                    gross_revenue REAL,
                    net_revenue REAL,
                    cogs REAL,
                    gross_profit REAL,
                    operating_profit REAL,
                    pbt REAL,
                    pat REAL,
                    eps REAL,
                    PRIMARY KEY (ticker, year, quarter)
                );

                CREATE TABLE IF NOT EXISTS cash_flows (
                    ticker TEXT,
                    year INTEGER,
                    quarter INTEGER,
                    operating_cf REAL,
                    investing_cf REAL,
                    financing_cf REAL,
                    net_cf REAL,
                    beginning_cash REAL,
                    ending_cash REAL,
                    PRIMARY KEY (ticker, year, quarter)
                );

                CREATE TABLE IF NOT EXISTS financial_ratios (
                    ticker TEXT,
                    year INTEGER,
                    quarter INTEGER,
                    gross_margin REAL,
                    net_margin REAL,
                    roe REAL,
                    roa REAL,
                    current_ratio REAL,
                    quick_ratio REAL,
                    debt_to_equity REAL,
                    altman_z_score REAL,
                    health_rating TEXT,
                    PRIMARY KEY (ticker, year, quarter)
                );

                CREATE TABLE IF NOT EXISTS audit_logs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ticker TEXT,
                    year INTEGER,
                    quarter INTEGER,
                    status INTEGER,
                    discrepancy REAL,
                    findings TEXT,
                    created_at TEXT
                );

                -- Bảng lưu trữ Ý kiến của kiểm toán viên độc lập (VSA 700 / 705)
                CREATE TABLE IF NOT EXISTS auditor_opinions (
                    ticker TEXT,
                    year INTEGER,
                    quarter INTEGER,
                    audit_firm TEXT,
                    opinion_type INTEGER,
                    opinion_title TEXT,
                    opinion_excerpt TEXT,
                    has_emphasis INTEGER,
                    emphasis_text TEXT,
                    auditor_names TEXT,
                    audit_date TEXT,
                    created_at TEXT,
                    PRIMARY KEY (ticker, year, quarter)
                );
            ";

            using var command = new SqliteCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Kiểm tra file đã được xử lý thành công trước đó hay chưa qua mã Hash SHA-256
    /// </summary>
    public async Task<bool> IsFileAlreadyProcessedAsync(string fileHash)
    {
        using var connection = await CreateOpenConnectionAsync();

        string sql = "SELECT COUNT(1) FROM processed_files WHERE file_hash = $hash AND status = 'SUCCESS';";
        using var cmd = new SqliteCommand(sql, connection);
        cmd.Parameters.AddWithValue("$hash", fileHash);

        var result = await cmd.ExecuteScalarAsync();
        return Convert.ToInt64(result) > 0;
    }

    /// <summary>
    /// Kiểm tra kỳ báo cáo (Mã CP, Năm, Quý) đã tồn tại trong DB hay chưa để nối tiếp xử lý kỳ mới
    /// </summary>
    public async Task<bool> IsPeriodAlreadyProcessedAsync(string ticker, int year, int quarter)
    {
        using var connection = await CreateOpenConnectionAsync();

        string sql = "SELECT COUNT(1) FROM balance_sheets WHERE ticker = $ticker AND year = $year AND quarter = $quarter;";
        using var cmd = new SqliteCommand(sql, connection);
        cmd.Parameters.AddWithValue("$ticker", ticker);
        cmd.Parameters.AddWithValue("$year", year);
        cmd.Parameters.AddWithValue("$quarter", quarter);

        var result = await cmd.ExecuteScalarAsync();
        return Convert.ToInt64(result) > 0;
    }

    /// <summary>
    /// Ghi nhận Checkpoint lưu vết file đã xử lý
    /// </summary>
    public async Task RecordProcessedFileAsync(string fileHash, string fileName, long fileSize, string ticker, int year, int quarter, string status = "SUCCESS")
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();

            string sql = @"
                INSERT OR REPLACE INTO processed_files (file_hash, file_name, file_size, ticker, year, quarter, processed_at, status)
                VALUES ($hash, $fileName, $fileSize, $ticker, $year, $quarter, $processedAt, $status);
            ";

            using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("$hash", fileHash);
            cmd.Parameters.AddWithValue("$fileName", fileName);
            cmd.Parameters.AddWithValue("$fileSize", fileSize);
            cmd.Parameters.AddWithValue("$ticker", ticker);
            cmd.Parameters.AddWithValue("$year", year);
            cmd.Parameters.AddWithValue("$quarter", quarter);
            cmd.Parameters.AddWithValue("$processedAt", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("$status", status);

            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SaveBalanceSheetAsync(BalanceSheet bs)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();

            string sql = @"
                INSERT OR REPLACE INTO balance_sheets 
                (ticker, year, quarter, short_term_assets, cash_and_equivalents, inventories, long_term_assets, fixed_assets, total_assets, liabilities, short_term_debt, long_term_debt, equity, total_resources)
                VALUES ($ticker, $year, $quarter, $short_term_assets, $cash_and_equivalents, $inventories, $long_term_assets, $fixed_assets, $total_assets, $liabilities, $short_term_debt, $long_term_debt, $equity, $total_resources);
            ";

            using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("$ticker", bs.Ticker);
            cmd.Parameters.AddWithValue("$year", bs.Year);
            cmd.Parameters.AddWithValue("$quarter", bs.Quarter);
            cmd.Parameters.AddWithValue("$short_term_assets", (double)bs.ShortTermAssets);
            cmd.Parameters.AddWithValue("$cash_and_equivalents", (double)bs.CashAndEquivalents);
            cmd.Parameters.AddWithValue("$inventories", (double)bs.Inventories);
            cmd.Parameters.AddWithValue("$long_term_assets", (double)bs.LongTermAssets);
            cmd.Parameters.AddWithValue("$fixed_assets", (double)bs.FixedAssets);
            cmd.Parameters.AddWithValue("$total_assets", (double)bs.TotalAssets);
            cmd.Parameters.AddWithValue("$liabilities", (double)bs.Liabilities);
            cmd.Parameters.AddWithValue("$short_term_debt", (double)bs.ShortTermDebt);
            cmd.Parameters.AddWithValue("$long_term_debt", (double)bs.LongTermDebt);
            cmd.Parameters.AddWithValue("$equity", (double)bs.Equity);
            cmd.Parameters.AddWithValue("$total_resources", (double)bs.TotalResources);

            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SaveIncomeStatementAsync(IncomeStatement inc)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();

            string sql = @"
                INSERT OR REPLACE INTO income_statements 
                (ticker, year, quarter, gross_revenue, net_revenue, cogs, gross_profit, operating_profit, pbt, pat, eps)
                VALUES ($ticker, $year, $quarter, $gross_revenue, $net_revenue, $cogs, $gross_profit, $operating_profit, $pbt, $pat, $eps);
            ";

            using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("$ticker", inc.Ticker);
            cmd.Parameters.AddWithValue("$year", inc.Year);
            cmd.Parameters.AddWithValue("$quarter", inc.Quarter);
            cmd.Parameters.AddWithValue("$gross_revenue", (double)inc.GrossRevenue);
            cmd.Parameters.AddWithValue("$net_revenue", (double)inc.NetRevenue);
            cmd.Parameters.AddWithValue("$cogs", (double)inc.CostOfGoodsSold);
            cmd.Parameters.AddWithValue("$gross_profit", (double)inc.GrossProfit);
            cmd.Parameters.AddWithValue("$operating_profit", (double)inc.OperatingProfit);
            cmd.Parameters.AddWithValue("$pbt", (double)inc.ProfitBeforeTax);
            cmd.Parameters.AddWithValue("$pat", (double)inc.ProfitAfterTax);
            cmd.Parameters.AddWithValue("$eps", (double)inc.BasicEarningsPerShare);

            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SaveCashFlowAsync(CashFlowStatement cf)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();

            string sql = @"
                INSERT OR REPLACE INTO cash_flows 
                (ticker, year, quarter, operating_cf, investing_cf, financing_cf, net_cf, beginning_cash, ending_cash)
                VALUES ($ticker, $year, $quarter, $operating_cf, $investing_cf, $financing_cf, $net_cf, $beginning_cash, $ending_cash);
            ";

            using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("$ticker", cf.Ticker);
            cmd.Parameters.AddWithValue("$year", cf.Year);
            cmd.Parameters.AddWithValue("$quarter", cf.Quarter);
            cmd.Parameters.AddWithValue("$operating_cf", (double)cf.OperatingCashFlow);
            cmd.Parameters.AddWithValue("$investing_cf", (double)cf.InvestingCashFlow);
            cmd.Parameters.AddWithValue("$financing_cf", (double)cf.FinancingCashFlow);
            cmd.Parameters.AddWithValue("$net_cf", (double)cf.NetCashFlow);
            cmd.Parameters.AddWithValue("$beginning_cash", (double)cf.BeginningCash);
            cmd.Parameters.AddWithValue("$ending_cash", (double)cf.EndingCash);

            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SaveFinancialRatiosAsync(FinancialRatios r)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();

            string sql = @"
                INSERT OR REPLACE INTO financial_ratios 
                (ticker, year, quarter, gross_margin, net_margin, roe, roa, current_ratio, quick_ratio, debt_to_equity, altman_z_score, health_rating)
                VALUES ($ticker, $year, $quarter, $gross_margin, $net_margin, $roe, $roa, $current_ratio, $quick_ratio, $debt_to_equity, $altman_z_score, $health_rating);
            ";

            using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("$ticker", r.Ticker);
            cmd.Parameters.AddWithValue("$year", r.Year);
            cmd.Parameters.AddWithValue("$quarter", r.Quarter);
            cmd.Parameters.AddWithValue("$gross_margin", (double)r.GrossMargin);
            cmd.Parameters.AddWithValue("$net_margin", (double)r.NetMargin);
            cmd.Parameters.AddWithValue("$roe", (double)r.ROE);
            cmd.Parameters.AddWithValue("$roa", (double)r.ROA);
            cmd.Parameters.AddWithValue("$current_ratio", (double)r.CurrentRatio);
            cmd.Parameters.AddWithValue("$quick_ratio", (double)r.QuickRatio);
            cmd.Parameters.AddWithValue("$debt_to_equity", (double)r.DebtToEquity);
            cmd.Parameters.AddWithValue("$altman_z_score", (double)r.AltmanZScore);
            cmd.Parameters.AddWithValue("$health_rating", r.FinancialHealthRating);

            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SaveAuditReportAsync(AuditReport report)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();

            string sql = @"
                INSERT INTO audit_logs (ticker, year, quarter, status, discrepancy, findings, created_at)
                VALUES ($ticker, $year, $quarter, $status, $discrepancy, $findings, $created_at);
            ";

            using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("$ticker", report.Ticker);
            cmd.Parameters.AddWithValue("$year", report.Year);
            cmd.Parameters.AddWithValue("$quarter", report.Quarter);
            cmd.Parameters.AddWithValue("$status", (int)report.Status);
            cmd.Parameters.AddWithValue("$discrepancy", (double)report.BalanceDiscrepancy);
            cmd.Parameters.AddWithValue("$findings", string.Join(" | ", report.Findings));
            cmd.Parameters.AddWithValue("$created_at", DateTime.UtcNow.ToString("o"));

            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SaveAuditorOpinionAsync(AuditorOpinion op)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();

            string sql = @"
                INSERT OR REPLACE INTO auditor_opinions 
                (ticker, year, quarter, audit_firm, opinion_type, opinion_title, opinion_excerpt, has_emphasis, emphasis_text, auditor_names, audit_date, created_at)
                VALUES ($ticker, $year, $quarter, $audit_firm, $opinion_type, $opinion_title, $opinion_excerpt, $has_emphasis, $emphasis_text, $auditor_names, $audit_date, $created_at);
            ";

            using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("$ticker", op.Ticker);
            cmd.Parameters.AddWithValue("$year", op.Year);
            cmd.Parameters.AddWithValue("$quarter", op.Quarter);
            cmd.Parameters.AddWithValue("$audit_firm", op.AuditFirm);
            cmd.Parameters.AddWithValue("$opinion_type", (int)op.OpinionType);
            cmd.Parameters.AddWithValue("$opinion_title", op.OpinionTitle);
            cmd.Parameters.AddWithValue("$opinion_excerpt", op.OpinionExcerpt);
            cmd.Parameters.AddWithValue("$has_emphasis", op.HasEmphasisOfMatter ? 1 : 0);
            cmd.Parameters.AddWithValue("$emphasis_text", op.EmphasisOfMatterText);
            cmd.Parameters.AddWithValue("$auditor_names", op.AuditorNames);
            cmd.Parameters.AddWithValue("$audit_date", op.AuditDate);
            cmd.Parameters.AddWithValue("$created_at", DateTime.UtcNow.ToString("o"));

            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<AuditorOpinion?> GetAuditorOpinionAsync(string ticker, int year, int quarter = 0)
    {
        using var connection = await CreateOpenConnectionAsync();

        string sql = @"
            SELECT ticker, year, quarter, audit_firm, opinion_type, opinion_title, opinion_excerpt, has_emphasis, emphasis_text, auditor_names, audit_date 
            FROM auditor_opinions 
            WHERE ticker = $ticker AND year = $year AND quarter = $quarter LIMIT 1;
        ";

        using var cmd = new SqliteCommand(sql, connection);
        cmd.Parameters.AddWithValue("$ticker", ticker);
        cmd.Parameters.AddWithValue("$year", year);
        cmd.Parameters.AddWithValue("$quarter", quarter);

        using var reader = await cmd.ExecuteReaderAsync();
        if (await reader.ReadAsync())
        {
            return new AuditorOpinion
            {
                Ticker = reader.GetString(0),
                Year = reader.GetInt32(1),
                Quarter = reader.GetInt32(2),
                AuditFirm = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                OpinionType = (AuditorOpinionType)reader.GetInt32(4),
                OpinionTitle = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                OpinionExcerpt = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                HasEmphasisOfMatter = reader.GetInt32(7) == 1,
                EmphasisOfMatterText = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                AuditorNames = reader.IsDBNull(9) ? string.Empty : reader.GetString(9),
                AuditDate = reader.IsDBNull(10) ? string.Empty : reader.GetString(10)
            };
        }

        return null;
    }

    public async Task<Dictionary<string, int>> GetStatsAsync()
    {
        var stats = new Dictionary<string, int>();
        using var connection = await CreateOpenConnectionAsync();

        string[] tables = ["processed_files", "balance_sheets", "income_statements", "cash_flows", "financial_ratios", "audit_logs", "auditor_opinions"];
        foreach (var tbl in tables)
        {
            try
            {
                using var cmd = new SqliteCommand($"SELECT COUNT(1) FROM {tbl};", connection);
                var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                stats[tbl] = count;
            }
            catch
            {
                stats[tbl] = 0;
            }
        }

        return stats;
    }

    public async Task<List<MarketSummaryItem>> GetMarketSummaryItemsAsync(int? year = null)
    {
        var items = new List<MarketSummaryItem>();
        using var connection = await CreateOpenConnectionAsync();

        string sql = @"
            SELECT 
                b.ticker,
                COALESCE(c.name, b.ticker) as company_name,
                COALESCE(c.exchange, 'HOSE') as exchange,
                COALESCE(c.sub_industry, 'Doanh nghiệp niêm yết') as industry,
                b.year,
                b.short_term_assets,
                b.cash_and_equivalents,
                b.inventories,
                b.long_term_assets,
                b.fixed_assets,
                b.total_assets,
                b.liabilities,
                b.short_term_debt,
                b.long_term_debt,
                b.equity,
                b.total_resources,
                COALESCE(i.net_revenue, 0) as net_revenue,
                COALESCE(i.cogs, 0) as cogs,
                COALESCE(i.gross_profit, 0) as gross_profit,
                COALESCE(i.operating_profit, 0) as operating_profit,
                COALESCE(i.pbt, 0) as pbt,
                COALESCE(i.pat, 0) as pat,
                COALESCE(i.eps, 0) as eps,
                COALESCE(cf.operating_cf, 0) as operating_cf,
                COALESCE(cf.investing_cf, 0) as investing_cf,
                COALESCE(cf.financing_cf, 0) as financing_cf,
                COALESCE(cf.net_cf, 0) as net_cf,
                COALESCE(cf.ending_cash, 0) as ending_cash,
                COALESCE(op.audit_firm, 'Chưa ghi nhận') as audit_firm,
                COALESCE(op.opinion_title, 'Chấp nhận toàn phần') as auditor_opinion
            FROM balance_sheets b
            LEFT JOIN companies c ON b.ticker = c.ticker
            LEFT JOIN income_statements i ON b.ticker = i.ticker AND b.year = i.year AND b.quarter = i.quarter
            LEFT JOIN cash_flows cf ON b.ticker = cf.ticker AND b.year = cf.year AND b.quarter = cf.quarter
            LEFT JOIN auditor_opinions op ON b.ticker = op.ticker AND b.year = op.year AND b.quarter = op.quarter
        ";

        if (year.HasValue)
        {
            sql += " WHERE b.year = $year ORDER BY b.ticker;";
        }
        else
        {
            sql += " ORDER BY b.ticker, b.year DESC;";
        }

        using var cmd = new SqliteCommand(sql, connection);
        if (year.HasValue)
        {
            cmd.Parameters.AddWithValue("$year", year.Value);
        }

        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            decimal totalAssets = Convert.ToDecimal(reader.GetDouble(10));
            decimal totalResources = Convert.ToDecimal(reader.GetDouble(15));
            decimal diff = Math.Abs(totalAssets - totalResources);
            string status = diff <= 1000m ? "CÂN ĐỐI (ĐẠT)" : $"LỆCH {diff:N0} VNĐ";

            items.Add(new MarketSummaryItem
            {
                Ticker = reader.GetString(0),
                CompanyName = reader.GetString(1),
                Exchange = reader.GetString(2),
                Industry = reader.GetString(3),
                Year = reader.GetInt32(4),
                Standard = "Thông tư 99/2025/TT-BTC & TT 200/2014/TT-BTC",
                ShortTermAssets = Convert.ToDecimal(reader.GetDouble(5)),
                CashAndEquivalents = Convert.ToDecimal(reader.GetDouble(6)),
                Inventories = Convert.ToDecimal(reader.GetDouble(7)),
                LongTermAssets = Convert.ToDecimal(reader.GetDouble(8)),
                FixedAssets = Convert.ToDecimal(reader.GetDouble(9)),
                TotalAssets = totalAssets,
                Liabilities = Convert.ToDecimal(reader.GetDouble(11)),
                ShortTermDebt = Convert.ToDecimal(reader.GetDouble(12)),
                LongTermDebt = Convert.ToDecimal(reader.GetDouble(13)),
                Equity = Convert.ToDecimal(reader.GetDouble(14)),
                TotalResources = totalResources,
                NetRevenue = Convert.ToDecimal(reader.GetDouble(16)),
                CostOfGoodsSold = Convert.ToDecimal(reader.GetDouble(17)),
                GrossProfit = Convert.ToDecimal(reader.GetDouble(18)),
                OperatingProfit = Convert.ToDecimal(reader.GetDouble(19)),
                ProfitBeforeTax = Convert.ToDecimal(reader.GetDouble(20)),
                ProfitAfterTax = Convert.ToDecimal(reader.GetDouble(21)),
                BasicEarningsPerShare = Convert.ToDecimal(reader.GetDouble(22)),
                OperatingCashFlow = Convert.ToDecimal(reader.GetDouble(23)),
                InvestingCashFlow = Convert.ToDecimal(reader.GetDouble(24)),
                FinancingCashFlow = Convert.ToDecimal(reader.GetDouble(25)),
                NetCashFlow = Convert.ToDecimal(reader.GetDouble(26)),
                EndingCash = Convert.ToDecimal(reader.GetDouble(27)),
                AuditFirm = reader.GetString(28),
                AuditorOpinion = reader.GetString(29),
                BalanceStatus = status,
                BalanceDiscrepancy = diff
            });
        }

        return items;
    }
}
