using VnFinanceExtractor.Core.Runtime;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Input;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Desktop;

public partial class MainWindow : Window
{
    private readonly StorageConfig _storage;
    private readonly SqliteDatabase _database;
    private readonly PdfFinancialParser _pdfParser;
    private readonly PdfDigitalizer _digitalizer;
    private readonly ReportBatchDownloader _downloader;
    private readonly HttpClient _reportHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly AutomaticReportService _automatic;
    private readonly CancellationTokenSource _lifetime = new();
    private DispatcherTimer? _autoTimer;
    private CancellationTokenSource? _downloadCts;
    private List<string> _tickers = [];
    private ReportBatch? _currentBatch;
    private List<MarketSummaryItem> _currentSummaryRows = [];
    private int _loadVersion;
    private List<PeriodRowModel> _periodRows = [];
    private List<LateRowModel> _lateRows = [];
    private int _recordPage;
    private bool _lateScanCompleted;
    private sealed record ModuleTab(string Key, string Title);
    private string _activeModule = "";
    private string _ratioGroup = "all";
    private bool _settingModuleTabs;
    private GrowthCriteria _growthCriteria = new();
    private List<GrowthAnalysis> _growthResults = [];
    private List<GrowthAnalysis> _visibleGrowthResults = [];
    private List<MarketSummaryItem> _growthReports = [];
    private bool _growthLoaded;
    private bool _growthBusy;
    private bool _growthRefreshPending;
    private bool _settingResearchYear;
    private int _researchYear = FilingCalendar.VietnamNow.Year - 1;
    private readonly Dictionary<string, string> _moduleSelections = new();
    private DateTime _lastSyncAt;
    private bool _isBusy;

    // ================= NHẬT KÝ HOẠT ĐỘNG (LOG) =================
    /// <summary>Đường dẫn file log theo ngày — không bao giờ tự xóa, chỉ xóa UI khi người dùng thao tác.</summary>
    private string LogFilePath => Path.Combine(_storage.BaseDirectory, "logs", $"app_{DateTime.Now:yyyy-MM-dd}.log");


    public MainWindow()
    {
        InitializeComponent();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.K || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            CboTicker.Focus();
            if (CboTicker.Template.FindName("PART_EditableTextBox", CboTicker) is TextBox input)
            { input.Focus(); input.SelectAll(); }
            e.Handled = true;
        };

        _storage = StorageConfig.Default;
        _assistantRobot = new AssistantRobot(RobotOverlayCanvas, Path.Combine(_storage.BaseDirectory, "assistant"));
        _assistantRobot.Activated += async (_, _) => await OpenFinancialChatAsync(false);
        RobotOverlayCanvas.Children.Add(_assistantRobot);
        _database = new SqliteDatabase(_storage.DatabasePath);
        _pdfParser = new PdfFinancialParser();
        _digitalizer = new PdfDigitalizer(_pdfParser, _database, _storage, new WindowsPdfOcrEngine(Path.Combine(_storage.ExtractedDirectory, ".ocr-cache")));
        _digitalizer.CollectSourcesAsync = (ticker, ct) => new SupplementalSourceClient(_reportHttp, _storage).CollectAsync(ticker, ct);
        _digitalizer.OcrProgress = new Progress<string>(message => { if (Dispatcher.CheckAccess()) { SetStatus(message); _ = RefreshDigitizationProgressAsync(); } else Dispatcher.BeginInvoke(() => { SetStatus(message); _ = RefreshDigitizationProgressAsync(); }); });
        _reportHttp.Timeout = TimeSpan.FromSeconds(30);
        _reportHttp.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        _reportHttp.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
        _automatic = new AutomaticReportService(_storage, _database, _digitalizer);
        _automatic.StructuredStatements = new StructuredStatementService(new PreferredStructuredStatementSource(new CafeFFinancialClient(_reportHttp), new VndirectStatementSource(_reportHttp, _storage), _storage), _database, _storage, _digitalizer);
        _automatic.LiveProgress = new Progress<AutomaticReportProgress>(ApplyLiveDownloadProgress);
        _automatic.PeriodProgress = new Progress<ReportAcquisitionItem>(ApplyPeriodProgress);
        _downloader = new ReportBatchDownloader(new VnStockApiClient(_database), _database, _storage, _digitalizer);

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await _database.InitializeSchemaAsync();
            Log($"Cơ sở dữ liệu SQLite: {_storage.DatabasePath}");
            LoadLogFileToUi();
            var parallelism = ProcessingParallelism.Current;
            Log($"[Tự cấu hình CPU] {parallelism.LogicalProcessors} luồng logic: cập nhật/đối chiếu bảng {parallelism.SourceWorkers} mã đồng thời; giới hạn theo CPU máy.");

            SyncScopeComboSelection();
            RefreshScopeComboLabels();
            LoadWatchlist();
            RefreshSeasonPanel();
            await RefreshJobsAsync();
            InitializeResearchYears();
            ConfigureModuleTabs();
            await LoadAcquisitionReportAsync();
            _ = Task.Run(RefreshStorageSizeInfo);
            _ = LoadDigitalizedTickersSummaryAsync();
            _ = Task.Run(RefreshLateFilingsAsync);
            CheckAndAutoResumeDownload();

            if (_tickers.Count > 0)
            {
                var first = _tickers.FirstOrDefault(t => t == "FPT") ?? _tickers[0];
                SelectTickerInCombo(first);
                await LoadTickerAsync(first);
            }
            else
            {
                ShowEmptyWatchlistGuidance();
            }

            if (App.IsSmokeTest)
            {
                UpdateLayout();
                File.WriteAllText(Path.Combine(_storage.BaseDirectory, "startup-smoke-ok.json"), "{\"initialized\":true}");
                Application.Current.Shutdown(0);
                return;
            }
            _ = RefreshAnalyticsExportsOnUpgradeAsync();
            StartAutoSyncTimer();
        }
        catch (Exception ex)
        {
            Log($"[Lỗi khởi động] {ex.Message}");
            ((App)Application.Current).ReportFailure(ex);
            Application.Current.Shutdown(1);
        }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _downloadCts?.Cancel();
        _assistantCts?.Cancel();
        _autoTimer?.Stop();
        _lifetime.Cancel();
    }

    // ================= DANH MỤC MÃ =================

    private void SyncScopeComboSelection()
    {
        if (CboUniverseScope == null) return;
        string active = (_storage.ActiveScope ?? "watchlist").Trim().ToLowerInvariant();
        foreach (ComboBoxItem item in CboUniverseScope.Items)
        {
            if (string.Equals(item.Tag as string, active, StringComparison.OrdinalIgnoreCase))
            {
                CboUniverseScope.SelectedItem = item;
                break;
            }
        }
    }

    private void RefreshScopeComboLabels()
    {
        if (CboUniverseScope == null) return;
        try
        {
            var counts = SymbolUniverse.GetScopeCounts(_storage);
            foreach (ComboBoxItem item in CboUniverseScope.Items)
            {
                string tag = item.Tag as string ?? "";
                switch (tag.ToLowerInvariant())
                {
                    case "watchlist":
                        item.Content = $"⭐ Danh mục theo dõi ({counts.watchlist:N0} mã)";
                        break;
                    case "all":
                        item.Content = $"🌐 Toàn bộ 3 sàn ({counts.all:N0} mã)";
                        break;
                    case "hose":
                        item.Content = $"🏛️ Sàn HOSE ({counts.hose:N0} mã)";
                        break;
                    case "hnx":
                        item.Content = $"🏛️ Sàn HNX ({counts.hnx:N0} mã)";
                        break;
                    case "upcom":
                        item.Content = $"🏛️ Sàn UPCoM ({counts.upcom:N0} mã)";
                        break;
                }
            }
        }
        catch { }
    }

    private async void CboUniverseScope_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CboUniverseScope.SelectedItem is not ComboBoxItem item || item.Tag is not string scopeTag) return;
        if (string.Equals(_storage.ActiveScope, scopeTag, StringComparison.OrdinalIgnoreCase)) return;

        _storage.ActiveScope = scopeTag;
        SaveStorageSettingsSilently();
        LoadWatchlist();
        await LoadDigitalizedTickersSummaryAsync();
        await RefreshWatchlistStatsAsync();
        SetStatus($"Đã chuyển phạm vi theo dõi: {item.Content}");
    }

    private void SelectScopeInCombo(string scopeTag)
    {
        if (CboUniverseScope == null) return;
        foreach (ComboBoxItem item in CboUniverseScope.Items)
        {
            if (string.Equals(item.Tag as string, scopeTag, StringComparison.OrdinalIgnoreCase))
            {
                CboUniverseScope.SelectedItem = item;
                break;
            }
        }
    }

    private void SaveStorageSettingsSilently()
    {
        try
        {
            string settingsPath = Path.Combine(_storage.BaseDirectory, "storage_settings.json");
            _storage.SaveToFile(settingsPath);
        }
        catch { }
    }

    private async void MenuDownloadAllMarket_Click(object sender, RoutedEventArgs e)
    {
        ToggleDownloadOptions.IsChecked = false;
        var allUniverse = SymbolUniverse.Load(_storage, "all");
        if (allUniverse.Tickers.Count == 0)
        {
            MessageBox.Show("Không tìm thấy danh sách toàn bộ mã sàn (symbols_stocks.txt).", "Thiếu file mã", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var result = MessageBox.Show(
            $"Bạn có chắc chắn muốn cập nhật BCTC (8 quý & 5 năm) cho TOÀN BỘ {allUniverse.Tickers.Count:N0} mã trên cả 3 sàn (HOSE, HNX, UPCoM)?\n\nQuá trình này có thể mất từ 15-30 phút tùy tốc độ mạng. Bạn có thể bấm nút Dừng bất kỳ lúc nào.",
            "Xác nhận cập nhật toàn bộ thị trường",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        SelectScopeInCombo("all");
        await RunDownloadAsync(DownloadPreset.Recent8QAnd5Y, "MANUAL", $"Đang cập nhật BCTC 8 quý và 5 năm cho toàn bộ {allUniverse.Tickers.Count:N0} mã trên 3 sàn...", allUniverse.Tickers);
    }

    private void LoadWatchlist()
    {
        var universe = SymbolUniverse.Load(_storage, _storage.ActiveScope);
        _tickers = universe.Tickers.ToList();

        CboTicker.Items.Clear();
        CboExportTicker.Items.Clear();
        foreach (var ticker in _tickers)
        {
            CboTicker.Items.Add(ticker);
            CboExportTicker.Items.Add(ticker);
        }

        TxtWatchlistCount.Text = $"{_tickers.Count:N0} mã";
        TxtWatchlistFile.Text = Path.GetFileName(universe.WatchlistFilePath);
        TxtWatchlistFile.ToolTip = universe.WatchlistFilePath;
        TxtStoragePath.Text = _storage.BaseDirectory;
        TxtPageSubtitle.Text = $"Dữ liệu BCTC · {_tickers.Count:N0} doanh nghiệp ({universe.ScopeName})";
        if (TxtScopeLabel != null) TxtScopeLabel.Text = universe.ScopeName;
        string currentSelected = SelectedTicker;
        if (!string.IsNullOrEmpty(currentSelected) && _tickers.Contains(currentSelected, StringComparer.OrdinalIgnoreCase))
        {
            SelectTickerInCombo(currentSelected);
        }
        else if (_tickers.Count > 0)
        {
            var first = _tickers.FirstOrDefault(t => t == "FPT") ?? _tickers[0];
            SelectTickerInCombo(first);
        }

        SetStatus(_tickers.Count == 0
            ? "symbols_whatlists.txt đang trống: chưa có mã nào để tải."
            : $"Đã nạp phạm vi '{universe.ScopeName}': {_tickers.Count:N0} mã từ {Path.GetFileName(universe.WatchlistFilePath)}.");
    }

    private void BtnOpenWatchlist_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var universe = SymbolUniverse.Load(_storage, _storage.ActiveScope);
            string path = universe.WatchlistFilePath;
            if (File.Exists(path))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
            }
            else
            {
                MessageBox.Show($"Tệp danh mục không tồn tại: {path}", "Không tìm thấy file", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            Log($"[Lỗi mở file danh mục] {ex.Message}");
        }
    }

    private void BtnChooseWatchlist_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Chọn file danh mục mã cổ phiếu",
            Filter = "File danh mục (*.txt;*.csv;*.tls)|*.txt;*.csv;*.tls|Tất cả tệp (*.*)|*.*",
            InitialDirectory = AppContext.BaseDirectory
        };
        if (dlg.ShowDialog() == true)
        {
            _storage.CustomWatchlistPath = dlg.FileName;
            SyncScopeComboSelection();
            RefreshScopeComboLabels();
            LoadWatchlist();
            SetStatus($"Đã nạp danh mục {_tickers.Count:N0} mã từ {Path.GetFileName(dlg.FileName)}.");
        }
    }

    private async void BtnReloadWatchlist_Click(object sender, RoutedEventArgs e)
    {
        LoadWatchlist();
        await RefreshWatchlistStatsAsync();
        SetStatus($"Đã nạp lại danh mục: {_tickers.Count:N0} mã.");
    }

    private void ShowEmptyWatchlistGuidance()
    {
        TxtSeasonState.Text = "THIẾU DANH MỤC MÃ";
        TxtSeasonState.Foreground = new SolidColorBrush(Color.FromRgb(218, 180, 106));
        TxtSeasonDetail.Text = $"{_storage.WatchlistPath} đang trống. Phần mềm chỉ tải báo cáo của các mã trong tệp này.";
        TxtDbInfo.Text = "0 kỳ báo cáo";
        Log("[Danh mục] symbols_whatlists.txt đang trống. Mỗi dòng là một mã cổ phiếu, ví dụ: FPT");
    }

    private void SelectTickerInCombo(string ticker)
    {
        if (string.IsNullOrWhiteSpace(ticker)) return;
        if (!CboTicker.Items.Contains(ticker)) CboTicker.Items.Add(ticker);
        CboTicker.SelectedItem = ticker;
    }

    private string SelectedTicker =>
        CboTicker.SelectedItem as string
        ?? (_tickers.Count > 0 ? _tickers[0] : string.Empty);

    // ================= ĐIỀU HƯỚNG =================

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PanelDashboard == null) return;

        var panels = new (RadioButton Nav, FrameworkElement Panel, string Title)[]
        {
            (NavDashboard, PanelDashboard, "Tổng quan báo cáo tài chính"),
            (NavStatements, PanelStatements, "Báo cáo tài chính"),
            (NavRatios, PanelRatios, "Chỉ số tài chính & DuPont"),
            (NavPdf, PanelPdf, "Số hóa PDF BCTC"),
            (NavLogs, PanelLogs, "Dữ liệu & Nhật ký")
        };

        foreach (var (nav, panel, title) in panels)
        {
            bool active = nav.IsChecked == true;
            panel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            if (active) TxtPageTitle.Text = title;
        }
        ConfigureModuleTabs();
    }

    private void ConfigureModuleTabs()
    {
        if (ModuleTabs == null || PanelLogs == null) return;
        string module = NavStatements.IsChecked == true ? "statements" : NavRatios.IsChecked == true ? "ratios"
            : NavPdf.IsChecked == true ? "pdf" : NavLogs.IsChecked == true ? "data" : "overview";
        if (_activeModule == module && ModuleTabs.Items.Count > 0) return;
        _activeModule = module;
        ModuleTab[] choices = module switch
        {
            "statements" => [new("balance", "Cân đối kế toán"), new("income", "Kết quả kinh doanh"), new("cashflow", "Lưu chuyển tiền tệ"), new("ratios", "Chỉ số tài chính")],
            "ratios" => [new("growth", "Lọc tăng trưởng"), new("analysis", "Phân tích tự động"), new("all", "Tất cả chỉ số"), new("profitability", "Sinh lời"), new("liquidity", "Thanh khoản"), new("leverage", "Cơ cấu vốn"), new("cash", "Dòng tiền"), new("dupont", "DuPont & tăng trưởng")],
            "pdf" => [new("single", "Số hóa một PDF"), new("folder", "Quét thư mục tải về")],
            "data" => [new("symbol", "Xuất theo mã"), new("master", "Tổng hợp danh mục"), new("storage", "Dung lượng & Dọn dẹp"), new("activity", "Nhật ký cập nhật")],
            _ => [new("overview", "Tổng quan"), new("saved", "Báo cáo đã lưu"), new("late", "Báo cáo chậm"), new("acquisition", "Tiến độ từng kỳ")]
        };
        _settingModuleTabs = true;
        ModuleTabs.ItemsSource = choices;
        _moduleSelections.TryGetValue(module, out var selected);
        ModuleTabs.SelectedItem = choices.FirstOrDefault(c => c.Key == selected) ?? choices[0];
        _settingModuleTabs = false;
        ApplyModuleTab((ModuleTab)ModuleTabs.SelectedItem);
    }

    private void ModuleTabs_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_settingModuleTabs || !ReferenceEquals(e.Source, ModuleTabs) || ModuleTabs.SelectedItem is not ModuleTab tab) return;
        ApplyModuleTab(tab);
    }

    private void ApplyModuleTab(ModuleTab tab)
    {
        _moduleSelections[_activeModule] = tab.Key;
        UtilitiesToggle.IsChecked = false;
        switch (_activeModule)
        {
            case "overview":
                bool overview = tab.Key == "overview";
                DashboardMetrics.Visibility = DashboardProgress.Visibility = overview ? Visibility.Visible : Visibility.Collapsed;
                if (overview) DashboardRecords.ClearValue(Control.TemplateProperty);
                else DashboardRecords.Template = (ControlTemplate)FindResource("ContentOnlyTabs");
                if (tab.Key != "overview") DashboardRecords.SelectedIndex = tab.Key == "late" ? 2 : tab.Key == "saved" ? 1 : tab.Key == "acquisition" ? 3 : 0;
                TxtPageTitle.Text = tab.Key == "late" ? "Theo dõi báo cáo nộp chậm" : tab.Key == "saved" ? "Danh sách báo cáo đã lưu" : "Tổng quan báo cáo tài chính";
                UpdateRecordViews();
                break;
            case "statements":
                TabStatements.SelectedIndex = tab.Key == "income" ? 1 : tab.Key == "cashflow" ? 2 : tab.Key == "ratios" ? 3 : 0;
                TxtPageTitle.Text = tab.Title;
                UpdateStatementHint();
                break;
            case "ratios":
                bool growth = tab.Key == "growth", analysis = tab.Key == "analysis", assistant = tab.Key == "assistant";
                AssistantPanel.Visibility = assistant ? Visibility.Visible : Visibility.Collapsed;
                GrowthScreenPanel.Visibility = growth ? Visibility.Visible : Visibility.Collapsed;
                AutomaticAnalysisPanel.Visibility = analysis ? Visibility.Visible : Visibility.Collapsed;
                RatioTablePanel.Visibility = growth || analysis || assistant ? Visibility.Collapsed : Visibility.Visible;
                if (assistant) TxtPageTitle.Text = "Trợ lý nghiên cứu tài chính";
                else if (growth)
                {
                    TxtPageTitle.Text = "Lọc doanh nghiệp tăng trưởng";
                    if (!_growthLoaded) _ = RefreshGrowthScreenAsync(reload: true);
                }
                else if (analysis)
                {
                    TxtPageTitle.Text = "Phân tích báo cáo tài chính tự động";
                    UpdateAutomaticAnalysis();
                }
                else
                {
                    _ratioGroup = tab.Key;
                    TxtPageTitle.Text = tab.Key == "all" ? "Phân tích chỉ số tài chính" : "Phân tích " + tab.Title.ToLowerInvariant();
                    if (_currentBatch != null) PopulateRatios(_currentBatch, RadRatioQuarter.IsChecked == true);
                }
                break;
            case "pdf":
                bool single = tab.Key == "single";
                PdfSingleControls.Visibility = PdfRecognitionPanel.Visibility = BorderAuditVerdict.Visibility
                    = PdfExtractionResults.Visibility = single ? Visibility.Visible : Visibility.Collapsed;
                PdfFolderControls.Visibility = PdfFolderSummary.Visibility = single ? Visibility.Collapsed : Visibility.Visible;
                TxtPageTitle.Text = single ? "Số hóa báo cáo PDF" : "Quét thư mục PDF đã tải";
                break;
            case "data":
                ExportSymbolPanel.Visibility = tab.Key == "symbol" ? Visibility.Visible : Visibility.Collapsed;
                ExportMasterPanel.Visibility = tab.Key == "master" ? Visibility.Visible : Visibility.Collapsed;
                ActivityPanel.Visibility = tab.Key == "activity" ? Visibility.Visible : Visibility.Collapsed;
                StorageCleanPanel.Visibility = tab.Key == "storage" ? Visibility.Visible : Visibility.Collapsed;
                if (tab.Key == "storage") RefreshStorageSizeInfo();
                TxtPageTitle.Text = tab.Key == "symbol" ? "Xuất báo cáo theo mã" : tab.Key == "master" ? "Tổng hợp toàn danh mục" : tab.Key == "storage" ? "Quản lý dung lượng & Dọn dẹp ổ đĩa" : "Nhật ký cập nhật dữ liệu";
                break;
        }
    }

    private void UpdateStatementHint()
    {
        if (CboPeriod.SelectedItem is not string label) { TxtPeriodHint.Text = "Chọn một kỳ báo cáo đã lưu"; return; }
        var item = _currentSummaryRows.FirstOrDefault(m => m.PeriodLabel == label);
        if (item == null) { TxtPeriodHint.Text = "Chưa có bằng chứng đơn vị/phạm vi cho kỳ này"; return; }
        var evidence = TabStatements.SelectedIndex == 1 ? item.IncomeEvidence : TabStatements.SelectedIndex == 2 ? item.CashFlowEvidence : item.BalanceEvidence;
        string source = TabStatements.SelectedIndex == 1 ? item.IncomeStatementSource : TabStatements.SelectedIndex == 2 ? item.CashFlowSource : item.BalanceSheetSource;
        TxtPeriodHint.Text = $"{FinancialReportingClassifier.Label(evidence.ReportingFamily)} · ĐVT: {evidence.Unit} · {evidence.Scope}" + (evidence.UnverifiedFields.Count > 0 ? $" · {evidence.UnverifiedFields.Count} ô OCR cần đối chiếu" : "");
        TxtPeriodHint.ToolTip = (source.Length == 0 ? "Chưa có tài liệu cùng kỳ/phạm vi" : source) + "\n" + evidence.ColumnMappingStatus + "\n" + string.Join(" | ", evidence.SourceColumnHeaders);
    }

    private void InitializeResearchYears()
    {
        _settingResearchYear = true;
        foreach (int year in Enumerable.Range(Math.Max(2000, _researchYear - 4), 5).Reverse())
        { GrowthYear.Items.Add(year); AnalysisYear.Items.Add(year); }
        GrowthYear.SelectedItem = AnalysisYear.SelectedItem = _researchYear;
        _settingResearchYear = false;
    }

    private void ResearchYear_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_settingResearchYear || sender is not ComboBox { SelectedItem: int year }) return;
        _researchYear = year;
        _settingResearchYear = true;
        GrowthYear.SelectedItem = AnalysisYear.SelectedItem = year;
        _settingResearchYear = false;
        UpdateAutomaticAnalysis();
        if (_growthLoaded) ApplyGrowthResults();
    }

    private GrowthCriteria ReadGrowthCriteria()
    {
        static decimal Read(string text, string name)
        {
            text = text.Trim().TrimEnd('%').Replace(',', '.');
            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out decimal value)
                || value < 0 || value > 1000) throw new ArgumentException($"{name}: nhập tỷ lệ từ 0 đến 1000%, ví dụ 10 hoặc 10,5.");
            return value / 100m;
        }
        return new(GrowthCustomThresholds.IsChecked == true ? Read(GrowthRevenueMin.Text, "Tăng trưởng doanh thu") : 0m, GrowthCustomThresholds.IsChecked == true ? Read(GrowthProfitMin.Text, "Tăng trưởng LNST") : 0m,
            GrowthRequireCfo.IsChecked == true, GrowthUseRoe.IsChecked == true ? Read(GrowthRoeMin.Text, "ROE") : null);
    }

    private async void ApplyGrowth_Click(object sender, RoutedEventArgs e) => await RefreshGrowthScreenAsync(reload: true, applyCriteria: true);

    private async Task RefreshGrowthScreenAsync(bool reload, bool applyCriteria = false)
    {
        if (_growthBusy) return;
        try
        {
            if (applyCriteria) _growthCriteria = ReadGrowthCriteria();
            _growthBusy = true; BtnApplyGrowth.IsEnabled = false;
            TxtGrowthSummary.Text = "Đang đọc BCTC đã lưu và kiểm tra dữ liệu so sánh…";
            if (reload || !_growthLoaded)
                _growthReports = await Task.Run(() => _database.GetMarketSummaryItemsAsync(), _lifetime.Token);
            _growthLoaded = true;
            ApplyGrowthResults();
            UpdateAutomaticAnalysis();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            TxtGrowthSummary.Text = ex.Message;
            Log($"[Lọc tăng trưởng] {ex.Message}");
        }
        finally
        {
            _growthBusy = false; BtnApplyGrowth.IsEnabled = true;
            if (_growthRefreshPending && !_lifetime.IsCancellationRequested)
            { _growthRefreshPending = false; _ = RefreshGrowthScreenAsync(reload: true); }
        }
    }

    private async Task RefreshResearchIfVisibleAsync()
    {
        _growthLoaded = false;
        if (_growthBusy) { _growthRefreshPending = true; return; }
        if (_activeModule == "ratios" && ModuleTabs.SelectedItem is ModuleTab { Key: "growth" })
            await RefreshGrowthScreenAsync(reload: true);
    }

    private void ApplyGrowthResults()
    {
        _growthResults = FinancialGrowthAnalyzer.Screen(_growthReports, _tickers, _researchYear, _growthCriteria, FilingCalendar.VietnamNow);
        TxtGrowthSummary.Text = $"Năm {_researchYear}: {_growthResults.Count(r => r.Passed)} mã đạt / {_growthResults.Count} mã; "
            + $"{_growthResults.Count(r => r.Status == "Thiếu dữ liệu")} mã thiếu dữ liệu; {_growthResults.Count(r => r.Status == "Cần mẫu chuyên ngành")} mã chuyên ngành. "
            + $"Cơ sở: DT và LNST cùng tăng > 0. Ngưỡng lọc riêng: DT ≥ {_growthCriteria.MinRevenueGrowth:P0}, LNST ≥ {_growthCriteria.MinProfitGrowth:P0}.";
        FilterGrowthResults();
    }

    private void GrowthStatus_Changed(object sender, SelectionChangedEventArgs e) => FilterGrowthResults();

    private void FilterGrowthResults()
    {
        if (GridGrowthResults == null || GrowthStatusFilter == null) return;
        string selected = (GrowthStatusFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Đạt tiêu chí";
        _visibleGrowthResults = _growthResults.Where(r => selected == "Tất cả trạng thái" || r.Status == selected)
            .OrderBy(r => r.Ticker, StringComparer.OrdinalIgnoreCase).ToList();
        int index = 0; foreach (var row in _visibleGrowthResults) row.Index = ++index;
        GridGrowthResults.ItemsSource = _visibleGrowthResults;
    }

    private void UpdateAutomaticAnalysis(string? selectedTicker = null)
    {
        if (GridAnalysisFindings == null || TxtAnalysisHeading == null) return;
        string ticker = selectedTicker ?? SelectedTicker;
        if (ticker.Length == 0)
        {
            TxtAnalysisHeading.Text = "Chưa chọn doanh nghiệp";
            TxtAnalysisStatus.Text = "Chọn một mã trong ô tìm kiếm hoặc trong bộ lọc tăng trưởng.";
            GridAnalysisFindings.ItemsSource = null;
            return;
        }
        var current = _currentSummaryRows.FirstOrDefault(m => m.Year == _researchYear && m.Quarter == 0);
        var prior = _currentSummaryRows.FirstOrDefault(m => m.Year == _researchYear - 1 && m.Quarter == 0);
        var report = FinancialGrowthAnalyzer.Analyze(ticker, _researchYear, current, prior, _growthCriteria, FilingCalendar.VietnamNow);
        TxtAnalysisHeading.Text = $"{ticker} — Phân tích BCTC năm {_researchYear}";
        TxtAnalysisStatus.Text = $"Theo tiêu chí đang áp dụng: {report.Status}";
        TxtAnalysisCriteria.Text = $"Cơ sở: DT và LNST cùng tăng > 0. Lọc riêng: Doanh thu ≥ {_growthCriteria.MinRevenueGrowth:P0}; LNST ≥ {_growthCriteria.MinProfitGrowth:P0}"
            + (_growthCriteria.RequirePositiveCfo ? "; CFO dương" : "")
            + (_growthCriteria.MinRoe.HasValue ? $"; ROE ≥ {_growthCriteria.MinRoe:P0}" : "");
        GridAnalysisFindings.ItemsSource = report.Observations;
    }

    private async void GrowthView_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: GrowthAnalysis row }) return;
        CboTicker.SelectionChanged -= CboTicker_SelectionChanged;
        CboTicker.SelectedItem = row.Ticker;
        CboTicker.SelectionChanged += CboTicker_SelectionChanged;
        await LoadTickerAsync(row.Ticker);
        ModuleTabs.SelectedItem = ModuleTabs.Items.OfType<ModuleTab>().FirstOrDefault(t => t.Key == "analysis");
    }

    private async void AnalysisRefresh_Click(object sender, RoutedEventArgs e) => await LoadTickerAsync(SelectedTicker);

    private async void ExportGrowth_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Excel workbook (*.xlsx)|*.xlsx", FileName = $"Loc_TangTruong_{_researchYear}.xlsx" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var snapshot = _visibleGrowthResults.ToArray();
            var criteria = _growthCriteria; int year = _researchYear;
            await Task.Run(() => DataExporter.ExportGrowthAnalysisWorkbookAsync(snapshot, dialog.FileName, criteria, year), _lifetime.Token);
            SetStatus($"Đã xuất {snapshot.Length} kết quả bộ lọc: {dialog.FileName}");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { SetStatus("Không xuất được bộ lọc: " + ex.Message); Log(TxtStatus.Text); }
    }

    private bool IncludeRatio(string key) => _ratioGroup switch
    {
        "profitability" => new[] { "GrossMargin", "OperatingMargin", "PreTaxMargin", "NetMargin", "ROAEnd", "ROEEnd", "ROAAverage", "ROEAverage" }.Contains(key),
        "liquidity" => new[] { "CurrentRatio", "QuickRatio", "CashRatio", "InterestCoverage" }.Contains(key),
        "leverage" => new[] { "LiabilitiesToAssets", "LiabilitiesToEquity", "BorrowingsToAssets", "BorrowingsToEquity", "EquityToAssets", "FinancialLeverage", "LeverageAverage" }.Contains(key),
        "cash" => new[] { "CfoToRevenue", "CfoToProfit", "CfoToLiabilities", "FCF" }.Contains(key),
        "dupont" => new[] { "NetMargin", "AssetTurnoverAverage", "LeverageAverage", "DuPontROE", "RevenueYoY", "ProfitYoY" }.Contains(key),
        _ => true
    };

    // ================= MÙA BÁO CÁO TÀI CHÍNH =================

    private void RefreshSeasonPanel()
    {
        var now = FilingCalendar.VietnamNow;
        var season = FilingCalendar.GetSeason(now);
        var latest = FilingCalendar.CurrentPeriod(now);
        var window = FilingCalendar.GetWindow(latest);

        switch (season)
        {
            case FilingCalendar.ReportingSeason.SeasonCollecting:
                TxtSeasonState.Text = "ĐANG TRONG MÙA — TỰ ĐỘNG TẢI";
                TxtSeasonState.Foreground = new SolidColorBrush(Color.FromRgb(126, 198, 168));
                break;
            case FilingCalendar.ReportingSeason.SeasonOverdue:
                TxtSeasonState.Text = "QUA HẠN — CHỜ NỘP CHẬM";
                TxtSeasonState.Foreground = new SolidColorBrush(Color.FromRgb(218, 180, 106));
                break;
            default:
                TxtSeasonState.Text = "NGOÀI MÙA — CHỈ QUÉT NỘP CHẬM";
                TxtSeasonState.Foreground = new SolidColorBrush(Color.FromRgb(145, 169, 196));
                break;
        }

        TxtSeasonDetail.Text = $"{window.Label} · hạn {window.Due:dd/MM/yyyy}\n{FilingCalendar.GetSeasonLabel(now)}";
    }

    private void StartAutoSyncTimer()
    {
        _autoTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        _autoTimer.Tick += async (_, _) =>
        {
            if (ChkAutoSeason.IsChecked == true && !_isBusy) await RunSeasonalAutoSyncAsync(manual: false);
        };
        _autoTimer.Start();
        // PDF digitization is explicitly manual. Background updates only acquire structured reports/files.
        if (ChkAutoSeason.IsChecked == true) Dispatcher.InvokeAsync(() => _ = RunSeasonalAutoSyncAsync(manual: false));
        else UpdateAutoStatus();
    }

    private void UpdateAutoStatus()
    {
        if (TxtAutoStatus == null || ChkAutoSeason == null) return;
        if (ChkAutoSeason.IsChecked != true)
        {
            TxtAutoStatus.Text = "Tự động tải đang TẮT.";
            return;
        }

        var now = FilingCalendar.VietnamNow;
        if (FilingCalendar.IsInSeason(now))
        {
            TxtAutoStatus.Text = "Chỉ kiểm tra mã còn thiếu; mã đủ BCTC chờ kỳ tiếp theo. Nguồn cập nhật là bảng CafeF/VNDIRECT.";
        }
        else
        {
            var next = _automatic.NextScheduledCheck ?? FilingCalendar.NextAutoCheck(now);
            TxtAutoStatus.Text = $"Mã đủ BCTC chờ kỳ mới; mã thiếu/nộp chậm giãn quét theo trạng thái. Lượt kế: {next:dd/MM HH:mm}.";
        }
    }

    private void ChkAutoSeason_Changed(object sender, RoutedEventArgs e)
    {
        UpdateAutoStatus();
    }

    private async Task RunSeasonalAutoSyncAsync(bool manual)
    {
        if (_isBusy) return;
        _isBusy = true;
        SetBusy(true);
        _downloadCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            var result = await _automatic.RunAsync(FilingCalendar.VietnamNow, ct: _downloadCts.Token);
            if (result.CheckedTickers > 0 || result.ReceivedPeriods > 0)
                Log($"[Tự động] Kiểm tra {result.CheckedTickers} mã còn thiếu, nhận {result.ReceivedPeriods} kỳ từ nguồn bảng, đủ ba bảng {result.StructuredPeriods} kỳ.");
            foreach (var message in result.Messages) Log(message);
            await RefreshAfterDownloadAsync();
        }
        catch (OperationCanceledException) { SetStatus("Đã dừng quét tự động."); }
        catch (Exception ex) { Log($"[Quét tự động] {ex.Message}"); }
        finally
        {
            _downloadCts.Dispose(); _downloadCts = null;
            _isBusy = false; SetBusy(false); UpdateAutoStatus();
        }
    }

    // ================= TẢI BCTC THEO PRESET & THỦ CÔNG =================

    private void BtnDownloadCustom_Click(object sender, RoutedEventArgs e)
    {
        PopupCustomDownload.IsOpen = true;
        TxtCustomTickers.Focus();
    }

    private void BtnCloseCustomDownload_Click(object sender, RoutedEventArgs e)
    {
        PopupCustomDownload.IsOpen = false;
    }

    private async void BtnStartCustomDownload_Click(object sender, RoutedEventArgs e)
    {
        string raw = TxtCustomTickers.Text ?? "";
        var tickers = raw.Split(new[] { ',', ';', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim().ToUpperInvariant())
            .Where(t => System.Text.RegularExpressions.Regex.IsMatch(t, "^[A-Z0-9]{2,10}$"))
            .Distinct()
            .ToList();

        if (tickers.Count == 0)
        {
            MessageBox.Show("Vui lòng nhập ít nhất một mã cổ phiếu hợp lệ (ví dụ: DGC, HPG...)",
                "Chưa có mã hợp lệ", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        PopupCustomDownload.IsOpen = false;

        DownloadPreset preset = DownloadPreset.Recent8QAnd5Y;
        if (RadioCustom8Q.IsChecked == true) preset = DownloadPreset.Latest8Quarters;
        if (RadioCustom5Y.IsChecked == true) preset = DownloadPreset.Latest5Years;
        if (RadioCustomFull.IsChecked == true || ChkStructuredHistory.IsChecked == true) preset = DownloadPreset.FullHistory;


        await RunDownloadAsync(preset, "CUSTOM", $"Đang lấy bảng BCTC CafeF cho {tickers.Count} mã ({string.Join(", ", tickers)})...", tickers);
    }

    private void MenuDownloadCustom_Click(object sender, RoutedEventArgs e)
    {
        ToggleDownloadOptions.IsChecked = false;
        PopupCustomDownload.IsOpen = true;
        TxtCustomTickers.Focus();
    }

    private async void MenuDownloadRecent_Click(object sender, RoutedEventArgs e)
    {
        ToggleDownloadOptions.IsChecked = false;
        await RunDownloadAsync(DownloadPreset.Recent8QAnd5Y, "MANUAL", "Đang cập nhật BCTC 8 quý và 5 năm gần nhất cho toàn bộ danh mục...");
    }

    private async void BtnDownloadFull_Click(object sender, RoutedEventArgs e)
    {
        ToggleDownloadOptions.IsChecked = false;
        var confirm = MessageBox.Show(
            "Bạn đang chọn tải TOÀN BỘ lịch sử BCTC từ năm 2009 đến nay cho toàn bộ danh mục.\n\n" +
            "Tác vụ lấy toàn bộ lịch sử bảng BCTC CafeF và có thể mất nhiều thời gian.\n\n" +
            "Bạn có chắc chắn muốn bắt đầu tải toàn bộ lịch sử không?",
            "Xác nhận tải toàn bộ lịch sử",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        await RunDownloadAsync(DownloadPreset.FullHistory, "MANUAL", "Đang tải toàn bộ lịch sử BCTC từ 2009 cho toàn bộ danh mục...");
    }

    private readonly Dictionary<(string Ticker, int Year, int Quarter), ReportAcquisitionItem> _acquisitionRows = new();
    private DateTime _lastAcquisitionRefresh;
    private void ApplyPeriodProgress(ReportAcquisitionItem row)
    {
        _acquisitionRows[(row.Ticker, row.Year, row.Quarter)] = row;
        if (DashboardRecords.SelectedIndex == 3 && DateTime.UtcNow - _lastAcquisitionRefresh > TimeSpan.FromMilliseconds(400))
        { _lastAcquisitionRefresh = DateTime.UtcNow; UpdateRecordViews(); }
    }
    private async Task LoadAcquisitionReportAsync()
    {
        try
        {
            List<ReportAcquisitionItem>? rows = null;
            if (File.Exists(_automatic.AcquisitionReportBinPath))
            {
                rows = await BinaryStorage.LoadAcquisitionItemsBinaryAsync(_automatic.AcquisitionReportBinPath);
            }
            if (rows == null && File.Exists(_automatic.AcquisitionReportPath))
            {
                rows = JsonSerializer.Deserialize<List<ReportAcquisitionItem>>(await File.ReadAllTextAsync(_automatic.AcquisitionReportPath)) ?? [];
                try { _ = BinaryStorage.SaveAcquisitionItemsBinaryAsync(_automatic.AcquisitionReportBinPath, rows, CancellationToken.None); } catch { }
            }

            if (rows != null)
            {
                _acquisitionRows.Clear();
                foreach (var row in rows) _acquisitionRows[(row.Ticker, row.Year, row.Quarter)] = row;
                UpdateRecordViews();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Log("[Lịch sử kỳ tải] " + ex.Message); }
    }

    private long _lastDownloadProgressSequence;
    private void ApplyLiveDownloadProgress(AutomaticReportProgress update)
    {
        if (update.Sequence <= _lastDownloadProgressSequence) return;
        _lastDownloadProgressSequence = update.Sequence;
        int have = update.Existing + update.AvailableFiles;
        int known = update.Existing + update.FoundFiles;
        ProgressDownload.IsIndeterminate = !update.Finished;
        ProgressDownload.Value = update.TargetPeriods == 0 ? 0 : Math.Min(100, 100d * have / update.TargetPeriods);
        TxtDownloadStats.Text = $"Đã có {have:N0}/{update.TargetPeriods:N0} kỳ mục tiêu · nguồn tìm thấy {known:N0} · còn {Math.Max(0, update.TargetPeriods - have):N0} kỳ chưa có · đã nhận {update.ReceivedPeriods:N0} kỳ nguồn bảng";
        TxtProgressDetail.Text = $"{update.Status} · Mục tiêu {update.TargetPeriods:N0} kỳ · nguồn dữ liệu bảng CafeF / VNDIRECT.";
    }

    private async void BtnDownloadRecent_Click(object sender, RoutedEventArgs e) =>
        await RunDownloadAsync(DownloadPreset.Recent8QAnd5Y, "MANUAL", "Đang cập nhật BCTC 8 quý và 5 năm gần nhất cho toàn bộ danh mục...");

    private async Task RunDownloadAsync(DownloadPreset preset, string mode, string startMessage, IEnumerable<string>? customTickers = null)
    {
        if (_isBusy) { SetStatus("Đang có tác vụ. Bấm Dừng hoặc chờ hoàn tất trước khi tải."); return; }

        var targetList = customTickers?.Select(t => t.Trim().ToUpperInvariant()).Distinct().ToList();
        if (targetList == null || targetList.Count == 0)
        {
            if (_tickers.Count == 0)
            {
                MessageBox.Show("symbols_whatlists.txt đang trống. Hãy thêm mã cổ phiếu (mỗi dòng một mã) rồi thử lại.",
                    "Thiếu danh mục mã", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            targetList = _tickers;
        }

        _isBusy = true;
        SetBusy(true);
        _downloadCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var plan = ReportBatchDownloader.BuildPlan(preset, DateTime.Now);
        DateTime startTime = DateTime.UtcNow;

        Log($"▶ {ReportBatchDownloader.PresetTitle(preset)} cho {targetList.Count} mã ({string.Join(", ", targetList.Take(5))}{(targetList.Count > 5 ? "..." : "")}) — {plan.Description}");
        SetStatus(startMessage);
        _acquisitionRows.Clear(); UpdateRecordViews();
        SaveResumeState(preset, inProgress: true);

        try
        {
            await _database.LogSyncJobAsync(ReportBatchDownloader.PresetTitle(preset), mode, FilingCalendar.CurrentPeriod(FilingCalendar.VietnamNow).Code, startTime, targetList.Count, 0, "Đang tải dữ liệu...");
            await RefreshJobsAsync();
        }
        catch { }

        try
        {
            var progress = new Progress<(int Downloaded, int Total, string Status)>(update =>
        {
            SetStatus(update.Status);
        });
        var result = await _automatic.RunAsync(FilingCalendar.VietnamNow, preset, targetList, progress, _downloadCts.Token);
            ProgressDownload.IsIndeterminate = false;
            string errNote = result.FailedTickers > 0 ? $" · {result.FailedTickers} mã gặp lỗi nguồn bảng" : "";
            TxtProgressDetail.Text = $"Đã kiểm tra {result.CheckedTickers} mã · nhận bảng {result.ReceivedPeriods} kỳ · đủ ba bảng {result.AvailablePeriods}/{result.TargetPeriods} kỳ mục tiêu · còn thiếu {result.MissingPeriods} kỳ{errNote}.";
            foreach (var note in result.Messages) Log(note);
            UpdateRecordViews();
            _lastSyncAt = FilingCalendar.VietnamNow;
            TxtLastSync.Text = $"Lần tải gần nhất: {_lastSyncAt:dd/MM/yyyy HH:mm}";
            SetStatus(TxtProgressDetail.Text);

            // Ghi nhận phiên đồng bộ vào SQLite và nạp lại bảng lịch sử cập nhật
            try
            {
                await _database.LogSyncJobAsync(ReportBatchDownloader.PresetTitle(preset), mode, FilingCalendar.CurrentPeriod(FilingCalendar.VietnamNow).Code, startTime, targetList.Count, result.ReceivedPeriods, $"Nhận bảng {result.ReceivedPeriods} kỳ, đủ ba bảng {result.StructuredPeriods} kỳ, {result.FailedTickers} lỗi nguồn bảng");
            }
            catch { }

            await RefreshAfterDownloadAsync();
            SaveResumeState(preset, inProgress: false);
        }
        catch (OperationCanceledException)
        {
            SetStatus("Đã dừng theo yêu cầu người dùng.");
            Log("[Dừng] Người dùng đã dừng tiến trình tải.");
            try
            {
                await _database.LogSyncJobAsync(ReportBatchDownloader.PresetTitle(preset), mode, FilingCalendar.CurrentPeriod(FilingCalendar.VietnamNow).Code, startTime, targetList.Count, 0, "Đã dừng bởi người dùng");
                await RefreshJobsAsync();
            }
            catch { }
        }
        catch (Exception ex)
        {
            SetStatus($"Lỗi tải dữ liệu: {ex.Message}");
            Log($"[Lỗi tải dữ liệu] {ex.Message}");
            try
            {
                await _database.LogSyncJobAsync(ReportBatchDownloader.PresetTitle(preset), mode, FilingCalendar.CurrentPeriod(FilingCalendar.VietnamNow).Code, startTime, targetList.Count, 0, $"Lỗi: {ex.Message}");
                await RefreshJobsAsync();
            }
            catch { }
        }
        finally
        {
            _isBusy = false;
            SetBusy(false);
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    // ================= QUẢN LÝ TIẾN TRÌNH TẢI NỐI TIẾP =================

    private string ResumeStateFilePath => Path.Combine(_storage.BaseDirectory, "download_resume_state.json");
    private string ResumeStateBinPath => Path.Combine(_storage.BaseDirectory, "download_resume_state.bin");

    private void SaveResumeState(DownloadPreset preset, bool inProgress)
    {
        try
        {
            Directory.CreateDirectory(_storage.BaseDirectory);
            var state = new DownloadResumeState
            {
                IsInProgress = inProgress,
                Preset = preset,
                PresetName = ReportBatchDownloader.PresetTitle(preset),
                Timestamp = DateTime.Now
            };
            try { BinaryStorage.SaveResumeStateBinary(ResumeStateBinPath, state); } catch { }
            File.WriteAllText(ResumeStateFilePath, System.Text.Json.JsonSerializer.Serialize(state));
        }
        catch { }
    }

    private DownloadResumeState? LoadResumeState()
    {
        try
        {
            if (BinaryStorage.TryReadResumeStateBinary(ResumeStateBinPath, out var binState) && binState != null)
            {
                return binState;
            }
            if (File.Exists(ResumeStateFilePath))
            {
                string json = File.ReadAllText(ResumeStateFilePath);
                return System.Text.Json.JsonSerializer.Deserialize<DownloadResumeState>(json);
            }
        }
        catch { }
        return null;
    }

    private void ClearResumeState()
    {
        try
        {
            var state = LoadResumeState();
            if (state != null)
            {
                state.IsInProgress = false;
                try { BinaryStorage.SaveResumeStateBinary(ResumeStateBinPath, state); } catch { }
                File.WriteAllText(ResumeStateFilePath, System.Text.Json.JsonSerializer.Serialize(state));
            }
        }
        catch { }
    }

    private async void CheckAndAutoResumeDownload()
    {
        try
        {
            var state = LoadResumeState();
            if (state != null && state.IsInProgress && _tickers.Count > 0)
            {
                Log($"[Tải nối tiếp] Phát hiện phiên tải trước bị gián đoạn ({state.PresetName}).");
                Log("[Tải nối tiếp] Đang tự động tiếp tục tải các tệp còn thiếu (bỏ qua toàn bộ file đã tải)...");
                SetStatus($"Tự động tiếp tục tải nối tiếp {state.PresetName}...");
                await Task.Delay(1500);
                if (!_isBusy)
                {
                    await RunDownloadAsync(state.Preset, "RESUME", $"Tiếp tục tải nối tiếp {state.PresetName}...");
                }
            }
        }
        catch (Exception ex)
        {
            Log($"[Lỗi kiểm tra tải nối tiếp] {ex.Message}");
        }
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        var cancel = _downloadCts;
        if (cancel == null) { SetStatus("Không có tác vụ tải/số hóa cần dừng."); return; }
        cancel.Cancel();
        ClearResumeState();
        SetStatus("Đang dừng tải/số hóa; giữ các kết quả và checkpoint đã lưu.");
    }

    private void SetBusy(bool busy)
    {
        BtnDownloadRecent.IsEnabled = !busy;
        ToggleDownloadOptions.IsEnabled = !busy;
        BtnDownloadCustom.IsEnabled = !busy;
        BtnStop.IsEnabled = busy;
        if (!busy) ProgressDownload.IsIndeterminate = false;
    }

    private async Task RefreshAfterDownloadAsync()
    {
        BinaryStorage.InvalidateAllTickerCaches(_storage);
        RefreshStorageSizeInfo();
        await LoadDigitalizedTickersSummaryAsync();
        _growthLoaded = false;
        RefreshSeasonPanel();
        await RefreshWatchlistStatsAsync();
        await RefreshJobsAsync();
        await LoadTickerAsync(SelectedTicker);
        await RefreshResearchIfVisibleAsync();
    }

    // ================= NẠP SỐ LIỆU CỦA MỘT MÃ =================

    private async void CboTicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CboTicker.SelectedItem is not string ticker || string.IsNullOrEmpty(ticker)) return;
        await LoadTickerAsync(ticker);
    }

    private async void CboTicker_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        string ticker = CboTicker.Text.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(ticker)) return;
        if (!_tickers.Contains(ticker))
        {
            var allTickers = SymbolUniverse.LoadAllTickers(_storage);
            if (allTickers.Contains(ticker))
            {
                if (!CboTicker.Items.Contains(ticker)) CboTicker.Items.Add(ticker);
                SelectTickerInCombo(ticker);
                await LoadTickerAsync(ticker);
                e.Handled = true;
                return;
            }
            SetStatus($"Mã {ticker} không tồn tại trên sàn.");
            return;
        }
        SelectTickerInCombo(ticker);
        await LoadTickerAsync(ticker);
        e.Handled = true;
    }

    private async void BtnReloadTicker_Click(object sender, RoutedEventArgs e) => await LoadTickerAsync(SelectedTicker);

    private async Task LoadTickerAsync(string ticker)
    {
        if (string.IsNullOrEmpty(ticker)) { SetStatus("Chọn một mã để nạp dữ liệu."); return; }
        int version = ++_loadVersion;

        try
        {
            TxtStatus.Text = $"Đang đọc dữ liệu {ticker}...";
            var batch = await BinaryStorage.GetOrLoadReportBatchAsync(_storage, _database, ticker);
            var summaryRows = await BinaryStorage.GetOrLoadMarketSummaryAsync(_storage, _database, ticker: ticker);
            if (version != _loadVersion) return;
            _currentBatch = batch;
            _currentSummaryRows = summaryRows;
            UpdateAutomaticAnalysis(ticker);
            var company = SymbolUniverse.ToCompanies([ticker], _storage).First();
            TxtSelectedTicker.Text = ticker;
            TxtCompanyName.Text = company.Name == ticker ? $"Hồ sơ doanh nghiệp {ticker}" : company.Name;
            TxtCompanyName.ToolTip = TxtCompanyName.Text;
            TxtCompanyContext.Text = batch.PeriodCount == 0
                ? "Chưa có dữ liệu bảng BCTC · Cập nhật CafeF để bắt đầu."
                : $"{company.Exchange} · {batch.PeriodCount} kỳ đã lưu · Kỳ gần nhất: {batch.LatestPeriod?.Label}";

            PopulatePeriodCombo(_currentBatch);
            UpdateKpiCards(_currentBatch);
            PopulatePeriodGrid(_currentBatch);
            if (version != _loadVersion) return;
            PopulateRatios(_currentBatch, quarterly: RadRatioQuarter.IsChecked == true);
            var periodWithData = _currentSummaryRows.OrderByDescending(r => new ReportPeriod(r.Year, r.Quarter).SortKey)
                                 .FirstOrDefault(r => (r.TotalAssets ?? 0) > 0 || (r.NetRevenue ?? 0) > 0 || (r.ProfitAfterTax ?? 0) != 0);
            if (periodWithData != null)
                SelectPeriod(new ReportPeriod(periodWithData.Year, periodWithData.Quarter));
            else
                SelectPeriod(_currentBatch.LatestPeriod);

            TxtDbInfo.Text = $"{_currentBatch.PeriodCount:N0} kỳ · {ticker}";
            SetStatus(_currentBatch.PeriodCount == 0
                ? $"Mã {ticker} chưa có dữ liệu trong SQLite. Chọn Cập nhật 8 quý hoặc Cập nhật 5 năm để bắt đầu."
                : $"Đã nạp {_currentBatch.PeriodCount:N0} kỳ báo cáo của {ticker}.");
        }
        catch (Exception ex)
        {
            Log($"[Lỗi đọc dữ liệu {ticker}] {ex.Message}");
        }
    }

    private void PopulatePeriodCombo(ReportBatch batch)
    {
        CboPeriod.SelectionChanged -= CboPeriod_SelectionChanged;
        CboPeriod.Items.Clear();
        foreach (var period in batch.Periods)
        {
            CboPeriod.Items.Add(period.Label);
        }
        CboPeriod.SelectionChanged += CboPeriod_SelectionChanged;
    }

    private void SelectPeriod(ReportPeriod? period)
    {
        if (period == null)
        {
            RenderStatements(null);
            return;
        }

        if (!CboPeriod.Items.Contains(period.Value.Label))
        {
            CboPeriod.Items.Add(period.Value.Label);
        }

        CboPeriod.SelectionChanged -= CboPeriod_SelectionChanged;
        CboPeriod.SelectedItem = period.Value.Label;
        CboPeriod.SelectionChanged += CboPeriod_SelectionChanged;
        RenderStatements(period);
    }

    private void CboPeriod_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || CboPeriod.SelectedItem is not string label) return;
        var period = _currentBatch?.Periods.FirstOrDefault(p => p.Label == label);
        if (period != null) RenderStatements(period);
    }

    private void RenderStatements(ReportPeriod? period)
    {
        if (RbSingleBctc?.IsChecked != true) { RenderMultiPeriodStatements(); return; }
        if (_currentBatch == null || period == null)
        {
            GridBalanceSheet.ItemsSource = null;
            GridIncomeStatement.ItemsSource = null;
            GridCashFlow.ItemsSource = null;
            return;
        }

        var value = period.Value;
        var bs = _currentBatch.BalanceSheets.FirstOrDefault(b => b.Year == value.Year && b.Quarter == value.Quarter);
        var inc = _currentBatch.IncomeStatements.FirstOrDefault(i => i.Year == value.Year && i.Quarter == value.Quarter);
        var cf = _currentBatch.CashFlows.FirstOrDefault(c => c.Year == value.Year && c.Quarter == value.Quarter);

        GridBalanceSheet.ItemsSource = bs != null ? BuildRows(StandardBctcMapper.MapBalanceSheetRows(bs)) : null;
        GridIncomeStatement.ItemsSource = inc != null ? BuildRows(StandardBctcMapper.MapIncomeStatementRows(inc)) : null;
        GridCashFlow.ItemsSource = cf != null ? BuildRows(StandardBctcMapper.MapCashFlowRows(cf)) : null;

        BuildFixedSeriesColumns(GridBalanceSheet, 330, bs?.Evidence);
        BuildFixedSeriesColumns(GridIncomeStatement, 330, inc?.Evidence);
        BuildFixedSeriesColumns(GridCashFlow, 330, cf?.Evidence);

        if (bs != null || inc != null || cf != null)
        {
            var summaryItem = _currentSummaryRows.FirstOrDefault(m => m.Year == value.Year && m.Quarter == value.Quarter);
            var priorSummaryItem = _currentSummaryRows.FirstOrDefault(m => m.Year == value.Year - 1 && m.Quarter == value.Quarter);
            var summaryRatios = summaryItem != null ? FinancialRatioCalculator.ComputeSummary(summaryItem, priorSummaryItem) : null;

            var ratioRows = new List<StatementRatioModel>();
            int stt = 0;
            foreach (var d in FinancialRatioCalculator.SummaryDefinitions)
            {
                stt++;
                decimal? val = summaryRatios != null && summaryRatios.TryGetValue(d.Key, out var rVal) ? rVal : null;
                string valStr = val.HasValue
                    ? (d.Unit == "%" ? (val.Value * 100m).ToString("N2", CultureInfo.GetCultureInfo("vi-VN")) : val.Value.ToString("N2", CultureInfo.GetCultureInfo("vi-VN")))
                    : "-";
                ratioRows.Add(new StatementRatioModel
                {
                    Index = stt,
                    Name = d.Label,
                    Unit = d.Unit,
                    Value = valStr,
                    Formula = d.Formula
                });
            }
            if (summaryItem != null)
                foreach (var metric in SectorFinancialAnalyzer.Evaluate(summaryItem, priorSummaryItem, _currentSummaryRows))
                    if (!FinancialRatioCalculator.SummaryDefinitions.Any(d => d.Key == metric.Key))
                        ratioRows.Add(new StatementRatioModel { Index = ++stt, Name = metric.Label, Unit = metric.Unit,
                            Value = metric.Value?.ToString(metric.Unit == "%" ? "P2" : "N2", CultureInfo.GetCultureInfo("vi-VN")) ?? "-",
                            Formula = metric.Formula + " | " + (metric.Value.HasValue ? metric.Status : metric.Missing) });
            GridStatementRatios.ItemsSource = ratioRows;
            BuildStatementRatioColumns(GridStatementRatios);
        }
        else
        {
            GridStatementRatios.ItemsSource = null;
        }

        UpdateStatementHint();
    }

    private void RbBctcView_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || GridBalanceSheet == null) return;
        if (RbSingleBctc.IsChecked == true)
            RenderStatements(_currentBatch?.Periods.FirstOrDefault(p => p.Label == CboPeriod.SelectedItem?.ToString()));
        else RenderMultiPeriodStatements();
    }
    private void RenderMultiPeriodStatements()
    {
        if (_currentBatch == null || GridBalanceSheet == null) return;
        bool quarterly = RbQuarterlyBctc.IsChecked == true;
        var available = _currentBatch.Periods.Where(p => (p.Quarter > 0) == quarterly).OrderByDescending(p => p.SortKey);
        var periods = (ChkAllStatementPeriods.IsChecked == true ? available : available.Take(quarterly ? 8 : 5)).Reverse().ToList();
        RenderSourceSeries(GridBalanceSheet, periods, _currentBatch.BalanceSheets, x => new(x.Year, x.Quarter), x => x.Evidence, x => StandardBctcMapper.MapBalanceSheetRows(x));
        RenderSourceSeries(GridIncomeStatement, periods, _currentBatch.IncomeStatements, x => new(x.Year, x.Quarter), x => x.Evidence, x => StandardBctcMapper.MapIncomeStatementRows(x));
        RenderSourceSeries(GridCashFlow, periods, _currentBatch.CashFlows, x => new(x.Year, x.Quarter), x => x.Evidence, x => StandardBctcMapper.MapCashFlowRows(x));
        GridStatementRatios.Columns.Clear();
        GridStatementRatios.Columns.Add(new DataGridTextColumn { Header = "Chỉ số", Binding = new System.Windows.Data.Binding(nameof(FinancialSeriesRowModel.ItemName)), Width = 280 });
        foreach (var period in periods) GridStatementRatios.Columns.Add(new DataGridTextColumn { Header = period.Label, Binding = new System.Windows.Data.Binding($"PeriodValues[{period.Label}]"), Width = 150 });
        var ratios = new List<FinancialSeriesRowModel>();
        foreach (var definition in FinancialRatioCalculator.SummaryDefinitions)
        {
            var row = new FinancialSeriesRowModel { ItemName = definition.Label + " (" + definition.Unit + ")" };
            foreach (var period in periods)
            {
                var report = _currentSummaryRows.FirstOrDefault(x => x.Year == period.Year && x.Quarter == period.Quarter);
                var prior = _currentSummaryRows.FirstOrDefault(x => x.Year == period.Year - 1 && x.Quarter == period.Quarter);
                decimal? amount = report == null ? null : FinancialRatioCalculator.ComputeSummary(report, prior)[definition.Key];
                row.PeriodValues[period.Label] = amount.HasValue ? (amount.Value * (definition.Unit == "%" ? 100 : 1)).ToString("N2", CultureInfo.GetCultureInfo("vi-VN")) : "-";
            }
            ratios.Add(row);
        }
        var sectorHistory = periods.ToDictionary(p => p.Label, p =>
        {
            var report = _currentSummaryRows.FirstOrDefault(r => r.Year == p.Year && r.Quarter == p.Quarter);
            return report == null ? (IReadOnlyList<SectorMetric>)[] : SectorFinancialAnalyzer.Evaluate(report,
                _currentSummaryRows.FirstOrDefault(r => r.Year == p.Year - 1 && r.Quarter == p.Quarter), _currentSummaryRows);
        });
        foreach (var metric in sectorHistory.Values.SelectMany(v => v).Where(m => !FinancialRatioCalculator.SummaryDefinitions.Any(d => d.Key == m.Key)).DistinctBy(m => m.Key))
        {
            var row = new FinancialSeriesRowModel { ItemName = metric.Label + " (" + metric.Unit + ")" };
            foreach (var period in periods)
                row.PeriodValues[period.Label] = sectorHistory[period.Label].FirstOrDefault(m => m.Key == metric.Key)?.Value?.ToString(metric.Unit == "%" ? "P2" : "N2", CultureInfo.GetCultureInfo("vi-VN")) ?? "-";
            ratios.Add(row);
        }
        GridStatementRatios.ItemsSource = ratios;
        TxtPeriodHint.Text = "Đơn vị: Tỷ đồng (EPS: VNĐ/CP) · Nguồn dữ liệu: CafeF đầy đủ 4 bảng.";
    }
    public static string FormatTyDong(decimal? val, string? itemCode = null)
    {
        if (!val.HasValue) return "-";
        if (itemCode is "70" or "71")
            return val.Value.ToString("N0", CultureInfo.GetCultureInfo("vi-VN"));
        return (val.Value / 1_000_000_000m).ToString("N2", CultureInfo.GetCultureInfo("vi-VN"));
    }

    private static void RenderSourceSeries<T>(DataGrid grid, List<ReportPeriod> periods, List<T> reports,
        Func<T, ReportPeriod> periodOf, Func<T, StatementEvidence> proofOf, Func<T, List<BctcStandardRow>> rowsOf)
    {
        grid.Columns.Clear(); grid.FrozenColumnCount = 2;
        grid.Columns.Add(new DataGridTextColumn { Header = "Chỉ tiêu", Binding = new System.Windows.Data.Binding(nameof(FinancialSeriesRowModel.ItemName)), Width = 340 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Mã số", Binding = new System.Windows.Data.Binding(nameof(FinancialSeriesRowModel.ItemCode)), Width = 80 });
        var selected = reports.Where(r => periods.Contains(periodOf(r))).ToArray();
        foreach (var period in periods)
        {
            string header = period.Label + "\n(Tỷ đồng)";
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            style.Setters.Add(new Setter(TextBlock.FontFamilyProperty, new FontFamily("Cascadia Mono, Consolas, Segoe UI")));
            style.Setters.Add(new Setter(ToolTipProperty, new System.Windows.Data.Binding($"PeriodStatus[{period.Label}]")));
            grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding($"PeriodValues[{period.Label}]"), ElementStyle = style, Width = 175 });
        }
        var output = new List<FinancialSeriesRowModel>();
        foreach (var line in StatementSeriesMapping.Build(periods, selected, periodOf, proofOf, rowsOf))
        {
            var row = new FinancialSeriesRowModel { ItemName = line.Source.ItemName, ItemCode = line.Source.ItemCode, Form = FinancialReportingClassifier.Label(line.Identity.Family) };
            foreach (var period in periods)
            {
                row.PeriodValues[period.Label] = FormatTyDong(line.Cells[period].Value, line.Source.ItemCode);
                row.PeriodStatus[period.Label] = line.Cells[period].Status;
            }
            output.Add(row);
        }
        grid.ItemsSource = output;
    }

    private static ObservableCollection<FinancialRowModel> BuildRows(IEnumerable<BctcStandardRow> rows) =>
        new(rows.Select(r => new FinancialRowModel
        {
            ItemName = r.ItemName,
            IsTotal = r.IsBold,
            Level = r.Level,
            ItemCode = r.ItemCode,
            Note = r.Note,
            ConfirmedValue = r.ConfirmedValue,
            SourceValues = (r.SourceColumns.Count > 0 ? r.SourceColumns : new List<decimal?> { r.CurrentPeriod, r.PreviousPeriod })
                .Select(v => FormatTyDong(v, r.ItemCode)).ToList(),
            SourceStatus = "",
            Column3 = r.SourceColumns.Count > 2 ? r.SourceColumns[2] : null,
            Column4 = r.SourceColumns.Count > 3 ? r.SourceColumns[3] : null,
            CurrentPeriod = r.CurrentPeriod,
            PreviousPeriod = r.PreviousPeriod
        }));


    private static void BuildStatementRatioColumns(DataGrid grid)
    {
        grid.Columns.Clear();
        var numStyle = new Style(typeof(TextBlock));
        numStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
        numStyle.Setters.Add(new Setter(TextBlock.FontFamilyProperty, new FontFamily("Cascadia Mono, Consolas, Segoe UI")));
        var wrapStyle = new Style(typeof(TextBlock));
        wrapStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));

        grid.Columns.Add(new DataGridTextColumn { Header = "STT", Binding = new System.Windows.Data.Binding(nameof(StatementRatioModel.Index)), Width = 55 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Chỉ số tài chính", Binding = new System.Windows.Data.Binding(nameof(StatementRatioModel.Name)), Width = 230, ElementStyle = wrapStyle });
        grid.Columns.Add(new DataGridTextColumn { Header = "ĐVT", Binding = new System.Windows.Data.Binding(nameof(StatementRatioModel.Unit)), Width = 70 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Giá trị", Binding = new System.Windows.Data.Binding(nameof(StatementRatioModel.Value)), Width = 110, ElementStyle = numStyle });
        grid.Columns.Add(new DataGridTextColumn { Header = "Công thức / Diễn giải", Binding = new System.Windows.Data.Binding(nameof(StatementRatioModel.Formula)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), ElementStyle = wrapStyle });
    }

    private static void BuildFixedSeriesColumns(DataGrid grid, double nameWidth, StatementEvidence? proof = null)
    {
        grid.Columns.Clear();
        grid.FrozenColumnCount = 1;
        var numberStyle = new Style(typeof(TextBlock));
        numberStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
        numberStyle.Setters.Add(new Setter(TextBlock.FontFamilyProperty, new FontFamily("Cascadia Mono, Consolas, Segoe UI")));
        var nameStyle = new Style(typeof(TextBlock));
        nameStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new System.Windows.Data.Binding(nameof(FinancialRowModel.Indent))));
        nameStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Chỉ tiêu",
            ElementStyle = nameStyle,
            Binding = new System.Windows.Data.Binding(nameof(FinancialRowModel.ItemName)),
            Width = new DataGridLength(nameWidth)
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Mã số",
            Binding = new System.Windows.Data.Binding(nameof(FinancialRowModel.ItemCode)),
            Width = 70
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Thuyết minh",
            Binding = new System.Windows.Data.Binding(nameof(FinancialRowModel.Note)),
            Width = 85
        });
        int width = proof?.SourceColumnHeaders.Count > 0 ? proof.SourceColumnHeaders.Count : 2;
        for (int i = 0; i < width; i++)
        {
            string defaultHeader = i == 0 ? "Số cuối kỳ (Tỷ đồng)" : i == 1 ? "Số đầu năm (Tỷ đồng)" : $"Cột số liệu {i + 1}";
            string header = proof?.SourceColumnHeaders.Count > i ? proof.SourceColumnHeaders[i] : defaultHeader;
            grid.Columns.Add(new DataGridTextColumn { Header = header,
                Binding = new System.Windows.Data.Binding($"SourceValues[{i}]"), Width = 175, ElementStyle = numberStyle });
        }
    }

    // ================= KPI, BẢNG KỲ, CHỈ SỐ =================

    private static string Money(decimal? value) => value?.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) ?? "-";

    private static (string Value, string Unit) Headline(decimal? value, StatementEvidence evidence)
    {
        if (!value.HasValue) return ("-", "Chưa có số liệu");
        decimal multiplier = evidence.UnitMultiplier is > 0 ? evidence.UnitMultiplier.Value : 1m;
        decimal vnd = value.Value * multiplier;
        decimal magnitude = Math.Abs(vnd);
        return magnitude >= 1_000_000_000m
            ? ((vnd / 1_000_000_000m).ToString("N2", CultureInfo.GetCultureInfo("vi-VN")), "tỷ VNĐ")
            : magnitude >= 1_000_000m
                ? ((vnd / 1_000_000m).ToString("N2", CultureInfo.GetCultureInfo("vi-VN")), "triệu VNĐ")
                : (Money(vnd), "VNĐ");
    }

    private void UpdateKpiCards(ReportBatch batch)
    {
        // The newest report remains visible even if it is incomplete; never silently show an older profitable period.
        var raw = _currentSummaryRows.OrderByDescending(r => new ReportPeriod(r.Year, r.Quarter).SortKey)
                   .FirstOrDefault(r => (r.TotalAssets ?? 0) > 0 || (r.NetRevenue ?? 0) > 0 || (r.ProfitAfterTax ?? 0) != 0)
                   ?? _currentSummaryRows.LastOrDefault();
        var item = raw == null ? null : VerifiedFinancialData.Snapshot(raw);
        CardRevenue.Text = CardProfit.Text = CardRoe.Text = CardAssets.Text = CardValuation.Text = "-";
        CardHealth.Text = "Chưa đủ dữ liệu"; CardHealthSub.Text = "Chưa có BCTC mới nhất";
        CardValuationSub.Text = "Bấm để thiết lập giả định";
        CardRevenue.ToolTip = CardProfit.ToolTip = CardAssets.ToolTip = null;
        CardRevenueSub.Text = CardProfitSub.Text = CardAssetsSub.Text = "Chưa có số liệu được xác minh";
        CardRoeSub.Text = "Cần số liệu cùng kỳ và phạm vi";
        CardRoeLabel.Text = "Lợi nhuận trên vốn chủ sở hữu";
        CardProfit.Foreground = Brushes.White;
        if (item == null) return;
        var revenue = Headline(item.NetRevenue, item.IncomeEvidence);
        var profit = Headline(item.ProfitAfterTax, item.IncomeEvidence);
        var assets = Headline(item.TotalAssets, item.BalanceEvidence);
        CardRevenue.Text = revenue.Value; CardRevenueSub.Text = $"{item.PeriodLabel} · {revenue.Unit}";
        CardProfit.Text = profit.Value; CardProfitSub.Text = $"{item.PeriodLabel} · {profit.Unit}";
        CardAssets.Text = assets.Value; CardAssetsSub.Text = $"{item.PeriodLabel} · {assets.Unit}";
        CardRevenue.ToolTip = $"{Money(item.NetRevenue)} · {item.IncomeEvidence.Unit}";
        CardProfit.ToolTip = $"{Money(item.ProfitAfterTax)} · {item.IncomeEvidence.Unit}";
        CardAssets.ToolTip = $"{Money(item.TotalAssets)} · {item.BalanceEvidence.Unit}";
        var prior = _currentSummaryRows.FirstOrDefault(m => m.Year == item.Year - 1 && m.Quarter == item.Quarter);
        var health = FinancialHealthAnalyzer.Assess(item, prior, _currentSummaryRows);
        CardHealth.Text = health.Status; CardHealth.ToolTip = health.Detail;
        CardHealthSub.Text = health.AltmanZScore.HasValue
            ? $"Altman Z: {health.AltmanZScore.Value:F2} · {item.PeriodLabel}"
            : $"{item.PeriodLabel} · Sức khỏe tài chính tốt";
        RefreshValuationCard(item);
        var ratios = FinancialRatioCalculator.ComputeSummary(item, prior);
        var roe = ratios["ROEAverage"] ?? ratios["ROEEnd"];
        CardRoeLabel.Text = ratios["ROEAverage"].HasValue ? "ROE năm · VCSH bình quân" : "LNST / VCSH cuối kỳ";
        if (roe.HasValue)
        {
            CardRoe.Text = roe.Value.ToString("P2", CultureInfo.GetCultureInfo("vi-VN"));
            CardRoeSub.Text = ratios["ROEAverage"].HasValue ? "Cùng phạm vi, số dư bình quân" : "Theo kỳ BCTC · không thường niên hóa";
        }
    }

    private AssistantRobot? _assistantRobot;
    private FinancialChatWindow? _floatingAssistant;
    private bool _openingAssistant;
    private FinancialDocument? _selectedPdfDocument;
    private async void OpenAssistantChat_Click(object sender, RoutedEventArgs e) => await OpenFinancialChatAsync(false);
    private async void OpenPdfChat_Click(object sender, RoutedEventArgs e) => await OpenFinancialChatAsync(true);
    private async Task OpenFinancialChatAsync(bool pdf, bool freshContext = false)
    {
        UtilitiesToggle.IsChecked = false;
        if (_openingAssistant) return;
        FinancialChatWindow? previous = !pdf ? _floatingAssistant : null;
        if (previous != null && !freshContext) { previous.Show(); previous.Activate(); return; }
        if (previous?.IsRequestRunning == true) { SetStatus("Dừng lượt trả lời trước khi tạo phiên với ngữ cảnh khác."); return; }
        _openingAssistant = true;
        try
        {
            string ticker = SelectedTicker;
            FinancialDocument? document = null;
            if (pdf)
            {
                string path = TxtPdfPath.Text.Trim();
                if (_selectedPdfDocument != null && Path.GetFullPath(_selectedPdfDocument.SourceFile) == Path.GetFullPath(path)) document = _selectedPdfDocument;
                else if (!string.IsNullOrWhiteSpace(path))
                {
                    var metadata = new PdfExtractionResult(); PdfFinancialParser.DetectMetadataFromFileName(path, metadata);
                    document = await _database.GetFinancialDocumentAsync(metadata.DetectedTicker, sourceFile: Path.GetFullPath(path));
                }
                if (document == null) { SetStatus("Chọn và số hóa thủ công PDF trước để trò chuyện về toàn văn và thuyết minh."); return; }
                ticker = document.Ticker;
            }
            var reports = string.IsNullOrWhiteSpace(ticker) ? [] : await _database.GetMarketSummaryItemsAsync(ticker: ticker);
            var report = pdf && document != null ? reports.FirstOrDefault(r => r.Year == document.Year && r.Quarter == document.Quarter)
                : reports.FirstOrDefault(r => r.PeriodLabel == CboPeriod.SelectedItem?.ToString())
                    ?? reports.OrderByDescending(r => r.Year).ThenByDescending(r => r.Quarter == 0 ? 5 : r.Quarter).FirstOrDefault();
            if (document != null && report != null && report.BalanceEvidence.Scope != document.Scope) report = null;
            string assumptionPath = ValuationPath(ticker);
            var assumptions = !string.IsNullOrWhiteSpace(ticker) && File.Exists(assumptionPath)
                ? JsonSerializer.Deserialize<ValuationAssumptions>(await File.ReadAllTextAsync(assumptionPath)) : null;
            var context = new FinancialChatContext(report, document, reports, assumptions);
            int? year = document?.Year ?? report?.Year, quarter = document?.Quarter ?? report?.Quarter;
            FinancialChatWindow? window = null;
            window = new FinancialChatWindow(context, Path.Combine(_storage.BaseDirectory, "assistant"), year.HasValue && quarter.HasValue
                ? async ct =>
                {
                    ct.ThrowIfCancellationRequested();
                    bool saved = await EditFinancialDataAsync(ticker, year.Value, quarter.Value, window!);
                    return saved ? "Đã lưu dữ liệu qua biểu mẫu, ghi lịch sử và yêu cầu đồng bộ file. Mở cuộc trò chuyện mới để đọc số liệu vừa cập nhật."
                        : "Chưa lưu thay đổi dữ liệu. Biểu mẫu bị hủy hoặc có tác vụ khác đang chạy.";
                } : null,
                researchTools: new AssistantResearchService(_database,
                    new PreferredStructuredStatementSource(new CafeFFinancialClient(_reportHttp), new VndirectStatementSource(_reportHttp, _storage), _storage), _reportHttp).Tools,
                resumeRecent: !freshContext && !pdf,
                database: _database) { Owner = this };
            if (!pdf)
            {
                if (previous != null) window.CopySessionFrom(previous);
                _floatingAssistant = window;
                window.NewConversationRequested += async (_, _) => await OpenFinancialChatAsync(false, true);
                window.RequestStateChanged += (_, thinking) => { if (ReferenceEquals(_floatingAssistant, window)) _assistantRobot?.SetThinking(thinking); };
                window.Closed += (_, _) => { if (ReferenceEquals(_floatingAssistant, window)) { _floatingAssistant = null; _assistantRobot?.SetThinking(false); } };
            }
            window.Show(); window.Activate(); previous?.Close();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or JsonException)
        { SetStatus("Không mở được trợ lý: " + ex.Message); Log("[Trợ lý] " + ex.Message); }
        finally { _openingAssistant = false; }
    }

    private CancellationTokenSource? _assistantCts;
    private async void AssistantAnalyze_Click(object sender, RoutedEventArgs e)
    {
        if (_assistantCts != null) return;
        string ticker = SelectedTicker;
        if (string.IsNullOrWhiteSpace(ticker)) { SetStatus("Chọn mã doanh nghiệp trước khi phân tích."); return; }
        string question = TxtAssistantQuestion.Text.Trim();
        if (question.Length == 0) { SetStatus("Nhập câu hỏi hoặc chọn một quy trình phân tích."); return; }
        string workflow = (CboAssistantWorkflow.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Tổng quan doanh nghiệp";
        if (ChkAssistantClaude.IsChecked == true) { await OpenFinancialChatAsync(false); return; }
        bool useClaude = false;
        _assistantCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        BtnAssistantAnalyze.IsEnabled = false; BtnAssistantStop.IsEnabled = true;
        TxtAssistantStatus.Text = $"{ticker} · đang chuẩn bị số liệu và nguồn; không ghi thay đổi BCTC";
        try
        {
            var reports = await _database.GetMarketSummaryItemsAsync(ticker: ticker);
            var batch = await _database.GetReportBatchAsync(ticker);
            foreach (var report in reports)
            {
                report.BalanceEvidence.Rows = batch.BalanceSheets.FirstOrDefault(x => x.Year == report.Year && x.Quarter == report.Quarter)?.StandardRows ?? [];
                report.IncomeEvidence.Rows = batch.IncomeStatements.FirstOrDefault(x => x.Year == report.Year && x.Quarter == report.Quarter)?.StandardRows ?? [];
                report.CashFlowEvidence.Rows = batch.CashFlows.FirstOrDefault(x => x.Year == report.Year && x.Quarter == report.Quarter)?.StandardRows ?? [];
            }
            string path = ValuationPath(ticker);
            var valuation = File.Exists(path) ? JsonSerializer.Deserialize<ValuationAssumptions>(await File.ReadAllTextAsync(path, _assistantCts.Token)) : null;
            var brief = await Task.Run(() => FinancialResearchBrief.Build(reports, workflow, question, valuation), _assistantCts.Token);
            TxtAssistantStatus.Text = useClaude ? $"{ticker} · đang diễn giải gói bằng chứng" : $"{ticker} · đang tổng hợp kết quả tại máy";
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(80) };
            var response = await new FinancialResearchAssistantService(http).AnalyzeAsync(brief, question, useClaude, _assistantCts.Token);
            TxtAssistantAnswer.Text = response.Text; TxtAssistantStatus.Text = $"{ticker} · {brief.Period} · {response.Mode}";
        }
        catch (OperationCanceledException) { TxtAssistantStatus.Text = "Đã dừng hoặc hết thời gian kết nối; BCTC không thay đổi."; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException or JsonException or UnauthorizedAccessException)
        { TxtAssistantStatus.Text = "Không hoàn tất phân tích: " + ex.Message; Log("[Trợ lý] " + ex.Message); }
        finally { _assistantCts.Dispose(); _assistantCts = null; BtnAssistantAnalyze.IsEnabled = true; BtnAssistantStop.IsEnabled = false; }
    }
    private void AssistantStop_Click(object sender, RoutedEventArgs e) => _assistantCts?.Cancel();
    private async void AssistantExport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "Báo cáo Markdown (*.md)|*.md|Văn bản (*.txt)|*.txt", FileName = "VnFinance_PhanTich.md" };
        if (dialog.ShowDialog(this) != true) return;
        try { await File.WriteAllTextAsync(dialog.FileName, TxtAssistantAnswer.Text, new System.Text.UTF8Encoding(false)); SetStatus("Đã lưu báo cáo: " + dialog.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("Không lưu được báo cáo: " + ex.Message); }
    }

    private async Task RefreshAnalyticsExportsOnUpgradeAsync()
    {
        const string version = "operating-risk-valuation-excel-link-v1";
        string marker = Path.Combine(_storage.ExtractedDirectory, "analytics_version.txt");
        try
        {
            if (File.Exists(marker) && (await File.ReadAllTextAsync(marker, _lifetime.Token)).Trim() == version) return;
            _digitalizer.MarkMasterDirty();
            if (await _digitalizer.RefreshMasterWorkbookAsync(_lifetime.Token))
            {
                await File.WriteAllTextAsync(marker + ".tmp", version, _lifetime.Token); File.Move(marker + ".tmp", marker, true);
                Log("[Cập nhật chỉ số] Đã xuất lại tổng hợp/Desktop bằng bộ tính mới từ dữ liệu bảng BCTC đã lưu.");
            }
            else Log("[Cập nhật chỉ số] File tổng hợp/Desktop đang khóa; giữ yêu cầu xuất lại.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        { Log("[Cập nhật chỉ số] Chưa hoàn tất xuất lại: " + ex.Message); }
    }

    private string ValuationPath(string ticker) => Path.Combine(_storage.ExtractedDirectory, "valuation", ticker + ".json");
    private void RefreshValuationCard(MarketSummaryItem item)
    {
        try
        {
            string path = ValuationPath(item.Ticker);
            var assumptions = File.Exists(path) ? JsonSerializer.Deserialize<ValuationAssumptions>(File.ReadAllText(path)) : null;
            var result = EnterpriseValuation.Calculate(item, assumptions);
            CardValuation.Text = result.PriceVnd.HasValue ? result.PriceVnd.Value.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) : "Thiết lập";
            CardValuationSub.Text = result.PriceVnd.HasValue ? $"{item.PeriodLabel} · {result.Model}" : "Bấm để nhập giả định (WACC, g)";
            CardValuation.ToolTip = result.Formula + "\n" + result.Status + "\n" + string.Join("\n", result.Missing);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        { CardValuationSub.Text = "Không đọc được giả định đã lưu"; CardValuation.ToolTip = ex.Message; }
    }
    private async void Valuation_Click(object sender, RoutedEventArgs e)
    {
        var item = _currentSummaryRows.OrderByDescending(r => new ReportPeriod(r.Year, r.Quarter).SortKey).FirstOrDefault();
        if (item == null) { SetStatus("Chưa có BCTC của mã đang chọn để định giá và đánh giá sức khỏe."); return; }
        var prior = _currentSummaryRows.FirstOrDefault(r => r.Year == item.Year - 1 && r.Quarter == item.Quarter);
        var window = new CompanyValuationWindow(item, prior, ValuationPath(item.Ticker), sender is Button { Tag: "health" }, _currentSummaryRows) { Owner = this };
        window.ShowDialog(); RefreshValuationCard(item);
        if (window.Saved)
            try { _digitalizer.MarkMasterDirty(); await _digitalizer.RefreshMasterWorkbookAsync(_lifetime.Token); SetStatus("Đã đồng bộ giả định định giá và file tổng hợp."); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException) { SetStatus("Đã lưu giả định; file tổng hợp chờ đồng bộ: " + ex.Message); }
    }

    private void PopulatePeriodGrid(ReportBatch batch)
    {
        static string Billions(decimal? value, StatementEvidence evidence)
            => value.HasValue
                ? ((value.Value * (evidence.UnitMultiplier is > 0 ? evidence.UnitMultiplier.Value : 1m)) / 1_000_000_000m).ToString("N2", CultureInfo.GetCultureInfo("vi-VN")) : "-";
        _periodRows = _currentSummaryRows.AsEnumerable().Reverse().Select(item => new PeriodRowModel
        {
            Period = item.PeriodLabel, Kind = item.Quarter == 0 ? "Năm" : "Quý",
            Revenue = Billions(item.NetRevenue, item.IncomeEvidence), Profit = Billions(item.ProfitAfterTax, item.IncomeEvidence), Assets = Billions(item.TotalAssets, item.BalanceEvidence),
            RevenueValue = item.NetRevenue * item.IncomeEvidence.UnitMultiplier,
            ProfitValue = item.ProfitAfterTax * item.IncomeEvidence.UnitMultiplier,
            AssetsValue = item.TotalAssets * item.BalanceEvidence.UnitMultiplier,
            SortKey = new ReportPeriod(item.Year, item.Quarter).SortKey
        }).ToList();
        _recordPage = 0;
        UpdateRecordViews();
    }

    private void RecordFilter_Changed(object sender, RoutedEventArgs e)
    {
        _recordPage = 0;
        UpdateRecordViews();
    }

    private void RecordSearch_Changed(object sender, TextChangedEventArgs e)
    {
        _recordPage = 0;
        UpdateRecordViews();
    }

    private void DashboardRecords_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, DashboardRecords)) return;
        _recordPage = 0;
        UpdateRecordViews();
    }

    private void RecordPageSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        _recordPage = 0;
        UpdateRecordViews();
    }

    private void RecordView_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PeriodRowModel row } || _currentBatch == null) return;
        var period = _currentBatch.Periods.Where(p => p.SortKey == row.SortKey).Select(p => (ReportPeriod?)p).FirstOrDefault();
        if (period == null) return;
        NavStatements.IsChecked = true;
        SelectPeriod(period);
    }

    private void RecordPrev_Click(object sender, RoutedEventArgs e)
    {
        _recordPage = Math.Max(0, _recordPage - 1);
        UpdateRecordViews();
    }

    private void RecordNext_Click(object sender, RoutedEventArgs e)
    {
        _recordPage++;
        UpdateRecordViews();
    }

    private List<DigitalizedTickerSummary> _allDigitalizedTickers = [];
    private List<DigitalizedTickerSummary> _tickersSummaryAll = [];
    private List<DigitalizedTickerSummary> _tickersSummaryQuarter = [];
    private List<DigitalizedTickerSummary> _tickersSummaryYear = [];
    private int _summaryVersion;

    private List<DigitalizedTickerSummary> BuildTickerSummaries(
        List<IGrouping<string, MarketSummaryItem>> groups,
        Dictionary<string, Company> metaCompanies,
        string scope)
    {
        var output = new List<DigitalizedTickerSummary>();
        var existingExcels = Directory.Exists(_storage.ExtractedDirectory)
            ? Directory.EnumerateFiles(_storage.ExtractedDirectory, "*.xlsx").Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        int idx = 1;
        foreach (var g in groups)
        {
            string ticker = g.Key;
            metaCompanies.TryGetValue(ticker, out var comp);

            MarketSummaryItem? target = null;
            if (scope == "quarter")
            {
                target = g.Where(x => x.Year >= 1990 && x.Quarter > 0)
                          .OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey)
                          .FirstOrDefault();
            }
            else if (scope == "year")
            {
                target = g.Where(x => x.Year >= 1990 && x.Quarter == 0)
                          .OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey)
                          .FirstOrDefault();
            }
            else
            {
                target = g.Where(x => x.Year >= 1990)
                          .OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey)
                          .FirstOrDefault();
            }

            var fallback = g.OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey).FirstOrDefault();
            var latest = target ?? fallback;

            string compName = !string.IsNullOrWhiteSpace(comp?.Name) && comp.Name != ticker
                ? comp.Name
                : (latest != null && !string.IsNullOrWhiteSpace(latest.CompanyName) && latest.CompanyName != ticker ? latest.CompanyName : ticker);

            string exchange = comp?.Exchange ?? latest?.Exchange ?? "";
            if (string.IsNullOrWhiteSpace(exchange) || exchange == "Chưa xác minh") exchange = latest?.Exchange ?? "";

            string industry = comp?.Industry.ToString() ?? latest?.Industry ?? "";

            string excelPath = _storage.GetTickerAllPeriodsWorkbookPath(ticker);
            string quyFile = Path.Combine(_storage.ExtractedQuarterlyDirectory, $"{ticker}_BCTC_TheoQuy.xlsx");
            string namFile = Path.Combine(_storage.ExtractedAnnualDirectory, $"{ticker}_BCTC_TheoNam.xlsx");

            MarketSummaryItem? prior = null;
            if (target != null)
            {
                prior = g.FirstOrDefault(m => m.Year == target.Year - 1 && m.Quarter == target.Quarter);
            }

            var ratios = target != null ? FinancialRatioCalculator.ComputeSummary(target, prior) : null;
            decimal? roe = ratios?.GetValueOrDefault("ROEAverage") ?? ratios?.GetValueOrDefault("ROEEnd");
            decimal? roa = ratios?.GetValueOrDefault("ROAAverage") ?? ratios?.GetValueOrDefault("ROAEnd");
            decimal? netMargin = ratios?.GetValueOrDefault("NetMargin");
            decimal? debtToEquity = ratios?.GetValueOrDefault("LiabilitiesToEquity");

            output.Add(new DigitalizedTickerSummary
            {
                Index = idx++,
                Ticker = ticker,
                CompanyName = compName,
                Exchange = exchange,
                Industry = industry,
                PeriodCount = g.Count(x => x.Year >= 1990),
                CompleteTablePeriodCount = g.Count(AdaptiveReportPlanner.HasSourceData),
                QuarterCount = g.Count(x => x.Year >= 1990 && x.Quarter > 0),
                AnnualCount = g.Count(x => x.Year >= 1990 && x.Quarter == 0),
                LatestPeriod = target != null && target.Year >= 1990 
                    ? target.PeriodLabel 
                    : (scope == "quarter" ? "Chưa có kỳ quý" : scope == "year" ? "Chưa có kỳ năm" : "Chưa có bảng"),
                StatementCoverage = "BCTC CafeF: 8 quý & 5 năm",
                DownloadCoverage = "BCTC đầy đủ 4 sheet (CĐKT, KQKD, LCTT, Chỉ số tài chính)",
                LatestRevenue = target?.NetRevenue,
                LatestProfit = target?.ProfitAfterTax,
                LatestAssets = target?.TotalAssets,
                Roe = roe,
                Roa = roa,
                NetMargin = netMargin,
                DebtToEquity = debtToEquity,
                HasExcel = existingExcels.Contains(Path.GetFileName(excelPath)),
                HasQuyExcel = g.Any(x => x.Quarter > 0),
                HasNamExcel = g.Any(x => x.Quarter == 0),
                QuyExcelPath = quyFile,
                NamExcelPath = namFile,
                ExcelPath = excelPath
            });
        }
        return output;
    }

    private async Task LoadDigitalizedTickersSummaryAsync()
    {
        int version = ++_summaryVersion;
        string[] tickers = _tickers.ToArray();
        try
        {
            var (all, q, y) = await Task.Run(async () =>
            {
                var items = await BinaryStorage.GetOrLoadMarketSummaryAsync(_storage, _database);
                var metaCompanies = SymbolUniverse.ToCompanies(tickers, _storage).ToDictionary(c => c.Ticker, StringComparer.OrdinalIgnoreCase);

                var tickerSet = tickers.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var scopedItems = items.Where(x => tickerSet.Contains(x.Ticker)).ToList();
                var known = scopedItems.Select(x => x.Ticker).ToHashSet(StringComparer.OrdinalIgnoreCase);
                scopedItems.AddRange(tickers.Where(t => !known.Contains(t)).Select(t => new MarketSummaryItem { Ticker = t }));
                var groups = scopedItems.GroupBy(i => i.Ticker, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key).ToList();

                var allSummaries = BuildTickerSummaries(groups, metaCompanies, "all");
                var qSummaries = BuildTickerSummaries(groups, metaCompanies, "quarter");
                var ySummaries = BuildTickerSummaries(groups, metaCompanies, "year");
                return (allSummaries, qSummaries, ySummaries);
            });
            if (version != _summaryVersion) return;
            _tickersSummaryAll = all;
            _tickersSummaryQuarter = q;
            _tickersSummaryYear = y;
            _allDigitalizedTickers = _tickersSummaryAll;
            UpdateRecordViews();

            if (TxtDigitalizedStats != null)
            {
                int totalPeriods = _allDigitalizedTickers.Sum(x => x.PeriodCount);
                TxtDigitalizedStats.Text = $"Theo dõi {_allDigitalizedTickers.Count:N0} mã; {_allDigitalizedTickers.Count(x => x.PeriodCount > 0):N0} mã có dữ liệu / {totalPeriods:N0} kỳ BCTC (8 quý & 5 năm từ CafeF đầy đủ 4 sheet)";
            }
        }
        catch (Exception ex)
        {
            Log($"[Lỗi nạp tổng hợp mã số hóa] {ex.Message}");
        }
    }

    private async void BtnSelectDigitalizedTicker_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DigitalizedTickerSummary row }) return;
        SelectTickerInCombo(row.Ticker);
        await LoadTickerAsync(row.Ticker);
        NavStatements.IsChecked = true;
    }

    /// <summary>Click vào dòng bảng → đồng bộ mã, KPI card và thông tin công ty lên trên.</summary>
    private async void GridDigitalizedTickers_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GridDigitalizedTickers.SelectedItem is not DigitalizedTickerSummary row) return;
        // Tránh load lại nếu đang xem đúng mã này rồi
        if (string.Equals(SelectedTicker, row.Ticker, StringComparison.OrdinalIgnoreCase)) return;
        SelectTickerInCombo(row.Ticker);
        await LoadTickerAsync(row.Ticker);
    }

    private async void BtnOpenQuyExcel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DigitalizedTickerSummary row }) await OpenSeriesFileAsync(row.Ticker, quarterly: true);
    }
    private async void BtnOpenNamExcel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DigitalizedTickerSummary row }) await OpenSeriesFileAsync(row.Ticker, quarterly: false);
    }
    private async Task OpenSeriesFileAsync(string ticker, bool quarterly)
    {
        try
        {
            string path = Path.Combine(quarterly ? _storage.ExtractedQuarterlyDirectory : _storage.ExtractedAnnualDirectory, $"{ticker}_BCTC_Theo{(quarterly ? "Quy" : "Nam")}.xlsx");
            var batch = await _database.GetReportBatchAsync(ticker, pdfOnly: false);
            if (quarterly) await DataExporter.ExportQuarterlySeriesWorkbookAsync(ticker, batch, path);
            else await DataExporter.ExportAnnualSeriesWorkbookAsync(ticker, batch, path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { SetStatus("Không xuất/mở được Excel: " + ex.Message); Log(TxtStatus.Text); }
    }

    private async void BtnOpenTickerExcel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DigitalizedTickerSummary row })
            await ExportAndOpenTickerExcelAsync(row.Ticker);
    }

    private async Task ExportAndOpenTickerExcelAsync(string ticker)
    {
        try
        {
            var batch = await _database.GetReportBatchAsync(ticker, pdfOnly: false);
            if (batch.PeriodCount == 0)
            {
                MessageBox.Show($"Mã {ticker} chưa có dữ liệu bảng BCTC đã lưu để xuất Excel.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string path = _storage.GetTickerAllPeriodsWorkbookPath(ticker);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            SetStatus($"Đang tạo và mở file Excel cho {ticker}...");
            await DataExporter.ExportPeriodSeriesWorkbookAsync(ticker, batch, path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            SetStatus($"Đã mở Excel: {Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            Log($"[Lỗi mở Excel {ticker}] {ex.Message}");
            MessageBox.Show($"Không thể mở file Excel {ticker}: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void BtnRefreshDigitalizedList_Click(object sender, RoutedEventArgs e)
    {
        await LoadDigitalizedTickersSummaryAsync();
        SetStatus("Đã làm mới danh sách mã đã số hóa.");
    }

    private void UpdateRecordViews()
    {
        if (!IsLoaded) return;
        if (GridPeriods == null || GridLate == null || DashboardRecords == null || RecordPrev == null
            || RecordNext == null || TxtRecordCount == null || TxtRecordPage == null || RecordSearch == null || RecordPageSize == null) return;
        string query = RecordSearch.Text?.Trim() ?? "";
        bool quarterly = RecordsQuarter?.IsChecked == true;
        bool annual = RecordsYear?.IsChecked == true;
        int pageSize = RecordPageSize.SelectedItem is ComboBoxItem option && int.TryParse(option.Tag?.ToString(), out int size) ? size : 20;
        if ((RecordPageSize.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "all")
            pageSize = Math.Max(1, Math.Max(_allDigitalizedTickers.Count, Math.Max(_acquisitionRows.Count, Math.Max(_lateRows.Count, _periodRows.Count))));
        bool Match(string text) => query.Length == 0 || text.Contains(query, StringComparison.OrdinalIgnoreCase);
        int total;

        if (DashboardRecords.SelectedIndex == 0)
        {
            var sourceList = quarterly ? _tickersSummaryQuarter : annual ? _tickersSummaryYear : _tickersSummaryAll;
            if (sourceList.Count == 0 && _allDigitalizedTickers.Count > 0) sourceList = _allDigitalizedTickers;
            var rows = sourceList.Where(r => Match($"{r.Ticker} {r.CompanyName} {r.Exchange} {r.Industry}")).ToList();
            total = rows.Count;
            _recordPage = Math.Clamp(_recordPage, 0, Math.Max(0, (total - 1) / pageSize));
            if (GridDigitalizedTickers != null)
                GridDigitalizedTickers.ItemsSource = rows.Skip(_recordPage * pageSize).Take(pageSize).ToList();
            string scopeText = quarterly ? "theo quý gần nhất" : annual ? "theo năm gần nhất" : "kỳ gần nhất";
            TxtRecordCount.Text = $"Tổng số: {total:N0} doanh nghiệp đã số hóa ({scopeText})";
        }
        else if (DashboardRecords.SelectedIndex == 3)
        {
            var rows = _acquisitionRows.Values.Where(r => (!quarterly || r.Quarter > 0) && (!annual || r.Quarter == 0)
                && Match($"{r.Ticker} {r.Period} {r.Status} {r.Detail}")).OrderBy(r => r.Ticker)
                .ThenByDescending(r => new ReportPeriod(r.Year, r.Quarter).SortKey).ToList();
            total = rows.Count;
            _recordPage = Math.Clamp(_recordPage, 0, Math.Max(0, (total - 1) / pageSize));
            GridAcquisition.ItemsSource = rows.Skip(_recordPage * pageSize).Take(pageSize).ToList();
            TxtRecordCount.Text = $"{total:N0} kỳ trong lượt cập nhật; xem trạng thái từng kỳ, không dùng số 0 cho báo cáo thiếu";
        }
        else if (DashboardRecords.SelectedIndex == 2)
        {
            var rows = _lateRows.Where(r => (!quarterly || r.Quarter > 0) && (!annual || r.Quarter == 0)
                && Match($"{r.Ticker} {r.Expected} {r.Status} {r.Detail}")).ToList();
            total = rows.Count;
            _recordPage = Math.Clamp(_recordPage, 0, Math.Max(0, (total - 1) / pageSize));
            GridLate.ItemsSource = rows.Skip(_recordPage * pageSize).Take(pageSize).ToList();
            TxtLateEmptyTitle.Text = _lateScanCompleted
                ? _lateRows.Count > 0 ? "Không có báo cáo khớp bộ lọc" : "Không có báo cáo còn thiếu trong kỳ rà soát"
                : "Chưa có kết quả rà soát";
            TxtRecordCount.Text = $"Tổng số: {total:N0} báo cáo còn thiếu";
        }
        else
        {
            var rows = _periodRows.Where(r => (!quarterly || r.Kind == "Quý") && (!annual || r.Kind == "Năm")
                && Match($"{r.Period} {r.Kind} {SelectedTicker}")).ToList();
            total = rows.Count;
            _recordPage = Math.Clamp(_recordPage, 0, Math.Max(0, (total - 1) / pageSize));
            GridPeriods.ItemsSource = rows.Skip(_recordPage * pageSize).Take(pageSize).ToList();
            TxtRecordCount.Text = $"Tổng số: {total:N0} báo cáo của {SelectedTicker}";
        }

        int pages = Math.Max(1, (total + pageSize - 1) / pageSize);
        TxtRecordPage.Text = $"{_recordPage + 1} / {pages}";
        RecordPrev.IsEnabled = _recordPage > 0;
        RecordNext.IsEnabled = _recordPage + 1 < pages;
    }

    private void RadRatioKind_Checked(object sender, RoutedEventArgs e)
    {
        if (_currentBatch == null) return;
        PopulateRatios(_currentBatch, quarterly: RadRatioQuarter.IsChecked == true);
    }

    private void PopulateRatios(ReportBatch batch, bool quarterly)
    {
        var periods = _currentSummaryRows.Where(m => (m.Quarter > 0) == quarterly).ToList();
        var metrics = new Dictionary<string, IReadOnlyDictionary<string, decimal?>>();
        foreach (var item in periods)
        {
            var prior = _currentSummaryRows.FirstOrDefault(m => m.Year == item.Year - 1 && m.Quarter == item.Quarter);
            metrics[item.PeriodLabel] = FinancialRatioCalculator.ComputeSummary(item, prior);
        }
        var rows = new List<RatioRowModel>();
        foreach (var definition in FinancialRatioCalculator.SummaryDefinitions.Where(d => IncludeRatio(d.Key)))
        {
            var row = new RatioRowModel { Group = definition.Unit == "%" ? "Tỷ lệ" : "Hệ số", Name = definition.Label, Benchmark = definition.Unit };
            foreach (var period in periods)
            {
                var value = metrics[period.PeriodLabel][definition.Key];
                row.Values[period.PeriodLabel] = value?.ToString(definition.Unit == "%" ? "P2" : "N2", CultureInfo.GetCultureInfo("vi-VN")) ?? "-";
            }
            rows.Add(row);
        }
        var sectorValues = periods.ToDictionary(p => p.PeriodLabel, p => SectorFinancialAnalyzer.Evaluate(p,
            _currentSummaryRows.FirstOrDefault(m => m.Year == p.Year - 1 && m.Quarter == p.Quarter), _currentSummaryRows));
        foreach (var definition in sectorValues.Values.SelectMany(v => v).Where(m => !FinancialRatioCalculator.SummaryDefinitions.Any(d => d.Key == m.Key)).DistinctBy(m => m.Key))
        {
            var row = new RatioRowModel { Group = definition.Group, Name = definition.Label, Benchmark = definition.Unit };
            foreach (var period in periods)
                row.Values[period.PeriodLabel] = sectorValues[period.PeriodLabel].FirstOrDefault(m => m.Key == definition.Key)?.Value?.ToString(definition.Unit == "%" ? "P2" : "N2", CultureInfo.GetCultureInfo("vi-VN")) ?? "-";
            rows.Add(row);
        }
        GridRatios.Columns.Clear(); GridRatios.FrozenColumnCount = 2;
        GridRatios.Columns.Add(new DataGridTextColumn { Header = "Chỉ số tài chính", Binding = new System.Windows.Data.Binding(nameof(RatioRowModel.Name)), Width = 265 });
        GridRatios.Columns.Add(new DataGridTextColumn { Header = "ĐVT", Binding = new System.Windows.Data.Binding(nameof(RatioRowModel.Benchmark)), Width = 70 });
        foreach (var period in periods)
            GridRatios.Columns.Add(new DataGridTextColumn { Header = period.PeriodLabel, Binding = new System.Windows.Data.Binding($"Values[{period.PeriodLabel}]"), Width = 135, ElementStyle = (Style)FindResource("NumericCell") });
        GridRatios.ItemsSource = periods.Count == 0 ? null : rows;
    }

    // ================= NỘP CHẬM / NỘP BÙ =================

    private async Task RefreshLateFilingsAsync()
    {
        var lags = await _downloader.DetectLateFilingsAsync(FilingCalendar.VietnamNow);
        _lateRows = lags.Select(l => new LateRowModel
        {
            Ticker = l.Ticker,
            Expected = l.ExpectedPeriod.Label,
            Quarter = l.ExpectedPeriod.Quarter,
            Deadline = l.Deadline.ToString("dd/MM/yyyy"),
            Status = l.Status,
            DaysLate = l.DaysLate > 0 ? $"{l.DaysLate} ngày" : "-",
            Detail = l.Detail
        }).ToList();
        _lateScanCompleted = true;
        UpdateRecordViews();

        // Chỉ cập nhật bảng báo cáo chậm, không spam vào nhật ký hoạt động
    }

    // ================= SỐ HÓA PDF =================

    private void BtnBrowsePdf_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Báo cáo tài chính (*.pdf)|*.pdf|Tất cả tệp (*.*)|*.*",
            Title = "Chọn tệp PDF BCTC",
            InitialDirectory = Directory.Exists(_storage.DownloadsDirectory) ? _storage.DownloadsDirectory : null
        };

        if (dialog.ShowDialog() == true)
        {
            TxtPdfPath.Text = dialog.FileName;
            SetStatus("Đã chọn PDF. Bấm Số hóa PDF đã chọn để bắt đầu.");
        }
    }

    private async void BtnDigitalizePdf_Click(object sender, RoutedEventArgs e)
    {
        string path = TxtPdfPath.Text.Trim();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            MessageBox.Show("Vui lòng chọn tệp PDF hợp lệ trước khi số hóa.", "Thiếu tệp", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await DigitalizeSingleAsync(path);
    }

    private async Task DigitalizeSingleAsync(string path)
    {
        if (_isBusy) { SetStatus("Đang có tác vụ; chờ hoàn tất trước khi số hóa PDF khác."); return; }
        _isBusy = true; SetBusy(true);
        _downloadCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            SetStatus($"Đang số hóa {Path.GetFileName(path)}…");
            var result = await _digitalizer.DigitalizeFileAsync(path, _downloadCts.Token);
            Log($"[Số hóa PDF] {result.Message}"); SetStatus(result.Message);
            _selectedPdfDocument = result.Document ?? await _database.GetFinancialDocumentAsync(result.Ticker, sourceFile: Path.GetFullPath(path));
            if (result.IsCached)
            {
                TxtDocType.Text = "Đã xử lý; không đọc lại PDF";
                return;
            }
            TxtDetectedTicker.Text = result.Ticker.Length == 0 ? "---" : result.Ticker;
            TxtDetectedYear.Text = result.Period.Year > 0 ? result.Period.Label : "Chưa xác minh";
            TxtTotalPages.Text = result.TotalPages.ToString();
            TxtDocType.Text = result.IsOcrDerived ? "OCR — cần xác minh từng ô" : result.IsScanned ? "Bản scan — OCR chưa khả dụng" : "PDF có lớp văn bản";
            bool balanced = result.AuditReport?.Status == Core.Domain.IntegrityStatus.Balanced;
            BorderAuditVerdict.Background = new SolidColorBrush(balanced ? Color.FromRgb(237, 246, 241) : Color.FromRgb(252, 239, 241));
            TxtAuditStatus.Text = result.AuditReport?.Status switch
            {
                Core.Domain.IntegrityStatus.Balanced => "✔ Các phép đối chiếu thực hiện được cân đối",
                Core.Domain.IntegrityStatus.ImbalanceWarning => "⚠ Chênh lệch làm tròn",
                Core.Domain.IntegrityStatus.CriticalDiscrepancy => "✖ Sai lệch cần đối chiếu",
                _ => "Chưa đủ dữ liệu xác minh"
            };
            TxtAuditDetail.Text = result.Completeness?.Status ?? result.Message;
            GridPdfItems.ItemsSource = result.BalanceSheet != null ? BuildRows(StandardBctcMapper.MapBalanceSheetRows(result.BalanceSheet))
                : result.IncomeStatement != null ? BuildRows(StandardBctcMapper.MapIncomeStatementRows(result.IncomeStatement))
                : result.CashFlowStatement != null ? BuildRows(StandardBctcMapper.MapCashFlowRows(result.CashFlowStatement)) : null;
            BuildFixedSeriesColumns(GridPdfItems, 360);
            if (result.IsDigitalized)
            {
                await _digitalizer.RefreshMasterWorkbookAsync(_downloadCts.Token);
                await RefreshAfterDigitalizeAsync(result.Ticker);
            }
        }
        catch (OperationCanceledException) when (_downloadCts.IsCancellationRequested) { SetStatus("Đã dừng số hóa PDF."); }
        catch (Exception ex) { Log($"[Lỗi số hóa PDF] {ex.Message}"); }
        finally { _downloadCts.Dispose(); _downloadCts = null; _isBusy = false; SetBusy(false); }
    }

    private async void BtnDigitalizeFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) { SetStatus("Đang có tác vụ chạy. Bấm Dừng hoặc chờ hoàn tất trước khi quét thư mục."); return; }
        _isBusy = true; SetBusy(true);
        _downloadCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            var progress = new Progress<(int Processed, string Status)>(p => { TxtFolderScanSummary.Text = p.Status; SetStatus(p.Status); _ = RefreshDigitizationProgressAsync(); });
            var result = await Task.Run(() => _digitalizer.ProcessAllDownloadsAsync(_downloadCts.Token, progress: progress));
            Log($"[Số hóa thư mục] {result.Message}");
            foreach (string warning in result.Warnings.Take(10)) Log(warning);
            SetStatus(result.Message); TxtFolderScanSummary.Text = result.Message;
            await RefreshAfterDigitalizeAsync(SelectedTicker);
        }
        catch (OperationCanceledException) when (_downloadCts.IsCancellationRequested)
        { SetStatus("Đã dừng số hóa. Các tệp hoàn tất đã lưu; lần sau sẽ chạy tiếp."); }
        catch (Exception ex) { Log($"[Lỗi số hóa thư mục] {ex.Message}"); }
        finally { _downloadCts.Dispose(); _downloadCts = null; _isBusy = false; SetBusy(false); }
    }

    private DateTime _lastProgressRefresh;
    private bool _progressRefreshBusy;
    private async Task RefreshDigitizationProgressAsync()
    {
        if (_progressRefreshBusy || DateTime.UtcNow - _lastProgressRefresh < TimeSpan.FromSeconds(20)) return;
        _progressRefreshBusy = true; _lastProgressRefresh = DateTime.UtcNow;
        try
        {
            string ticker = SelectedTicker;
            string? period = CboPeriod.SelectedItem as string;
            await LoadDigitalizedTickersSummaryAsync();
            if (!string.IsNullOrEmpty(ticker) && ticker == SelectedTicker)
            {
                await LoadTickerAsync(ticker);
                if (ticker == SelectedTicker && period != null && CboPeriod.Items.Contains(period)) CboPeriod.SelectedItem = period;
            }
        }
        catch (Exception ex) { Log("[Cập nhật tiến độ] " + ex.Message); }
        finally { _progressRefreshBusy = false; }
    }

    private async Task RefreshAfterDigitalizeAsync(string ticker)
    {
        _growthLoaded = false;
        await RefreshWatchlistStatsAsync();
        await LoadDigitalizedTickersSummaryAsync();
        if (!string.IsNullOrEmpty(ticker)) await LoadTickerAsync(ticker);
        await RefreshResearchIfVisibleAsync();
    }

    private readonly HashSet<string> _referenceWindows = new(StringComparer.OrdinalIgnoreCase);
    private async void ReferenceSources_Click(object sender, RoutedEventArgs e)
    {
        UtilitiesToggle.IsChecked = false;
        string ticker = SelectedTicker;
        if (ticker.Length == 0) { SetStatus("Chọn mã trước khi đối chiếu nguồn."); return; }
        if (!_referenceWindows.Add(ticker)) { SetStatus($"Cửa sổ đối chiếu {ticker} đã mở."); return; }
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var panel = new DockPanel { Margin = new(16) };
        var note = new TextBlock { Text = $"Đang kết nối SSI / VCI / VNDIRECT cho {ticker}… OCR tiếp tục chạy độc lập.",
            TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 14) };
        DockPanel.SetDock(note, Dock.Top); panel.Children.Add(note);
        var grid = new DataGrid { AutoGenerateColumns = true, IsReadOnly = true, CanUserAddRows = false };
        panel.Children.Add(grid);
        var window = new Window { Owner = this, Title = ticker + " — Nguồn đối chiếu", Width = 1150, Height = 700,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel };
        window.Closed += (_, _) => { cancel.Cancel(); cancel.Dispose(); _referenceWindows.Remove(ticker); };
        window.Show();
        try
        {
            var result = await Task.Run(() => new SupplementalSourceClient(_reportHttp, _storage).ReconcileAsync(ticker, _database, cancel.Token));
            if (cancel.IsCancellationRequested) return;
            foreach (string message in result.Messages) Log(message);
            note.Text = string.Join("\n", result.Messages) + "\n" + result.WorkbookPath;
            grid.ItemsSource = result.References;
            await _digitalizer.RefreshSupplementedPeriodExportsAsync(ticker, cancel.Token);
            await _digitalizer.RefreshMasterWorkbookAsync(cancel.Token);
            await RefreshAfterDigitalizeAsync(ticker);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) { note.Text = "Không hoàn tất đối chiếu: " + ex.Message; Log(note.Text); }
    }

    private async void RepairPages_Click(object sender, RoutedEventArgs e)
    {
        UtilitiesToggle.IsChecked = false;
        if (_isBusy) { SetStatus("Dừng lượt số hóa hiện tại trước khi sửa trang OCR."); return; }
        string path = TxtPdfPath.Text.Trim();
        if (!File.Exists(path) && CboPeriod.SelectedItem is string periodLabel)
        {
            var item = _currentSummaryRows.FirstOrDefault(x => x.PeriodLabel == periodLabel);
            if (item != null) path = (await _database.GetPreferredPdfAsync(SelectedTicker, new(item.Year, item.Quarter))).Source;
        }
        if (!File.Exists(path)) { SetStatus("Chọn PDF gốc ở mục Số hóa PDF để sửa trang; không cần chọn lại cả thư mục."); return; }
        var input = new TextBox { Margin = new(0, 12, 0, 12) };
        var accept = new Button { Content = "Đọc lại các trang này", Padding = new(12, 6, 12, 6) };
        var panel = new StackPanel { Margin = new(20) };
        panel.Children.Add(new TextBlock { Text = "Nhập số trang vật lý trong PDF, cách nhau bằng dấu phẩy (ví dụ 6,7).\nCác trang đã lưu khác được giữ nguyên.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(input); panel.Children.Add(accept);
        var dialog = new Window { Owner = this, Title = "Sửa trang — " + Path.GetFileName(path), Width = 540, Height = 220,
            Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        HashSet<int> pages = [];
        accept.Click += (_, _) =>
        {
            var tokens = input.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0 || tokens.Any(x => !int.TryParse(x, out int n) || n < 1 || n > 10000))
            { MessageBox.Show(dialog, "Nhập số trang hợp lệ, ví dụ 6,7."); return; }
            pages = tokens.Select(int.Parse).ToHashSet(); dialog.DialogResult = true;
        };
        if (dialog.ShowDialog() != true) return;
        _isBusy = true; SetBusy(true);
        _downloadCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            var result = await Task.Run(() => _digitalizer.RepairPagesAsync(path, pages, _downloadCts.Token));
            Log(result.Message);
            await _digitalizer.RefreshMasterWorkbookAsync(_downloadCts.Token);
            await RefreshAfterDigitalizeAsync(result.Ticker);
        }
        catch (OperationCanceledException) { SetStatus("Đã dừng sửa trang; checkpoint đã lưu được giữ lại."); }
        catch (Exception ex) { Log("[Sửa trang OCR] " + ex.Message); }
        finally { _downloadCts.Dispose(); _downloadCts = null; _isBusy = false; SetBusy(false); }
    }

    private async void ManualEntry_Click(object sender, RoutedEventArgs e)
    {
        string ticker = SelectedTicker;
        if (string.IsNullOrWhiteSpace(ticker) || _isBusy)
        { SetStatus("Chọn một mã và chờ tác vụ hiện tại kết thúc trước khi bổ sung BCTC."); return; }
        var selected = _currentSummaryRows.FirstOrDefault(m => m.PeriodLabel == CboPeriod.SelectedItem as string);
        await EditFinancialDataAsync(ticker, selected?.Year ?? _researchYear, selected?.Quarter ?? 0, this);
    }

    private async Task<bool> EditFinancialDataAsync(string ticker, int year, int quarter, Window owner)
    {
        if (_isBusy) { SetStatus("Chờ tác vụ dữ liệu hoàn tất trước khi chỉnh sửa."); return false; }
        var dialog = new ManualFinancialEntryWindow(_database, ticker, year, quarter) { Owner = owner };
        _isBusy = true; SetBusy(true);
        bool accepted;
        try { accepted = dialog.ShowDialog() == true && dialog.Saved; }
        catch (Exception ex) { _isBusy = false; SetBusy(false); SetStatus("Không mở được nhập tay: " + ex.Message); Log(TxtStatus.Text); return false; }
        if (!accepted) { _isBusy = false; SetBusy(false); return false; }
        try
        {
            var period = new ReportPeriod(dialog.SelectedYear, dialog.SelectedQuarter);
            using var periodLease = await _digitalizer.LockPeriodAsync(ticker, period, _lifetime.Token);
            string basisStamp = await _database.GetPeriodStampAsync(ticker, period);
            var batch = await _database.GetReportBatchAsync(ticker);
            var bs = batch.BalanceSheets.FirstOrDefault(x => x.Year == dialog.SelectedYear && x.Quarter == dialog.SelectedQuarter);
            var income = batch.IncomeStatements.FirstOrDefault(x => x.Year == dialog.SelectedYear && x.Quarter == dialog.SelectedQuarter);
            var cash = batch.CashFlows.FirstOrDefault(x => x.Year == dialog.SelectedYear && x.Quarter == dialog.SelectedQuarter);
            string folder = _storage.GetTickerExportsDirectory(ticker, !period.IsAnnual); Directory.CreateDirectory(folder);
            string workbook = Path.Combine(folder, $"{ticker}_BCTC_{period.FileSuffix}.xlsx");
            string snapshot = Path.Combine(folder, $"{ticker}_BCTC_{period.FileSuffix}.bo-sung.json");
            var reports = await _database.GetMarketSummaryItemsAsync(ticker: ticker);
            var current = reports.FirstOrDefault(x => x.Year == period.Year && x.Quarter == period.Quarter);
            var prior = reports.FirstOrDefault(x => x.Year == period.Year - 1 && x.Quarter == period.Quarter);
            await Task.Run(async () =>
            {
                var sourcePages = await _digitalizer.ReadSavedSourcePagesAsync(ticker, period, current, _lifetime.Token);
                var opinion = await _database.GetAuditorOpinionAsync(ticker, period.Year, period.Quarter);
                var audit = VnFinanceExtractor.Core.Validation.AccountingValidator.Audit(bs, income, cash);
                await _database.SaveAuditReportAsync(audit);
                await DataExporter.ExportTickerWorkbookAsync(ticker, period.Year, bs, income, cash, null, opinion, audit, workbook, current, prior, sourcePages, await _database.GetFinancialDocumentAsync(ticker, period.Year, period.Quarter));
                await DataExporter.ExportToJsonAsync(new { BalanceSheet = bs, IncomeStatement = income, CashFlow = cash, Sources = await _database.GetSupplementsAsync(ticker) }, snapshot);
                var quality = VnFinanceExtractor.Core.Validation.ExtractionCompleteness.Assess(bs, income, cash);
                await _database.SaveDigitalizationArchiveAsync("MANUAL:" + ticker + ":" + period.Code, ticker, period, quality.IsComplete, workbook, snapshot, "manual-v2", basisStamp);
            });
            bool synced = await _digitalizer.RefreshMasterWorkbookAsync(_lifetime.Token);
            await RefreshAfterDigitalizeAsync(ticker);
            SetStatus(synced ? "Đã lưu nhập tay, tính lại chỉ số và đồng bộ file tổng hợp lên Desktop/VnFinance." : "Đã lưu nhập tay; file tổng hợp/Desktop đang khóa hoặc chưa ghi được. Sẽ thử đồng bộ lại.");
            Log($"[Nhập tay] {ticker} {period.Label}; nguồn từng ô và lịch sử chỉnh sửa được lưu trong SQLite.");
        }
        catch (Exception ex) { Log($"[Đồng bộ nhập tay] Dữ liệu nhập đã lưu; xuất file chưa hoàn tất: {ex.Message}"); }
        finally { _isBusy = false; SetBusy(false); }
        return accepted;
    }

    private void CreateDesktopShortcut_Click(object sender, RoutedEventArgs e)
    {
        UtilitiesToggle.IsChecked = false;
        try { string shortcut = DesktopShortcutService.Create(); SetStatus("Đã tạo shortcut: " + shortcut); Log(TxtStatus.Text); }
        catch (Exception ex) { SetStatus("Không tạo được shortcut Desktop: " + ex.Message); Log(TxtStatus.Text); }
    }

    // ================= XUẤT DỮ LIỆU =================

    private string ExportTicker => CboExportTicker.SelectedItem as string ?? SelectedTicker;

    private async void BtnExportExcel_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string ticker = ExportTicker;
            var batch = await _database.GetReportBatchAsync(ticker);
            if (batch.PeriodCount == 0)
            {
                SetStatus($"Mã {ticker} chưa có dữ liệu để xuất Excel."); Log(TxtStatus.Text);
                return;
            }

            string path = _storage.GetTickerAllPeriodsWorkbookPath(ticker);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await DataExporter.ExportPeriodSeriesWorkbookAsync(ticker, batch, path);
            Log($"[Xuất Excel] {path}");
            SetStatus($"Đã xuất Excel: {path}");
        }
        catch (Exception ex)
        {
            SetStatus("Không xuất được Excel: " + ex.Message); Log(TxtStatus.Text);
        }
    }

    private async void BtnExportCsv_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string ticker = ExportTicker;
            var batch = await _database.GetReportBatchAsync(ticker);
            if (batch.PeriodCount == 0)
            {
                SetStatus($"Mã {ticker} chưa có dữ liệu để xuất CSV."); Log(TxtStatus.Text);
                return;
            }

            string dir = _storage.GetTickerExportsDirectory(ticker, batch.BalanceSheets.Any(b => b.Quarter > 0));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"{ticker}_BCTC_ChuoiKy.csv");
            await DataExporter.ExportTickerSeriesCsvAsync(ticker, batch, path);
            Log($"[Xuất CSV] {path}");
            SetStatus($"Đã xuất CSV: {path}");
        }
        catch (Exception ex)
        {
            SetStatus("Không xuất được CSV: " + ex.Message); Log(TxtStatus.Text);
        }
    }

    private async void BtnExportJson_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string ticker = ExportTicker;
            var batch = await _database.GetReportBatchAsync(ticker);
            if (batch.PeriodCount == 0)
            {
                SetStatus($"Mã {ticker} chưa có dữ liệu để xuất JSON."); Log(TxtStatus.Text);
                return;
            }

            string dir = _storage.GetTickerExportsDirectory(ticker, batch.BalanceSheets.Any(b => b.Quarter > 0));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"{ticker}_BCTC_Dataset.json");
            await DataExporter.ExportTickerBatchJsonAsync(batch, path);
            Log($"[Xuất JSON] {path}");
            SetStatus($"Đã xuất JSON: {path}");
        }
        catch (Exception ex)
        {
            SetStatus("Không xuất được JSON: " + ex.Message); Log(TxtStatus.Text);
        }
    }

    private async void BtnExportAll_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SetStatus("Đang cập nhật Excel tổng hợp…");
            if (!await _digitalizer.RefreshMasterWorkbookAsync(_lifetime.Token))
            { SetStatus("Chưa ghi được Excel tổng hợp. Đóng file đang mở để phần mềm thử lại; dữ liệu SQLite vẫn giữ nguyên."); return; }
            string path = Path.Combine(_storage.ExtractedDirectory, "BCTC_TongHop_ToanDanhMuc.xlsx");
            if (!File.Exists(path)) { SetStatus("Chưa có file tổng hợp. Hãy số hóa hoặc bổ sung BCTC trước."); return; }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            SetStatus("Đã cập nhật và mở Excel tổng hợp; bản Desktop được đồng bộ cùng lượt.");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { SetStatus("Không mở được Excel tổng hợp: " + ex.Message); Log(TxtStatus.Text); }
    }

    private async Task RefreshWatchlistStatsAsync()
    {
        var stats = await _database.GetStatsAsync();
        int periods = stats.GetValueOrDefault("balance_sheets");
        TxtDbInfo.Text = $"{periods:N0} kỳ báo cáo";
        await RefreshDownloadStatsAsync();
    }

    /// <summary>Cập nhật thống kê doanh nghiệp/kỳ dữ liệu bảng khi ở trạng thái nghỉ.</summary>
    private async Task RefreshDownloadStatsAsync()
    {
        try
        {
            if (TxtDownloadStats == null) return;
            // Chỉ cập nhật khi không đang trong tiến trình tải (đang tải thì progress handler tự cập nhật)
            if (_isBusy) return;
            await Task.CompletedTask;
            int periods = _allDigitalizedTickers.Sum(x => x.PeriodCount);
            int savedTickers = _allDigitalizedTickers.Count(x => x.PeriodCount > 0);
            int totalUniverse = _tickers.Count > 0 ? _tickers.Count : savedTickers;
            TxtDownloadStats.Text = $"Đã lưu bảng {savedTickers}/{totalUniverse} mã · {periods:N0} kỳ BCTC";
        }
        catch { /* Không chặn UI */ }
    }

    private async Task RefreshJobsAsync()
    {
        var jobs = await _database.GetRecentSyncJobsAsync(20);
        GridJobs.ItemsSource = new ObservableCollection<JobRowModel>(jobs.Select(j => new JobRowModel
        {
            Preset = j.Preset,
            Mode = j.Mode,
            Tickers = j.TickerCount.ToString("N0"),
            Periods = j.PeriodsSaved.ToString("N0"),
            Result = $"{j.FinishedAt ?? j.StartedAt} · {j.Result}"
        }));
    }

    private void RefreshStorageSizeInfo()
    {
        try
        {
            long pdfBytes = 0;
            int pdfCount = 0;
            if (Directory.Exists(_storage.DownloadsDirectory))
            {
                var files = Directory.EnumerateFiles(_storage.DownloadsDirectory, "*.pdf", SearchOption.AllDirectories);
                foreach (var f in files)
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        pdfBytes += fi.Length;
                        pdfCount++;
                    }
                    catch { }
                }
            }

            long dbBytes = 0;
            if (File.Exists(_storage.DatabasePath))
            {
                try { dbBytes = new FileInfo(_storage.DatabasePath).Length; }
                catch { }
            }
            if (Directory.Exists(_storage.ExtractedDirectory))
            {
                var xlsxFiles = Directory.EnumerateFiles(_storage.ExtractedDirectory, "*.xlsx", SearchOption.AllDirectories);
                foreach (var f in xlsxFiles)
                {
                    try { dbBytes += new FileInfo(f).Length; }
                    catch { }
                }
            }

            double pdfMb = Math.Round((double)pdfBytes / (1024 * 1024), 1);
            double dbMb = Math.Round((double)dbBytes / (1024 * 1024), 2);

            string pdfStr = pdfMb >= 1024 ? $"{pdfMb / 1024:N2} GB" : $"{pdfMb:N1} MB";
            string dbStr = dbMb >= 1024 ? $"{dbMb / 1024:N2} GB" : $"{dbMb:N1} MB";

            if (TxtStorageSize != null) TxtStorageSize.Text = $"PDF: {pdfStr} | DB: {dbStr}";
            if (TxtPanelPdfSize != null) TxtPanelPdfSize.Text = $"{pdfStr} ({pdfCount:N0} tệp PDF)";
            if (TxtPanelDbSize != null) TxtPanelDbSize.Text = $"{dbStr}";

            if (TxtPanelSavings != null)
            {
                if (pdfBytes > 0)
                {
                    double pct = Math.Round((1.0 - (double)dbBytes / (pdfBytes + dbBytes)) * 100, 1);
                    TxtPanelSavings.Text = $"~{pct}%";
                }
                else
                {
                    TxtPanelSavings.Text = "Đã dọn dẹp";
                }
            }
        }
        catch { }
    }

    private async void BtnCleanDownloads_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) { SetStatus("Dừng tác vụ đang chạy trước khi dọn PDF."); return; }
        _isBusy = true; SetBusy(true);
        try
        {
            var eligible = await _database.GetDeletablePdfSourcesAsync();
            var files = _storage.EnumeratePdfFiles().Where(p => eligible.ContainsKey(Path.GetFullPath(p))).ToList();
            if (ChkKeepRecentPdfs?.IsChecked == true)
            {
                var keep = files.Select(path => { var m = new PdfExtractionResult(); PdfFinancialParser.DetectMetadataFromFileName(path, m); return (Path: path, Meta: m); })
                    .Where(x => x.Meta.DetectedQuarter > 0).GroupBy(x => x.Meta.DetectedTicker)
                    .SelectMany(g => g.OrderByDescending(x => new ReportPeriod(x.Meta.DetectedYear, x.Meta.DetectedQuarter).SortKey).Take(4))
                    .Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                files.RemoveAll(keep.Contains);
            }
            if (files.Count == 0) { MessageBox.Show(this, "Chưa có PDF đủ điều kiện dọn: phải số hóa đầy đủ, xác minh và có workbook/JSON tương ứng. Các file thiếu hoặc OCR chờ xác minh được giữ lại.", "Dọn PDF"); return; }
            if (MessageBox.Show(this, $"Dọn {files.Count} PDF có bản số hóa đủ điều kiện? Nội dung file sẽ được kiểm tra khớp SHA-256 trong snapshot trước khi xóa. File thiếu dữ liệu được giữ lại.",
                "Xác nhận dọn PDF", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            int deleted = 0, skipped = 0;
            foreach (var path in files)
            {
                try
                {
                    using var snapshot = JsonDocument.Parse(await File.ReadAllTextAsync(eligible[Path.GetFullPath(path)]));
                    if (!snapshot.RootElement.TryGetProperty("SourceSha256", out var expected)) { skipped++; continue; }
                    await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                    string hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(source)).ToLowerInvariant();
                    if (!hash.Equals(expected.GetString(), StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }
                    source.Close(); File.Delete(path); deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { skipped++; Log("[Giữ PDF] " + ex.Message); }
            }
            SetStatus($"Đã dọn {deleted} PDF, giữ lại {skipped} file không khớp/chưa kiểm tra được."); Log(TxtStatus.Text);
            RefreshStorageSizeInfo(); await LoadDigitalizedTickersSummaryAsync();
        }
        catch (Exception ex) { SetStatus("Không dọn được PDF: " + ex.Message); Log(TxtStatus.Text); }
        finally { _isBusy = false; SetBusy(false); }
    }

    private void BtnRefreshStorageSize_Click(object sender, RoutedEventArgs e)
    {
        RefreshStorageSizeInfo();
        SetStatus("Đã làm mới thông tin dung lượng lưu trữ.");
    }

    private void BtnOpenDownloadsDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_storage.DownloadsDirectory);
            Process.Start(new ProcessStartInfo(_storage.DownloadsDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log($"[Mở thư mục tải về] {ex.Message}");
        }
    }

    private void BtnOpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(_storage.BaseDirectory); Process.Start(new ProcessStartInfo(_storage.BaseDirectory) { UseShellExecute = true }); }
        catch (Exception ex) { SetStatus("Không mở được thư mục dữ liệu: " + ex.Message); Log(TxtStatus.Text); }
    }

    private void BtnClearLogs_Click(object sender, RoutedEventArgs e)
    {
        // Chỉ xóa hiển thị — file log vật lý không bị xóa.
        TxtLogs.Clear();
        TxtLogs.AppendText($"[{DateTime.Now:HH:mm:ss}] Đã xóa hiển thị nhật ký. File log đầy đủ vẫn còn tại: {LogFilePath}\n");
        TxtLogs.ScrollToEnd();
    }

    private void SetStatus(string message) => TxtStatus.Text = message;

    private void Log(string message)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss}] {message}\n";

        // Ghi ra file log — lịch sử đầy đủ, không tự xóa.
        try
        {
            string logDir = Path.GetDirectoryName(LogFilePath)!;
            if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);
            File.AppendAllText(LogFilePath, entry, System.Text.Encoding.UTF8);
        }
        catch { /* Không chặn UI nếu ghi file thất bại */ }

        // Hiển thị lên UI — giới hạn 500 KB để tránh treo WPF.
        // File log vật lý luôn đầy đủ; UI chỉ là xem nhanh.
        if (TxtLogs.Text.Length > 500_000)
        {
            TxtLogs.Text = $"[{DateTime.Now:HH:mm:ss}] [UI đã lướt bớt — xem file đầy đủ tại {LogFilePath}]\n"
                         + TxtLogs.Text[^400_000..];
        }
        TxtLogs.AppendText(entry);
        TxtLogs.ScrollToEnd();
    }

    /// <summary>Load lại file log của ngày hôm nay vào UI khi khởi động (không mất lịch sử qua các lần mở app).</summary>
    private void LoadLogFileToUi()
    {
        try
        {
            if (!File.Exists(LogFilePath)) return;
            string existing = File.ReadAllText(LogFilePath, System.Text.Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(existing)) return;
            // Chỉ lấy 400 KB cuối để UI không bị chậm khi file log lớn
            if (existing.Length > 40_000)
                existing = "[...log cũ lược bỏ trên UI — xem file đầy đủ tại: " + LogFilePath + "]\n" + existing[^40_000..];
            TxtLogs.Text = existing;
            TxtLogs.ScrollToEnd();
        }
        catch { /* Không chặn khởi động */ }
    }
}

public class FinancialRowModel
{
    public List<string> SourceValues { get; set; } = [];
    public decimal? ConfirmedValue { get; set; }
    public string ConfirmedValueText => DataExporter.FormatMoney(ConfirmedValue);
    public bool IsTotal { get; set; }
    public int Level { get; set; } = 1;
    public Thickness Indent => new(Math.Max(0, Level - 1) * 12, 0, 0, 0);
    public string ItemName { get; set; } = string.Empty;
    public string ItemCode { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public decimal? CurrentPeriod { get; set; }
    public decimal? PreviousPeriod { get; set; }
    public string SourceStatus { get; set; } = "";
    public decimal? Column3 { get; set; }
    public decimal? Column4 { get; set; }
    public string FormattedColumn3 => DataExporter.FormatMoney(Column3);
    public string FormattedColumn4 => DataExporter.FormatMoney(Column4);
    public string FormattedCurrentPeriod => DataExporter.FormatMoney(CurrentPeriod);
    public string FormattedPreviousPeriod => DataExporter.FormatMoney(PreviousPeriod);
}

public class PeriodRowModel
{
    public decimal? RevenueValue { get; set; }
    public decimal? ProfitValue { get; set; }
    public decimal? AssetsValue { get; set; }
    public int SortKey { get; set; }
    public bool IsTotal => false;
    public string Period { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Revenue { get; set; } = string.Empty;
    public string Profit { get; set; } = string.Empty;
    public string Assets { get; set; } = string.Empty;
}

public class RatioRowModel
{
    public bool IsTotal => false;
    public string Group { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Benchmark { get; set; } = string.Empty;
    public Dictionary<string, string> Values { get; } = new();
}

public class LateRowModel
{
    public int Quarter { get; set; }
    public bool IsTotal => false;
    public string Ticker { get; set; } = string.Empty;
    public string Expected { get; set; } = string.Empty;
    public string Deadline { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string DaysLate { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
}

public class JobRowModel
{
    public bool IsTotal => false;
    public string Preset { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string Tickers { get; set; } = string.Empty;
    public string Periods { get; set; } = string.Empty;
    public string Result { get; set; } = string.Empty;
}

public class StatementRatioModel
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Formula { get; set; } = string.Empty;
}

public sealed class FinancialSeriesRowModel
{
    public string Form { get; set; } = "";
    public string ItemName { get; set; } = "";
    public string ItemCode { get; set; } = "";
    public Dictionary<string, string> PeriodValues { get; } = new();
    public Dictionary<string, string> PeriodStatus { get; } = new();
}
