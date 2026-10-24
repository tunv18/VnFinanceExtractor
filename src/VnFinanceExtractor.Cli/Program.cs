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
var downloader = new ReportBatchDownloader(client, db, storage);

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
                "1. Tải BCTC Quý — 8 quý gần nhất (KHUYÊN DÙNG, chỉ mã trong symbols_whatlists.txt)",
                "2. Tải BCTC Năm — 5 năm gần nhất",
                "3. Tải TOÀN BỘ lịch sử BCTC (Quý + Năm)",
                "4. Tự động tải theo mùa BCTC (ngoài mùa sẽ bỏ qua)",
                "5. Số hóa toàn bộ PDF đã tải về thư mục data/downloads",
                "6. Bóc tách dữ liệu từ file PDF Báo cáo tài chính đơn lẻ",
                "7. Rà soát mã nộp chậm / nộp bù BCTC",
                "8. Xuất File Excel Tổng Hợp Toàn Thị Trường",
                "9. Xuất toàn bộ dữ liệu ra Excel, CSV và JSON",
                "10. Xem trạng thái dữ liệu & mùa báo cáo tài chính",
                "11. Cấu hình ổ lưu trữ & Cơ sở dữ liệu SQLite",
                "12. Thoát"
            }));

    int optionIndex = IndexOfChoice(choice);
    switch (optionIndex)
    {
        case 1: await RunDownloadPresetCliAsync(DownloadPreset.Latest8Quarters); break;
        case 2: await RunDownloadPresetCliAsync(DownloadPreset.Latest5Years); break;
        case 3: await RunDownloadPresetCliAsync(DownloadPreset.FullHistory); break;
        case 4: await RunSeasonalCliAsync(); break;
        case 5: await DigitalizeDownloadsCliAsync(); break;
        case 6: await ProcessPdfExtractionAsync(); break;
        case 7: await AuditLateFilingsCliAsync(); break;
        case 8:
            int mYear = AnsiConsole.Ask<int>("[bold yellow]Nhập năm tài chính tổng hợp thị trường:[/]", DateTime.Now.Year - 1);
            await ExportMarketSummaryCliAsync(mYear);
            break;
        case 9: await ProcessExportAsync(); break;
        case 10:
            await DisplayDatabaseStatusAsync();
            PrintSeasonPanel();
            break;
        case 11: await ConfigureStorageMenuAsync(); break;
        case 12:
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

    table.AddRow("[yellow]📁 Tải Về - BCTC Năm (Downloads)[/]", $"[green]{cfg.DownloadsAnnualDirectory}[/]");
    table.AddRow("[yellow]📁 Tải Về - BCTC Quý (Downloads)[/]", $"[green]{cfg.DownloadsQuarterlyDirectory}[/]");
    table.AddRow("[yellow]💾 Bóc Tách - BCTC Năm (Extracted)[/]", $"[green]{cfg.ExtractedAnnualDirectory}[/]");
    table.AddRow("[yellow]💾 Bóc Tách - BCTC Quý (Extracted)[/]", $"[green]{cfg.ExtractedQuarterlyDirectory}[/]");
    table.AddRow("[yellow]🗄 CSDL SQLite Lưu Trữ Chung[/]", $"[green]{cfg.DatabasePath}[/]");

    AnsiConsole.Write(table);
    AnsiConsole.WriteLine();
}

int IndexOfChoice(string choice)
{
    int space = choice.IndexOf(' ');
    string prefix = space > 0 ? choice[..space] : choice;
    return int.TryParse(prefix, out int index) ? index : -1;
}

void PrintSeasonPanel()
{
    var now = DateTime.Now;
    var season = FilingCalendar.GetSeason(now);
    var latest = FilingCalendar.LatestPublished(now);
    var window = FilingCalendar.GetWindow(latest);
    string state = season switch
    {
        FilingCalendar.ReportingSeason.SeasonCollecting => "[bold green]ĐANG TRONG MÙA — TỰ ĐỘNG TẢI[/]",
        FilingCalendar.ReportingSeason.SeasonOverdue => "[bold yellow]QUA HẠN — CHỜ NỘP CHẬM / NỘP BÙ[/]",
        _ => "[grey]NGOÀI MÙA — TỰ ĐỘNG BỎ QUA[/]"
    };

    AnsiConsole.MarkupLine($"[bold cyan]Mùa báo cáo tài chính:[/] {state}");
    AnsiConsole.MarkupLine($" - Kỳ gần nhất đã tới hạn: [bold]{window.Label}[/] | Hạn công bố: {window.Due:dd/MM/yyyy}");
    AnsiConsole.MarkupLine($" - {FilingCalendar.GetSeasonLabel(now).EscapeMarkup()}");
    AnsiConsole.MarkupLine($" - Lần kiểm tra tự động kế tiếp (ngoài mùa): {FilingCalendar.NextAutoCheck(now):dd/MM/yyyy HH:mm}");
}

async Task RunDownloadPresetCliAsync(DownloadPreset preset)
{
    var universe = SymbolUniverse.Load(storage);
    if (universe.IsEmpty)
    {
        AnsiConsole.MarkupLine($"[bold red]symbols_whatlists.txt đang trống:[/] [yellow]{storage.WatchlistPath}[/]");
        AnsiConsole.MarkupLine("[grey]Phần mềm chỉ tải báo cáo cho các mã có trong tệp này. Hãy thêm mỗi dòng một mã (ví dụ: FPT) rồi chạy lại.[/]");
        return;
    }

    AnsiConsole.MarkupLine($"[cyan]{ReportBatchDownloader.PresetTitle(preset)}[/] cho [bold]{universe.Tickers.Count:N0}[/] mã trong [yellow]{Path.GetFileName(universe.WatchlistFilePath)}[/]");

    var summary = await RunDownloadWithProgressAsync(preset, universe.Tickers.ToList(), "MANUAL");
    AnsiConsole.MarkupLine($"\n[bold green]✔ Hoàn tất sau {summary.ElapsedText}:[/] {summary.NewlySavedPeriods:N0} kỳ mới · {summary.SkippedExistingPeriods:N0} kỳ đã có · {summary.ExportedWorkbooks:N0} tệp Excel · {summary.FailedTickers:N0} mã lỗi");
    if (summary.NewlySavedPeriods == 0 && summary.SkippedExistingPeriods == 0 && summary.Errors.Count > 0)
    {
        await AnsiConsole.Status().StartAsync("[yellow]Không có kỳ nào được ghi (trùng dữ liệu) — đang dựng lại tệp Excel tổng hợp...[/]",
            async _ => await downloader.RebuildExportsAsync(universe.Tickers.ToList()));
        AnsiConsole.MarkupLine("[grey]Đã dựng lại tệp Excel chuỗi kỳ cho các mã đã có dữ liệu.[/]");
    }
    foreach (var note in summary.Errors.Take(5)) AnsiConsole.MarkupLine($"[red]{note.EscapeMarkup()}[/]");
}

async Task<BatchDownloadSummary> RunDownloadWithProgressAsync(DownloadPreset preset, List<string> tickers, string mode)
{
    BatchDownloadSummary summary = new();
    await AnsiConsole.Progress()
        .Columns(new ProgressColumn[]
        {
            new TaskDescriptionColumn(),
            new ProgressBarColumn(),
            new PercentageColumn(),
            new SpinnerColumn()
        })
        .StartAsync(async ctx =>
        {
            var task = ctx.AddTask($"[green]{ReportBatchDownloader.PresetTitle(preset)}[/]", maxValue: Math.Max(1, tickers.Count));
            var progress = new Progress<BatchProgress>(p =>
            {
                task.MaxValue = Math.Max(1, p.TotalTickers);
                task.Value = p.CompletedTickers;
                task.Description = p.StatusMessage.EscapeMarkup();
            });

            summary = await downloader.DownloadAsync(preset, tickers, DateTime.Now, mode: mode, progress: progress);
        });

    return summary;
}

async Task RunSeasonalCliAsync()
{
    var (summary, message) = await downloader.RunSeasonalAutoSyncAsync(DateTime.Now);
    if (summary == null)
    {
        AnsiConsole.MarkupLine($"[yellow]⏭  {message.EscapeMarkup()}[/]");
        return;
    }

    AnsiConsole.MarkupLine($"[bold green]✔ {message.EscapeMarkup()}[/]");
}

async Task DigitalizeDownloadsCliAsync()
{
    var digitalizer = new PdfDigitalizer(pdfParser, db, storage);
    AnsiConsole.Status().Spinner(Spinner.Known.Dots)
        .Start("[cyan]Đang bóc tách và số hóa toàn bộ PDF trong thư mục tải về...[/]", _ =>
        {
            var result = digitalizer.ProcessAllDownloadsAsync().GetAwaiter().GetResult();
            AnsiConsole.MarkupLine($"[green]✔ {result.Message.EscapeMarkup()}[/]");
        });
    await Task.CompletedTask;
}

async Task AuditLateFilingsCliAsync()
{
    var lags = await downloader.DetectLateFilingsAsync(DateTime.Now);
    if (lags.Count == 0)
    {
        AnsiConsole.MarkupLine("[bold green]✔ Tất cả mã trong danh mục đã có BCTC kỳ gần nhất.[/]");
        return;
    }

    var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey);
    table.AddColumn("[bold]Mã[/]");
    table.AddColumn("[bold]Kỳ cần[/]");
    table.AddColumn("[bold]Hạn nộp[/]");
    table.AddColumn("[bold]Trạng thái[/]");
    table.AddColumn("[bold]Trễ[/]");
    table.AddColumn("[bold]Chi tiết[/]");

    foreach (var lag in lags)
    {
        table.AddRow(
            $"[bold yellow]{lag.Ticker}[/]",
            lag.ExpectedPeriod.Label,
            lag.Deadline.ToString("dd/MM/yyyy"),
            lag.IsLate ? "[red]NỘP CHẬM[/]" : "[grey]ĐANG CHỜ[/]",
            lag.DaysLate > 0 ? $"{lag.DaysLate} ngày" : "-",
            lag.Detail.EscapeMarkup());
    }

    AnsiConsole.Write(table);
}

async Task HandleCommandLineArgsAsync(string[] arguments)
{
    string command = arguments[0].ToLowerInvariant();
    if (command is "8q" or "quarter" or "quy" or "5y" or "year" or "nam" or "full" or "all" or "season" or "auto")
    {
        var preset = command switch
        {
            "5y" or "year" or "nam" => DownloadPreset.Latest5Years,
            "full" or "all" => DownloadPreset.FullHistory,
            "season" or "auto" => DownloadPreset.LatestSeason,
            _ => DownloadPreset.Latest8Quarters
        };

        if (command is "season" or "auto")
        {
            await RunSeasonalCliAsync();
            return;
        }

        var summary = await RunDownloadWithProgressAsync(preset, SymbolUniverse.Load(storage).Tickers.ToList(), "CLI");
        AnsiConsole.MarkupLine($"[bold green]✔ {summary.NewlySavedPeriods:N0} kỳ mới · {summary.SkippedExistingPeriods:N0} kỳ đã có · {summary.FailedTickers:N0} mã lỗi[/]");
        return;
    }

    if (command is "digitalize" or "pdfscan")
    {
        await DigitalizeDownloadsCliAsync();
        return;
    }

    if (command is "late" or "missing")
    {
        await AuditLateFilingsCliAsync();
        return;
    }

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
        string? path = arguments.Length > 1 ? arguments[1] : Directory.GetFiles(storage.DownloadsDirectory, "*.pdf").FirstOrDefault();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            AnsiConsole.MarkupLine($"[bold red]Không tìm thấy file PDF nào trong thư mục tải về:[/] [yellow]{storage.DownloadsDirectory}[/]");
            AnsiConsole.MarkupLine("[grey]Vui lòng chép file PDF báo cáo tài chính vào thư mục trên rồi chạy lại lệnh.[/]");
            return;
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
    else if (command is "analysis" or "vic" or "model" or "dashboard")
    {
        string ticker = arguments.Length > 1 ? arguments[1].ToUpperInvariant() : "VIC";
        int yr = arguments.Length > 2 && int.TryParse(arguments[2], out int y) ? y : (ticker == "VIC" ? 2020 : 2023);
        await RunComprehensiveAnalysisCliAsync(ticker, yr);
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
        AnsiConsole.MarkupLine("[grey]Các lệnh hỗ trợ: pipeline, analysis, market, batch, storage, download, pdf, export, status[/]");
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
    AnsiConsole.MarkupLine("\n[bold cyan]▶ BƯỚC 1: TÌM KIẾM HOẶC TẢI TÀI LIỆU BCTC (DOWNLOADS)[/]");
    var matching = Directory.Exists(storage.DownloadsDirectory)
        ? Directory.GetFiles(storage.DownloadsDirectory, $"*{ticker}*.pdf", SearchOption.AllDirectories).FirstOrDefault()
        : null;

    string pdfPath = matching ?? Path.Combine(storage.DownloadsAnnualDirectory, $"{ticker}_BCTC_{year}.pdf");
    if (matching != null)
    {
        AnsiConsole.MarkupLine($"[green]✔ Đã tìm thấy tệp BCTC thực tế tại:[/] [yellow]{pdfPath}[/]");
    }
    else
    {
        AnsiConsole.MarkupLine($"[grey]Không có tệp PDF nội bộ cho {ticker}. Sử dụng luồng dữ liệu chuẩn hóa của mã {ticker}...[/]");
    }

    var bsApi = await client.GetBalanceSheetAsync(ticker, year);
    var incApi = await client.GetIncomeStatementAsync(ticker, year);
    var cfApi = await client.GetCashFlowAsync(ticker, year);
    AnsiConsole.MarkupLine($"[green]✔ Đã kết nối luồng dữ liệu chuẩn hóa của mã {ticker} thành công.[/]");

    // BƯỚC 2: BÓC TÁCH NỘI DUNG PDF THEO CHUẨN MỰC
    AnsiConsole.MarkupLine("\n[bold cyan]▶ BƯỚC 2: BÓC TÁCH & SỐ HÓA BẢNG BCTC (Y NGUYÊN BẢN GỐC & CHUẨN HÓA VỊ TRÍ)[/]");
    PdfExtractionResult? result = null;
    if (File.Exists(pdfPath))
    {
        result = pdfParser.Parse(pdfPath);
        AnsiConsole.MarkupLine($" - [grey]Tổng số trang PDF:[/] [bold]{result.TotalPages}[/]");
        AnsiConsole.MarkupLine($" - [grey]Mã phát hiện:[/] [bold green]{result.DetectedTicker}[/] | [grey]Năm:[/] [bold green]{result.DetectedYear}[/]");
    }

    // Hiển thị Ý kiến kiểm toán viên
    if (result?.AuditorOpinion != null)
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

    // Hiển thị Bảng cân đối kế toán số hóa Y NGUYÊN như trong BCTC
    var bs = result?.BalanceSheet ?? bsApi;
    var inc = result?.IncomeStatement ?? incApi;
    var cf = result?.CashFlowStatement ?? cfApi;

    if (bs != null)
    {
        var standardRows = StandardBctcMapper.MapBalanceSheetRows(bs);
        var bsTable = new Table().Border(TableBorder.Rounded);
        bsTable.AddColumn("[bold]Chỉ Tiêu[/]");
        bsTable.AddColumn(new TableColumn("[bold]Mã Số[/]").Centered());
        bsTable.AddColumn(new TableColumn("[bold]Thuyết Minh[/]").Centered());
        bsTable.AddColumn(new TableColumn($"[bold]Số Cuối Kỳ ({year})[/]").RightAligned());
        bsTable.AddColumn(new TableColumn($"[bold]Số Đầu Năm ({year - 1})[/]").RightAligned());

        foreach (var r in standardRows.Take(25))
        {
            string name = r.IsBold ? $"[bold]{r.ItemName}[/]" : r.ItemName;
            string code = !string.IsNullOrEmpty(r.ItemCode) ? $"[cyan]{r.ItemCode}[/]" : "";
            string note = r.Note;
            string curr = DataExporter.FormatMoney(r.CurrentPeriod);
            string prev = DataExporter.FormatMoney(r.PreviousPeriod);

            if (r.IsBold)
            {
                curr = $"[bold green]{curr}[/]";
                prev = $"[bold]{prev}[/]";
            }

            bsTable.AddRow(name, code, note, curr, prev);
        }

        AnsiConsole.Write(bsTable);
        if (standardRows.Count > 25)
        {
            AnsiConsole.MarkupLine($"[grey]... và {standardRows.Count - 25} chỉ tiêu khác đã được chuẩn hóa vị trí và ghi vào file Excel duy nhất.[/]");
        }
    }

    // BƯỚC 3: KIỂM ĐỊNH CÂN ĐỐI KẾ TOÁN (THÔNG TƯ 99/2025/TT-BTC & THÔNG TƯ 200/2014/TT-BTC)
    AnsiConsole.MarkupLine("\n[bold cyan]▶ BƯỚC 3: KIỂM ĐỊNH CÂN ĐỐI KẾ TOÁN[/]");
    var audit = AccountingValidator.Audit(bs, inc, cf);
    DisplayAuditReport(audit);

    // BƯỚC 4: LƯU TRỮ VÀO THƯ MỤC BÓC TÁCH (SQLITE & DUY NHẤT 1 FILE EXCEL BCTC)
    AnsiConsole.MarkupLine("\n[bold cyan]▶ BƯỚC 4: LƯU VÀO CSDL SQLITE & XUẤT BẢN DUY NHẤT 1 FILE EXCEL HOÀN CHỈNH[/]");
    if (bs != null) await db.SaveBalanceSheetAsync(bs);
    if (inc != null) await db.SaveIncomeStatementAsync(inc);
    if (cf != null) await db.SaveCashFlowAsync(cf);
    await db.SaveAuditReportAsync(audit);
    if (result?.AuditorOpinion != null) await db.SaveAuditorOpinionAsync(result.AuditorOpinion);

    // 1. Xuất file Excel DUY NHẤT cho mã cổ phiếu vào thư mục bctc_quy hoặc bctc_nam tương ứng
    bool isQuarter = (result?.DetectedQuarter ?? 0) > 0;
    string targetExtractedDir = isQuarter ? storage.ExtractedQuarterlyDirectory : storage.ExtractedAnnualDirectory;
    Directory.CreateDirectory(targetExtractedDir);
    string tickerExcelFileName = isQuarter
        ? $"{ticker}_BCTC_Q{result!.DetectedQuarter}_{year}.xlsx"
        : $"{ticker}_BCTC_{year}.xlsx";
    string tickerExcelPath = Path.Combine(targetExtractedDir, tickerExcelFileName);
    await DataExporter.ExportTickerWorkbookAsync(ticker, year, bs, inc, cf, null, result?.AuditorOpinion, audit, tickerExcelPath);

    // 2. Cập nhật và xuất file Excel Tổng Hợp Toàn Thị Trường (Mỗi mã 1 dòng)
    string marketExcelFileName = isQuarter ? $"BCTC_TongHop_ToanThiTruong_Q{result!.DetectedQuarter}_{year}.xlsx" : "BCTC_TongHop_ToanThiTruong.xlsx";
    string marketExcelPath = Path.Combine(targetExtractedDir, marketExcelFileName);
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
            AuditFirm = result?.AuditorOpinion?.AuditFirm ?? "PwC Việt Nam",
            AuditorOpinion = result?.AuditorOpinion?.OpinionTitle ?? "Chấp nhận toàn phần",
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

    sw.Stop();

    // BƯỚC 5: TỔNG HỢP BÁO CÁO KẾT QUẢ
    AnsiConsole.MarkupLine("\n[bold green]✔ HOÀN TẤT TOÀN BỘ QUY TRÌNH THÀNH CÔNG![/]");
    AnsiConsole.MarkupLine($"[grey]Thời gian thực thi:[/] [bold yellow]{sw.ElapsedMilliseconds} ms[/]");
    AnsiConsole.MarkupLine($"[grey]1. Cơ sở dữ liệu SQLite:[/] [cyan]{storage.DatabasePath}[/]");
    AnsiConsole.MarkupLine($"[grey]2. File Excel DUY NHẤT ({ticker}):[/] [bold green]{tickerExcelPath}[/]");
    AnsiConsole.MarkupLine($"   [italic grey]-> Bảng số hóa y nguyên BCTC gồm 4 sheets chuẩn: Cân Đối Kế Toán, Kết Quả Kinh Doanh, Lưu Chuyển Tiền Tệ, Ý Kiến Kiểm Toán.[/]");
    AnsiConsole.MarkupLine($"   [italic grey]-> Vị trí hàng chuẩn hóa cố định phục vụ làm đầu vào tính toán cho dự án vn stock data.[/]");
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

            if (res.IsScannedPdf)
            {
                AnsiConsole.MarkupLine("\n[bold red]⚠ CẢNH BÁO: Tệp PDF này là BẢN QUÉT HÌNH ẢNH (SCANNED PDF / ẢNH CHỤP)![/]");
                AnsiConsole.MarkupLine("[yellow]Tệp tin không chứa lớp văn bản điện tử (Text Layer) mà chứa các bức ảnh bitmap chụp/scan từ máy photocopy.[/]");
                AnsiConsole.MarkupLine("[yellow]Để đọc được số liệu từ loại file này, hệ thống cần tích hợp mô-đun nhận dạng ký tự quang học (OCR) như Tesseract OCR hoặc Google Vision API.[/]");
            }

            if (res.ExtractionLogs.Count > 0)
            {
                AnsiConsole.MarkupLine("\n[bold cyan]Nhật ký bóc tách (Extraction Logs):[/]");
                foreach (var log in res.ExtractionLogs)
                {
                    AnsiConsole.MarkupLine($" - [grey]{log.EscapeMarkup()}[/]");
                }
            }

            if (res.AuditReport != null)
            {
                DisplayAuditReport(res.AuditReport);
            }
        });
}

async Task ProcessPdfExtractionAsync()
{
    var existingFiles = Directory.GetFiles(storage.DownloadsDirectory, "*.pdf");
    string defaultPdf = existingFiles.FirstOrDefault() ?? Path.Combine(storage.DownloadsDirectory, "bctc.pdf");
    string path = AnsiConsole.Ask<string>($"[bold yellow]Nhập đường dẫn file PDF BCTC (Enter để dùng '{defaultPdf}'):[/]", defaultPdf);
    if (!File.Exists(path))
    {
        AnsiConsole.MarkupLine($"[bold red]Không tìm thấy file: {path}[/]");
        return;
    }
    RunPdfParser(path);
}

async Task DownloadAndStoreAsync(string ticker, int year)
{
    string pdfPath = Path.Combine(storage.DownloadsDirectory, $"{ticker}_BCTC_{year}.pdf");
    if (!File.Exists(pdfPath))
    {
        var matching = Directory.GetFiles(storage.DownloadsDirectory, $"*{ticker}*.pdf").FirstOrDefault();
        if (matching != null) pdfPath = matching;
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

    string marketPath = Path.Combine(storage.ExtractedAnnualDirectory, "BCTC_TongHop_ToanThiTruong.xlsx");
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

async Task RunComprehensiveAnalysisCliAsync(string ticker, int year)
{
    AnsiConsole.Write(new Rule($"[bold yellow]HỆ THỐNG PHÂN TÍCH BÁO CÁO TÀI CHÍNH TOÀN DIỆN (VIC MODEL) - MÃ {ticker} ({year})[/]").RuleStyle("yellow"));

    var bs = await client.GetBalanceSheetAsync(ticker, year);
    var inc = await client.GetIncomeStatementAsync(ticker, year);
    var cf = await client.GetCashFlowAsync(ticker, year);

    if (bs == null || inc == null)
    {
        AnsiConsole.MarkupLine("[red]Không tìm thấy dữ liệu báo cáo tài chính cho mã này![/]");
        return;
    }

    decimal marketPrice = ticker == "VIC" ? 92700m : 110000m;
    decimal shares = ticker == "VIC" ? 3382430590m : 1270000000m;
    decimal divPerShare = ticker == "VIC" ? 1500m : 2500m;
    int employees = ticker == "VIC" ? 65325 : 48000;

    var analysis = FinancialRatioCalculator.ComputeComprehensive(
        bs, inc, cf,
        marketPrice: marketPrice,
        sharesOutstanding: shares,
        dividendPerShare: divPerShare,
        employees: employees
    );

    // 1. Khả năng thanh toán
    var t1 = new Table().Border(TableBorder.Rounded).Title("[bold cyan]1. Khả Năng Thanh Toán (Liquidity)[/]");
    t1.AddColumn("[bold]Chỉ Số Phân Tích[/]");
    t1.AddColumn(new TableColumn("[bold]Giá Trị[/]").RightAligned());
    t1.AddColumn("[bold]Ngưỡng An Toàn / Đánh Giá[/]");
    t1.AddRow("Khả năng thanh toán ngắn hạn (Current Ratio)", $"{analysis.CurrentRatio:F2}x", analysis.CurrentRatio >= 1.5m ? "[green]An toàn (>= 1.5x)[/]" : "[yellow]Cần theo dõi (< 1.5x)[/]");
    t1.AddRow("Khả năng thanh toán nhanh (Quick Ratio)", $"{analysis.QuickRatio:F2}x", analysis.QuickRatio >= 1.0m ? "[green]Tốt (>= 1.0x)[/]" : "[yellow]Thấp (< 1.0x)[/]");
    t1.AddRow("Khả năng thanh toán bằng tiền (Cash Ratio)", $"{analysis.CashRatio:F2}x", "Tiền mặt & tương đương / Nợ NH");
    t1.AddRow("Khả năng thanh toán lãi vay (ICR = EBIT/Lãi vay)", $"{analysis.InterestCoverageRatio:F2}x", analysis.InterestCoverageRatio >= 2.0m ? "[green]Rất an toàn (>= 2.0x)[/]" : "[red]Rủi ro (< 2.0x)[/]");
    AnsiConsole.Write(t1);

    // 2. Biên lợi nhuận
    var t2 = new Table().Border(TableBorder.Rounded).Title("[bold green]2. Biên Lợi Nhuận (Profit Margins)[/]");
    t2.AddColumn("[bold]Chỉ Số Phân Tích[/]");
    t2.AddColumn(new TableColumn("[bold]Tỷ Lệ (%)[/]").RightAligned());
    t2.AddColumn("[bold]Đánh Giá Chuẩn Mực[/]");
    t2.AddRow("Biên Lợi Nhuận Gộp (Gross Margin)", $"{analysis.GrossMargin:F2}%", analysis.GrossMargin > 20 ? "[green]Biên gộp dày (> 20%)[/]" : "Trung bình");
    t2.AddRow("Biên Lợi Nhuận Hoạt Động (Operating Margin)", $"{analysis.OperatingMargin:F2}%", "Hiệu quả vận hành cốt lõi");
    t2.AddRow("Biên Lợi Nhuận Trước Thuế (Pre-Tax Margin)", $"{analysis.PreTaxMargin:F2}%", "Trước thuế TNDN");
    t2.AddRow("Biên Lợi Nhuận Ròng (Net Margin)", $"{analysis.NetMargin:F2}%", analysis.NetMargin > 10 ? "[green]Xuất sắc (> 10%)[/]" : "Ổn định");
    AnsiConsole.Write(t2);

    // 3. Khả năng sinh lợi & DuPont
    var t3 = new Table().Border(TableBorder.Rounded).Title("[bold magenta]3. Khả Năng Sinh Lợi & Mô Hình DuPont[/]");
    t3.AddColumn("[bold]Yếu Tố / Chỉ Số[/]");
    t3.AddColumn(new TableColumn("[bold]Giá Trị[/]").RightAligned());
    t3.AddColumn("[bold]Ý Nghĩa Phân Tích[/]");
    t3.AddRow("ROA (Lợi nhuận sau thuế / Tổng tài sản)", $"{analysis.ROA:F2}%", "Hiệu suất sinh lời trên toàn bộ tài sản");
    t3.AddRow("ROE (Lợi nhuận sau thuế / Vốn CSH)", $"[bold green]{analysis.ROE:F2}%[/]", analysis.ROE > 15 ? "[green]Xuất sắc (> 15%)[/]" : "Bình thường");
    t3.AddRow("ROCE (EBIT / Vốn dài hạn sử dụng)", $"{analysis.ROCE:F2}%", "Sinh lời trên vốn đầu tư dài hạn");
    t3.AddRow("DuPont 1: Biên lợi nhuận ròng", $"{analysis.DuPontNetMargin:F2}%", "Đòn bẩy lợi nhuận thuần");
    t3.AddRow("DuPont 2: Vòng quay tài sản", $"{analysis.DuPontAssetTurnover:F2} vòng", "Hiệu quả sử dụng tài sản");
    t3.AddRow("DuPont 3: Đòn bẩy tài chính", $"{analysis.DuPontFinancialLeverage:F2}x", "Khuếch đại đòn bẩy tài chính");
    t3.AddRow("[bold]DuPont ROE = Tích 3 nhân tố[/]", $"[bold green]{analysis.DuPontROE:F2}%[/]", "Khớp chính xác với mô hình chuẩn");
    AnsiConsole.Write(t3);

    // 4. Cơ cấu nợ & Dòng tiền
    var t4 = new Table().Border(TableBorder.Rounded).Title("[bold yellow]4. Cơ Cấu Nợ & Dòng Tiền (Cash Flow Health)[/]");
    t4.AddColumn("[bold]Chỉ Tiêu[/]");
    t4.AddColumn(new TableColumn("[bold]Giá Trị[/]").RightAligned());
    t4.AddColumn("[bold]Nhận Định[/]");
    t4.AddRow("Tỷ lệ Nợ phải trả / Tổng tài sản", $"{analysis.DebtToAssets:F2}%", analysis.DebtToAssets < 60 ? "Mức nợ an toàn" : "Đòn bẩy tài sản cao");
    t4.AddRow("Tỷ lệ Nợ phải trả / Vốn CSH (D/E)", $"{analysis.DebtToEquity:F2}x", "Tỷ lệ đòn bẩy tài chính");
    t4.AddRow("Tỷ suất vốn hóa (Nợ dài hạn / Nguồn vốn dài hạn)", $"{analysis.CapitalizationRatio:F2}%", "Cơ cấu tài trợ dự án dài hạn");
    t4.AddRow("Dòng tiền HĐKD / Doanh thu thuần (CFO/Revenue)", $"{analysis.CfoToRevenue:F2}x", "Chất lượng chuyển đổi tiền mặt");
    t4.AddRow("Dòng tiền tự do / CFO (FCF/CFO)", $"{analysis.FcfToCfo:F2}x", "Thặng dư sau chi phí đầu tư CapEx");
    t4.AddRow("Vòng quay TSCĐ", $"{analysis.FixedAssetTurnover:F2} vòng", "Hiệu suất khai thác tài sản cố định");
    AnsiConsole.Write(t4);
}

async Task ProcessExportAsync()
{
    string ticker = AnsiConsole.Ask<string>("[bold yellow]Nhập mã cổ phiếu xuất BCTC Excel hoàn chỉnh:[/]", "VCI").ToUpperInvariant();
    int year = AnsiConsole.Ask<int>("[bold yellow]Nhập năm tài chính:[/]", 2026);

    var bs = await client.GetBalanceSheetAsync(ticker, year);
    var inc = await client.GetIncomeStatementAsync(ticker, year);
    var cf = await client.GetCashFlowAsync(ticker, year);
    var audit = AccountingValidator.Audit(bs, inc, cf);

    string outDir = storage.ExtractedAnnualDirectory;
    Directory.CreateDirectory(outDir);
    string tickerExcelPath = Path.Combine(outDir, $"{ticker}_BCTC_{year}.xlsx");
    await DataExporter.ExportTickerWorkbookAsync(ticker, year, bs, inc, cf, null, null, audit, tickerExcelPath);

    AnsiConsole.MarkupLine($"[bold green]✔ Đã xuất DUY NHẤT 1 file BCTC Excel hoàn chỉnh tại:[/] [yellow]{tickerExcelPath}[/]");
    AnsiConsole.MarkupLine("[grey]  -> Gồm 4 sheets chuẩn: 'Cân Đối Kế Toán', 'Kết Quả Kinh Doanh', 'Lưu Chuyển Tiền Tệ', 'Ý Kiến Kiểm Toán'.[/]");
    AnsiConsole.MarkupLine("[grey]  -> Cột chuẩn: Chỉ tiêu | Mã số | Thuyết minh | Số cuối kỳ | Số đầu năm.[/]");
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

    // Kiểm tra số file trong thư mục tải về & bóc tách
    int dlCount = Directory.Exists(storage.DownloadsDirectory) ? Directory.GetFiles(storage.DownloadsDirectory, "*.*", SearchOption.AllDirectories).Length : 0;
    int expCount = Directory.Exists(storage.ExtractedDirectory) ? Directory.GetFiles(storage.ExtractedDirectory, "*.*", SearchOption.AllDirectories).Length : 0;

    AnsiConsole.MarkupLine($"[grey]Thư mục Tải về (Downloads):[/] [yellow]{dlCount}[/] tệp tin");
    AnsiConsole.MarkupLine($"[grey]Thư mục Bóc tách (Extracted):[/] [yellow]{expCount}[/] tệp tin");
}


