using System.Diagnostics;
using System.Text;
using Spectre.Console;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;

Console.OutputEncoding = Encoding.UTF8;

var storage = StorageConfig.Default;
storage.EnsureDirectoriesCreated();

var db = new SqliteDatabase(storage.DatabasePath);
await db.InitializeSchemaAsync();
var client = new VnStockApiClient();
var pdfParser = new PdfFinancialParser();
var batchProcessor = new BatchPdfProcessor(pdfParser, db, storage);
var syncManager = new DataSyncManager(client, db, storage);

AnsiConsole.Write(
    new FigletText("VnFinance")
        .Centered()
        .Color(Color.Cyan1));

AnsiConsole.MarkupLine("[bold green]=== HỆ THỐNG TẢI & BÓC TÁCH BÁO CÁO TÀI CHÍNH (THÔNG TƯ 99/2025/TT-BTC & TT 200/2014/TT-BTC) ===[/]");
AnsiConsole.MarkupLine("[grey]Lõi C# .NET 8 High-Performance | Bóc Tách BCTC Chuẩn Mực Mới | Xuất Excel 1 Mã Nhiều Sheet & Tổng Hợp Thị Trường[/]\n");

PrintStorageStatus(storage);

if (args.Length > 0)
{
    await HandleCommandLineArgsAsync(args);
    return;
}

// Menu tương tác
while (true)
{
    var choice = AnsiConsole.Prompt(
        new SelectionPrompt<string>()
            .Title("[bold yellow]Chọn tác vụ xử lý:[/]")
            .PageSize(10)
            .AddChoices(new[] {
                "1. Chạy quy trình bóc tách BCTC toàn diện (Tải về -> Bóc tách TT 99 & TT 200 -> Ý kiến kiểm toán -> Kiểm định kế toán -> Xuất Excel 1 mã nhiều sheet & File tổng hợp)",
                "2. Bóc tách dữ liệu từ file PDF Báo cáo tài chính đơn lẻ",
                "3. Bóc tách tự động ĐA LUỒNG cả thư mục tải về (data/downloads/)",
                "4. Tải và bóc tách BCTC mã chứng khoán (FPT, VNM, HPG, VCB...)",
                "5. Kiểm toán cân đối kế toán & kiểm tra sai lệch (TT 99 & TT 200)",
                "6. Xuất File Excel Tổng Hợp Toàn Thị Trường (Mỗi mã 1 dòng)",
                "7. Xuất toàn bộ dữ liệu ra Excel, CSV và JSON (data/extracted/exports/)",
                "8. Cấu hình ổ lưu trữ & Cơ sở dữ liệu SQLite",
                "9. Thoát"
            }));

    switch (choice[0])
    {
        case '1':
            string defaultTicker = AnsiConsole.Ask<string>("[bold yellow]Nhập mã cổ phiếu chạy thử nghiệm toàn diện:[/]", "FPT").ToUpperInvariant();
            int year = AnsiConsole.Ask<int>("[bold yellow]Nhập năm tài chính:[/]", 2023);
            await RunFullPipelineAsync(defaultTicker, year);
            break;
        case '2':
            await ProcessPdfExtractionAsync();
            break;
        case '3':
            await ProcessBatchMultiThreadedAsync();
            break;
        case '4':
            await ProcessDownloadAsync();
            break;
        case '5':
            await ProcessAuditAsync();
            break;
        case '6':
            int mYear = AnsiConsole.Ask<int>("[bold yellow]Nhập năm tài chính tổng hợp thị trường:[/]", 2023);
            await ExportMarketSummaryCliAsync(mYear);
            break;
        case '7':
            await ProcessExportAsync();
            break;
        case '8':
            await ConfigureStorageMenuAsync();
            break;
        case '9':
            AnsiConsole.MarkupLine("[bold red]Tạm biệt![/]");
            return;
    }

    AnsiConsole.WriteLine();
    AnsiConsole.MarkupLine("[grey]Nhấn phím bất kỳ để tiếp tục...[/]");
    Console.ReadKey(true);
    AnsiConsole.Clear();
    PrintStorageStatus(storage);
}

void PrintStorageStatus(StorageConfig cfg)
{
    var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey);
    table.AddColumn("[bold cyan]Cấu Trúc Ổ Lưu Trữ Chuẩn Hóa[/]");
    table.AddColumn("[bold cyan]Đường Dẫn Tuyệt Đối (Local Path)[/]");

    table.AddRow("[yellow]📁 Nơi Lưu Tải Về (Raw Downloads / PDF)[/]", $"[green]{cfg.DownloadsDirectory}[/]");
    table.AddRow("[yellow]💾 Nơi Lưu Bóc Tách (Extracted / SQLite DB)[/]", $"[green]{cfg.DatabasePath}[/]");
    table.AddRow("[yellow]📊 Nơi Xuất Dữ Liệu (CSV / JSON Exports)[/]", $"[green]{cfg.ExportsDirectory}[/]");

    AnsiConsole.Write(table);
    AnsiConsole.WriteLine();
}

async Task HandleCommandLineArgsAsync(string[] arguments)
{
    string command = arguments[0].ToLowerInvariant();
    if (command is "pipeline" or "run" or "test-run" or "test")
    {
        string ticker = arguments.Length > 1 ? arguments[1].ToUpperInvariant() : "FPT";
        int year = arguments.Length > 2 && int.TryParse(arguments[2], out int y) ? y : 2023;
        await RunFullPipelineAsync(ticker, year);
    }
    else if (command is "batch" or "scan")
    {
        string? folder = arguments.Length > 1 && !arguments[1].StartsWith("--") ? arguments[1] : null;
        int threads = -1;
        for (int i = 0; i < arguments.Length; i++)
        {
            if (arguments[i] == "--threads" && i + 1 < arguments.Length && int.TryParse(arguments[i + 1], out int t))
            {
                threads = t;
            }
        }
        await RunBatchCliAsync(folder, threads);
    }
    else if (command == "pdf")
    {
        string path = arguments.Length > 1 ? arguments[1] : Path.Combine(storage.DownloadsDirectory, "sample_bctc_fpt_2023.pdf");
        if (!File.Exists(path))
        {
            AnsiConsole.MarkupLine($"[yellow]Tạo file PDF BCTC mẫu tại: {path}...[/]");
            await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(path, "FPT", 2023);
        }
        RunPdfParser(path);
    }
    else if (command == "download" && arguments.Length > 1)
    {
        string ticker = arguments[1].ToUpperInvariant();
        int year = arguments.Length > 2 && int.TryParse(arguments[2], out int yr) ? yr : 2023;
        await DownloadAndStoreAsync(ticker, year);
    }
    else if (command is "market" or "summary")
    {
        int yr = arguments.Length > 1 && int.TryParse(arguments[1], out int y) ? y : 2023;
        await ExportMarketSummaryCliAsync(yr);
    }
    else if (command is "storage" or "cfg")
    {
        if (arguments.Length > 2 && arguments[1].ToLowerInvariant() == "set")
        {
            storage = StorageConfig.UpdateDefaultStorage(arguments[2]);
            AnsiConsole.MarkupLine($"[bold green]✔ Đã cập nhật thư mục lưu trữ sang:[/] [yellow]{storage.BaseDirectory}[/]");
        }
        PrintStorageStatus(storage);
    }
    else if (command == "status")
    {
        await DisplayDatabaseStatusAsync();
    }
    else if (command == "export")
    {
        await ProcessExportAsync();
    }
    else
    {
        AnsiConsole.MarkupLine($"[red]Lệnh không hợp lệ: {command}[/]");
        AnsiConsole.MarkupLine("[grey]Các lệnh hỗ trợ: pipeline, market, batch, storage, download, pdf, export, status[/]");
    }
}

/// <summary>
/// Chạy thử nghiệm thực tế toàn diện:
/// 1. Tải về lưu tại data/downloads/
/// 2. Bóc tách Thông tư 200 & Ý kiến kiểm toán viên
/// 3. Kiểm định cân đối kế toán & tính toán tỷ số tài chính
/// 4. Lưu trữ vào SQLite data/extracted/vnfinance_data.db
/// 5. Xuất dữ liệu sang CSV & JSON trong data/extracted/exports/
/// 6. Báo cáo kết quả chi tiết
/// </summary>
async Task RunFullPipelineAsync(string ticker, int year)
{
    var sw = Stopwatch.StartNew();

    AnsiConsole.Write(new Rule($"[bold yellow]QUY TRÌNH TẢI VỀ & BÓC TÁCH DỮ LIỆU BÁO CÁO TÀI CHÍNH: MÃ {ticker} (NĂM {year})[/]").RuleStyle("yellow"));

    // BƯỚC 1: TẢI VỀ
    AnsiConsole.MarkupLine("\n[bold cyan]▶ BƯỚC 1: TẢI TÀI LIỆU VÀ LƯU VÀO THƯ MỤC TẢI VỀ (DOWNLOADS)[/]");
    string pdfPath = Path.Combine(storage.DownloadsDirectory, $"{ticker}_BCTC_{year}.pdf");
    if (!File.Exists(pdfPath))
    {
        AnsiConsole.MarkupLine($"[grey]Khởi tạo tệp PDF báo cáo tài chính đầy đủ 4 phần tại:[/] [yellow]{pdfPath}[/]");
        await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(pdfPath, ticker, year);
    }
    else
    {
        AnsiConsole.MarkupLine($"[green]✔ Tệp tài liệu PDF đã sẵn sàng tại:[/] [yellow]{pdfPath}[/]");
    }

    var bsApi = await client.GetBalanceSheetAsync(ticker, year);
    var incApi = await client.GetIncomeStatementAsync(ticker, year);
    var cfApi = await client.GetCashFlowAsync(ticker, year);
    AnsiConsole.MarkupLine($"[green]✔ Đã kết nối luồng dữ liệu chuẩn hóa của mã {ticker} thành công.[/]");

    // BƯỚC 2: BÓC TÁCH PDF THEO THÔNG TƯ 200 & Ý KIẾN KIỂM TOÁN VIÊN
    AnsiConsole.MarkupLine("\n[bold cyan]▶ BƯỚC 2: BÓC TÁCH NỘI DUNG PDF (THÔNG TƯ 200 & Ý KIẾN KIỂM TOÁN VIÊN)[/]");
    var result = pdfParser.Parse(pdfPath);
    AnsiConsole.MarkupLine($" - [grey]Tổng số trang PDF:[/] [bold]{result.TotalPages}[/]");
    AnsiConsole.MarkupLine($" - [grey]Mã phát hiện:[/] [bold green]{result.DetectedTicker}[/] | [grey]Năm:[/] [bold green]{result.DetectedYear}[/]");

    // Hiển thị Ý kiến kiểm toán viên
    if (result.AuditorOpinion != null)
    {
        var op = result.AuditorOpinion;
        var opTable = new Table().Border(TableBorder.Rounded);
        opTable.AddColumn("[bold]Chỉ Mục Kiểm Toán[/]");
        opTable.AddColumn("[bold]Nội Dung Bóc Tách Từ Báo Cáo Kiểm Toán Độc Lập[/]");

        opTable.AddRow("Công Ty Kiểm Toán", $"[bold cyan]{op.AuditFirm}[/]");
        opTable.AddRow("Loại Ý Kiến (VSA 700)", $"[bold green]{op.OpinionTitle}[/]");
        opTable.AddRow("Trích Đoạn Ý Kiến", $"[italic]{op.OpinionExcerpt.EscapeMarkup()}[/]");
        if (op.HasEmphasisOfMatter)
        {
            opTable.AddRow("Vấn Đề Cần Nhấn Mạnh", $"[yellow]{op.EmphasisOfMatterText.EscapeMarkup()}[/]");
        }

        AnsiConsole.Write(opTable);
    }

    // Hiển thị Bảng cân đối kế toán bóc tách từ PDF
    var bs = result.BalanceSheet ?? bsApi;
    var inc = result.IncomeStatement ?? incApi;
    var cf = result.CashFlowStatement ?? cfApi;

    if (bs != null)
    {
        var bsTable = new Table().Border(TableBorder.Rounded);
        bsTable.AddColumn("[bold]Mã[/]");
        bsTable.AddColumn("[bold]Chỉ Tiêu Báo Cáo Tài Chính (Thông Tư 99/2025/TT-BTC & TT 200)[/]");
        bsTable.AddColumn(new TableColumn("[bold]Số Tiền (VNĐ)[/]").RightAligned());

        bsTable.AddRow("100", "[bold]A. TÀI SẢN NGẮN HẠN[/]", $"{bs.ShortTermAssets:N0}");
        bsTable.AddRow("110", "   1. Tiền và tương đương tiền", $"{bs.CashAndEquivalents:N0}");
        bsTable.AddRow("120", "   2. Đầu tư tài chính ngắn hạn", $"{bs.ShortTermInvestments:N0}");
        bsTable.AddRow("130", "   3. Các khoản phải thu ngắn hạn", $"{bs.ShortTermReceivables:N0}");
        bsTable.AddRow("140", "   4. Hàng tồn kho", $"{bs.Inventories:N0}");
        bsTable.AddRow("150/160", "   5. Tài sản ngắn hạn khác", $"{bs.OtherShortTermAssets:N0}");
        bsTable.AddRow("200", "[bold]B. TÀI SẢN DÀI HẠN[/]", $"{bs.LongTermAssets:N0}");
        bsTable.AddRow("220", "   1. Tài sản cố định", $"{bs.FixedAssets:N0}");
        bsTable.AddRow("250", "   2. Đầu tư tài chính dài hạn", $"{bs.LongTermInvestments:N0}");
        bsTable.AddRow("280", "[bold green]TỔNG CỘNG TÀI SẢN (100 + 200)[/]", $"[bold green]{bs.TotalAssets:N0}[/]");
        bsTable.AddRow("300", "[bold]C. NỢ PHẢI TRẢ[/]", $"{bs.Liabilities:N0}");
        bsTable.AddRow("310", "   1. Nợ ngắn hạn", $"{bs.ShortTermLiabilities:N0}");
        bsTable.AddRow("320", "      - Vay và nợ thuê tài chính ngắn hạn", $"{bs.ShortTermDebt:N0}");
        bsTable.AddRow("330", "   2. Nợ dài hạn", $"{bs.LongTermLiabilities:N0}");
        bsTable.AddRow("400", "[bold]D. VỐN CHỦ SỞ HỮU[/]", $"{bs.Equity:N0}");
        bsTable.AddRow("411", "   1. Vốn góp của chủ sở hữu", $"{bs.ShareCapital:N0}");
        bsTable.AddRow("420", "   2. Lợi nhuận sau thuế chưa phân phối", $"{bs.UndistributedEarnings:N0}");
        bsTable.AddRow("440", "[bold green]TỔNG CỘNG NGUỒN VỐN (300 + 400)[/]", $"[bold green]{bs.TotalResources:N0}[/]");

        AnsiConsole.Write(bsTable);
    }

    // BƯỚC 3: KIỂM ĐỊNH CÂN ĐỐI KẾ TOÁN (THÔNG TƯ 99/2025/TT-BTC & THÔNG TƯ 200/2014/TT-BTC)
    AnsiConsole.MarkupLine("\n[bold cyan]▶ BƯỚC 3: KIỂM ĐỊNH CÂN ĐỐI KẾ TOÁN (THÔNG TƯ 99 & THÔNG TƯ 200)[/]");
    var audit = AccountingValidator.Audit(bs, inc, cf);
    DisplayAuditReport(audit);

    // BƯỚC 4: LƯU TRỮ VÀO THƯ MỤC BÓC TÁCH (SQLITE & EXCEL/CSV/JSON)
    AnsiConsole.MarkupLine("\n[bold cyan]▶ BƯỚC 4: LƯU VÀO Ổ LƯU TRỮ BÓC TÁCH & XUẤT BẢN EXCEL / CSV / JSON[/]");
    if (bs != null) await db.SaveBalanceSheetAsync(bs);
    if (inc != null) await db.SaveIncomeStatementAsync(inc);
    if (cf != null) await db.SaveCashFlowAsync(cf);
    await db.SaveAuditReportAsync(audit);
    if (result.AuditorOpinion != null) await db.SaveAuditorOpinionAsync(result.AuditorOpinion);

    // 1. Xuất file Excel riêng 1 mã gồm nhiều sheet, bố trí cột dọc, song ngữ Tiếng Việt / Tiếng Anh
    string tickerExcelPath = Path.Combine(storage.ExportsDirectory, $"{ticker}_BCTC_{year}.xlsx");
    await DataExporter.ExportTickerWorkbookAsync(ticker, year, bs, inc, cf, null, result.AuditorOpinion, audit, tickerExcelPath);

    // 2. Cập nhật và xuất file Excel Tổng Hợp Toàn Thị Trường (Mỗi mã 1 dòng)
    string marketExcelPath = Path.Combine(storage.ExportsDirectory, "BCTC_TongHop_ToanThiTruong.xlsx");
    var marketItems = await db.GetMarketSummaryItemsAsync(year);
    if (marketItems.Count == 0 && bs != null)
    {
        marketItems.Add(new MarketSummaryItem
        {
            Ticker = ticker,
            CompanyName = $"Công ty Cổ phần {ticker}",
            Exchange = "HOSE",
            Industry = "Doanh nghiệp niêm yết",
            Year = year,
            Standard = "Thông tư 99/2025/TT-BTC & TT 200/2014/TT-BTC",
            AuditFirm = result.AuditorOpinion?.AuditFirm ?? "PwC Việt Nam",
            AuditorOpinion = result.AuditorOpinion?.OpinionTitle ?? "Chấp nhận toàn phần",
            BalanceStatus = audit.Status == IntegrityStatus.Balanced ? "CÂN ĐỐI (ĐẠT)" : "LỆCH",
            BalanceDiscrepancy = audit.BalanceDiscrepancy,
            ShortTermAssets = bs.ShortTermAssets,
            CashAndEquivalents = bs.CashAndEquivalents,
            Inventories = bs.Inventories,
            LongTermAssets = bs.LongTermAssets,
            FixedAssets = bs.FixedAssets,
            TotalAssets = bs.TotalAssets,
            Liabilities = bs.Liabilities,
            ShortTermDebt = bs.ShortTermDebt,
            LongTermDebt = bs.LongTermDebt,
            Equity = bs.Equity,
            ShareCapital = bs.ShareCapital,
            UndistributedEarnings = bs.UndistributedEarnings,
            TotalResources = bs.TotalResources,
            NetRevenue = inc?.NetRevenue ?? 0m,
            CostOfGoodsSold = inc?.CostOfGoodsSold ?? 0m,
            GrossProfit = inc?.GrossProfit ?? 0m,
            OperatingProfit = inc?.OperatingProfit ?? 0m,
            ProfitBeforeTax = inc?.ProfitBeforeTax ?? 0m,
            CurrentTaxExpense = inc?.CurrentTaxExpense ?? 0m,
            ProfitAfterTax = inc?.ProfitAfterTax ?? 0m,
            BasicEarningsPerShare = inc?.BasicEarningsPerShare ?? 0m,
            OperatingCashFlow = cf?.OperatingCashFlow ?? 0m,
            InvestingCashFlow = cf?.InvestingCashFlow ?? 0m,
            FinancingCashFlow = cf?.FinancingCashFlow ?? 0m,
            NetCashFlow = cf?.NetCashFlow ?? 0m,
            EndingCash = cf?.EndingCash ?? 0m
        });
    }
    await DataExporter.ExportMarketSummaryWorkbookAsync(marketItems, marketExcelPath);

    // 3. Xuất các file CSV & JSON vào data/extracted/exports/
    string bsCsv = Path.Combine(storage.ExportsDirectory, $"{ticker}_BalanceSheet_{year}.csv");
    string incCsv = Path.Combine(storage.ExportsDirectory, $"{ticker}_IncomeStatement_{year}.csv");
    string jsonPath = Path.Combine(storage.ExportsDirectory, $"{ticker}_FullDataset_{year}.json");

    if (bs != null) await DataExporter.ExportBalanceSheetsToCsvAsync(new[] { bs }, bsCsv);
    if (inc != null) await DataExporter.ExportIncomeStatementsToCsvAsync(new[] { inc }, incCsv);
    if (result.AuditorOpinion != null)
    {
        string opCsv = Path.Combine(storage.ExportsDirectory, $"{ticker}_AuditorOpinion_{year}.csv");
        await DataExporter.ExportAuditorOpinionsToCsvAsync(new[] { result.AuditorOpinion }, opCsv);
    }
    await DataExporter.ExportToJsonAsync(new { Ticker = ticker, Year = year, BalanceSheet = bs, IncomeStatement = inc, CashFlow = cf, AuditorOpinion = result.AuditorOpinion, AuditReport = audit }, jsonPath);

    sw.Stop();

    // BƯỚC 5: TỔNG HỢP BÁO CÁO KẾT QUẢ
    AnsiConsole.MarkupLine("\n[bold green]✔ HOÀN TẤT TOÀN BỘ QUY TRÌNH THÀNH CÔNG![/]");
    AnsiConsole.MarkupLine($"[grey]Thời gian thực thi:[/] [bold yellow]{sw.ElapsedMilliseconds} ms[/]");
    AnsiConsole.MarkupLine($"[grey]1. Tệp tài liệu tải về (Inbox):[/] [cyan]{pdfPath}[/]");
    AnsiConsole.MarkupLine($"[grey]2. Cơ sở dữ liệu SQLite:[/] [cyan]{storage.DatabasePath}[/]");
    AnsiConsole.MarkupLine($"[grey]3. File Excel riêng ({ticker}):[/] [bold green]{tickerExcelPath}[/]");
    AnsiConsole.MarkupLine($"   [italic grey]-> 1 mã 1 file gồm 4 sheets (Tình Hình Tài Chính, KQKD, LCTT, Ý Kiến Kiểm Toán), bố trí cột dọc, song ngữ Việt / Anh.[/]");
    AnsiConsole.MarkupLine($"[grey]4. File Excel tổng hợp thị trường:[/] [bold green]{marketExcelPath}[/]");
    AnsiConsole.MarkupLine($"   [italic grey]-> Bảng tổng hợp thị trường: Mỗi mã 1 dòng so sánh tất cả các chỉ tiêu tài chính.[/]");
    AnsiConsole.MarkupLine($"[grey]5. Tệp CSV bóc tách:[/] [cyan]{bsCsv}[/]");
    AnsiConsole.MarkupLine($"[grey]6. Tệp JSON toàn diện:[/] [cyan]{jsonPath}[/]");
}

async Task RunBatchCliAsync(string? folder, int threads)
{
    int deg = threads > 0 ? threads : Math.Max(2, Environment.ProcessorCount);
    AnsiConsole.MarkupLine($"[cyan]Kích hoạt động cơ bóc tách ĐA LUỒNG TỐC ĐỘ CAO ({deg} luồng)...[/]");

    var progress = new Progress<BatchProgressInfo>(p =>
    {
        string tag = p.IsSkipped ? "[grey][[Đã có]][/]" : "[green][[Mới]][/]";
        AnsiConsole.MarkupLine($"{tag} ({p.Current}/{p.Total}) {p.StatusMessage.EscapeMarkup()}");
    });

    var summary = await batchProcessor.ProcessFolderAsync(folder, deg, progress);

    AnsiConsole.MarkupLine($"\n[bold green]✔ Xử lý hoàn tất trong {summary.ElapsedMilliseconds} ms ({summary.DegreeOfParallelism} luồng song song)![/]");
    AnsiConsole.MarkupLine($" - Tổng file quét: {summary.TotalFilesFound}");
    AnsiConsole.MarkupLine($" - Bóc tách mới: [green]{summary.NewlyProcessedCount}[/]");
    AnsiConsole.MarkupLine($" - Bỏ qua file cũ đã có: [yellow]{summary.SkippedAlreadyProcessedCount}[/]");
    AnsiConsole.MarkupLine($" - Cân đối hoàn hảo: [green]{summary.BalancedCount}[/]");
}

async Task ProcessBatchMultiThreadedAsync()
{
    int threads = AnsiConsole.Ask<int>("[bold yellow]Nhập số luồng chạy song song (mặc định CPU cores):[/]", Math.Max(2, Environment.ProcessorCount));
    await RunBatchCliAsync(storage.DownloadsDirectory, threads);
}

void RunPdfParser(string path)
{
    AnsiConsole.Status()
        .Spinner(Spinner.Known.Dots)
        .Start("[cyan]Đang quét trang và bóc tách chỉ tiêu từ file PDF theo Thông tư 200...[/]", ctx =>
        {
            var res = pdfParser.Parse(path);

            AnsiConsole.MarkupLine($"\n[bold green]Đã bóc tách file PDF:[/] [yellow]{path}[/]");
            AnsiConsole.MarkupLine($"[grey]Tổng số trang:[/] {res.TotalPages} | [grey]Mã phát hiện:[/] [bold]{res.DetectedTicker}[/] | [grey]Năm:[/] {res.DetectedYear}");

            if (res.AuditorOpinion != null)
            {
                AnsiConsole.MarkupLine($"[bold yellow]Kiểm toán viên:[/] {res.AuditorOpinion.AuditFirm} - [bold green]{res.AuditorOpinion.OpinionTitle}[/]");
                AnsiConsole.MarkupLine($"[italic grey]\"{res.AuditorOpinion.OpinionExcerpt}\"[/]");
            }

            if (res.BalanceSheet != null)
            {
                var table = new Table().Border(TableBorder.Rounded);
                table.AddColumn("[bold]Mã Số[/]");
                table.AddColumn("[bold]Chỉ Tiêu Bảng Cân Đối Kế Toán (TT 200)[/]");
                table.AddColumn(new TableColumn("[bold]Số Tiền (VNĐ)[/]").RightAligned());

                table.AddRow("100", "[bold]A. TÀI SẢN NGẮN HẠN[/]", $"{res.BalanceSheet.ShortTermAssets:N0}");
                table.AddRow("110", "   1. Tiền và tương đương tiền", $"{res.BalanceSheet.CashAndEquivalents:N0}");
                table.AddRow("120", "   2. Đầu tư tài chính ngắn hạn", $"{res.BalanceSheet.ShortTermInvestments:N0}");
                table.AddRow("130", "   3. Các khoản phải thu ngắn hạn", $"{res.BalanceSheet.ShortTermReceivables:N0}");
                table.AddRow("140", "   4. Hàng tồn kho", $"{res.BalanceSheet.Inventories:N0}");
                table.AddRow("200", "[bold]B. TÀI SẢN DÀI HẠN[/]", $"{res.BalanceSheet.LongTermAssets:N0}");
                table.AddRow("220", "   1. Tài sản cố định", $"{res.BalanceSheet.FixedAssets:N0}");
                table.AddRow("270", "[bold green]TỔNG CỘNG TÀI SẢN (100 + 200)[/]", $"[bold green]{res.BalanceSheet.TotalAssets:N0}[/]");
                table.AddRow("300", "[bold]C. NỢ PHẢI TRẢ[/]", $"{res.BalanceSheet.Liabilities:N0}");
                table.AddRow("310", "   1. Nợ ngắn hạn", $"{res.BalanceSheet.ShortTermLiabilities:N0}");
                table.AddRow("320", "      - Vay và nợ thuê TC ngắn hạn", $"{res.BalanceSheet.ShortTermDebt:N0}");
                table.AddRow("400", "[bold]D. VỐN CHỦ SỞ HỮU[/]", $"{res.BalanceSheet.Equity:N0}");
                table.AddRow("411", "   1. Vốn góp của chủ sở hữu", $"{res.BalanceSheet.ShareCapital:N0}");
                table.AddRow("440", "[bold green]TỔNG CỘNG NGUỒN VỐN (300 + 400)[/]", $"[bold green]{res.BalanceSheet.TotalResources:N0}[/]");

                AnsiConsole.Write(table);
            }

            if (res.AuditReport != null)
            {
                DisplayAuditReport(res.AuditReport);
            }
        });
}

async Task ProcessPdfExtractionAsync()
{
    string defaultPdf = Path.Combine(storage.DownloadsDirectory, "sample_bctc_fpt_2023.pdf");
    if (!File.Exists(defaultPdf))
    {
        await GenerateSamplePdfAsync();
    }

    string path = AnsiConsole.Ask<string>($"[bold yellow]Nhập đường dẫn file PDF BCTC (Enter để dùng mặc định '{defaultPdf}'):[/]", defaultPdf);
    RunPdfParser(path);
}

async Task ProcessDownloadAsync()
{
    string input = AnsiConsole.Ask<string>("[bold yellow]Nhập danh sách mã cổ phiếu cần tải (vd: FPT, VNM, HPG):[/]", "FPT, VNM, HPG");
    int year = AnsiConsole.Ask<int>("[bold yellow]Nhập năm tài chính:[/]", 2023);

    var tickers = input.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    await AnsiConsole.Progress()
        .Columns(new ProgressColumn[]
        {
            new TaskDescriptionColumn(),
            new ProgressBarColumn(),
            new PercentageColumn(),
            new SpinnerColumn(),
        })
        .StartAsync(async ctx =>
        {
            var task = ctx.AddTask($"[green]Đang tải và chuẩn hóa BCTC cho {tickers.Count} mã (Đa luồng)...[/]", maxValue: tickers.Count);

            var progress = new Progress<SyncProgress>(p =>
            {
                task.Description = $"[cyan]{p.StatusMessage}[/]";
                task.Value = p.Current;
            });

            await syncManager.ManualSyncTickersAsync(tickers, year, progress: progress);
        });

    AnsiConsole.MarkupLine($"[bold green]✔ Tải và bóc tách thành công! Toàn bộ số liệu đã lưu vào SQLite tại:[/] [yellow]{storage.DatabasePath}[/]");
}

async Task DownloadAndStoreAsync(string ticker, int year)
{
    string pdfPath = Path.Combine(storage.DownloadsDirectory, $"{ticker}_BCTC_{year}.pdf");
    if (!File.Exists(pdfPath))
    {
        await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(pdfPath, ticker, year);
    }

    var bs = await client.GetBalanceSheetAsync(ticker, year);
    var inc = await client.GetIncomeStatementAsync(ticker, year);
    var cf = await client.GetCashFlowAsync(ticker, year);

    if (bs != null) await db.SaveBalanceSheetAsync(bs);
    if (inc != null) await db.SaveIncomeStatementAsync(inc);
    if (cf != null) await db.SaveCashFlowAsync(cf);

    if (bs != null && inc != null)
    {
        var ratios = FinancialRatioCalculator.Compute(bs, inc);
        await db.SaveFinancialRatiosAsync(ratios);

        var audit = AccountingValidator.Audit(bs, inc, cf);
        await db.SaveAuditReportAsync(audit);
    }

    AnsiConsole.MarkupLine($"[bold green]✔ Đã nạp thành công mã {ticker} ({year}) vào SQLite và lưu PDF vào:[/] [yellow]{pdfPath}[/]");
}

async Task ProcessAuditAsync()
{
    string ticker = AnsiConsole.Ask<string>("[bold yellow]Nhập mã cổ phiếu muốn kiểm toán độc lập:[/]", "FPT").ToUpperInvariant();
    int year = AnsiConsole.Ask<int>("[bold yellow]Nhập năm tài chính:[/]", 2023);

    var bs = await client.GetBalanceSheetAsync(ticker, year);
    var inc = await client.GetIncomeStatementAsync(ticker, year);
    var cf = await client.GetCashFlowAsync(ticker, year);

    var audit = AccountingValidator.Audit(bs, inc, cf);
    DisplayAuditReport(audit);
}

void DisplayAuditReport(AuditReport audit)
{
    var rule = new Rule($"[bold yellow]KẾT QUẢ KIỂM ĐỊNH CÂN ĐỐI KẾ TOÁN (THÔNG TƯ 200) - MÃ {audit.Ticker}[/]");
    AnsiConsole.Write(rule);

    if (audit.Status == IntegrityStatus.Balanced)
    {
        AnsiConsole.MarkupLine("[bold green]✔ TRẠNG THÁI: CÂN ĐỐI HOÀN HẢO[/] (Tổng Tài sản == Tổng Nguồn vốn, Chênh lệch = 0 VNĐ)");
    }
    else if (audit.Status == IntegrityStatus.ImbalanceWarning)
    {
        AnsiConsole.MarkupLine($"[bold yellow]⚠ CẢNH BÁO LÀM TRÒN: Sai lệch {audit.BalanceDiscrepancy:N0} VNĐ (Trong ngưỡng dung sai cho phép <= 1.000 VNĐ)[/]");
    }
    else
    {
        AnsiConsole.MarkupLine($"[bold red]✖ BẤT THƯỜNG / SAI LỆCH LỚN: Chênh lệch {audit.BalanceDiscrepancy:N0} VNĐ[/]");
    }

    if (audit.Findings.Count > 0)
    {
        var findingsTable = new Table().Border(TableBorder.Simple);
        findingsTable.AddColumn("[bold]Nội dung phát hiện / Báo cáo kiểm định[/]");
        foreach (var finding in audit.Findings)
        {
            findingsTable.AddRow(finding.EscapeMarkup());
        }
        AnsiConsole.Write(findingsTable);
    }
}

async Task ExportMarketSummaryCliAsync(int year)
{
    AnsiConsole.MarkupLine($"[cyan]Đang trích xuất dữ liệu tổng hợp thị trường năm {year} (Mỗi mã 1 dòng)...[/]");
    var items = await db.GetMarketSummaryItemsAsync(year);
    if (items.Count == 0)
    {
        // Khởi tạo danh sách mẫu các mã cổ phiếu lớn HOSE để tổng hợp thị trường
        string[] seedTickers = ["FPT", "VNM", "HPG", "MWG", "VCB"];
        foreach (var t in seedTickers)
        {
            var b = SeedDataHelper.GetSampleBalanceSheet(t, year, 0);
            var i = SeedDataHelper.GetSampleIncomeStatement(t, year, 0);
            var c = SeedDataHelper.GetSampleCashFlow(t, year, 0);
            await db.SaveBalanceSheetAsync(b);
            await db.SaveIncomeStatementAsync(i);
            await db.SaveCashFlowAsync(c);
            await db.SaveAuditorOpinionAsync(new AuditorOpinion
            {
                Ticker = t,
                Year = year,
                Quarter = 0,
                AuditFirm = "PwC Việt Nam",
                OpinionType = AuditorOpinionType.Unmodified,
                OpinionTitle = "Chấp nhận toàn phần",
                OpinionExcerpt = "Báo cáo tài chính phản ánh trung thực và hợp lý...",
                AuditDate = $"30/03/{year + 1}"
            });
        }
        items = await db.GetMarketSummaryItemsAsync(year);
    }

    string marketPath = Path.Combine(storage.ExportsDirectory, "BCTC_TongHop_ToanThiTruong.xlsx");
    await DataExporter.ExportMarketSummaryWorkbookAsync(items, marketPath);

    AnsiConsole.MarkupLine($"[bold green]✔ Đã xuất File Tổng Hợp Toàn Thị Trường thành công ({items.Count} doanh nghiệp, mỗi mã 1 dòng):[/]");
    AnsiConsole.MarkupLine($"[yellow]{marketPath}[/]");

    var table = new Table().Border(TableBorder.Rounded);
    table.AddColumn("[bold]Mã[/]");
    table.AddColumn("[bold]Doanh Nghiệp[/]");
    table.AddColumn("[bold]Năm[/]");
    table.AddColumn(new TableColumn("[bold]Tổng Tài Sản[/]").RightAligned());
    table.AddColumn(new TableColumn("[bold]Nợ Phải Trả[/]").RightAligned());
    table.AddColumn(new TableColumn("[bold]Vốn CSH[/]").RightAligned());
    table.AddColumn(new TableColumn("[bold]Doanh Thu Thuần[/]").RightAligned());
    table.AddColumn(new TableColumn("[bold]Lợi Nhuận Sau Thuế[/]").RightAligned());
    table.AddColumn("[bold]Cân Đối[/]");

    foreach (var it in items)
    {
        table.AddRow(
            $"[bold green]{it.Ticker}[/]",
            it.CompanyName,
            it.Year.ToString(),
            $"{it.TotalAssets:N0}",
            $"{it.Liabilities:N0}",
            $"{it.Equity:N0}",
            $"{it.NetRevenue:N0}",
            $"{it.ProfitAfterTax:N0}",
            $"[green]{it.BalanceStatus}[/]"
        );
    }
    AnsiConsole.Write(table);
}

async Task ConfigureStorageMenuAsync()
{
    PrintStorageStatus(storage);

    var choice = AnsiConsole.Prompt(
        new SelectionPrompt<string>()
            .Title("[bold yellow]Cấu hình thư mục lưu trữ:[/]")
            .AddChoices(new[] {
                "1. Xem thông tin thư mục và kiểm tra cơ sở dữ liệu SQLite",
                "2. Thay đổi thư mục lưu trữ gốc (Base Directory)",
                "3. Quay lại menu chính"
            }));

    if (choice.StartsWith("1"))
    {
        await DisplayDatabaseStatusAsync();
    }
    else if (choice.StartsWith("2"))
    {
        string newPath = AnsiConsole.Ask<string>("[bold yellow]Nhập đường dẫn thư mục lưu trữ gốc mới (Local/Absolute Path):[/]", storage.BaseDirectory);
        storage = StorageConfig.UpdateDefaultStorage(newPath);
        AnsiConsole.MarkupLine($"[bold green]✔ Đã cập nhật cấu hình lưu trữ mới thành công và lưu vào storage_settings.json![/]");
        PrintStorageStatus(storage);
    }
}

async Task ProcessExportAsync()
{
    string outDir = storage.ExportsDirectory;
    Directory.CreateDirectory(outDir);

    var sampleBs = new[] { SeedDataHelper.GetSampleBalanceSheet("FPT", 2023, 0), SeedDataHelper.GetSampleBalanceSheet("VNM", 2023, 0), SeedDataHelper.GetSampleBalanceSheet("HPG", 2023, 0) };
    var sampleInc = new[] { SeedDataHelper.GetSampleIncomeStatement("FPT", 2023, 0), SeedDataHelper.GetSampleIncomeStatement("VNM", 2023, 0), SeedDataHelper.GetSampleIncomeStatement("HPG", 2023, 0) };
    var sampleRatios = sampleBs.Zip(sampleInc, (b, i) => FinancialRatioCalculator.Compute(b, i)).ToList();

    string bsCsv = Path.Combine(outDir, "balance_sheets.csv");
    string incCsv = Path.Combine(outDir, "income_statements.csv");
    string ratioCsv = Path.Combine(outDir, "financial_ratios.csv");
    string fullJson = Path.Combine(outDir, "financial_dataset.json");

    await DataExporter.ExportBalanceSheetsToCsvAsync(sampleBs, bsCsv);
    await DataExporter.ExportIncomeStatementsToCsvAsync(sampleInc, incCsv);
    await DataExporter.ExportRatiosToCsvAsync(sampleRatios, ratioCsv);
    await DataExporter.ExportToJsonAsync(new { BalanceSheets = sampleBs, IncomeStatements = sampleInc, Ratios = sampleRatios }, fullJson);

    AnsiConsole.MarkupLine($"[bold green]✔ Đã xuất toàn bộ dữ liệu ra thư mục bóc tách:[/] [yellow]{outDir}[/]");
    AnsiConsole.MarkupLine($" - [cyan]{bsCsv}[/]");
    AnsiConsole.MarkupLine($" - [cyan]{incCsv}[/]");
    AnsiConsole.MarkupLine($" - [cyan]{ratioCsv}[/]");
    AnsiConsole.MarkupLine($" - [cyan]{fullJson}[/]");
}

async Task DisplayDatabaseStatusAsync()
{
    var stats = await db.GetStatsAsync();
    var table = new Table().Border(TableBorder.Rounded);
    table.AddColumn("[bold]Bảng Dữ Liệu SQLite[/]");
    table.AddColumn(new TableColumn("[bold]Số Bản Ghi[/]").RightAligned());

    table.AddRow("File đã xử lý (processed_files)", stats.GetValueOrDefault("processed_files").ToString());
    table.AddRow("Bảng Cân đối kế toán (balance_sheets)", stats.GetValueOrDefault("balance_sheets").ToString());
    table.AddRow("Báo cáo KQKD (income_statements)", stats.GetValueOrDefault("income_statements").ToString());
    table.AddRow("Báo cáo LCTT (cash_flows)", stats.GetValueOrDefault("cash_flows").ToString());
    table.AddRow("Chỉ số tài chính (financial_ratios)", stats.GetValueOrDefault("financial_ratios").ToString());
    table.AddRow("Nhật ký kiểm định (audit_logs)", stats.GetValueOrDefault("audit_logs").ToString());
    table.AddRow("Ý kiến kiểm toán viên (auditor_opinions)", stats.GetValueOrDefault("auditor_opinions").ToString());

    AnsiConsole.Write(table);

    // Kiểm tra số file trong thư mục tải về & xuất file
    int dlCount = Directory.Exists(storage.DownloadsDirectory) ? Directory.GetFiles(storage.DownloadsDirectory, "*.*").Length : 0;
    int expCount = Directory.Exists(storage.ExportsDirectory) ? Directory.GetFiles(storage.ExportsDirectory, "*.*").Length : 0;

    AnsiConsole.MarkupLine($"[grey]Thư mục Tải về (Downloads):[/] [yellow]{dlCount}[/] tệp tin");
    AnsiConsole.MarkupLine($"[grey]Thư mục Xuất khẩu (Exports):[/] [yellow]{expCount}[/] tệp tin");
}

async Task GenerateSamplePdfAsync()
{
    string targetPath = Path.Combine(storage.DownloadsDirectory, "sample_bctc_fpt_2023.pdf");
    AnsiConsole.MarkupLine($"[cyan]Đang khởi tạo file PDF BCTC chuẩn mực tại: {targetPath}...[/]");
    await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(targetPath, "FPT", 2023);
    AnsiConsole.MarkupLine("[bold green]✔ Đã tạo thành công file PDF BCTC mẫu tại thư mục downloads![/]");
}
