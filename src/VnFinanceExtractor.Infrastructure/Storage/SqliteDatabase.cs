using Microsoft.Data.Sqlite;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Storage;

public class SqliteDatabase
{
    private readonly string _connectionString;

    public SqliteDatabase(string dbPath = "vnfinance_data.db")
    {
        _connectionString = $"Data Source={dbPath}";
    }

    public async Task InitializeSchemaAsync()
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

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
        ";

        using var command = new SqliteCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Kiểm tra file đã được xử lý thành công trước đó hay chưa qua mã Hash SHA-256
    /// </summary>
    public async Task<bool> IsFileAlreadyProcessedAsync(string fileHash)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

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
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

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
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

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

    public async Task SaveBalanceSheetAsync(BalanceSheet bs)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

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

    public async Task SaveIncomeStatementAsync(IncomeStatement inc)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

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

    public async Task SaveFinancialRatiosAsync(FinancialRatios r)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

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

    public async Task SaveAuditReportAsync(AuditReport report)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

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
}
