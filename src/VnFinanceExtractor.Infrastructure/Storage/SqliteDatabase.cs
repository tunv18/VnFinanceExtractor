using System.Text.Json;
using Microsoft.Data.Sqlite;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Analytics;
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
            Cache = SqliteCacheMode.Default,
            Pooling = true,
            DefaultTimeout = 30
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
                PRAGMA journal_mode = WAL;
                -- Bảng ghi nhận các file đã xử lý để không bao giờ xử lý lại (Checkpoint & Deduplication)
                CREATE TABLE IF NOT EXISTS financial_documents (
                    source_file TEXT PRIMARY KEY, ticker TEXT NOT NULL, year INTEGER NOT NULL, quarter INTEGER NOT NULL,
                    scope TEXT NOT NULL, source_sha256 TEXT NOT NULL, document_json TEXT NOT NULL, updated_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_financial_documents_period ON financial_documents(ticker,year,quarter,updated_at);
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

                CREATE TABLE IF NOT EXISTS financial_supplements (
                    ticker TEXT NOT NULL,year INTEGER NOT NULL,quarter INTEGER NOT NULL,field TEXT NOT NULL,
                    provider TEXT NOT NULL,payload_json TEXT NOT NULL,updated_at TEXT NOT NULL,
                    PRIMARY KEY(ticker,year,quarter,field,provider)
                );
                CREATE TABLE IF NOT EXISTS financial_supplement_history (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,payload_json TEXT NOT NULL,entered_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS app_metadata (name TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT OR IGNORE INTO app_metadata (name, value) VALUES ('database_id',lower(hex(randomblob(16))));
                CREATE TABLE IF NOT EXISTS pdf_digitalizations (
                    source_file TEXT PRIMARY KEY, ticker TEXT NOT NULL, year INTEGER NOT NULL, quarter INTEGER NOT NULL,
                    is_complete INTEGER NOT NULL, workbook_path TEXT NOT NULL, snapshot_path TEXT NOT NULL,
                    parser_version TEXT NOT NULL, basis_stamp TEXT NOT NULL DEFAULT '', updated_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_pdf_digitalizations_period ON pdf_digitalizations(ticker, year, quarter);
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
            ("pdf_digitalizations", "basis_stamp", "TEXT NOT NULL DEFAULT ''"),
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
            ("cash_flows", "updated_at", "TEXT"),
            ("balance_sheets", "evidence_json", "TEXT"),
            ("income_statements", "evidence_json", "TEXT"),
            ("cash_flows", "evidence_json", "TEXT"),
            ("auditor_opinions", "source_file", "TEXT")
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

            await RemediateSpecializedStatementsAsync(connection);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task RemediateSpecializedStatementsAsync(SqliteConnection connection)
    {
        try
        {
            using (var checkCmd = new SqliteCommand("SELECT value FROM app_metadata WHERE name = 'remediated_specialized_statements_v3';", connection))
            {
                var val = await checkCmd.ExecuteScalarAsync();
                if (val != null && val.ToString() == "1") return;
            }

            var specializedTickers = FinancialReportingClassifier.BankTickers
                .Concat(FinancialReportingClassifier.SecuritiesTickers)
                .Concat(FinancialReportingClassifier.InsuranceTickers)
                .Select(t => $"'{t}'");
            string inClause = string.Join(",", specializedTickers);

            using (var cmd = new SqliteCommand($@"
                SELECT ticker, year, quarter, evidence_json FROM balance_sheets 
                WHERE (ticker IN ({inClause}) OR evidence_json LIKE '%structured-v1%') AND evidence_json IS NOT NULL AND evidence_json <> '';", connection))
            using (var reader = await cmd.ExecuteReaderAsync())
            {
                var updates = new List<(string Ticker, int Year, int Quarter, StatementEvidence Evidence, decimal Assets, decimal Liab, decimal Eq, decimal Res)>();
                while (await reader.ReadAsync())
                {
                    string ticker = reader.GetString(0);
                    int year = reader.GetInt32(1);
                    int quarter = reader.GetInt32(2);
                    string json = reader.GetString(3);
                    try
                    {
                        var ev = JsonSerializer.Deserialize<StatementEvidence>(json, FinancialJsonOptions.Database);
                        if (ev?.Rows == null || ev.Rows.Count == 0) continue;
                        if (ev.ExtractionVersion == "structured-v1") ev.UnverifiedFields.Clear();
                        var fam = FinancialReportingClassifier.DetectByTicker(ticker);
                        if (fam == FinancialReportingFamily.Unknown && ev.ReportingFamily != FinancialReportingFamily.Unknown)
                            fam = ev.ReportingFamily;
                        bool familyChanged = fam != FinancialReportingFamily.Unknown && ev.ReportingFamily != fam;
                        if (fam != FinancialReportingFamily.Unknown) ev.ReportingFamily = fam;

                        var bsModel = new BalanceSheet { Ticker = ticker, Year = year, Quarter = quarter, Evidence = ev, StandardRows = ev.Rows };
                        Clients.CafeFFinancialClient.MapFields(bsModel, "BS", ev, ev.Rows);
                        if (bsModel.TotalAssets == 0 && bsModel.TotalResources > 0)
                        {
                            bsModel.TotalAssets = bsModel.TotalResources;
                            ev.Values["TotalAssets"] = bsModel.TotalAssets;
                            ev.Fields.Add("TotalAssets");
                        }
                        else if (bsModel.TotalResources == 0 && bsModel.TotalAssets > 0)
                        {
                            bsModel.TotalResources = bsModel.TotalAssets;
                            ev.Values["TotalResources"] = bsModel.TotalResources;
                            ev.Fields.Add("TotalResources");
                        }
                        if (bsModel.Equity == 0 && bsModel.TotalResources > 0 && bsModel.Liabilities > 0 && bsModel.TotalResources > bsModel.Liabilities)
                        {
                            bsModel.Equity = bsModel.TotalResources - bsModel.Liabilities;
                            ev.Values["Equity"] = bsModel.Equity;
                            ev.Fields.Add("Equity");
                        }
                        if (familyChanged || bsModel.TotalAssets > 0 || bsModel.TotalResources > 0)
                            updates.Add((ticker, year, quarter, ev, bsModel.TotalAssets, bsModel.Liabilities, bsModel.Equity, bsModel.TotalResources));
                    }
                    catch { }
                }
                reader.Close();
                foreach (var u in updates)
                {
                    using var upCmd = new SqliteCommand(@"
                        UPDATE balance_sheets SET total_assets = $ta, liabilities = $liab, equity = $eq, total_resources = $tr, evidence_json = $ev
                        WHERE ticker = $ticker AND year = $year AND quarter = $quarter;", connection);
                    upCmd.Parameters.AddWithValue("$ta", (double)u.Assets);
                    upCmd.Parameters.AddWithValue("$liab", (double)u.Liab);
                    upCmd.Parameters.AddWithValue("$eq", (double)u.Eq);
                    upCmd.Parameters.AddWithValue("$tr", (double)u.Res);
                    upCmd.Parameters.AddWithValue("$ev", JsonSerializer.Serialize(u.Evidence, FinancialJsonOptions.Database));
                    upCmd.Parameters.AddWithValue("$ticker", u.Ticker);
                    upCmd.Parameters.AddWithValue("$year", u.Year);
                    upCmd.Parameters.AddWithValue("$quarter", u.Quarter);
                    await upCmd.ExecuteNonQueryAsync();
                }
            }

            using (var cmd = new SqliteCommand($@"
                SELECT ticker, year, quarter, evidence_json FROM income_statements 
                WHERE (ticker IN ({inClause}) OR evidence_json LIKE '%structured-v1%') AND evidence_json IS NOT NULL AND evidence_json <> '';", connection))
            using (var reader = await cmd.ExecuteReaderAsync())
            {
                var updates = new List<(string Ticker, int Year, int Quarter, StatementEvidence Evidence, decimal Revenue, decimal Pbt, decimal Pat)>();
                while (await reader.ReadAsync())
                {
                    string ticker = reader.GetString(0);
                    int year = reader.GetInt32(1);
                    int quarter = reader.GetInt32(2);
                    string json = reader.GetString(3);
                    try
                    {
                        var ev = JsonSerializer.Deserialize<StatementEvidence>(json, FinancialJsonOptions.Database);
                        if (ev?.Rows == null || ev.Rows.Count == 0) continue;
                        if (ev.ExtractionVersion == "structured-v1") ev.UnverifiedFields.Clear();
                        var fam = FinancialReportingClassifier.DetectByTicker(ticker);
                        if (fam == FinancialReportingFamily.Unknown && ev.ReportingFamily != FinancialReportingFamily.Unknown)
                            fam = ev.ReportingFamily;
                        bool familyChanged = fam != FinancialReportingFamily.Unknown && ev.ReportingFamily != fam;
                        if (fam != FinancialReportingFamily.Unknown) ev.ReportingFamily = fam;

                        var isModel = new IncomeStatement { Ticker = ticker, Year = year, Quarter = quarter, Evidence = ev, StandardRows = ev.Rows };
                        Clients.CafeFFinancialClient.MapFields(isModel, "IS", ev, ev.Rows);
                        if (familyChanged || isModel.NetRevenue > 0 || isModel.ProfitAfterTax != 0)
                            updates.Add((ticker, year, quarter, ev, isModel.NetRevenue, isModel.ProfitBeforeTax, isModel.ProfitAfterTax));
                    }
                    catch { }
                }
                reader.Close();
                foreach (var u in updates)
                {
                    using var upCmd = new SqliteCommand(@"
                        UPDATE income_statements SET net_revenue = $nr, pbt = $pbt, pat = $pat, evidence_json = $ev
                        WHERE ticker = $ticker AND year = $year AND quarter = $quarter;", connection);
                    upCmd.Parameters.AddWithValue("$nr", (double)u.Revenue);
                    upCmd.Parameters.AddWithValue("$pbt", (double)u.Pbt);
                    upCmd.Parameters.AddWithValue("$pat", (double)u.Pat);
                    upCmd.Parameters.AddWithValue("$ev", JsonSerializer.Serialize(u.Evidence, FinancialJsonOptions.Database));
                    upCmd.Parameters.AddWithValue("$ticker", u.Ticker);
                    upCmd.Parameters.AddWithValue("$year", u.Year);
                    upCmd.Parameters.AddWithValue("$quarter", u.Quarter);
                    await upCmd.ExecuteNonQueryAsync();
                }
            }

            using (var cmd = new SqliteCommand($@"
                SELECT ticker, year, quarter, evidence_json FROM cash_flows 
                WHERE (ticker IN ({inClause}) OR evidence_json LIKE '%structured-v1%') AND evidence_json IS NOT NULL AND evidence_json <> '';", connection))
            using (var reader = await cmd.ExecuteReaderAsync())
            {
                var updates = new List<(string Ticker, int Year, int Quarter, StatementEvidence Evidence, decimal Ocf, decimal Icf, decimal Fcf, decimal NetCf, decimal EndCash)>();
                while (await reader.ReadAsync())
                {
                    string ticker = reader.GetString(0);
                    int year = reader.GetInt32(1);
                    int quarter = reader.GetInt32(2);
                    string json = reader.GetString(3);
                    try
                    {
                        var ev = JsonSerializer.Deserialize<StatementEvidence>(json, FinancialJsonOptions.Database);
                        if (ev?.Rows == null || ev.Rows.Count == 0) continue;
                        if (ev.ExtractionVersion == "structured-v1") ev.UnverifiedFields.Clear();
                        var fam = FinancialReportingClassifier.DetectByTicker(ticker);
                        if (fam == FinancialReportingFamily.Unknown && ev.ReportingFamily != FinancialReportingFamily.Unknown)
                            fam = ev.ReportingFamily;
                        bool familyChanged = fam != FinancialReportingFamily.Unknown && ev.ReportingFamily != fam;
                        if (fam != FinancialReportingFamily.Unknown) ev.ReportingFamily = fam;

                        var cfModel = new CashFlowStatement { Ticker = ticker, Year = year, Quarter = quarter, Evidence = ev, StandardRows = ev.Rows };
                        Clients.CafeFFinancialClient.MapFields(cfModel, "CF", ev, ev.Rows);
                        if (familyChanged || cfModel.OperatingCashFlow != 0 || cfModel.NetCashFlow != 0 || cfModel.EndingCash != 0)
                            updates.Add((ticker, year, quarter, ev, cfModel.OperatingCashFlow, cfModel.InvestingCashFlow, cfModel.FinancingCashFlow, cfModel.NetCashFlow, cfModel.EndingCash));
                    }
                    catch { }
                }
                reader.Close();
                foreach (var u in updates)
                {
                    using var upCmd = new SqliteCommand(@"
                        UPDATE cash_flows SET operating_cf = $ocf, investing_cf = $icf, financing_cf = $fcf, net_cf = $ncf, ending_cash = $ec, evidence_json = $ev
                        WHERE ticker = $ticker AND year = $year AND quarter = $quarter;", connection);
                    upCmd.Parameters.AddWithValue("$ocf", (double)u.Ocf);
                    upCmd.Parameters.AddWithValue("$icf", (double)u.Icf);
                    upCmd.Parameters.AddWithValue("$fcf", (double)u.Fcf);
                    upCmd.Parameters.AddWithValue("$ncf", (double)u.NetCf);
                    upCmd.Parameters.AddWithValue("$ec", (double)u.EndCash);
                    upCmd.Parameters.AddWithValue("$ev", JsonSerializer.Serialize(u.Evidence, FinancialJsonOptions.Database));
                    upCmd.Parameters.AddWithValue("$ticker", u.Ticker);
                    upCmd.Parameters.AddWithValue("$year", u.Year);
                    upCmd.Parameters.AddWithValue("$quarter", u.Quarter);
                    await upCmd.ExecuteNonQueryAsync();
                }
            }

            using (var setCmd = new SqliteCommand("INSERT OR REPLACE INTO app_metadata (name, value) VALUES ('remediated_specialized_statements_v3', '1');", connection))
            {
                await setCmd.ExecuteNonQueryAsync();
            }
        }
        catch { }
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
                 short_term_liabilities, long_term_liabilities, share_capital, share_premium, undistributed_earnings, source_file, updated_at, evidence_json)
                VALUES ($ticker, $year, $quarter, $short_term_assets, $cash_and_equivalents, $inventories, $long_term_assets, $fixed_assets, $total_assets, $liabilities, $short_term_debt, $long_term_debt, $equity, $total_resources,
                 $other_short_term_assets, $short_term_investments, $short_term_receivables, $long_term_receivables, $investment_property, $long_term_in_progress_assets, $long_term_investments, $other_long_term_assets,
                 $short_term_liabilities, $long_term_liabilities, $share_capital, $share_premium, $undistributed_earnings, $source_file, $updated_at, $evidence_json);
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
            cmd.Parameters.AddWithValue("$evidence_json", JsonSerializer.Serialize(CaptureEvidence(bs, bs.Evidence, bs.StandardRows, sourceFile), FinancialJsonOptions.Database));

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
                 other_income, other_expenses, other_profit, current_tax_expense, deferred_tax_expense, source_file, updated_at, evidence_json)
                VALUES ($ticker, $year, $quarter, $gross_revenue, $net_revenue, $cogs, $gross_profit, $operating_profit, $pbt, $pat, $eps,
                 $revenue_deductions, $financial_income, $financial_expenses, $interest_expense, $selling_expenses, $general_admin_expenses,
                 $other_income, $other_expenses, $other_profit, $current_tax_expense, $deferred_tax_expense, $source_file, $updated_at, $evidence_json);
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
            cmd.Parameters.AddWithValue("$evidence_json", JsonSerializer.Serialize(CaptureEvidence(inc, inc.Evidence, inc.StandardRows, sourceFile), FinancialJsonOptions.Database));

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
                (ticker, year, quarter, operating_cf, investing_cf, financing_cf, net_cf, beginning_cash, ending_cash, source_file, updated_at, evidence_json)
                VALUES ($ticker, $year, $quarter, $operating_cf, $investing_cf, $financing_cf, $net_cf, $beginning_cash, $ending_cash, $source_file, $updated_at, $evidence_json);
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
            cmd.Parameters.AddWithValue("$evidence_json", JsonSerializer.Serialize(CaptureEvidence(cf, cf.Evidence, cf.StandardRows, sourceFile), FinancialJsonOptions.Database));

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

    public async Task SaveAuditorOpinionAsync(AuditorOpinion op, string? sourceFile = null)
    {
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();

            string sql = @"
                INSERT OR REPLACE INTO auditor_opinions 
                (ticker, year, quarter, audit_firm, opinion_type, opinion_title, opinion_excerpt, has_emphasis, emphasis_text, auditor_names, audit_date, created_at, source_file)
                VALUES ($ticker, $year, $quarter, $audit_firm, $opinion_type, $opinion_title, $opinion_excerpt, $has_emphasis, $emphasis_text, $auditor_names, $audit_date, $created_at, $source_file);
            ";

            using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("$source_file", (object?)sourceFile ?? DBNull.Value);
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

    public async Task<ReportBatch> GetReportBatchAsync(string ticker, ReportPeriodFilter? filter = null, bool pdfOnly = true, ReportPeriod? exactPeriod = null)
    {
        filter ??= ReportPeriodFilter.All;
        var batch = new ReportBatch { Ticker = ticker };

        using var connection = await CreateOpenConnectionAsync();
        string periodClause = exactPeriod.HasValue ? " AND year = $year AND quarter = $quarter" : "";
        void Bind(SqliteCommand command)
        {
            command.Parameters.AddWithValue("$ticker", ticker);
            if (exactPeriod.HasValue)
            {
                command.Parameters.AddWithValue("$year", exactPeriod.Value.Year);
                command.Parameters.AddWithValue("$quarter", exactPeriod.Value.Quarter);
            }
        }

        using (var cmd = new SqliteCommand("SELECT * FROM balance_sheets WHERE ticker = $ticker"
            + (pdfOnly ? " AND source_file IS NOT NULL AND source_file <> ''" : "") + periodClause + " ORDER BY year, quarter;", connection))
        {
            Bind(cmd);
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var bs = ReadBalanceSheet(reader);
                if (filter.Accept(new ReportPeriod(bs.Year, bs.Quarter))) batch.BalanceSheets.Add(bs);
            }
        }

        using (var cmd = new SqliteCommand("SELECT * FROM income_statements WHERE ticker = $ticker"
            + (pdfOnly ? " AND source_file IS NOT NULL AND source_file <> ''" : "") + periodClause + " ORDER BY year, quarter;", connection))
        {
            Bind(cmd);
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var inc = ReadIncomeStatement(reader);
                if (filter.Accept(new ReportPeriod(inc.Year, inc.Quarter))) batch.IncomeStatements.Add(inc);
            }
        }

        using (var cmd = new SqliteCommand("SELECT * FROM cash_flows WHERE ticker = $ticker"
            + (pdfOnly ? " AND source_file IS NOT NULL AND source_file <> ''" : "") + periodClause + " ORDER BY year, quarter;", connection))
        {
            Bind(cmd);
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var cf = ReadCashFlow(reader);
                if (filter.Accept(new ReportPeriod(cf.Year, cf.Quarter))) batch.CashFlows.Add(cf);
            }
        }

        FinancialSupplementMerger.ApplyToBatch(batch, (await GetSupplementsAsync(ticker)).Where(x => filter.Accept(new ReportPeriod(x.Year, x.Quarter))
            && (!exactPeriod.HasValue || new ReportPeriod(x.Year, x.Quarter) == exactPeriod.Value)));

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

    public async Task<HashSet<ReportPeriod>> GetStoredPeriodsAsync(string ticker, bool pdfOnly = false)
    {
        var set = new HashSet<ReportPeriod>();
        using var connection = await CreateOpenConnectionAsync();
        using var cmd = new SqliteCommand("SELECT year, quarter FROM balance_sheets WHERE ticker = $ticker"
            + (pdfOnly ? " AND source_file IS NOT NULL AND source_file <> ''" : "") + ";", connection);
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
        var evidence = ReadEvidence(r);
        decimal Value(string column, string field) => evidence.Values.TryGetValue(field, out var exact) ? exact : ReadDecimal(r, column);
        return new BalanceSheet
        {
            Evidence = evidence,
            StandardRows = evidence.Rows,
            Ticker = r.GetString(r.GetOrdinal("ticker")),
            Year = r.GetInt32(r.GetOrdinal("year")),
            Quarter = r.GetInt32(r.GetOrdinal("quarter")),
            ShortTermAssets = Value("short_term_assets", nameof(BalanceSheet.ShortTermAssets)),
            CashAndEquivalents = Value("cash_and_equivalents", nameof(BalanceSheet.CashAndEquivalents)),
            Inventories = Value("inventories", nameof(BalanceSheet.Inventories)),
            LongTermAssets = Value("long_term_assets", nameof(BalanceSheet.LongTermAssets)),
            FixedAssets = Value("fixed_assets", nameof(BalanceSheet.FixedAssets)),
            TotalAssets = Value("total_assets", nameof(BalanceSheet.TotalAssets)),
            Liabilities = Value("liabilities", nameof(BalanceSheet.Liabilities)),
            ShortTermDebt = Value("short_term_debt", nameof(BalanceSheet.ShortTermDebt)),
            LongTermDebt = Value("long_term_debt", nameof(BalanceSheet.LongTermDebt)),
            Equity = Value("equity", nameof(BalanceSheet.Equity)),
            TotalResources = Value("total_resources", nameof(BalanceSheet.TotalResources)),
            OtherShortTermAssets = Value("other_short_term_assets", nameof(BalanceSheet.OtherShortTermAssets)),
            ShortTermInvestments = Value("short_term_investments", nameof(BalanceSheet.ShortTermInvestments)),
            ShortTermReceivables = Value("short_term_receivables", nameof(BalanceSheet.ShortTermReceivables)),
            LongTermReceivables = Value("long_term_receivables", nameof(BalanceSheet.LongTermReceivables)),
            InvestmentProperty = Value("investment_property", nameof(BalanceSheet.InvestmentProperty)),
            LongTermInProgressAssets = Value("long_term_in_progress_assets", nameof(BalanceSheet.LongTermInProgressAssets)),
            LongTermInvestments = Value("long_term_investments", nameof(BalanceSheet.LongTermInvestments)),
            OtherLongTermAssets = Value("other_long_term_assets", nameof(BalanceSheet.OtherLongTermAssets)),
            ShortTermLiabilities = Value("short_term_liabilities", nameof(BalanceSheet.ShortTermLiabilities)),
            LongTermLiabilities = Value("long_term_liabilities", nameof(BalanceSheet.LongTermLiabilities)),
            ShareCapital = Value("share_capital", nameof(BalanceSheet.ShareCapital)),
            SharePremium = Value("share_premium", nameof(BalanceSheet.SharePremium)),
            UndistributedEarnings = Value("undistributed_earnings", nameof(BalanceSheet.UndistributedEarnings))
        };
    }

    private static IncomeStatement ReadIncomeStatement(SqliteDataReader r)
    {
        var evidence = ReadEvidence(r);
        decimal Value(string column, string field) => evidence.Values.TryGetValue(field, out var exact) ? exact : ReadDecimal(r, column);
        return new IncomeStatement
        {
            Evidence = evidence,
            StandardRows = evidence.Rows,
            Ticker = r.GetString(r.GetOrdinal("ticker")),
            Year = r.GetInt32(r.GetOrdinal("year")),
            Quarter = r.GetInt32(r.GetOrdinal("quarter")),
            GrossRevenue = Value("gross_revenue", nameof(IncomeStatement.GrossRevenue)),
            NetRevenue = Value("net_revenue", nameof(IncomeStatement.NetRevenue)),
            CostOfGoodsSold = Value("cogs", nameof(IncomeStatement.CostOfGoodsSold)),
            GrossProfit = Value("gross_profit", nameof(IncomeStatement.GrossProfit)),
            OperatingProfit = Value("operating_profit", nameof(IncomeStatement.OperatingProfit)),
            ProfitBeforeTax = Value("pbt", nameof(IncomeStatement.ProfitBeforeTax)),
            ProfitAfterTax = Value("pat", nameof(IncomeStatement.ProfitAfterTax)),
            BasicEarningsPerShare = Value("eps", nameof(IncomeStatement.BasicEarningsPerShare)),
            RevenueDeductions = Value("revenue_deductions", nameof(IncomeStatement.RevenueDeductions)),
            FinancialIncome = Value("financial_income", nameof(IncomeStatement.FinancialIncome)),
            FinancialExpenses = Value("financial_expenses", nameof(IncomeStatement.FinancialExpenses)),
            InterestExpense = Value("interest_expense", nameof(IncomeStatement.InterestExpense)),
            SellingExpenses = Value("selling_expenses", nameof(IncomeStatement.SellingExpenses)),
            GeneralAdminExpenses = Value("general_admin_expenses", nameof(IncomeStatement.GeneralAdminExpenses)),
            OtherIncome = Value("other_income", nameof(IncomeStatement.OtherIncome)),
            OtherExpenses = Value("other_expenses", nameof(IncomeStatement.OtherExpenses)),
            OtherProfit = Value("other_profit", nameof(IncomeStatement.OtherProfit)),
            CurrentTaxExpense = Value("current_tax_expense", nameof(IncomeStatement.CurrentTaxExpense)),
            DeferredTaxExpense = Value("deferred_tax_expense", nameof(IncomeStatement.DeferredTaxExpense))
        };
    }

    private static CashFlowStatement ReadCashFlow(SqliteDataReader r)
    {
        var evidence = ReadEvidence(r);
        decimal Value(string column, string field) => evidence.Values.TryGetValue(field, out var exact) ? exact : ReadDecimal(r, column);
        return new CashFlowStatement
        {
            Evidence = evidence,
            StandardRows = evidence.Rows,
            Ticker = r.GetString(r.GetOrdinal("ticker")),
            Year = r.GetInt32(r.GetOrdinal("year")),
            Quarter = r.GetInt32(r.GetOrdinal("quarter")),
            CapitalExpenditure = evidence.Values.TryGetValue(nameof(CashFlowStatement.CapitalExpenditure), out var capex) ? capex : 0m,
            OperatingCashFlow = Value("operating_cf", nameof(CashFlowStatement.OperatingCashFlow)),
            InvestingCashFlow = Value("investing_cf", nameof(CashFlowStatement.InvestingCashFlow)),
            FinancingCashFlow = Value("financing_cf", nameof(CashFlowStatement.FinancingCashFlow)),
            NetCashFlow = Value("net_cf", nameof(CashFlowStatement.NetCashFlow)),
            BeginningCash = Value("beginning_cash", nameof(CashFlowStatement.BeginningCash)),
            EndingCash = Value("ending_cash", nameof(CashFlowStatement.EndingCash))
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

    public async Task<(string Source, string Scope, int FieldCount)> GetPreferredPdfAsync(string ticker, ReportPeriod period)
    {
        using var connection = await CreateOpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_file,evidence_json FROM balance_sheets WHERE ticker=$ticker AND year=$year AND quarter=$quarter;";
        command.Parameters.AddWithValue("$ticker", ticker); command.Parameters.AddWithValue("$year", period.Year); command.Parameters.AddWithValue("$quarter", period.Quarter);
        using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return ("", "Chưa xác minh", 0);
        var evidence = ReadEvidence(reader, includeRows: false);
        return (reader.IsDBNull(0) ? "" : reader.GetString(0), evidence.Scope, evidence.Fields.Except(evidence.UnverifiedFields).Count());
    }

    public async Task SaveSupplementsAsync(IEnumerable<FinancialSupplement> inputs)
    {
        var rows = inputs.ToArray();
        foreach (var row in rows)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(row.Ticker, "^[A-Z0-9]{2,10}$") || row.Year is < 2000 or > 2100 || row.Quarter is < 0 or > 4)
                throw new ArgumentException("Mã/kỳ bổ sung không hợp lệ.");
            if (new ReportPeriod(row.Year, row.Quarter).EndOfPeriodDate > VnFinanceExtractor.Infrastructure.Services.FilingCalendar.VietnamNow.Date)
                throw new ArgumentException("Kỳ báo cáo chưa kết thúc; không ghi dữ liệu dự kiến như BCTC đã công bố.");
            if (row.Source.Length > 4000) throw new ArgumentException("Ghi chú nguồn tối đa 4000 ký tự.");
            var empty = new MarketSummaryItem { Ticker = row.Ticker, Year = row.Year, Quarter = row.Quarter };
            string? issue = FinancialSupplementMerger.Apply(empty, row);
            if (issue != null) throw new ArgumentException(issue);
        }
        foreach (var group in rows.GroupBy(x => (x.Ticker, x.Year, x.Quarter)))
        {
            var report = (await GetMarketSummaryItemsAsync(group.Key.Year, group.Key.Ticker)).FirstOrDefault(x => x.Quarter == group.Key.Quarter)
                ?? new MarketSummaryItem { Ticker = group.Key.Ticker, Year = group.Key.Year, Quarter = group.Key.Quarter };
            foreach (var input in group)
            {
                var field = FinancialFieldCatalog.Find(input.Field)!;
                var proof = field.Statement == "BS" ? report.BalanceEvidence : field.Statement == "IS" ? report.IncomeEvidence : report.CashFlowEvidence;
                if (input.Provider == "MANUAL" && proof.SupplementarySources.TryGetValue(input.Field, out var source) && source.StartsWith("MANUAL:"))
                {
                    var property = typeof(MarketSummaryItem).GetProperty(input.Field);
                    if (property != null) property.SetValue(report, null);
                    else { proof.Fields.Remove(input.Field); proof.Values.Remove(input.Field); }
                }
                string? issue = FinancialSupplementMerger.Apply(report, input);
                if (issue != null) throw new ArgumentException(input.Field + ": " + issue);
            }
        }
        await _writeLock.WaitAsync();
        try
        {
            using var connection = await CreateOpenConnectionAsync();
            using var transaction = connection.BeginTransaction();
            foreach (var row in rows)
            {
                using var command = connection.CreateCommand(); command.Transaction = transaction;
                command.CommandText = @"INSERT OR REPLACE INTO financial_supplements (ticker,year,quarter,field,provider,payload_json,updated_at)
                    VALUES ($ticker,$year,$quarter,$field,$provider,$payload,$updated);
                    INSERT INTO financial_supplement_history (payload_json,entered_at) VALUES ($payload,$updated);";
                command.Parameters.AddWithValue("$ticker", row.Ticker); command.Parameters.AddWithValue("$year", row.Year);
                command.Parameters.AddWithValue("$quarter", row.Quarter); command.Parameters.AddWithValue("$field", row.Field);
                command.Parameters.AddWithValue("$provider", row.Provider); command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(row));
                command.Parameters.AddWithValue("$updated", DateTime.UtcNow.ToString("O"));
                await command.ExecuteNonQueryAsync();
            }
            transaction.Commit();
        }
        finally { _writeLock.Release(); }
    }

    public async Task<List<FinancialSupplement>> GetSupplementsAsync(string? ticker = null, CancellationToken ct = default)
    {
        using var connection = await CreateOpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM financial_supplements" + (ticker == null ? "" : " WHERE ticker=$ticker") + " ORDER BY updated_at;";
        if (ticker != null) command.Parameters.AddWithValue("$ticker", ticker.Trim().ToUpperInvariant());
        using var reader = await command.ExecuteReaderAsync(ct);
        var values = new List<FinancialSupplement>();
        while (await reader.ReadAsync(ct)) values.Add(JsonSerializer.Deserialize<FinancialSupplement>(reader.GetString(0))!);
        return values;
    }

    public async Task<string> GetDatabaseIdentityAsync()
    {
        using var connection = await CreateOpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM app_metadata WHERE name='database_id';";
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private const string PeriodStamp = @"COALESCE(b.updated_at,'') || '|' || COALESCE(b.source_file,'') || '|'
        || COALESCE(i.updated_at,'') || '|' || COALESCE(i.source_file,'') || '|'
        || COALESCE(f.updated_at,'') || '|' || COALESCE(f.source_file,'') || '|'
        || COALESCE((SELECT MAX(s.updated_at) FROM financial_supplements s WHERE s.ticker=p.ticker AND s.year=p.year AND s.quarter=p.quarter),'')";
    private const string PeriodStampJoins = @" LEFT JOIN balance_sheets b ON b.ticker=p.ticker AND b.year=p.year AND b.quarter=p.quarter
        LEFT JOIN income_statements i ON i.ticker=p.ticker AND i.year=p.year AND i.quarter=p.quarter
        LEFT JOIN cash_flows f ON f.ticker=p.ticker AND f.year=p.year AND f.quarter=p.quarter ";

    public async Task<string> GetPeriodStampAsync(string ticker, ReportPeriod period)
    {
        using var connection = await CreateOpenConnectionAsync(); using var command = connection.CreateCommand();
        command.CommandText = "SELECT " + PeriodStamp + " FROM (SELECT $ticker AS ticker,$year AS year,$quarter AS quarter) p " + PeriodStampJoins;
        command.Parameters.AddWithValue("$ticker", ticker); command.Parameters.AddWithValue("$year", period.Year); command.Parameters.AddWithValue("$quarter", period.Quarter);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    public async Task SaveDigitalizationArchiveAsync(string sourceFile, string ticker, ReportPeriod period, bool complete,
        string workbook, string snapshot, string version, string? expectedStamp = null)
    {
        await _writeLock.WaitAsync();
        try
        {
            string stamp = await GetPeriodStampAsync(ticker, period);
            if (expectedStamp != null && stamp != expectedStamp) complete = false;
            using var connection = await CreateOpenConnectionAsync(); using var command = connection.CreateCommand();
            command.CommandText = @"INSERT OR REPLACE INTO pdf_digitalizations
                (source_file,ticker,year,quarter,is_complete,workbook_path,snapshot_path,parser_version,basis_stamp,updated_at)
                VALUES ($source,$ticker,$year,$quarter,$complete,$workbook,$snapshot,$version,$stamp,$updated);";
            command.Parameters.AddWithValue("$source", sourceFile); command.Parameters.AddWithValue("$ticker", ticker);
            command.Parameters.AddWithValue("$year", period.Year); command.Parameters.AddWithValue("$quarter", period.Quarter);
            command.Parameters.AddWithValue("$complete", complete ? 1 : 0); command.Parameters.AddWithValue("$workbook", Path.GetRelativePath(Path.GetDirectoryName(DatabasePath)!, workbook));
            command.Parameters.AddWithValue("$snapshot", Path.GetRelativePath(Path.GetDirectoryName(DatabasePath)!, snapshot)); command.Parameters.AddWithValue("$version", version);
            command.Parameters.AddWithValue("$stamp", stamp); command.Parameters.AddWithValue("$updated", DateTime.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync();
        }
        finally { _writeLock.Release(); }
    }

    public async Task<HashSet<(string Ticker, ReportPeriod Period)>> GetArchivedPeriodsAsync(CancellationToken ct = default)
    {
        using var connection = await CreateOpenConnectionAsync(); using var command = connection.CreateCommand();
        command.CommandText = "SELECT p.ticker,p.year,p.quarter,p.workbook_path,p.snapshot_path,p.basis_stamp," + PeriodStamp
            + " AS current_stamp FROM pdf_digitalizations p " + PeriodStampJoins
            + " WHERE p.is_complete=1 AND p.parser_version IN ('evidence-v5:','evidence-v6:','evidence-v7:','evidence-v8:','evidence-v9:','manual-v2') AND (p.source_file=b.source_file OR p.source_file LIKE 'MANUAL:%');";
        using var reader = await command.ExecuteReaderAsync(ct);
        var periods = new HashSet<(string, ReportPeriod)>();
        while (await reader.ReadAsync(ct))
        {
            if (reader.GetString(5) != reader.GetString(6)) continue; // A later PDF/manual revision invalidates the old completion receipt.
            try
            {
                var workbook = new FileInfo(Path.GetFullPath(reader.GetString(3), Path.GetDirectoryName(DatabasePath)!)); var snapshot = new FileInfo(Path.GetFullPath(reader.GetString(4), Path.GetDirectoryName(DatabasePath)!));
                if (workbook.Exists && workbook.Length > 0 && snapshot.Exists && snapshot.Length > 0)
                    periods.Add((reader.GetString(0).ToUpperInvariant(), new(reader.GetInt32(1), reader.GetInt32(2))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return periods;
    }

    public async Task<Dictionary<string, string>> GetDeletablePdfSourcesAsync()
    {
        using var connection = await CreateOpenConnectionAsync(); using var command = connection.CreateCommand();
        command.CommandText = "SELECT p.source_file,p.workbook_path,p.snapshot_path,p.basis_stamp," + PeriodStamp
            + " FROM pdf_digitalizations p " + PeriodStampJoins
            + " WHERE p.is_complete=1 AND p.parser_version IN ('evidence-v9:') AND p.source_file=b.source_file;";
        using var reader = await command.ExecuteReaderAsync();
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync())
        {
            if (reader.GetString(3) != reader.GetString(4)) continue;
            string workbook = Path.GetFullPath(reader.GetString(1), Path.GetDirectoryName(DatabasePath)!);
            string snapshot = Path.GetFullPath(reader.GetString(2), Path.GetDirectoryName(DatabasePath)!);
            if (File.Exists(workbook) && new FileInfo(workbook).Length > 0 && File.Exists(snapshot) && new FileInfo(snapshot).Length > 0)
                files[Path.GetFullPath(reader.GetString(0))] = snapshot;
        }
        return files;
    }

    public async Task<Dictionary<string, int>> GetStatsAsync()
    {
        var stats = new Dictionary<string, int>();
        using var connection = await CreateOpenConnectionAsync();

        string[] tables = ["processed_files", "balance_sheets", "income_statements", "cash_flows", "financial_ratios", "audit_logs", "auditor_opinions", "report_period_state", "sync_jobs", "pdf_digitalizations"];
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

    private static StatementEvidence CaptureEvidence<T>(T model, StatementEvidence evidence, List<BctcStandardRow> rows, string? sourceFile)
    {
        foreach (var property in typeof(T).GetProperties().Where(p => p.PropertyType == typeof(decimal)))
            if (evidence.Fields.Contains(property.Name)) evidence.Values[property.Name] = (decimal)property.GetValue(model)!;
        evidence.Rows = rows;
        if (!string.IsNullOrEmpty(sourceFile)) evidence.SourcePath = sourceFile;
        return evidence;
    }

    private static StatementEvidence ReadEvidence(SqliteDataReader reader, string column = "evidence_json", bool includeRows = true)
    {
        int ordinal = reader.GetOrdinal(column);
        if (reader.IsDBNull(ordinal)) return new();
        try
        {
            var proof = JsonSerializer.Deserialize<StatementEvidence>(reader.GetString(ordinal), includeRows ? FinancialJsonOptions.Database : FinancialJsonOptions.Snapshot) ?? new();
            if (proof.ExtractionVersion is not ("pdf-v5" or "pdf-v6" or "pdf-v7" or "pdf-v8" or "pdf-v9" or "structured-v1" or "cafef-v1" or "cafef-v2" or "cafef-v3" or "manual-v1") && !proof.ExtractionVersion.StartsWith("cafef-", StringComparison.OrdinalIgnoreCase)) proof.UnverifiedFields.UnionWith(proof.Fields);
            return proof;
        }
        catch (JsonException) { return new(); }
    }

    public async Task SaveFinancialDocumentAsync(FinancialDocument document, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            using var connection = await CreateOpenConnectionAsync(); using var command = connection.CreateCommand();
            command.CommandText = "INSERT OR REPLACE INTO financial_documents(source_file,ticker,year,quarter,scope,source_sha256,document_json,updated_at) VALUES($source,$ticker,$year,$quarter,$scope,$hash,$json,$updated)";
            command.Parameters.AddWithValue("$source", document.SourceFile); command.Parameters.AddWithValue("$ticker", document.Ticker);
            command.Parameters.AddWithValue("$year", document.Year); command.Parameters.AddWithValue("$quarter", document.Quarter);
            command.Parameters.AddWithValue("$scope", document.Scope); command.Parameters.AddWithValue("$hash", document.SourceSha256);
            command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(document)); command.Parameters.AddWithValue("$updated", DateTime.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync(ct);
        }
        finally { _writeLock.Release(); }
    }
    public async Task<FinancialDocument?> GetFinancialDocumentAsync(string ticker, int? year = null, int? quarter = null, string? sourceFile = null, CancellationToken ct = default)
    {
        using var connection = await CreateOpenConnectionAsync(); using var command = connection.CreateCommand();
        command.CommandText = "SELECT document_json FROM financial_documents WHERE ticker=$ticker";
        command.Parameters.AddWithValue("$ticker", ticker);
        if (year.HasValue) { command.CommandText += " AND year=$year"; command.Parameters.AddWithValue("$year", year.Value); }
        if (quarter.HasValue) { command.CommandText += " AND quarter=$quarter"; command.Parameters.AddWithValue("$quarter", quarter.Value); }
        if (!string.IsNullOrWhiteSpace(sourceFile)) { command.CommandText += " AND source_file=$source"; command.Parameters.AddWithValue("$source", sourceFile); }
        command.CommandText += " ORDER BY year DESC, CASE WHEN quarter=0 THEN 5 ELSE quarter END DESC,updated_at DESC LIMIT 1";
        return await command.ExecuteScalarAsync(ct) is string json ? JsonSerializer.Deserialize<FinancialDocument>(json) : null;
    }

    public async Task<List<MarketSummaryItem>> GetMarketSummaryItemsAsync(int? year = null, string? ticker = null, bool pdfOnly = true, bool includeEvidence = true)
    {
        using var connection = await CreateOpenConnectionAsync();
        string evCols = includeEvidence
            ? "b.evidence_json AS bs_evidence, i.evidence_json AS is_evidence, f.evidence_json AS cf_evidence,"
            : "NULL AS bs_evidence, NULL AS is_evidence, NULL AS cf_evidence,";
        string sql = $@"
            SELECT p.ticker, p.year, p.quarter,
                COALESCE(c.name, p.ticker) AS company_name,
                COALESCE(c.exchange, 'Chưa xác minh') AS exchange,
                COALESCE(c.sub_industry, 'Chưa xác minh') AS industry,
                b.source_file AS bs_source, i.source_file AS is_source, f.source_file AS cf_source,
                COALESCE(b.updated_at,i.updated_at,f.updated_at,'') AS updated_at, {evCols}
                COALESCE(op.audit_firm, 'Chưa xác định') AS audit_firm,
                COALESCE(op.opinion_title, 'Chưa xác định') AS opinion,
                b.short_term_assets AS b_short_term_assets,
                b.cash_and_equivalents AS b_cash_and_equivalents,
                b.inventories AS b_inventories,
                b.long_term_assets AS b_long_term_assets,
                b.fixed_assets AS b_fixed_assets,
                b.total_assets AS b_total_assets,
                b.liabilities AS b_liabilities,
                b.short_term_debt AS b_short_term_debt,
                b.long_term_debt AS b_long_term_debt,
                b.equity AS b_equity,
                b.total_resources AS b_total_resources,
                b.other_short_term_assets AS b_other_short_term_assets,
                b.short_term_investments AS b_short_term_investments,
                b.short_term_receivables AS b_short_term_receivables,
                b.long_term_receivables AS b_long_term_receivables,
                b.investment_property AS b_investment_property,
                b.long_term_in_progress_assets AS b_long_term_in_progress_assets,
                b.long_term_investments AS b_long_term_investments,
                b.other_long_term_assets AS b_other_long_term_assets,
                b.short_term_liabilities AS b_short_term_liabilities,
                b.long_term_liabilities AS b_long_term_liabilities,
                b.share_capital AS b_share_capital,
                b.share_premium AS b_share_premium,
                b.undistributed_earnings AS b_undistributed_earnings,
                i.gross_revenue AS i_gross_revenue,
                i.net_revenue AS i_net_revenue,
                i.cogs AS i_cogs,
                i.gross_profit AS i_gross_profit,
                i.operating_profit AS i_operating_profit,
                i.pbt AS i_pbt,
                i.pat AS i_pat,
                i.eps AS i_eps,
                i.revenue_deductions AS i_revenue_deductions,
                i.financial_income AS i_financial_income,
                i.financial_expenses AS i_financial_expenses,
                i.interest_expense AS i_interest_expense,
                i.selling_expenses AS i_selling_expenses,
                i.general_admin_expenses AS i_general_admin_expenses,
                i.other_income AS i_other_income,
                i.other_expenses AS i_other_expenses,
                i.other_profit AS i_other_profit,
                i.current_tax_expense AS i_current_tax_expense,
                i.deferred_tax_expense AS i_deferred_tax_expense,
                f.operating_cf AS f_operating_cf,
                f.investing_cf AS f_investing_cf,
                f.financing_cf AS f_financing_cf,
                f.net_cf AS f_net_cf,
                f.beginning_cash AS f_beginning_cash,
                f.ending_cash AS f_ending_cash
            FROM (SELECT ticker,year,quarter FROM balance_sheets
                UNION SELECT ticker,year,quarter FROM income_statements
                UNION SELECT ticker,year,quarter FROM cash_flows) p
            LEFT JOIN balance_sheets b ON b.ticker=p.ticker AND b.year=p.year AND b.quarter=p.quarter
            LEFT JOIN companies c ON c.ticker = p.ticker
            LEFT JOIN income_statements i ON i.ticker = p.ticker AND i.year = p.year AND i.quarter = p.quarter
            LEFT JOIN cash_flows f ON f.ticker = p.ticker AND f.year = p.year AND f.quarter = p.quarter
            LEFT JOIN auditor_opinions op ON op.ticker = p.ticker AND op.year = p.year AND op.quarter = p.quarter
            WHERE 1=1";
        if (pdfOnly) sql += " AND (COALESCE(b.source_file,'') <> '' OR COALESCE(i.source_file,'') <> '' OR COALESCE(f.source_file,'') <> '')";
        if (year.HasValue) sql += " AND p.year = $year";
        if (!string.IsNullOrWhiteSpace(ticker)) sql += " AND p.ticker = $ticker";
        sql += " ORDER BY p.ticker COLLATE NOCASE, p.year, CASE WHEN p.quarter = 0 THEN 5 ELSE p.quarter END";
        using var command = new SqliteCommand(sql, connection);
        if (year.HasValue) command.Parameters.AddWithValue("$year", year.Value);
        if (!string.IsNullOrWhiteSpace(ticker)) command.Parameters.AddWithValue("$ticker", ticker.Trim().ToUpperInvariant());
        using var reader = await command.ExecuteReaderAsync();
        var items = new List<MarketSummaryItem>();
        while (await reader.ReadAsync())
        {
            string Text(string col) => reader.IsDBNull(reader.GetOrdinal(col)) ? "" : reader.GetString(reader.GetOrdinal(col));
            var be = includeEvidence ? ReadEvidence(reader, "bs_evidence", includeRows: false) : new StatementEvidence { ExtractionVersion = "structured-v1" };
            var ie = includeEvidence ? ReadEvidence(reader, "is_evidence", includeRows: false) : new StatementEvidence { ExtractionVersion = "structured-v1" };
            var fe = includeEvidence ? ReadEvidence(reader, "cf_evidence", includeRows: false) : new StatementEvidence { ExtractionVersion = "structured-v1" };
            decimal? Value(string col, string field, StatementEvidence evidence)
                => !includeEvidence ? (!reader.IsDBNull(reader.GetOrdinal(col)) ? ReadDecimal(reader, col) : null)
                    : evidence.Values.TryGetValue(field, out var exact) ? exact
                    : (evidence.ExtractionVersion.StartsWith("cafef-", StringComparison.OrdinalIgnoreCase) || evidence.ExtractionVersion is "structured-v1" or "manual-v1" || (evidence.Fields.Contains(field) && !evidence.UnverifiedFields.Contains(field)))
                        && !reader.IsDBNull(reader.GetOrdinal(col)) ? ReadDecimal(reader, col) : null;
            var item = new MarketSummaryItem
            {
                Ticker = Text("ticker"), Year = reader.GetInt32(reader.GetOrdinal("year")), Quarter = reader.GetInt32(reader.GetOrdinal("quarter")),
                CompanyName = Text("company_name"), Exchange = Text("exchange"), Industry = Text("industry"),
                BalanceSheetSource = Text("bs_source"), IncomeStatementSource = Text("is_source"), CashFlowSource = Text("cf_source"),
                UpdatedAt = Text("updated_at"), BalanceEvidence = be, IncomeEvidence = ie, CashFlowEvidence = fe,
                ReportScope = be.Scope, AuditFirm = Text("audit_firm"), AuditorOpinion = Text("opinion"),
                ShortTermAssets = Value("b_short_term_assets", "ShortTermAssets", be),
                CashAndEquivalents = Value("b_cash_and_equivalents", "CashAndEquivalents", be),
                Inventories = Value("b_inventories", "Inventories", be),
                LongTermAssets = Value("b_long_term_assets", "LongTermAssets", be),
                FixedAssets = Value("b_fixed_assets", "FixedAssets", be),
                TotalAssets = Value("b_total_assets", "TotalAssets", be),
                Liabilities = Value("b_liabilities", "Liabilities", be),
                ShortTermDebt = Value("b_short_term_debt", "ShortTermDebt", be),
                LongTermDebt = Value("b_long_term_debt", "LongTermDebt", be),
                Equity = Value("b_equity", "Equity", be),
                TotalResources = Value("b_total_resources", "TotalResources", be),
                OtherShortTermAssets = Value("b_other_short_term_assets", "OtherShortTermAssets", be),
                ShortTermInvestments = Value("b_short_term_investments", "ShortTermInvestments", be),
                ShortTermReceivables = Value("b_short_term_receivables", "ShortTermReceivables", be),
                LongTermReceivables = Value("b_long_term_receivables", "LongTermReceivables", be),
                InvestmentProperty = Value("b_investment_property", "InvestmentProperty", be),
                LongTermInProgressAssets = Value("b_long_term_in_progress_assets", "LongTermInProgressAssets", be),
                LongTermInvestments = Value("b_long_term_investments", "LongTermInvestments", be),
                OtherLongTermAssets = Value("b_other_long_term_assets", "OtherLongTermAssets", be),
                ShortTermLiabilities = Value("b_short_term_liabilities", "ShortTermLiabilities", be),
                LongTermLiabilities = Value("b_long_term_liabilities", "LongTermLiabilities", be),
                ShareCapital = Value("b_share_capital", "ShareCapital", be),
                SharePremium = Value("b_share_premium", "SharePremium", be),
                UndistributedEarnings = Value("b_undistributed_earnings", "UndistributedEarnings", be),
                GrossRevenue = Value("i_gross_revenue", "GrossRevenue", ie),
                NetRevenue = Value("i_net_revenue", "NetRevenue", ie),
                CostOfGoodsSold = Value("i_cogs", "CostOfGoodsSold", ie),
                GrossProfit = Value("i_gross_profit", "GrossProfit", ie),
                OperatingProfit = Value("i_operating_profit", "OperatingProfit", ie),
                ProfitBeforeTax = Value("i_pbt", "ProfitBeforeTax", ie),
                ProfitAfterTax = Value("i_pat", "ProfitAfterTax", ie),
                BasicEarningsPerShare = Value("i_eps", "BasicEarningsPerShare", ie),
                RevenueDeductions = Value("i_revenue_deductions", "RevenueDeductions", ie),
                FinancialIncome = Value("i_financial_income", "FinancialIncome", ie),
                FinancialExpenses = Value("i_financial_expenses", "FinancialExpenses", ie),
                InterestExpense = Value("i_interest_expense", "InterestExpense", ie),
                SellingExpenses = Value("i_selling_expenses", "SellingExpenses", ie),
                GeneralAdminExpenses = Value("i_general_admin_expenses", "GeneralAdminExpenses", ie),
                OtherIncome = Value("i_other_income", "OtherIncome", ie),
                OtherExpenses = Value("i_other_expenses", "OtherExpenses", ie),
                OtherProfit = Value("i_other_profit", "OtherProfit", ie),
                CurrentTaxExpense = Value("i_current_tax_expense", "CurrentTaxExpense", ie),
                DeferredTaxExpense = Value("i_deferred_tax_expense", "DeferredTaxExpense", ie),
                CapitalExpenditure = (fe.ExtractionVersion.StartsWith("cafef-", StringComparison.OrdinalIgnoreCase) || fe.ExtractionVersion is "structured-v1" or "manual-v1" || (fe.Fields.Contains(nameof(CashFlowStatement.CapitalExpenditure)) && !fe.UnverifiedFields.Contains(nameof(CashFlowStatement.CapitalExpenditure)))) && fe.Values.TryGetValue(nameof(CashFlowStatement.CapitalExpenditure), out var capex) ? capex : null,
                OperatingCashFlow = Value("f_operating_cf", "OperatingCashFlow", fe),
                InvestingCashFlow = Value("f_investing_cf", "InvestingCashFlow", fe),
                FinancingCashFlow = Value("f_financing_cf", "FinancingCashFlow", fe),
                NetCashFlow = Value("f_net_cf", "NetCashFlow", fe),
                BeginningCash = Value("f_beginning_cash", "BeginningCash", fe),
                EndingCash = Value("f_ending_cash", "EndingCash", fe),
            };
            item.BalanceDiscrepancy = item.TotalAssets.HasValue && item.TotalResources.HasValue ? Math.Abs(item.TotalAssets.Value - item.TotalResources.Value) : null;
            if (item.BalanceDiscrepancy.HasValue)
                item.BalanceStatus = item.BalanceDiscrepancy == 0 ? "CÂN ĐỐI" : "Có chênh lệch — đối chiếu PDF";
            var notes = new List<string>();
            if (be.Fields.Count == 0 || be.ExtractionVersion == "legacy") notes.Add("Bộ đọc cũ/chưa có bằng chứng phiên bản hiện tại; cần số hóa lại PDF hoặc xác minh nhập tay");
            if (item.IncomeStatementSource.Length == 0) notes.Add("Chưa nhận dạng được KQKD của kỳ");
            if (item.CashFlowSource.Length == 0) notes.Add("Chưa nhận dạng được LCTT của kỳ");
            if (item.Quarter > 0) notes.Add("KQKD/LCTT quý hay lũy kế chưa xác minh; không thường niên hóa");
            if (be.UnitMultiplier == null || ie.UnitMultiplier == null || fe.UnitMultiplier == null) notes.Add("Có đơn vị tiền chưa xác minh");
            if (be.Scope == "Chưa xác minh") notes.Add("Phạm vi hợp nhất/riêng lẻ chưa xác minh");
            item.DataNotes = string.Join("; ", notes);
            items.Add(item);
        }
        foreach (var supplement in await GetSupplementsAsync(ticker))
        {
            if (year.HasValue && supplement.Year != year.Value) continue;
            var target = items.FirstOrDefault(x => x.Ticker.Equals(supplement.Ticker, StringComparison.OrdinalIgnoreCase) && x.Year == supplement.Year && x.Quarter == supplement.Quarter);
            if (target == null)
            {
                target = new() { Ticker = supplement.Ticker, CompanyName = supplement.Ticker, Year = supplement.Year, Quarter = supplement.Quarter };
                items.Add(target);
            }
            string? issue = FinancialSupplementMerger.Apply(target, supplement);
            target.DataNotes += issue == null ? "; Có dữ liệu bổ sung; xem nguồn từng ô" : "; Bổ sung không áp dụng: " + issue;
            target.UpdatedAt = supplement.EnteredAtUtc.ToString("O");
        }
        foreach (var item in items)
        {
            item.ReportScope = item.BalanceEvidence.Scope;
            item.BalanceDiscrepancy = item.TotalAssets.HasValue && item.TotalResources.HasValue ? Math.Abs(item.TotalAssets.Value - item.TotalResources.Value) : null;
            item.BalanceStatus = !item.BalanceDiscrepancy.HasValue ? "Chưa đủ dữ liệu kiểm định"
                : item.BalanceDiscrepancy == 0 ? "CÂN ĐỐI" : "Có chênh lệch — đối chiếu nguồn";
            int unverified = item.BalanceEvidence.UnverifiedFields.Count + item.IncomeEvidence.UnverifiedFields.Count + item.CashFlowEvidence.UnverifiedFields.Count;
            if (unverified > 0) item.DataNotes += $"; {unverified} ô OCR/dữ liệu cũ chưa xác minh, giữ trống trong tổng hợp/chỉ số";
        }
        var companyMetadata = SymbolUniverse.ToCompanies(items.Select(m => m.Ticker).Distinct()).ToDictionary(c => c.Ticker, StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (!companyMetadata.TryGetValue(item.Ticker, out var company)) continue;
            if (item.CompanyName == item.Ticker && company.Name != item.Ticker) item.CompanyName = company.Name;
            if (item.Exchange == "Chưa xác minh") item.Exchange = company.Exchange;
            if (FinancialRatioCalculator.UsesSpecialFinancialStatements(item)) item.DataNotes += "; Doanh nghiệp tài chính cần mẫu/chỉ số chuyên ngành";
        }
        return items;
    }
}
