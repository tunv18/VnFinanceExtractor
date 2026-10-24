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
                    other_short_term_assets REAL,
                    short_term_investments REAL,
                    short_term_receivables REAL,
                    long_term_receivables REAL,
                    investment_property REAL,
                    long_term_in_progress_assets REAL,
                    long_term_investments REAL,
                    other_long_term_assets REAL,
                    short_term_liabilities REAL,
                    long_term_liabilities REAL,
                    share_capital REAL,
                    share_premium REAL,
                    undistributed_earnings REAL,
                    source_file TEXT,
                    updated_at TEXT,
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
                    revenue_deductions REAL,
                    financial_income REAL,
                    financial_expenses REAL,
                    interest_expense REAL,
                    selling_expenses REAL,
                    general_admin_expenses REAL,
                    other_income REAL,
                    other_expenses REAL,
                    other_profit REAL,
                    current_tax_expense REAL,
                    deferred_tax_expense REAL,
                    source_file TEXT,
                    updated_at TEXT,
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
                    source_file TEXT,
                    updated_at TEXT,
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

                -- Sổ theo dõi tiến độ tải BCTC theo kỳ của từng mã (phục vụ phát hiện nộp chậm / nộp bù)
                CREATE TABLE IF NOT EXISTS report_period_state (
                    ticker TEXT,
                    year INTEGER,
                    quarter INTEGER,
                    kind TEXT,
                    first_fetched_at TEXT,
                    last_checked_at TEXT,
                    last_changed_at TEXT,
                    latest_period_known TEXT,
                    PRIMARY KEY (ticker, year, quarter)
                );

                -- Nhật ký các lần tự động tải theo mùa báo cáo tài chính
                CREATE TABLE IF NOT EXISTS sync_jobs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    preset TEXT,
                    mode TEXT,
                    season_code TEXT,
                    started_at TEXT,
                    finished_at TEXT,
                    ticker_count INTEGER,
                    periods_saved INTEGER,
                    result TEXT
                );

                CREATE INDEX IF NOT EXISTS idx_balance_sheets_ticker ON balance_sheets(ticker, year, quarter);
                CREATE INDEX IF NOT EXISTS idx_report_period_state_last_checked ON report_period_state(last_checked_at);
            ";

            using var command = new SqliteCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }

        await EnsureOptionalColumnsAsync();
    }

    /// <summary>
    /// Bổ sung cột mới cho cơ sở dữ liệu được tạo từ phiên bản trước (không làm mất dữ liệu đã tải).
    /// </summary>
    private async Task EnsureOptionalColumnsAsync()
    {
        var columns = new (string Table, string Column, string Type)[]
        {
            ("balance_sheets", "other_short_term_assets", "REAL"),
            ("balance_sheets", "short_term_investments", "REAL"),
            ("balance_sheets", "short_term_receivables", "REAL"),
            ("balance_sheets", "long_term_receivables", "REAL"),
            ("balance_sheets", "investment_property", "REAL"),
            ("balance_sheets", "long_term_in_progress_assets", "REAL"),
            ("balance_sheets", "long_term_investments", "REAL"),
            ("balance_sheets", "other_long_term_assets", "REAL"),
            ("balance_sheets", "short_term_liabilities", "REAL"),
            ("balance_sheets", "long_term_liabilities", "REAL"),
            ("balance_sheets", "share_capital", "REAL"),
            ("balance_sheets", "share_premium", "REAL"),
            ("balance_sheets", "undistributed_earnings", "REAL"),
            ("balance_sheets", "source_file", "TEXT"),
            ("balance_sheets", "updated_at", "TEXT"),
            ("income_statements", "revenue_deductions", "REAL"),
            ("income_statements", "financial_income", "REAL"),
            ("income_statements", "financial_expenses", "REAL"),
            ("income_statements", "interest_expense", "REAL"),
            ("income_statements", "selling_expenses", "REAL"),
            ("income_statements", "general_admin_expenses", "REAL"),
            ("income_statements", "other_income", "REAL"),
            ("income_statements", "other_expenses", "REAL"),
            ("income_statements", "other_profit", "REAL"),
            ("income_statements", "current_tax_expense", "REAL"),
            ("income_statements", "deferred_tax_expense", "REAL"),
            ("income_statements", "source_file", "TEXT"),
            ("income_statements", "updated_at", "TEXT"),
            ("cash_flows", "source_file", "TEXT"),
            ("cash_flows", "updated_at", "TEXT")
        };

        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();
            var existing = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (var table in columns.Select(c => c.Table).Distinct())
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using var info = new SqliteCommand($"PRAGMA table_info({table});", connection);
                using var reader = await info.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    set.Add(reader.GetString(1));
                }
                existing[table] = set;
            }

            foreach (var (table, column, type) in columns)
            {
                if (existing[table].Contains(column)) continue;
                using var alter = new SqliteCommand($"ALTER TABLE {table} ADD COLUMN {column} {type};", connection);
                try
                {
                    await alter.ExecuteNonQueryAsync();
                }
                catch (SqliteException)
                {
                    // Cột đã được thêm bởi tiến trình khác.
                }
            }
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

    public async Task SaveBalanceSheetAsync(BalanceSheet bs, string? sourceFile = null)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();

            string sql = @"
                INSERT OR REPLACE INTO balance_sheets 
                (ticker, year, quarter, short_term_assets, cash_and_equivalents, inventories, long_term_assets, fixed_assets, total_assets, liabilities, short_term_debt, long_term_debt, equity, total_resources,
                 other_short_term_assets, short_term_investments, short_term_receivables, long_term_receivables, investment_property, long_term_in_progress_assets, long_term_investments, other_long_term_assets,
                 short_term_liabilities, long_term_liabilities, share_capital, share_premium, undistributed_earnings, source_file, updated_at)
                VALUES ($ticker, $year, $quarter, $short_term_assets, $cash_and_equivalents, $inventories, $long_term_assets, $fixed_assets, $total_assets, $liabilities, $short_term_debt, $long_term_debt, $equity, $total_resources,
                 $other_short_term_assets, $short_term_investments, $short_term_receivables, $long_term_receivables, $investment_property, $long_term_in_progress_assets, $long_term_investments, $other_long_term_assets,
                 $short_term_liabilities, $long_term_liabilities, $share_capital, $share_premium, $undistributed_earnings, $source_file, $updated_at);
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
            cmd.Parameters.AddWithValue("$other_short_term_assets", (double)bs.OtherShortTermAssets);
            cmd.Parameters.AddWithValue("$short_term_investments", (double)bs.ShortTermInvestments);
            cmd.Parameters.AddWithValue("$short_term_receivables", (double)bs.ShortTermReceivables);
            cmd.Parameters.AddWithValue("$long_term_receivables", (double)bs.LongTermReceivables);
            cmd.Parameters.AddWithValue("$investment_property", (double)bs.InvestmentProperty);
            cmd.Parameters.AddWithValue("$long_term_in_progress_assets", (double)bs.LongTermInProgressAssets);
            cmd.Parameters.AddWithValue("$long_term_investments", (double)bs.LongTermInvestments);
            cmd.Parameters.AddWithValue("$other_long_term_assets", (double)bs.OtherLongTermAssets);
            cmd.Parameters.AddWithValue("$short_term_liabilities", (double)bs.ShortTermLiabilities);
            cmd.Parameters.AddWithValue("$long_term_liabilities", (double)bs.LongTermLiabilities);
            cmd.Parameters.AddWithValue("$share_capital", (double)bs.ShareCapital);
            cmd.Parameters.AddWithValue("$share_premium", (double)bs.SharePremium);
            cmd.Parameters.AddWithValue("$undistributed_earnings", (double)bs.UndistributedEarnings);
            cmd.Parameters.AddWithValue("$source_file", (object?)sourceFile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$updated_at", DateTime.UtcNow.ToString("o"));

            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SaveIncomeStatementAsync(IncomeStatement inc, string? sourceFile = null)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();

            string sql = @"
                INSERT OR REPLACE INTO income_statements 
                (ticker, year, quarter, gross_revenue, net_revenue, cogs, gross_profit, operating_profit, pbt, pat, eps,
                 revenue_deductions, financial_income, financial_expenses, interest_expense, selling_expenses, general_admin_expenses,
                 other_income, other_expenses, other_profit, current_tax_expense, deferred_tax_expense, source_file, updated_at)
                VALUES ($ticker, $year, $quarter, $gross_revenue, $net_revenue, $cogs, $gross_profit, $operating_profit, $pbt, $pat, $eps,
                 $revenue_deductions, $financial_income, $financial_expenses, $interest_expense, $selling_expenses, $general_admin_expenses,
                 $other_income, $other_expenses, $other_profit, $current_tax_expense, $deferred_tax_expense, $source_file, $updated_at);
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
            cmd.Parameters.AddWithValue("$revenue_deductions", (double)inc.RevenueDeductions);
            cmd.Parameters.AddWithValue("$financial_income", (double)inc.FinancialIncome);
            cmd.Parameters.AddWithValue("$financial_expenses", (double)inc.FinancialExpenses);
            cmd.Parameters.AddWithValue("$interest_expense", (double)inc.InterestExpense);
            cmd.Parameters.AddWithValue("$selling_expenses", (double)inc.SellingExpenses);
            cmd.Parameters.AddWithValue("$general_admin_expenses", (double)inc.GeneralAdminExpenses);
            cmd.Parameters.AddWithValue("$other_income", (double)inc.OtherIncome);
            cmd.Parameters.AddWithValue("$other_expenses", (double)inc.OtherExpenses);
            cmd.Parameters.AddWithValue("$other_profit", (double)inc.OtherProfit);
            cmd.Parameters.AddWithValue("$current_tax_expense", (double)inc.CurrentTaxExpense);
            cmd.Parameters.AddWithValue("$deferred_tax_expense", (double)inc.DeferredTaxExpense);
            cmd.Parameters.AddWithValue("$source_file", (object?)sourceFile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$updated_at", DateTime.UtcNow.ToString("o"));

            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SaveCashFlowAsync(CashFlowStatement cf, string? sourceFile = null)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();

            string sql = @"
                INSERT OR REPLACE INTO cash_flows 
                (ticker, year, quarter, operating_cf, investing_cf, financing_cf, net_cf, beginning_cash, ending_cash, source_file, updated_at)
                VALUES ($ticker, $year, $quarter, $operating_cf, $investing_cf, $financing_cf, $net_cf, $beginning_cash, $ending_cash, $source_file, $updated_at);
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
            cmd.Parameters.AddWithValue("$source_file", (object?)sourceFile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$updated_at", DateTime.UtcNow.ToString("o"));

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

    // --- TRUY VẤN CHUỖI THỜI GIAN (đọc lại toàn bộ số liệu đã lưu từ SQLite) ---

    public async Task<ReportBatch> GetReportBatchAsync(string ticker, ReportPeriodFilter? filter = null)
    {
        filter ??= ReportPeriodFilter.All;
        var batch = new ReportBatch { Ticker = ticker };

        using var connection = await CreateOpenConnectionAsync();

        using (var cmd = new SqliteCommand("SELECT * FROM balance_sheets WHERE ticker = $ticker ORDER BY year, quarter;", connection))
        {
            cmd.Parameters.AddWithValue("$ticker", ticker);
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var bs = ReadBalanceSheet(reader);
                if (filter.Accept(new ReportPeriod(bs.Year, bs.Quarter))) batch.BalanceSheets.Add(bs);
            }
        }

        using (var cmd = new SqliteCommand("SELECT * FROM income_statements WHERE ticker = $ticker ORDER BY year, quarter;", connection))
        {
            cmd.Parameters.AddWithValue("$ticker", ticker);
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var inc = ReadIncomeStatement(reader);
                if (filter.Accept(new ReportPeriod(inc.Year, inc.Quarter))) batch.IncomeStatements.Add(inc);
            }
        }

        using (var cmd = new SqliteCommand("SELECT * FROM cash_flows WHERE ticker = $ticker ORDER BY year, quarter;", connection))
        {
            cmd.Parameters.AddWithValue("$ticker", ticker);
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var cf = ReadCashFlow(reader);
                if (filter.Accept(new ReportPeriod(cf.Year, cf.Quarter))) batch.CashFlows.Add(cf);
            }
        }

        batch.BalanceSheets.Sort((a, b) => new ReportPeriod(a.Year, a.Quarter).CompareTo(new ReportPeriod(b.Year, b.Quarter)));
        batch.IncomeStatements.Sort((a, b) => new ReportPeriod(a.Year, a.Quarter).CompareTo(new ReportPeriod(b.Year, b.Quarter)));
        batch.CashFlows.Sort((a, b) => new ReportPeriod(a.Year, a.Quarter).CompareTo(new ReportPeriod(b.Year, b.Quarter)));

        return batch;
    }

    /// <summary>Các mã đã có dữ liệu trong bảng cân đối kế toán.</summary>
    public async Task<HashSet<string>> GetTickersWithDataAsync()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var connection = await CreateOpenConnectionAsync();
        using var cmd = new SqliteCommand("SELECT DISTINCT ticker FROM balance_sheets;", connection);
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            set.Add(reader.GetString(0));
        }
        return set;
    }

    public async Task<HashSet<ReportPeriod>> GetStoredPeriodsAsync(string ticker)
    {
        var set = new HashSet<ReportPeriod>();
        using var connection = await CreateOpenConnectionAsync();
        using var cmd = new SqliteCommand("SELECT year, quarter FROM balance_sheets WHERE ticker = $ticker;", connection);
        cmd.Parameters.AddWithValue("$ticker", ticker);
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            set.Add(new ReportPeriod(reader.GetInt32(0), reader.GetInt32(1)));
        }
        return set;
    }

    public async Task<Dictionary<(string Ticker, int Year, int Quarter), ReportPeriodState>> GetPeriodStatesAsync(string? ticker = null)
    {
        var map = new Dictionary<(string, int, int), ReportPeriodState>();
        using var connection = await CreateOpenConnectionAsync();

        string sql = "SELECT ticker, year, quarter, kind, first_fetched_at, last_checked_at, last_changed_at, latest_period_known FROM report_period_state";
        if (!string.IsNullOrWhiteSpace(ticker)) sql += " WHERE ticker = $ticker";
        sql += ";";

        using var cmd = new SqliteCommand(sql, connection);
        if (!string.IsNullOrWhiteSpace(ticker)) cmd.Parameters.AddWithValue("$ticker", ticker);

        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var state = new ReportPeriodState
            {
                Ticker = reader.GetString(0),
                Year = reader.GetInt32(1),
                Quarter = reader.GetInt32(2),
                Kind = reader.IsDBNull(3) ? "AUTO" : reader.GetString(3),
                FirstFetchedAt = reader.IsDBNull(4) ? null : reader.GetString(4),
                LastCheckedAt = reader.IsDBNull(5) ? null : reader.GetString(5),
                LastChangedAt = reader.IsDBNull(6) ? null : reader.GetString(6),
                LatestPeriodKnown = reader.IsDBNull(7) ? string.Empty : reader.GetString(7)
            };
            map[(state.Ticker, state.Year, state.Quarter)] = state;
        }

        return map;
    }

    /// <summary>
    /// Ghi nhận trạng thái một kỳ: lần đầu thấy, lần kiểm tra gần nhất và kỳ mới nhất đã biết của mã.
    /// </summary>
    public async Task UpsertPeriodStateAsync(string ticker, int year, int quarter, string kind, string latestPeriodKnown, bool isNew)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();
            string now = DateTime.UtcNow.ToString("o");

            string sql = @"
                INSERT INTO report_period_state (ticker, year, quarter, kind, first_fetched_at, last_checked_at, last_changed_at, latest_period_known)
                VALUES ($ticker, $year, $quarter, $kind, $now, $now, $now, $latest)
                ON CONFLICT(ticker, year, quarter) DO UPDATE SET
                    last_checked_at = excluded.last_checked_at,
                    kind = CASE WHEN report_period_state.kind = 'MANUAL' THEN 'MANUAL' ELSE excluded.kind END,
                    last_changed_at = CASE WHEN $isNew = 1 THEN excluded.last_checked_at ELSE report_period_state.last_changed_at END,
                    latest_period_known = excluded.latest_period_known;
            ";

            using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("$ticker", ticker);
            cmd.Parameters.AddWithValue("$year", year);
            cmd.Parameters.AddWithValue("$quarter", quarter);
            cmd.Parameters.AddWithValue("$kind", kind);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$latest", latestPeriodKnown);
            cmd.Parameters.AddWithValue("$isNew", isNew ? 1 : 0);

            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Ghi nhận một lần kiểm tra mà chưa phát hiện kỳ mới (thăm dò ngoài mùa / sau hạn nộp).</summary>
    public async Task TouchTickerCheckedAsync(string ticker, string? latestPeriodKnown)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();
            using var cmd = new SqliteCommand(@"
                UPDATE report_period_state SET last_checked_at = $now,
                    latest_period_known = COALESCE($latest, latest_period_known)
                WHERE ticker = $ticker;", connection);
            cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("$latest", string.IsNullOrEmpty(latestPeriodKnown) ? DBNull.Value : latestPeriodKnown);
            cmd.Parameters.AddWithValue("$ticker", ticker);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task LogSyncJobAsync(string preset, string mode, string seasonCode, DateTime startedAtUtc, int tickerCount, int periodsSaved, string result)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();
            using var cmd = new SqliteCommand(@"
                INSERT INTO sync_jobs (preset, mode, season_code, started_at, finished_at, ticker_count, periods_saved, result)
                VALUES ($preset, $mode, $season, $started, $finished, $tickers, $periods, $result);", connection);
            cmd.Parameters.AddWithValue("$preset", preset);
            cmd.Parameters.AddWithValue("$mode", mode);
            cmd.Parameters.AddWithValue("$season", seasonCode);
            cmd.Parameters.AddWithValue("$started", startedAtUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$finished", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("$tickers", tickerCount);
            cmd.Parameters.AddWithValue("$periods", periodsSaved);
            cmd.Parameters.AddWithValue("$result", result);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<List<SyncJobRecord>> GetRecentSyncJobsAsync(int limit = 30)
    {
        var list = new List<SyncJobRecord>();
        using var connection = await CreateOpenConnectionAsync();
        using var cmd = new SqliteCommand("SELECT preset, mode, season_code, started_at, finished_at, ticker_count, periods_saved, result FROM sync_jobs ORDER BY id DESC LIMIT $limit;", connection);
        cmd.Parameters.AddWithValue("$limit", limit);
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new SyncJobRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetInt32(5),
                reader.GetInt32(6),
                reader.IsDBNull(7) ? string.Empty : reader.GetString(7)));
        }
        return list;
    }

    private static BalanceSheet ReadBalanceSheet(SqliteDataReader r)
    {
        return new BalanceSheet
        {
            Ticker = r.GetString(r.GetOrdinal("ticker")),
            Year = r.GetInt32(r.GetOrdinal("year")),
            Quarter = r.GetInt32(r.GetOrdinal("quarter")),
            ShortTermAssets = ReadDecimal(r, "short_term_assets"),
            CashAndEquivalents = ReadDecimal(r, "cash_and_equivalents"),
            Inventories = ReadDecimal(r, "inventories"),
            LongTermAssets = ReadDecimal(r, "long_term_assets"),
            FixedAssets = ReadDecimal(r, "fixed_assets"),
            TotalAssets = ReadDecimal(r, "total_assets"),
            Liabilities = ReadDecimal(r, "liabilities"),
            ShortTermDebt = ReadDecimal(r, "short_term_debt"),
            LongTermDebt = ReadDecimal(r, "long_term_debt"),
            Equity = ReadDecimal(r, "equity"),
            TotalResources = ReadDecimal(r, "total_resources"),
            OtherShortTermAssets = ReadDecimal(r, "other_short_term_assets"),
            ShortTermInvestments = ReadDecimal(r, "short_term_investments"),
            ShortTermReceivables = ReadDecimal(r, "short_term_receivables"),
            LongTermReceivables = ReadDecimal(r, "long_term_receivables"),
            InvestmentProperty = ReadDecimal(r, "investment_property"),
            LongTermInProgressAssets = ReadDecimal(r, "long_term_in_progress_assets"),
            LongTermInvestments = ReadDecimal(r, "long_term_investments"),
            OtherLongTermAssets = ReadDecimal(r, "other_long_term_assets"),
            ShortTermLiabilities = ReadDecimal(r, "short_term_liabilities"),
            LongTermLiabilities = ReadDecimal(r, "long_term_liabilities"),
            ShareCapital = ReadDecimal(r, "share_capital"),
            SharePremium = ReadDecimal(r, "share_premium"),
            UndistributedEarnings = ReadDecimal(r, "undistributed_earnings")
        };
    }

    private static IncomeStatement ReadIncomeStatement(SqliteDataReader r)
    {
        return new IncomeStatement
        {
            Ticker = r.GetString(r.GetOrdinal("ticker")),
            Year = r.GetInt32(r.GetOrdinal("year")),
            Quarter = r.GetInt32(r.GetOrdinal("quarter")),
            GrossRevenue = ReadDecimal(r, "gross_revenue"),
            NetRevenue = ReadDecimal(r, "net_revenue"),
            CostOfGoodsSold = ReadDecimal(r, "cogs"),
            GrossProfit = ReadDecimal(r, "gross_profit"),
            OperatingProfit = ReadDecimal(r, "operating_profit"),
            ProfitBeforeTax = ReadDecimal(r, "pbt"),
            ProfitAfterTax = ReadDecimal(r, "pat"),
            BasicEarningsPerShare = ReadDecimal(r, "eps"),
            RevenueDeductions = ReadDecimal(r, "revenue_deductions"),
            FinancialIncome = ReadDecimal(r, "financial_income"),
            FinancialExpenses = ReadDecimal(r, "financial_expenses"),
            InterestExpense = ReadDecimal(r, "interest_expense"),
            SellingExpenses = ReadDecimal(r, "selling_expenses"),
            GeneralAdminExpenses = ReadDecimal(r, "general_admin_expenses"),
            OtherIncome = ReadDecimal(r, "other_income"),
            OtherExpenses = ReadDecimal(r, "other_expenses"),
            OtherProfit = ReadDecimal(r, "other_profit"),
            CurrentTaxExpense = ReadDecimal(r, "current_tax_expense"),
            DeferredTaxExpense = ReadDecimal(r, "deferred_tax_expense")
        };
    }

    private static CashFlowStatement ReadCashFlow(SqliteDataReader r)
    {
        return new CashFlowStatement
        {
            Ticker = r.GetString(r.GetOrdinal("ticker")),
            Year = r.GetInt32(r.GetOrdinal("year")),
            Quarter = r.GetInt32(r.GetOrdinal("quarter")),
            OperatingCashFlow = ReadDecimal(r, "operating_cf"),
            InvestingCashFlow = ReadDecimal(r, "investing_cf"),
            FinancingCashFlow = ReadDecimal(r, "financing_cf"),
            NetCashFlow = ReadDecimal(r, "net_cf"),
            BeginningCash = ReadDecimal(r, "beginning_cash"),
            EndingCash = ReadDecimal(r, "ending_cash")
        };
    }

    private static decimal ReadDecimal(SqliteDataReader r, string column)
    {
        int i;
        try
        {
            i = r.GetOrdinal(column);
        }
        catch (IndexOutOfRangeException)
        {
            return 0m;
        }

        return r.IsDBNull(i) ? 0m : Convert.ToDecimal(r.GetDouble(i));
    }

    public async Task<Dictionary<string, int>> GetStatsAsync()
    {
        var stats = new Dictionary<string, int>();
        using var connection = await CreateOpenConnectionAsync();

        string[] tables = ["processed_files", "balance_sheets", "income_statements", "cash_flows", "financial_ratios", "audit_logs", "auditor_opinions", "report_period_state", "sync_jobs"];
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
