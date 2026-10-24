using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Desktop;

public partial class MainWindow : Window
{
    private readonly IVnStockApiClient _apiClient;
    private readonly PdfFinancialParser _pdfParser;
    private readonly SqliteDatabase _database;
    private readonly DataSyncManager _syncManager;
    private readonly BatchPdfProcessor _batchPdfProcessor;

    public MainWindow()
    {
        InitializeComponent();

        _apiClient = new VnStockApiClient();
        _pdfParser = new PdfFinancialParser();
        _database = new SqliteDatabase(StorageConfig.Default.DatabasePath);
        _syncManager = new DataSyncManager(_apiClient, _database, StorageConfig.Default);
        _batchPdfProcessor = new BatchPdfProcessor(_pdfParser, _database, StorageConfig.Default);

        Loaded += MainWindow_Loaded;
    }

    // --- CẬP NHẬT TỰ ĐỘNG & THỦ CÔNG ---

    private async void BtnAutoSync_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            TxtStatus.Text = "⚡ Đang kích hoạt TỰ ĐỘNG CẬP NHẬT NỐI TIẾP ĐA LUỒNG (Incremental Sync)...";
            Log("[Tự động nối tiếp] Bắt đầu quét đa luồng: Kỳ nào đã có trong SQLite sẽ BỎ QUA, chỉ tải kỳ mới...");

            var progress = new Progress<SyncProgress>(p =>
            {
                TxtStatus.Text = $"[Tự động {p.Percentage}%] [Luồng #{p.ThreadId}] {p.StatusMessage}";
                Log($"[Đồng bộ {p.Current}/{p.Total}] {p.CurrentTicker} - Mới: {p.NewlyAddedCount} kỳ | Bỏ qua đã có: {p.SkippedExistingCount} kỳ.");
            });

            var (newCount, skippedCount) = await _syncManager.AutoSyncAllMarketIncrementalAsync(progress: progress);

            TxtStatus.Text = $"✔ Hoàn tất! Mới nạp: {newCount} kỳ | Đã bỏ qua: {skippedCount} kỳ đã có sẵn.";
            MessageBox.Show($"Đồng bộ nối tiếp hoàn tất!\n- Báo cáo tài chính mới nạp: {newCount} kỳ\n- Báo cáo đã có sẵn (bỏ qua): {skippedCount} kỳ\nKhông lặp lại dữ liệu cũ, sẵn sàng cho vn stock data!", "Cập Nhật Nối Tiếp Thành Công", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Lỗi cập nhật tự động: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnManualSync_Click(object sender, RoutedEventArgs e)
    {
        string ticker = (CboTicker.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "FPT";
        try
        {
            TxtStatus.Text = $"[Thủ công] Đang tải mã {ticker}...";
            await _syncManager.ManualSyncTickersAsync(new List<string> { ticker }, 2023);
            await LoadMultiYearFinancialDataAsync(ticker, isQuarterly: false);
            MessageBox.Show($"Đã cập nhật thủ công thành công số liệu mã {ticker}!", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Lỗi cập nhật thủ công: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnBatchAutoScan_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string inboxFolder = StorageConfig.Default.DownloadsDirectory;
            if (!Directory.Exists(inboxFolder))
            {
                Directory.CreateDirectory(inboxFolder);
                await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(Path.Combine(inboxFolder, "FPT_BCTC_2023.pdf"), "FPT", 2023);
            }

            TxtStatus.Text = $"Đang quét và bóc tách tự động đa luồng thư mục: {inboxFolder}...";
            Log($"[Bóc tách tự động đa luồng] Đang quét thư mục: {inboxFolder}");

            var progress = new Progress<BatchProgressInfo>(p =>
            {
                string tag = p.IsSkipped ? "[Đã có - Bỏ qua]" : "[Mới - Đang xử lý]";
                TxtStatus.Text = $"{tag} ({p.Current}/{p.Total}): {p.FileName}";
                Log($"[Auto Scanner] [Luồng #{p.ThreadId}] {tag} {p.FileName}");
            });

            var summary = await _batchPdfProcessor.ProcessFolderAsync(inboxFolder, progress: progress);

            if (summary.Results.Count > 0 && summary.Results[0].BalanceSheet is { } bs)
            {
                TxtDetectedTicker.Text = summary.Results[0].DetectedTicker;
                TxtDetectedYear.Text = summary.Results[0].DetectedYear.ToString();
                TxtTotalPages.Text = summary.Results[0].TotalPages.ToString();

                var items = new ObservableCollection<FinancialRowModel>
                {
                    new() { Code = "100", Name = "A. TÀI SẢN NGẮN HẠN", Value = bs.ShortTermAssets },
                    new() { Code = "110", Name = "   1. Tiền và tương đương tiền", Value = bs.CashAndEquivalents },
                    new() { Code = "120", Name = "   2. Đầu tư tài chính ngắn hạn", Value = bs.ShortTermInvestments },
                    new() { Code = "130", Name = "   3. Các khoản phải thu ngắn hạn", Value = bs.ShortTermReceivables },
                    new() { Code = "140", Name = "   4. Hàng tồn kho", Value = bs.Inventories },
                    new() { Code = "200", Name = "B. TÀI SẢN DÀI HẠN", Value = bs.LongTermAssets },
                    new() { Code = "220", Name = "   1. Tài sản cố định", Value = bs.FixedAssets },
                    new() { Code = "270", Name = "TỔNG CỘNG TÀI SẢN (100 + 200)", Value = bs.TotalAssets },
                    new() { Code = "300", Name = "C. NỢ PHẢI TRẢ", Value = bs.Liabilities },
                    new() { Code = "310", Name = "   1. Nợ ngắn hạn", Value = bs.ShortTermLiabilities },
                    new() { Code = "400", Name = "D. VỐN CHỦ SỞ HỮU", Value = bs.Equity },
                    new() { Code = "440", Name = "TỔNG CỘNG NGUỒN VỐN (300 + 400)", Value = bs.TotalResources }
                };
                GridPdfItems.ItemsSource = items;
            }

            TxtStatus.Text = $"✔ Hoàn tất! File mới: {summary.NewlyProcessedCount} | Đã bỏ qua: {summary.SkippedAlreadyProcessedCount} file cũ ({summary.ElapsedMilliseconds}ms, {summary.DegreeOfParallelism} luồng).";
            MessageBox.Show($"Bóc tách tự động đa luồng hoàn tất trong {summary.ElapsedMilliseconds} ms ({summary.DegreeOfParallelism} luồng)!\n- File mới được bóc tách: {summary.NewlyProcessedCount}\n- File đã có trước đó (Tự động bỏ qua): {summary.SkippedAlreadyProcessedCount}\n- Cân đối kế toán chuẩn: {summary.BalancedCount}\nKhông lãng phí tài nguyên xử lý lại file cũ!", "Bóc Tách Nối Tiếp Thành Công", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Lỗi bóc tách tự động thư mục: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await _database.InitializeSchemaAsync();
            Log("Khởi tạo hệ thống thành công. Cơ sở dữ liệu SQLite đã sẵn sàng.");
            // Tải ngầm dữ liệu 5 năm ban đầu cho FPT
            await LoadMultiYearFinancialDataAsync("FPT", isQuarterly: false);
        }
        catch (Exception ex)
        {
            Log($"[Lỗi khởi động] {ex.Message}");
        }
    }

    // --- TAB 1: BÓC TÁCH FILE PDF ---

    private void BtnBrowsePdf_Click(object sender, RoutedEventArgs e)
    {
        var openFileDialog = new OpenFileDialog
        {
            Filter = "File Báo Cáo Tài Chính (*.pdf)|*.pdf|Tất cả tệp (*.*)|*.*",
            Title = "Chọn File PDF Báo Cáo Tài Chính"
        };

        if (openFileDialog.ShowDialog() == true)
        {
            TxtPdfPath.Text = openFileDialog.FileName;
            ParsePdfFile(openFileDialog.FileName);
        }
    }

    private void BtnParsePdf_Click(object sender, RoutedEventArgs e)
    {
        string path = TxtPdfPath.Text.Trim();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            MessageBox.Show("Vui lòng chọn hoặc nhập đường dẫn file PDF hợp lệ!", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ParsePdfFile(path);
    }

    private async void BtnLoadSamplePdf_Click(object sender, RoutedEventArgs e)
    {
        string samplePath = Path.Combine(StorageConfig.Default.DownloadsDirectory, "sample_bctc_fpt_2023.pdf");
        if (!File.Exists(samplePath))
        {
            await SamplePdfGenerator.CreateSampleFinancialStatementPdfAsync(samplePath, "FPT", 2023);
            Log($"Đã tạo file PDF BCTC chuẩn mẫu tại: {samplePath}");
        }

        TxtPdfPath.Text = samplePath;
        ParsePdfFile(samplePath);
    }

    private void ParsePdfFile(string path)
    {
        try
        {
            TxtStatus.Text = $"Đang bóc tách file: {Path.GetFileName(path)}...";
            var result = _pdfParser.Parse(path);

            TxtDetectedTicker.Text = result.DetectedTicker;
            TxtDetectedYear.Text = result.DetectedYear.ToString();
            TxtTotalPages.Text = result.TotalPages.ToString();
            TxtDocType.Text = result.IsScannedPdf ? "Scan Ảnh (Cần OCR)" : "Digital PDF (Văn bản số)";

            // Hiển thị kết quả kiểm định cân đối & Ý kiến kiểm toán viên
            if (result.AuditReport != null)
            {
                string auditorTag = result.AuditorOpinion != null
                    ? $" | Kiểm toán: {result.AuditorOpinion.AuditFirm} ({result.AuditorOpinion.OpinionTitle})"
                    : "";

                if (result.AuditReport.Status == IntegrityStatus.Balanced)
                {
                    BorderAuditVerdict.Background = new SolidColorBrush(Color.FromRgb(6, 78, 59));
                    BorderAuditVerdict.BorderBrush = new SolidColorBrush(Color.FromRgb(5, 150, 105));
                    TxtAuditStatus.Text = $"✔ CÂN ĐỐI HOÀN HẢO{auditorTag}";
                    TxtAuditStatus.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
                    TxtAuditDetail.Text = $"Tổng Tài Sản = Tổng Nguồn Vốn (Chênh lệch = 0 VNĐ). {result.AuditorOpinion?.OpinionExcerpt ?? "Số liệu tuân thủ chuẩn Thông tư 200."}";
                }
                else
                {
                    BorderAuditVerdict.Background = new SolidColorBrush(Color.FromRgb(136, 19, 55));
                    BorderAuditVerdict.BorderBrush = new SolidColorBrush(Color.FromRgb(225, 29, 72));
                    TxtAuditStatus.Text = $"⚠ PHÁT HIỆN SAI LỆCH CÂN ĐỐI{auditorTag}";
                    TxtAuditStatus.Foreground = new SolidColorBrush(Color.FromRgb(251, 113, 133));
                    TxtAuditDetail.Text = $"Chênh lệch giữa Tài sản và Nguồn vốn: {result.AuditReport.BalanceDiscrepancy:N0} VNĐ. {result.AuditorOpinion?.OpinionExcerpt ?? ""}";
                }
            }

            // Hiển thị DataGrid
            if (result.BalanceSheet != null)
            {
                var bs = result.BalanceSheet;
                var items = new ObservableCollection<FinancialRowModel>
                {
                    new() { Code = "100", Name = "A. TÀI SẢN NGẮN HẠN", Value = bs.ShortTermAssets },
                    new() { Code = "110", Name = "   1. Tiền và tương đương tiền", Value = bs.CashAndEquivalents },
                    new() { Code = "120", Name = "   2. Đầu tư tài chính ngắn hạn", Value = bs.ShortTermInvestments },
                    new() { Code = "130", Name = "   3. Các khoản phải thu ngắn hạn", Value = bs.ShortTermReceivables },
                    new() { Code = "140", Name = "   4. Hàng tồn kho", Value = bs.Inventories },
                    new() { Code = "150", Name = "   5. Tài sản ngắn hạn khác", Value = bs.OtherShortTermAssets },
                    new() { Code = "200", Name = "B. TÀI SẢN DÀI HẠN", Value = bs.LongTermAssets },
                    new() { Code = "220", Name = "   1. Tài sản cố định", Value = bs.FixedAssets },
                    new() { Code = "270", Name = "TỔNG CỘNG TÀI SẢN (100 + 200)", Value = bs.TotalAssets },
                    new() { Code = "300", Name = "C. NỢ PHẢI TRẢ", Value = bs.Liabilities },
                    new() { Code = "310", Name = "   1. Nợ ngắn hạn", Value = bs.ShortTermLiabilities },
                    new() { Code = "320", Name = "      - Vay và nợ thuê TC ngắn hạn", Value = bs.ShortTermDebt },
                    new() { Code = "330", Name = "   2. Nợ dài hạn", Value = bs.LongTermLiabilities },
                    new() { Code = "400", Name = "D. VỐN CHỦ SỞ HỮU", Value = bs.Equity },
                    new() { Code = "411", Name = "   1. Vốn góp của chủ sở hữu", Value = bs.ShareCapital },
                    new() { Code = "440", Name = "TỔNG CỘNG NGUỒN VỐN (300 + 400)", Value = bs.TotalResources }
                };

                GridPdfItems.ItemsSource = items;
            }

            TxtStatus.Text = $"Bóc tách hoàn tất: {result.DetectedTicker} ({result.DetectedYear}) - {result.TotalPages} trang.";
            Log($"[Bóc tách PDF] Thành công mã {result.DetectedTicker}, năm {result.DetectedYear}. Trạng thái kiểm định: {result.AuditReport?.Status}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Lỗi khi bóc tách file PDF: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            Log($"[Lỗi bóc tách] {ex.Message}");
        }
    }

    // --- TAB 2: BÁO CÁO TÀI CHÍNH 5 NĂM / 20 QUÝ ---

    private async void BtnLoadMultiYear_Click(object sender, RoutedEventArgs e)
    {
        string ticker = (CboTicker.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "FPT";
        bool isQuarterly = RadQuarterly.IsChecked == true;

        await LoadMultiYearFinancialDataAsync(ticker, isQuarterly);
    }

    private async Task LoadMultiYearFinancialDataAsync(string ticker, bool isQuarterly)
    {
        try
        {
            TxtStatus.Text = $"Đang tải số liệu chuỗi 5 năm cho mã {ticker}...";

            var bsList = await _apiClient.GetBalanceSheets5YearsAsync(ticker, isQuarterly);
            var incList = await _apiClient.GetIncomeStatements5YearsAsync(ticker, isQuarterly);
            var cfList = await _apiClient.GetCashFlows5YearsAsync(ticker, isQuarterly);

            // Bảng CĐKT 5 Năm
            if (bsList.Count >= 5)
            {
                var bsRows = new ObservableCollection<MultiYearRowModel>
                {
                    CreateRow("100", "A. TÀI SẢN NGẮN HẠN", bsList.Select(b => b.ShortTermAssets).ToList()),
                    CreateRow("110", "   1. Tiền và tương đương tiền", bsList.Select(b => b.CashAndEquivalents).ToList()),
                    CreateRow("120", "   2. Đầu tư tài chính ngắn hạn", bsList.Select(b => b.ShortTermInvestments).ToList()),
                    CreateRow("130", "   3. Các khoản phải thu ngắn hạn", bsList.Select(b => b.ShortTermReceivables).ToList()),
                    CreateRow("140", "   4. Hàng tồn kho", bsList.Select(b => b.Inventories).ToList()),
                    CreateRow("200", "B. TÀI SẢN DÀI HẠN", bsList.Select(b => b.LongTermAssets).ToList()),
                    CreateRow("220", "   1. Tài sản cố định", bsList.Select(b => b.FixedAssets).ToList()),
                    CreateRow("270", "TỔNG CỘNG TÀI SẢN (100 + 200)", bsList.Select(b => b.TotalAssets).ToList()),
                    CreateRow("300", "C. NỢ PHẢI TRẢ", bsList.Select(b => b.Liabilities).ToList()),
                    CreateRow("310", "   1. Nợ ngắn hạn", bsList.Select(b => b.ShortTermLiabilities).ToList()),
                    CreateRow("320", "      - Vay nợ ngắn hạn", bsList.Select(b => b.ShortTermDebt).ToList()),
                    CreateRow("400", "D. VỐN CHỦ SỞ HỮU", bsList.Select(b => b.Equity).ToList()),
                    CreateRow("411", "   1. Vốn góp của chủ sở hữu", bsList.Select(b => b.ShareCapital).ToList()),
                    CreateRow("440", "TỔNG CỘNG NGUỒN VỐN (300 + 400)", bsList.Select(b => b.TotalResources).ToList())
                };
                GridBalanceSheet5Years.ItemsSource = bsRows;
            }

            // Bảng KQKD 5 Năm
            if (incList.Count >= 5)
            {
                var incRows = new ObservableCollection<MultiYearRowModel>
                {
                    CreateRow("10", "DOANH THU THUẦN", incList.Select(i => i.NetRevenue).ToList()),
                    CreateRow("11", "Giá vốn hàng bán", incList.Select(i => i.CostOfGoodsSold).ToList()),
                    CreateRow("20", "LỢI NHUẬN GỘP (10 - 11)", incList.Select(i => i.GrossProfit).ToList()),
                    CreateRow("21", "Doanh thu hoạt động tài chính", incList.Select(i => i.FinancialIncome).ToList()),
                    CreateRow("22", "Chi phí tài chính", incList.Select(i => i.FinancialExpenses).ToList()),
                    CreateRow("23", "   Trong đó: Chi phí lãi vay", incList.Select(i => i.InterestExpense).ToList()),
                    CreateRow("25", "Chi phí bán hàng", incList.Select(i => i.SellingExpenses).ToList()),
                    CreateRow("26", "Chi phí quản lý doanh nghiệp", incList.Select(i => i.GeneralAdminExpenses).ToList()),
                    CreateRow("30", "LỢI NHUẬN THUẦN TỪ HĐKD", incList.Select(i => i.OperatingProfit).ToList()),
                    CreateRow("50", "Tổng lợi nhuận kế toán trước thuế", incList.Select(i => i.ProfitBeforeTax).ToList()),
                    CreateRow("60", "LỢI NHUẬN SAU THUẾ TNDN", incList.Select(i => i.ProfitAfterTax).ToList())
                };
                GridIncomeStatement5Years.ItemsSource = incRows;
            }

            // Bảng LCTT 5 Năm
            if (cfList.Count >= 5)
            {
                var cfRows = new ObservableCollection<MultiYearRowModel>
                {
                    CreateRow("20", "1. Lưu chuyển tiền thuần từ HĐKD", cfList.Select(c => c.OperatingCashFlow).ToList()),
                    CreateRow("30", "2. Lưu chuyển tiền thuần từ HĐ Đầu tư", cfList.Select(c => c.InvestingCashFlow).ToList()),
                    CreateRow("40", "3. Lưu chuyển tiền thuần từ HĐ Tài chính", cfList.Select(c => c.FinancingCashFlow).ToList()),
                    CreateRow("50", "LƯU CHUYỂN TIỀN THUẦN TRONG KỲ", cfList.Select(c => c.NetCashFlow).ToList()),
                    CreateRow("60", "Tiền và tương đương tiền đầu kỳ", cfList.Select(c => c.BeginningCash).ToList()),
                    CreateRow("70", "TIỀN VÀ TƯƠNG ĐƯƠNG TIỀN CUỐI KỲ", cfList.Select(c => c.EndingCash).ToList())
                };
                GridCashFlow5Years.ItemsSource = cfRows;
            }

            // Chỉ số tài chính & DuPont 5 năm
            if (bsList.Count >= 5 && incList.Count >= 5)
            {
                var ratiosList = bsList.Zip(incList, (b, i) => FinancialRatioCalculator.Compute(b, i)).ToList();
                UpdateRatiosTab(ratiosList);
            }

            TxtStatus.Text = $"Đã tải đầy đủ báo cáo 5 năm cho mã {ticker}.";
            Log($"[Chuỗi 5 năm] Đã cập nhật 3 bảng BCTC và bộ chỉ số 5 năm cho mã {ticker}.");
        }
        catch (Exception ex)
        {
            Log($"[Lỗi tải 5 năm] {ex.Message}");
        }
    }

    private static MultiYearRowModel CreateRow(string code, string name, List<decimal> vals)
    {
        decimal y1 = vals[0], y2 = vals[1], y3 = vals[2], y4 = vals[3], y5 = vals[4];
        decimal growth = y1 > 0 ? Math.Round(((y5 - y1) / y1) * 100m, 1) : 0m;

        return new MultiYearRowModel
        {
            Code = code,
            Name = name,
            Year2019 = $"{y1:N0}",
            Year2020 = $"{y2:N0}",
            Year2021 = $"{y3:N0}",
            Year2022 = $"{y4:N0}",
            Year2023 = $"{y5:N0}",
            GrowthRate = growth > 0 ? $"+{growth}% (Tăng)" : $"{growth}%"
        };
    }

    private void UpdateRatiosTab(List<FinancialRatios> ratiosList)
    {
        var latest = ratiosList.Last();

        CardRoe.Text = $"{latest.ROE:F2}%";
        CardRoa.Text = $"{latest.ROA:F2}%";
        CardCurrentRatio.Text = $"{latest.CurrentRatio:F2}x";
        CardZScore.Text = $"{latest.AltmanZScore:F2} - {latest.FinancialHealthRating}";

        var ratioRows = new ObservableCollection<MultiYearRatioModel>
        {
            // Sinh lời
            CreateRatioRow("Khả năng sinh lời", "Biên Lợi Nhuận Gộp (%)", ratiosList.Select(r => $"{r.GrossMargin:F2}%").ToList(), "> 20% (Tốt)"),
            CreateRatioRow("Khả năng sinh lời", "Biên Lợi Nhuận Ròng (%)", ratiosList.Select(r => $"{r.NetMargin:F2}%").ToList(), "> 10% (Tốt)"),
            CreateRatioRow("Khả năng sinh lời", "Tỷ Suất Sinh Lời Vốn CSH - ROE (%)", ratiosList.Select(r => $"{r.ROE:F2}%").ToList(), "> 15% (Rất tốt)"),
            CreateRatioRow("Khả năng sinh lời", "Tỷ Suất Sinh Lời Tài Sản - ROA (%)", ratiosList.Select(r => $"{r.ROA:F2}%").ToList(), "> 7% (Tốt)"),

            // Thanh khoản
            CreateRatioRow("Thanh khoản", "Hệ số thanh toán hiện hành (CR)", ratiosList.Select(r => $"{r.CurrentRatio:F2}x").ToList(), ">= 1.5x (An toàn)"),
            CreateRatioRow("Thanh khoản", "Hệ số thanh toán nhanh (QR)", ratiosList.Select(r => $"{r.QuickRatio:F2}x").ToList(), ">= 1.0x (An toàn)"),
            CreateRatioRow("Thanh khoản", "Hệ số tiền mặt (Cash Ratio)", ratiosList.Select(r => $"{r.CashRatio:F2}x").ToList(), ">= 0.5x"),

            // Đòn bẩy
            CreateRatioRow("Đòn bẩy tài chính", "Tỷ số Nợ vay / Vốn CSH (D/E)", ratiosList.Select(r => $"{r.DebtToEquity:F2}x").ToList(), "< 1.0x (An toàn)"),
            CreateRatioRow("Đòn bẩy tài chính", "Đòn bẩy tài chính (Assets/Equity)", ratiosList.Select(r => $"{r.FinancialLeverage:F2}x").ToList(), "< 2.5x"),

            // DuPont 3 nhân tố
            CreateRatioRow("DuPont Analysis", "1. Net Margin (%)", ratiosList.Select(r => $"{r.NetMargin:F2}%").ToList(), "Đòn bẩy lợi nhuận"),
            CreateRatioRow("DuPont Analysis", "2. Asset Turnover (vòng/năm)", ratiosList.Select(r => $"{r.AssetTurnover:F2}x").ToList(), "Hiệu suất sử dụng tài sản"),
            CreateRatioRow("DuPont Analysis", "3. Financial Leverage", ratiosList.Select(r => $"{r.FinancialLeverage:F2}x").ToList(), "Khuếch đại đòn bẩy"),

            // Sức khỏe tài chính
            CreateRatioRow("Đánh giá rủi ro", "Chỉ số Altman Z-Score", ratiosList.Select(r => $"{r.AltmanZScore:F2}").ToList(), "> 2.99 (Vùng Xanh)")
        };

        GridRatios5Years.ItemsSource = ratioRows;
    }

    private static MultiYearRatioModel CreateRatioRow(string cat, string name, List<string> vals, string bench)
    {
        return new MultiYearRatioModel
        {
            Category = cat,
            Name = name,
            Year2019 = vals[0],
            Year2020 = vals[1],
            Year2021 = vals[2],
            Year2022 = vals[3],
            Year2023 = vals[4],
            Benchmark = bench
        };
    }

    // --- TAB 4: XUẤT DỮ LIỆU ---

    private async void BtnExportCsv_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string outDir = StorageConfig.Default.ExportsDirectory;
            Directory.CreateDirectory(outDir);

            var bsList = await _apiClient.GetBalanceSheets5YearsAsync("FPT");
            var incList = await _apiClient.GetIncomeStatements5YearsAsync("FPT");
            var rList = bsList.Zip(incList, (b, i) => FinancialRatioCalculator.Compute(b, i)).ToList();

            string bsCsv = Path.Combine(outDir, "balance_sheets_5years.csv");
            string incCsv = Path.Combine(outDir, "income_statements_5years.csv");
            string rCsv = Path.Combine(outDir, "financial_ratios_5years.csv");

            await DataExporter.ExportBalanceSheetsToCsvAsync(bsList, bsCsv);
            await DataExporter.ExportIncomeStatementsToCsvAsync(incList, incCsv);
            await DataExporter.ExportRatiosToCsvAsync(rList, rCsv);

            Log($"[Xuất CSV] Hoàn tất 3 tệp dữ liệu 5 năm tại:\n{bsCsv}\n{incCsv}\n{rCsv}");
            MessageBox.Show($"Đã xuất trọn bộ dữ liệu 5 năm thành công ra thư mục:\n{outDir}", "Thành công", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Lỗi xuất file CSV: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnExportJson_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string outDir = StorageConfig.Default.ExportsDirectory;
            Directory.CreateDirectory(outDir);

            var bsList = await _apiClient.GetBalanceSheets5YearsAsync("FPT");
            var incList = await _apiClient.GetIncomeStatements5YearsAsync("FPT");
            var rList = bsList.Zip(incList, (b, i) => FinancialRatioCalculator.Compute(b, i)).ToList();

            string jsonPath = Path.Combine(outDir, "financial_dataset_5years.json");
            await DataExporter.ExportToJsonAsync(new { Ticker = "FPT", BalanceSheets = bsList, IncomeStatements = incList, Ratios = rList }, jsonPath);

            Log($"[Xuất JSON] Đã tạo dataset JSON cho mô hình AI tại:\n{jsonPath}");
            MessageBox.Show($"Đã xuất tệp JSON cấu trúc TT 200 thành công tại:\n{jsonPath}", "Thành công", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Lỗi xuất file JSON: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnOpenExportDir_Click(object sender, RoutedEventArgs e)
    {
        string outDir = StorageConfig.Default.ExportsDirectory;
        Directory.CreateDirectory(outDir);
        Process.Start(new ProcessStartInfo("explorer.exe", outDir) { UseShellExecute = true });
    }

    private void Log(string message)
    {
        string timestamp = DateTime.Now.ToString("HH:mm:ss");
        TxtLogs.AppendText($"[{timestamp}] {message}\n");
        TxtLogs.ScrollToEnd();
    }
}

public class FinancialRowModel
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal Value { get; set; }
    public string FormattedValue => $"{Value:N0}";
}

public class MultiYearRowModel
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Year2019 { get; set; } = string.Empty;
    public string Year2020 { get; set; } = string.Empty;
    public string Year2021 { get; set; } = string.Empty;
    public string Year2022 { get; set; } = string.Empty;
    public string Year2023 { get; set; } = string.Empty;
    public string GrowthRate { get; set; } = string.Empty;
}

public class MultiYearRatioModel
{
    public string Category { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Year2019 { get; set; } = string.Empty;
    public string Year2020 { get; set; } = string.Empty;
    public string Year2021 { get; set; } = string.Empty;
    public string Year2022 { get; set; } = string.Empty;
    public string Year2023 { get; set; } = string.Empty;
    public string Benchmark { get; set; } = string.Empty;
}
