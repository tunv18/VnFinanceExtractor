using Microsoft.AspNetCore.Mvc;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<SqliteDatabase>(_ =>
{
    var db = new SqliteDatabase(StorageConfig.Default.DatabasePath);
    db.InitializeSchemaAsync().GetAwaiter().GetResult();
    return db;
});
builder.Services.AddSingleton<IVnStockApiClient, VnStockApiClient>();
builder.Services.AddSingleton<PdfFinancialParser>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// --- API ENDPOINTS ---

// 1. Lấy danh sách công ty
app.MapGet("/api/companies", async (IVnStockApiClient client) =>
{
    var list = await client.GetAllCompaniesAsync();
    return Results.Ok(list);
});

// 2. Lấy dữ liệu tài chính của 1 mã CP
app.MapGet("/api/financials/{ticker}", async (string ticker, [FromQuery] int year, IVnStockApiClient client, SqliteDatabase db) =>
{
    if (year == 0) year = 2023;
    ticker = ticker.ToUpperInvariant();

    var bs = await client.GetBalanceSheetAsync(ticker, year);
    var inc = await client.GetIncomeStatementAsync(ticker, year);
    var cf = await client.GetCashFlowAsync(ticker, year);

    FinancialRatios? ratios = null;
    AuditReport? audit = null;

    if (bs != null && inc != null)
    {
        ratios = FinancialRatioCalculator.Compute(bs, inc);
        audit = AccountingValidator.Audit(bs, inc, cf);

        await db.SaveBalanceSheetAsync(bs);
        await db.SaveIncomeStatementAsync(inc);
        await db.SaveFinancialRatiosAsync(ratios);
        if (audit != null) await db.SaveAuditReportAsync(audit);
    }

    return Results.Ok(new
    {
        Ticker = ticker,
        Year = year,
        BalanceSheet = bs,
        IncomeStatement = inc,
        CashFlow = cf,
        Ratios = ratios,
        Audit = audit
    });
});

// 3. Upload & Bóc tách file PDF BCTC
app.MapPost("/api/pdf/upload", async (IFormFile file, PdfFinancialParser parser) =>
{
    if (file == null || file.Length == 0)
    {
        return Results.BadRequest(new { message = "Vui lòng chọn file PDF Báo cáo tài chính." });
    }

    string uploadsDir = StorageConfig.Default.DownloadsDirectory;
    Directory.CreateDirectory(uploadsDir);

    string tempFilePath = Path.Combine(uploadsDir, $"{Guid.NewGuid()}_{file.FileName}");
    using (var stream = new FileStream(tempFilePath, FileMode.Create))
    {
        await file.CopyToAsync(stream);
    }

    try
    {
        var result = parser.Parse(tempFilePath);
        FinancialRatios? ratios = null;
        if (result.BalanceSheet != null && result.IncomeStatement != null)
        {
            ratios = FinancialRatioCalculator.Compute(result.BalanceSheet, result.IncomeStatement);
        }

        return Results.Ok(new
        {
            FileName = file.FileName,
            Result = result,
            Ratios = ratios
        });
    }
    finally
    {
        if (File.Exists(tempFilePath))
        {
            try { File.Delete(tempFilePath); } catch { }
        }
    }
});

// 4. Tạo và bóc tách PDF mẫu thử nghiệm
app.MapGet("/api/pdf/sample", async (PdfFinancialParser parser) =>
{
    string samplePath = Path.Combine(StorageConfig.Default.DownloadsDirectory, "sample_bctc_fpt_2023.pdf");
    if (!File.Exists(samplePath))
    {
        await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(samplePath, "FPT", 2023);
    }

    var result = parser.Parse(samplePath);
    FinancialRatios? ratios = null;
    if (result.BalanceSheet != null && result.IncomeStatement != null)
    {
        ratios = FinancialRatioCalculator.Compute(result.BalanceSheet, result.IncomeStatement);
    }

    return Results.Ok(new
    {
        FileName = "sample_bctc_fpt_2023.pdf",
        Result = result,
        Ratios = ratios
    });
});

// 5. Tải hàng loạt mã chứng khoán (Batch Download)
app.MapPost("/api/download/batch", async ([FromBody] BatchDownloadRequest req, IVnStockApiClient client, SqliteDatabase db) =>
{
    var results = new List<object>();
    foreach (var ticker in req.Tickers)
    {
        var bs = await client.GetBalanceSheetAsync(ticker, req.Year);
        var inc = await client.GetIncomeStatementAsync(ticker, req.Year);
        var cf = await client.GetCashFlowAsync(ticker, req.Year);

        if (bs != null && inc != null)
        {
            var ratios = FinancialRatioCalculator.Compute(bs, inc);
            var audit = AccountingValidator.Audit(bs, inc, cf);

            await db.SaveBalanceSheetAsync(bs);
            await db.SaveIncomeStatementAsync(inc);
            await db.SaveFinancialRatiosAsync(ratios);
            await db.SaveAuditReportAsync(audit);

            results.Add(new { Ticker = ticker, Status = "Thành công", StatusAudit = audit.Status.ToString() });
        }
    }

    return Results.Ok(new { Count = results.Count, Items = results });
});

// 6. Xuất file dữ liệu
app.MapGet("/api/export/{format}", async (string format) =>
{
    string outDir = StorageConfig.Default.ExportsDirectory;
    Directory.CreateDirectory(outDir);

    var sampleBs = new[] { SeedDataHelper.GetSampleBalanceSheet("FPT", 2023, 0), SeedDataHelper.GetSampleBalanceSheet("VNM", 2023, 0), SeedDataHelper.GetSampleBalanceSheet("HPG", 2023, 0) };
    var sampleInc = new[] { SeedDataHelper.GetSampleIncomeStatement("FPT", 2023, 0), SeedDataHelper.GetSampleIncomeStatement("VNM", 2023, 0), SeedDataHelper.GetSampleIncomeStatement("HPG", 2023, 0) };
    var sampleRatios = sampleBs.Zip(sampleInc, (b, i) => FinancialRatioCalculator.Compute(b, i)).ToList();

    if (format.ToLowerInvariant() == "csv")
    {
        string bsCsv = Path.Combine(outDir, "balance_sheets.csv");
        await DataExporter.ExportBalanceSheetsToCsvAsync(sampleBs, bsCsv);
        byte[] bytes = await File.ReadAllBytesAsync(bsCsv);
        return Results.File(bytes, "text/csv", "balance_sheets.csv");
    }
    else
    {
        string fullJson = Path.Combine(outDir, "financial_dataset.json");
        await DataExporter.ExportToJsonAsync(new { BalanceSheets = sampleBs, IncomeStatements = sampleInc, Ratios = sampleRatios }, fullJson);
        byte[] bytes = await File.ReadAllBytesAsync(fullJson);
        return Results.File(bytes, "application/json", "financial_dataset.json");
    }
});

app.Run();

public record BatchDownloadRequest(List<string> Tickers, int Year);
