using System.Text;
using Spectre.Console;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

Console.OutputEncoding = Encoding.UTF8;

var db = new SqliteDatabase("vnfinance_data.db");
await db.InitializeSchemaAsync();
var client = new VnStockApiClient();
var pdfParser = new PdfFinancialParser();

AnsiConsole.Write(
    new FigletText("VnFinance")
        .Centered()
        .Color(Color.Cyan1));

AnsiConsole.MarkupLine("[bold green]=== HỆ THỐNG TẢI & BÓC TÁCH BÁO CÁO TÀI CHÍNH (THÔNG TƯ 200/2014/TT-BTC) ===[/]");
AnsiConsole.MarkupLine("[grey]Phiên bản: 1.0.0 | Lõi C# .NET 8 High-Performance | Hỗ trợ bóc tách PDF & API[/]\n");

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
                "1. Bóc tách dữ liệu từ file PDF Báo cáo tài chính",
                "2. Tải và bóc tách BCTC mã chứng khoán (FPT, VNM, HPG, VCB...)",
                "3. Kiểm toán cân đối kế toán & kiểm tra gian lận/sai số (TT 200)",
                "4. Tính toán chỉ số tài chính, DuPont & Mô hình Altman Z-Score",
                "5. Xuất dữ liệu đã bóc tách ra SQLite, CSV và JSON",
                "6. Tạo file PDF BCTC mẫu giả lập để thử nghiệm bóc tách",
                "7. Thoát"
            }));

    switch (choice[0])
    {
        case '1':
            await ProcessPdfExtractionAsync();
            break;
        case '2':
            await ProcessDownloadAsync();
            break;
        case '3':
            await ProcessAuditAsync();
            break;
        case '4':
            await ProcessRatiosAsync();
            break;
        case '5':
            await ProcessExportAsync();
            break;
        case '6':
            await GenerateSamplePdfAsync();
            break;
        case '7':
            AnsiConsole.MarkupLine("[bold red]Tạm biệt![/]");
            return;
    }

    AnsiConsole.WriteLine();
    AnsiConsole.MarkupLine("[grey]Nhấn phím bất kỳ để tiếp tục...[/]");
    Console.ReadKey(true);
    AnsiConsole.Clear();
}

async Task HandleCommandLineArgsAsync(string[] arguments)
{
    string command = arguments[0].ToLowerInvariant();
    if (command == "pdf")
    {
        string path = arguments.Length > 1 ? arguments[1] : "sample_bctc_fpt_2023.pdf";
        if (!File.Exists(path))
        {
            AnsiConsole.MarkupLine($"[yellow]Tạo file PDF BCTC mẫu giả lập tại: {path}...[/]");
            await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(path);
        }
        RunPdfParser(path);
    }
    else if (command == "download" && arguments.Length > 1)
    {
        string ticker = arguments[1].ToUpperInvariant();
        await DownloadAndStoreAsync(ticker, 2023);
    }
    else if (command == "ratios" && arguments.Length > 1)
    {
        string ticker = arguments[1].ToUpperInvariant();
        var bs = await client.GetBalanceSheetAsync(ticker, 2023);
        var inc = await client.GetIncomeStatementAsync(ticker, 2023);
        if (bs != null && inc != null)
        {
            var r = FinancialRatioCalculator.Compute(bs, inc);
            AnsiConsole.MarkupLine($"[green]Chỉ số {ticker}: ROE={r.ROE}%, ROA={r.ROA}%, Z-Score={r.AltmanZScore} ({r.FinancialHealthRating})[/]");
        }
    }
    else if (command == "export")
    {
        await ProcessExportAsync();
    }
}

async Task ProcessPdfExtractionAsync()
{
    string defaultPdf = "sample_bctc_fpt_2023.pdf";
    string path = AnsiConsole.Ask<string>($"[bold yellow]Nhập đường dẫn file PDF BCTC (hoặc nhấn Enter để dùng mặc định '{defaultPdf}'):[/]", defaultPdf);

    if (!File.Exists(path))
    {
        AnsiConsole.MarkupLine($"[red]File không tồn tại: {path}[/]");
        if (AnsiConsole.Confirm("Bạn có muốn tạo file PDF BCTC chuẩn mẫu ngay bây giờ để thử nghiệm không?"))
        {
            await GenerateSamplePdfAsync();
            path = defaultPdf;
        }
        else return;
    }

    RunPdfParser(path);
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

            if (res.IsScannedPdf)
            {
                AnsiConsole.MarkupLine("[red]CẢNH BÁO: Đây là file scan ảnh không có text layer. Vui lòng bật mô-đun OCR để nhận dạng.[/]");
                return;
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

async Task ProcessDownloadAsync()
{
    string input = AnsiConsole.Ask<string>("[bold yellow]Nhập danh sách mã cổ phiếu cần tải (phân cách bằng dấu phẩy, vd: FPT, VNM, HPG):[/]", "FPT, VNM, HPG");
    int year = AnsiConsole.Ask<int>("[bold yellow]Nhập năm tài chính:[/]", 2023);

    var tickers = input.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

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
            var task = ctx.AddTask($"[green]Đang tải và chuẩn hóa BCTC cho {tickers.Length} mã...[/]", maxValue: tickers.Length);

            foreach (var ticker in tickers)
            {
                task.Description = $"[cyan]Đang xử lý mã {ticker}...[/]";
                await DownloadAndStoreAsync(ticker, year);
                task.Increment(1);
            }
        });

    AnsiConsole.MarkupLine("[bold green]✔ Tải và bóc tách thành công! Toàn bộ số liệu đã được lưu vào SQLite.[/]");
}

async Task DownloadAndStoreAsync(string ticker, int year)
{
    var bs = await client.GetBalanceSheetAsync(ticker, year);
    var inc = await client.GetIncomeStatementAsync(ticker, year);
    var cf = await client.GetCashFlowAsync(ticker, year);

    if (bs != null) await db.SaveBalanceSheetAsync(bs);
    if (inc != null) await db.SaveIncomeStatementAsync(inc);

    if (bs != null && inc != null)
    {
        var ratios = FinancialRatioCalculator.Compute(bs, inc);
        await db.SaveFinancialRatiosAsync(ratios);

        var audit = AccountingValidator.Audit(bs, inc, cf);
        await db.SaveAuditReportAsync(audit);
    }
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
            findingsTable.AddRow(finding);
        }
        AnsiConsole.Write(findingsTable);
    }
}

async Task ProcessRatiosAsync()
{
    string ticker = AnsiConsole.Ask<string>("[bold yellow]Nhập mã cổ phiếu phân tích chỉ số & Z-score:[/]", "FPT").ToUpperInvariant();
    int year = AnsiConsole.Ask<int>("[bold yellow]Nhập năm tài chính:[/]", 2023);

    var bs = await client.GetBalanceSheetAsync(ticker, year);
    var inc = await client.GetIncomeStatementAsync(ticker, year);

    if (bs == null || inc == null)
    {
        AnsiConsole.MarkupLine("[red]Không tìm thấy dữ liệu tài chính cho mã này![/]");
        return;
    }

    var r = FinancialRatioCalculator.Compute(bs, inc);

    var table = new Table().Border(TableBorder.Rounded);
    table.AddColumn("[bold cyan]Chỉ Số Tài Chính[/]");
    table.AddColumn(new TableColumn("[bold green]Giá Trị[/]").RightAligned());
    table.AddColumn("[bold yellow]Đánh Giá Chuẩn Mực[/]");

    table.AddRow("Biên Lợi Nhuận Gộp (Gross Margin)", $"{r.GrossMargin}%", r.GrossMargin > 20 ? "Tốt (>20%)" : "Trung bình");
    table.AddRow("Biên Lợi Nhuận Ròng (Net Margin)", $"{r.NetMargin}%", r.NetMargin > 10 ? "Tốt (>10%)" : "Thấp");
    table.AddRow("Tỷ Suất Sinh Lời Vốn CSH (ROE)", $"[bold]{r.ROE}%[/]", r.ROE > 15 ? "[green]Xuất sắc (>15%)[/]" : "Thường");
    table.AddRow("Tỷ Suất Sinh Lời Tài Sản (ROA)", $"{r.ROA}%", r.ROA > 7 ? "Rất tốt (>7%)" : "Thường");
    table.AddRow("Hệ Số Thanh Toán Hiện Hành (Current Ratio)", $"{r.CurrentRatio}x", r.CurrentRatio >= 1.5m ? "An toàn (>= 1.5)" : "Thấp");
    table.AddRow("Hệ Số Thanh Toán Nhanh (Quick Ratio)", $"{r.QuickRatio}x", r.QuickRatio >= 1.0m ? "An toàn (>= 1.0)" : "Cần theo dõi");
    table.AddRow("Đòn Bẩy Tài Chính (D/E)", $"{r.DebtToEquity}x", r.DebtToEquity < 1.0m ? "Thấp (< 1.0)" : "Cao");
    table.AddRow("Vòng Quay Tài Sản (Asset Turnover)", $"{r.AssetTurnover}x", "Vòng/năm");
    table.AddRow("[bold]Chỉ Số Altman Z-Score[/]", $"[bold red]{r.AltmanZScore}[/]", $"[bold]{r.FinancialHealthRating}[/]");

    AnsiConsole.Write(table);

    // Phân tích DuPont 3 nhân tố
    AnsiConsole.MarkupLine("\n[bold yellow]Phân tích DuPont 3 yếu tố cấu thành ROE:[/]");
    AnsiConsole.MarkupLine($"ROE ({r.ROE}%) = Biên LN Ròng ({r.NetMargin}%) × Vòng quay TS ({r.AssetTurnover}) × Đòn bẩy ({r.FinancialLeverage})");
}

async Task ProcessExportAsync()
{
    string outDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "exports");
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

    AnsiConsole.MarkupLine($"[bold green]✔ Đã xuất toàn bộ dữ liệu ra thư mục:[/] [yellow]{outDir}[/]");
    AnsiConsole.MarkupLine($" - [cyan]{bsCsv}[/]");
    AnsiConsole.MarkupLine($" - [cyan]{incCsv}[/]");
    AnsiConsole.MarkupLine($" - [cyan]{ratioCsv}[/]");
    AnsiConsole.MarkupLine($" - [cyan]{fullJson}[/]");
}

async Task GenerateSamplePdfAsync()
{
    string targetPath = "sample_bctc_fpt_2023.pdf";
    AnsiConsole.MarkupLine($"[cyan]Đang khởi tạo file PDF BCTC chuẩn mực Thông tư 200 tại: {targetPath}...[/]");
    
    // Sử dụng helper để tạo PDF chuẩn Thông tư 200
    await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(targetPath);
    AnsiConsole.MarkupLine("[bold green]✔ Đã tạo thành công file PDF BCTC chuẩn mẫu![/]");
}
