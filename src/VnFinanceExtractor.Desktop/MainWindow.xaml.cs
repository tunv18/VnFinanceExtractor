using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Net.Http;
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
    private DispatcherTimer? _pdfTimer;
    private bool _pdfSweepBusy;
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
        _database = new SqliteDatabase(_storage.DatabasePath);
        _pdfParser = new PdfFinancialParser();
        _digitalizer = new PdfDigitalizer(_pdfParser, _database, _storage);
        _reportHttp.DefaultRequestHeaders.UserAgent.ParseAdd("VnFinanceExtractor/1.0");
        _automatic = new AutomaticReportService(_storage, _database, _digitalizer, new PublicReportPdfSource(_reportHttp));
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

            LoadWatchlist();
            RefreshSeasonPanel();
            await RefreshJobsAsync();
            InitializeResearchYears();
            ConfigureModuleTabs();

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

            StartAutoSyncTimer();
        }
        catch (Exception ex)
        {
            Log($"[Lỗi khởi động] {ex.Message}");
        }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _downloadCts?.Cancel();
        _autoTimer?.Stop();
        _pdfTimer?.Stop();
        _lifetime.Cancel();
    }

    // ================= DANH MỤC MÃ =================

    private void LoadWatchlist()
    {
        var universe = SymbolUniverse.Load(_storage);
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
        TxtStoragePath.Text = _storage.BaseDirectory;
        TxtPageSubtitle.Text = $"Dữ liệu BCTC · {_tickers.Count:N0} doanh nghiệp theo dõi";

        SetStatus(_tickers.Count == 0
            ? "symbols_whatlists.txt đang trống: chưa có mã nào để tải."
            : $"Đã nạp danh mục {_tickers.Count:N0} mã từ {Path.GetFileName(universe.WatchlistFilePath)}.");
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
        CboTicker.SelectedItem = _tickers.Contains(ticker) ? ticker : _tickers.FirstOrDefault();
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
            "statements" => [new("balance", "Cân đối kế toán"), new("income", "Kết quả kinh doanh"), new("cashflow", "Lưu chuyển tiền tệ")],
            "ratios" => [new("growth", "Lọc tăng trưởng"), new("analysis", "Phân tích tự động"), new("all", "Tất cả chỉ số"), new("profitability", "Sinh lời"), new("liquidity", "Thanh khoản"), new("leverage", "Cơ cấu vốn"), new("cash", "Dòng tiền"), new("dupont", "DuPont & tăng trưởng")],
            "pdf" => [new("single", "Số hóa một PDF"), new("folder", "Quét thư mục tải về")],
            "data" => [new("symbol", "Xuất theo mã"), new("master", "Tổng hợp danh mục"), new("activity", "Nhật ký cập nhật")],
            _ => [new("overview", "Tổng quan"), new("saved", "Báo cáo đã lưu"), new("late", "Báo cáo chậm")]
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
                if (tab.Key != "overview") DashboardRecords.SelectedIndex = tab.Key == "late" ? 1 : 0;
                TxtPageTitle.Text = tab.Key == "late" ? "Theo dõi báo cáo nộp chậm" : tab.Key == "saved" ? "Danh sách báo cáo đã lưu" : "Tổng quan báo cáo tài chính";
                UpdateRecordViews();
                break;
            case "statements":
                TabStatements.SelectedIndex = tab.Key == "income" ? 1 : tab.Key == "cashflow" ? 2 : 0;
                TxtPageTitle.Text = tab.Title;
                UpdateStatementHint();
                break;
            case "ratios":
                bool growth = tab.Key == "growth", analysis = tab.Key == "analysis";
                GrowthScreenPanel.Visibility = growth ? Visibility.Visible : Visibility.Collapsed;
                AutomaticAnalysisPanel.Visibility = analysis ? Visibility.Visible : Visibility.Collapsed;
                RatioTablePanel.Visibility = growth || analysis ? Visibility.Collapsed : Visibility.Visible;
                if (growth)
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
                TxtPageTitle.Text = tab.Key == "symbol" ? "Xuất báo cáo theo mã" : tab.Key == "master" ? "Tổng hợp toàn danh mục" : "Nhật ký cập nhật dữ liệu";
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
        TxtPeriodHint.Text = $"ĐVT: {evidence.Unit} · {evidence.Scope}";
        TxtPeriodHint.ToolTip = source.Length == 0 ? "Chưa có tài liệu cùng kỳ/phạm vi" : source;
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
        catch (Exception ex) { Log($"[Xuất bộ lọc] {ex.Message}"); }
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
        _pdfTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _pdfTimer.Tick += async (_, _) => await SweepNewPdfsAsync();
        _pdfTimer.Start();
        _ = SweepNewPdfsAsync();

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
            TxtAutoStatus.Text = "Trong mùa: quét kỳ công bố mỗi 6 giờ · PDF mới tự số hóa.";
        }
        else
        {
            var next = FilingCalendar.NextAutoCheck(now);
            TxtAutoStatus.Text = $"Ngoài mùa: chỉ quét kỳ thiếu/quá hạn mỗi 24 giờ · PDF mới tự số hóa.";
        }
    }

    private void ChkAutoSeason_Changed(object sender, RoutedEventArgs e)
    {
        UpdateAutoStatus();
    }

    private async Task SweepNewPdfsAsync()
    {
        if (_isBusy || _pdfSweepBusy || _lifetime.IsCancellationRequested) return;
        _pdfSweepBusy = true;
        try
        {
            var result = await _digitalizer.ProcessAllDownloadsAsync(_lifetime.Token);
            if (result.DigitalizedCount > 0 || result.ScannedCount > 0 || result.FailedCount > 0)
            {
                Log(result.Message);
                await RefreshAfterDigitalizeAsync(SelectedTicker);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { Log($"[Quét PDF] {ex.Message}"); }
        finally { _pdfSweepBusy = false; }
    }

    private async Task RunSeasonalAutoSyncAsync(bool manual)
    {
        if (_isBusy || _pdfSweepBusy) return;
        _isBusy = true;
        SetBusy(true);
        _downloadCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            var result = await _automatic.RunAsync(FilingCalendar.VietnamNow, ct: _downloadCts.Token);
            if (result.CheckedTickers > 0 || result.DownloadedFiles > 0)
                Log($"[Tự động] Kiểm tra {result.CheckedTickers} mã còn thiếu, tải {result.DownloadedFiles} PDF, số hóa {result.ConvertedFiles} tệp.");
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

    // ================= TẢI BCTC THEO PRESET =================

    private async void BtnDownload8Q_Click(object sender, RoutedEventArgs e) =>
        await RunDownloadAsync(DownloadPreset.Latest8Quarters, "MANUAL", "Đang tải BCTC 8 quý gần nhất cho toàn bộ danh mục...");

    private async void BtnDownload5Y_Click(object sender, RoutedEventArgs e) =>
        await RunDownloadAsync(DownloadPreset.Latest5Years, "MANUAL", "Đang tải BCTC năm của 5 năm gần nhất cho toàn bộ danh mục...");

    private async void BtnDownloadFull_Click(object sender, RoutedEventArgs e)
    {
        if (_tickers.Count == 0)
        {
            MessageBox.Show("symbols_whatlists.txt đang trống nên không có mã nào để tải.", "Thiếu danh mục mã", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(
            $"Tải TOÀN BỘ LỊCH SỬ BCTC (Quý + Năm) cho {_tickers.Count:N0} mã?\n\n" +
            "• Quét từ năm 2009 tới nay, gồm 4 quý và báo cáo năm của mỗi năm.\n" +
            "• Chạy đa luồng, kỳ nào đã có sẽ tự động bỏ qua.\n" +
            "• Chỉ chạy khi bạn xác nhận. Bạn có thể dừng tiến trình bất cứ lúc nào.",
            "Xác nhận tải toàn bộ lịch sử", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        await RunDownloadAsync(DownloadPreset.FullHistory, "MANUAL", "Đang quét toàn bộ lịch sử BCTC cho danh mục...");
    }

    private async Task RunDownloadAsync(DownloadPreset preset, string mode, string startMessage)
    {
        if (_isBusy) return;

        if (_tickers.Count == 0)
        {
            MessageBox.Show("symbols_whatlists.txt đang trống. Hãy thêm mã cổ phiếu (mỗi dòng một mã) rồi thử lại.",
                "Thiếu danh mục mã", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _isBusy = true;
        SetBusy(true);
        _downloadCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var plan = ReportBatchDownloader.BuildPlan(preset, DateTime.Now);

        Log($"▶ {ReportBatchDownloader.PresetTitle(preset)} — {plan.Description}");
        SetStatus(startMessage);

        try
        {
            var result = await _automatic.RunAsync(FilingCalendar.VietnamNow, preset, _downloadCts.Token);
            ProgressDownload.Value = 100;
            TxtProgressDetail.Text = $"Đã kiểm tra {result.CheckedTickers} mã · tải {result.DownloadedFiles} PDF · số hóa {result.ConvertedFiles} tệp · lỗi nguồn {result.FailedTickers} mã.";
            foreach (var note in result.Messages.Take(20)) Log(note);
            _lastSyncAt = FilingCalendar.VietnamNow;
            TxtLastSync.Text = $"Lần tải gần nhất: {_lastSyncAt:dd/MM/yyyy HH:mm}";
            SetStatus(TxtProgressDetail.Text);

            await RefreshAfterDownloadAsync();
        }
        catch (OperationCanceledException)
        {
            SetStatus("Đã dừng theo yêu cầu người dùng.");
            Log("[Dừng] Người dùng đã dừng tiến trình tải.");
        }
        catch (Exception ex)
        {
            SetStatus($"Lỗi tải dữ liệu: {ex.Message}");
            Log($"[Lỗi tải dữ liệu] {ex.Message}");
        }
        finally
        {
            _isBusy = false;
            SetBusy(false);
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        SetStatus("Đang dừng tiến trình tải...");
    }

    private void SetBusy(bool busy)
    {
        BtnDownload8Q.IsEnabled = !busy;
        BtnDownload5Y.IsEnabled = !busy;
        BtnDownloadFull.IsEnabled = !busy;
        BtnStop.IsEnabled = busy;
    }

    private async Task RefreshAfterDownloadAsync()
    {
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
        if (!_tickers.Contains(ticker)) { SetStatus($"Mã {ticker} chưa có trong danh mục."); return; }
        SelectTickerInCombo(ticker);
        await LoadTickerAsync(ticker);
        e.Handled = true;
    }

    private async void BtnReloadTicker_Click(object sender, RoutedEventArgs e) => await LoadTickerAsync(SelectedTicker);

    private async Task LoadTickerAsync(string ticker)
    {
        if (string.IsNullOrEmpty(ticker)) return;
        int version = ++_loadVersion;

        try
        {
            TxtStatus.Text = $"Đang đọc dữ liệu {ticker} từ SQLite...";
            var batch = await _database.GetReportBatchAsync(ticker, pdfOnly: true);
            var summaryRows = await _database.GetMarketSummaryItemsAsync(ticker: ticker);
            if (version != _loadVersion) return;
            _currentBatch = batch;
            _currentSummaryRows = summaryRows;
            UpdateAutomaticAnalysis(ticker);
            var company = SymbolUniverse.ToCompanies([ticker], _storage).First();
            TxtSelectedTicker.Text = ticker;
            TxtCompanyName.Text = company.Name == ticker ? $"Hồ sơ doanh nghiệp {ticker}" : company.Name;
            TxtCompanyName.ToolTip = TxtCompanyName.Text;
            TxtCompanyContext.Text = batch.PeriodCount == 0
                ? "Chưa có tài liệu đã số hóa · Cập nhật báo cáo hoặc nhập PDF công bố để bắt đầu."
                : $"{company.Exchange} · {batch.PeriodCount} kỳ đã lưu · Kỳ gần nhất: {batch.LatestPeriod?.Label}";

            PopulatePeriodCombo(_currentBatch);
            UpdateKpiCards(_currentBatch);
            PopulatePeriodGrid(_currentBatch);
            await RefreshLateFilingsAsync();
            if (version != _loadVersion) return;
            PopulateRatios(_currentBatch, quarterly: RadRatioQuarter.IsChecked == true);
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
        if (CboPeriod.SelectedItem is not string label) return;
        var period = _currentBatch?.Periods.FirstOrDefault(p => p.Label == label);
        if (period != null) RenderStatements(period);
    }

    private void RenderStatements(ReportPeriod? period)
    {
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

        BuildFixedSeriesColumns(GridBalanceSheet, 330);
        BuildFixedSeriesColumns(GridIncomeStatement, 330);
        BuildFixedSeriesColumns(GridCashFlow, 330);
        UpdateStatementHint();
    }

    private static ObservableCollection<FinancialRowModel> BuildRows(IEnumerable<BctcStandardRow> rows) =>
        new(rows.Select(r => new FinancialRowModel
        {
            ItemName = r.ItemName,
            IsTotal = r.IsBold,
            Level = r.Level,
            ItemCode = r.ItemCode,
            Note = r.Note,
            CurrentPeriod = r.CurrentPeriod,
            PreviousPeriod = r.PreviousPeriod
        }));

    private static void BuildFixedSeriesColumns(DataGrid grid, double nameWidth)
    {
        grid.Columns.Clear();
        grid.FrozenColumnCount = 1;
        var numberStyle = new Style(typeof(TextBlock));
        numberStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
        numberStyle.Setters.Add(new Setter(TextBlock.FontFamilyProperty, new FontFamily("Cascadia Mono, Consolas, Segoe UI")));
        var nameStyle = new Style(typeof(TextBlock));
        nameStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new System.Windows.Data.Binding(nameof(FinancialRowModel.Indent))));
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
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Giá trị kỳ này",
            ElementStyle = numberStyle,
            Binding = new System.Windows.Data.Binding(nameof(FinancialRowModel.FormattedCurrentPeriod)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star)
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Giá trị so sánh",
            ElementStyle = numberStyle,
            Binding = new System.Windows.Data.Binding(nameof(FinancialRowModel.FormattedPreviousPeriod)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star)
        });
    }

    // ================= KPI, BẢNG KỲ, CHỈ SỐ =================

    private static string Money(decimal? value) => value?.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) ?? "—";

    private static (string Value, string Unit) Headline(decimal? value, StatementEvidence evidence)
    {
        if (!value.HasValue) return ("—", "Chưa có số liệu được xác minh");
        if (evidence.UnitMultiplier is not > 0) return (Money(value), $"ĐVT: {evidence.Unit}");
        decimal vnd = value.Value * evidence.UnitMultiplier.Value;
        decimal magnitude = Math.Abs(vnd);
        return magnitude >= 1_000_000_000m
            ? ((vnd / 1_000_000_000m).ToString("N2", CultureInfo.GetCultureInfo("vi-VN")), "tỷ VNĐ")
            : magnitude >= 1_000_000m
                ? ((vnd / 1_000_000m).ToString("N2", CultureInfo.GetCultureInfo("vi-VN")), "triệu VNĐ")
                : (Money(vnd), "VNĐ");
    }

    private void UpdateKpiCards(ReportBatch batch)
    {
        var item = _currentSummaryRows.LastOrDefault();
        CardRevenue.Text = CardProfit.Text = CardRoe.Text = CardAssets.Text = "—";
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
        var ratios = FinancialRatioCalculator.ComputeSummary(item, prior);
        var roe = ratios["ROEAverage"] ?? ratios["ROEEnd"];
        CardRoeLabel.Text = ratios["ROEAverage"].HasValue ? "ROE năm · VCSH bình quân" : "LNST / VCSH cuối kỳ";
        if (roe.HasValue)
        {
            CardRoe.Text = roe.Value.ToString("P2", CultureInfo.GetCultureInfo("vi-VN"));
            CardRoeSub.Text = ratios["ROEAverage"].HasValue ? "Cùng phạm vi, số dư bình quân" : "Theo kỳ BCTC · không thường niên hóa";
        }
    }

    private void PopulatePeriodGrid(ReportBatch batch)
    {
        static string Billions(decimal? value, StatementEvidence evidence)
            => value.HasValue && evidence.UnitMultiplier > 0
                ? (value.Value * evidence.UnitMultiplier.Value / 1_000_000_000m).ToString("N2", CultureInfo.GetCultureInfo("vi-VN")) : "—";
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

    private void UpdateRecordViews()
    {
        // These events also fire while XAML controls are still being constructed.
        if (GridPeriods == null || GridLate == null || DashboardRecords == null || RecordPrev == null
            || RecordNext == null || TxtRecordCount == null || TxtRecordPage == null || RecordSearch == null || RecordPageSize == null) return;
        string query = RecordSearch.Text.Trim();
        bool quarterly = RecordsQuarter?.IsChecked == true;
        bool annual = RecordsYear?.IsChecked == true;
        int pageSize = RecordPageSize.SelectedItem is ComboBoxItem option && int.TryParse(option.Tag?.ToString(), out int size) ? size : 20;
        bool Match(string text) => query.Length == 0 || text.Contains(query, StringComparison.OrdinalIgnoreCase);
        int total;
        if (DashboardRecords.SelectedIndex == 1)
        {
            var rows = _lateRows.Where(r => (!quarterly || r.Quarter > 0) && (!annual || r.Quarter == 0)
                && Match($"{r.Ticker} {r.Expected} {r.Status} {r.Detail}")).ToList();
            total = rows.Count;
            _recordPage = Math.Clamp(_recordPage, 0, Math.Max(0, (total - 1) / pageSize));
            GridLate.ItemsSource = rows.Skip(_recordPage * pageSize).Take(pageSize).ToList();
            TxtLateEmptyTitle.Text = _lateScanCompleted
                ? _lateRows.Count > 0 ? "Không có báo cáo khớp bộ lọc" : "Không có báo cáo còn thiếu trong kỳ rà soát"
                : "Chưa có kết quả rà soát";
        }
        else
        {
            var rows = _periodRows.Where(r => (!quarterly || r.Kind == "Quý") && (!annual || r.Kind == "Năm")
                && Match($"{r.Period} {r.Kind} {SelectedTicker}")).ToList();
            total = rows.Count;
            _recordPage = Math.Clamp(_recordPage, 0, Math.Max(0, (total - 1) / pageSize));
            GridPeriods.ItemsSource = rows.Skip(_recordPage * pageSize).Take(pageSize).ToList();
        }
        int pages = Math.Max(1, (total + pageSize - 1) / pageSize);
        TxtRecordCount.Text = $"Tổng số: {total:N0} báo cáo";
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
                row.Values[period.PeriodLabel] = value?.ToString(definition.Unit == "%" ? "P2" : "N2", CultureInfo.GetCultureInfo("vi-VN")) ?? "—";
            }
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
            DaysLate = l.DaysLate > 0 ? $"{l.DaysLate} ngày" : "—",
            Detail = l.Detail
        }).ToList();
        _lateScanCompleted = true;
        UpdateRecordViews();

        if (lags.Count > 0)
        {
            Log($"[Nộp chậm] {lags.Count(l => l.IsLate):N0} mã đã trễ hạn và {lags.Count(l => !l.IsLate):N0} mã đang trong thời hạn nhưng chưa có BCTC {lags[0].ExpectedPeriod.Label}.");
        }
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
            _ = DigitalizeSingleAsync(dialog.FileName);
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
        try
        {
            SetStatus($"Đang số hóa {Path.GetFileName(path)}...");
            var parsed = await Task.Run(() => _pdfParser.Parse(path));

            TxtDetectedTicker.Text = string.IsNullOrEmpty(parsed.DetectedTicker) ? "---" : parsed.DetectedTicker;
            TxtDetectedYear.Text = new ReportPeriod(parsed.DetectedYear, parsed.DetectedQuarter).Label;
            TxtTotalPages.Text = parsed.TotalPages.ToString();
            TxtDocType.Text = parsed.IsScannedPdf ? "Bản scan — cần OCR" : "Digital PDF (text layer)";

            BorderAuditVerdict.Background = parsed.AuditReport?.Status == Core.Domain.IntegrityStatus.Balanced
                ? new SolidColorBrush(Color.FromRgb(237, 246, 241))
                : new SolidColorBrush(Color.FromRgb(252, 239, 241));
            TxtAuditStatus.Text = parsed.AuditReport?.Status switch
            {
                Core.Domain.IntegrityStatus.Balanced => "✔ CÂN ĐỐI HOÀN HẢO",
                Core.Domain.IntegrityStatus.ImbalanceWarning => "⚠ LỆCH NHỎ (làm tròn)",
                Core.Domain.IntegrityStatus.CriticalDiscrepancy => "✖ SAI LỆCH LỚN",
                _ => "CHƯA KIỂM ĐỊNH"
            };
            TxtAuditDetail.Text = parsed.AuditReport != null
                ? $"Tài sản {DataExporter.FormatMoney(parsed.BalanceSheet?.TotalAssets)} · Nguồn vốn {DataExporter.FormatMoney(parsed.BalanceSheet?.TotalResources)} · chênh lệch {DataExporter.FormatMoney(parsed.AuditReport.BalanceDiscrepancy)}"
                : "Không đọc được số liệu cân đối.";

            var rows = parsed.BalanceSheet != null
                ? BuildRows(StandardBctcMapper.MapBalanceSheetRows(parsed.BalanceSheet))
                : parsed.IncomeStatement != null
                    ? BuildRows(StandardBctcMapper.MapIncomeStatementRows(parsed.IncomeStatement))
                    : parsed.CashFlowStatement != null ? BuildRows(StandardBctcMapper.MapCashFlowRows(parsed.CashFlowStatement))
                    : new ObservableCollection<FinancialRowModel>();
            GridPdfItems.ItemsSource = rows;
            BuildFixedSeriesColumns(GridPdfItems, 360);

            if (parsed.IsScannedPdf)
            {
                Log($"[Số hóa PDF] {Path.GetFileName(path)} là bản scan, KHÔNG số hóa được — cần OCR.");
                return;
            }

            var result = await _digitalizer.DigitalizeFileAsync(path);
            if (result.IsDigitalized)
            {
                await _digitalizer.RefreshMasterWorkbookAsync(_lifetime.Token);
                Log($"[Số hóa PDF] {result.Message}");
                await RefreshAfterDigitalizeAsync(result.Ticker);
            }
        }
        catch (Exception ex)
        {
            Log($"[Lỗi số hóa PDF] {ex.Message}");
        }
    }

    private async void BtnDigitalizeFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SetStatus("Đang số hóa toàn bộ PDF trong thư mục tải về...");
            var message = string.Empty;
            await Task.Run(async () =>
            {
                var result = await _digitalizer.ProcessAllDownloadsAsync();
                message = result.Message;
            });

            Log($"[Số hóa thư mục] {message}");
            SetStatus(message);
            TxtFolderScanSummary.Text = message;
            await RefreshAfterDigitalizeAsync(SelectedTicker);
        }
        catch (Exception ex)
        {
            Log($"[Lỗi số hóa thư mục] {ex.Message}");
        }
    }

    private async Task RefreshAfterDigitalizeAsync(string ticker)
    {
        _growthLoaded = false;
        await RefreshWatchlistStatsAsync();
        if (!string.IsNullOrEmpty(ticker)) await LoadTickerAsync(ticker);
        await RefreshResearchIfVisibleAsync();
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
                Log($"[Xuất Excel] Mã {ticker} chưa có dữ liệu.");
                return;
            }

            bool quarterly = batch.BalanceSheets.Any(b => b.Quarter > 0);
            string dir = _storage.GetTickerExportsDirectory(ticker, quarterly);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"{ticker}_BCTC_DayDu_{(quarterly ? "Quy" : "Nam")}.xlsx");
            await DataExporter.ExportPeriodSeriesWorkbookAsync(ticker, batch, path);
            Log($"[Xuất Excel] {path}");
            SetStatus($"Đã xuất Excel: {path}");
        }
        catch (Exception ex)
        {
            Log($"[Lỗi xuất Excel] {ex.Message}");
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
                Log($"[Xuất CSV] Mã {ticker} chưa có dữ liệu.");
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
            Log($"[Lỗi xuất CSV] {ex.Message}");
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
                Log($"[Xuất JSON] Mã {ticker} chưa có dữ liệu.");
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
            Log($"[Lỗi xuất JSON] {ex.Message}");
        }
    }

    private async void BtnExportAll_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir = _storage.ExtractedDirectory;
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "BCTC_TongHop_ToanDanhMuc.xlsx");

            var allowed = _tickers.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rows = (await _database.GetMarketSummaryItemsAsync()).Where(m => allowed.Contains(m.Ticker)).ToList();

            await DataExporter.ExportMarketSummaryWorkbookAsync(rows, Path.ChangeExtension(path, ".xlsx"));
            Log($"[Xuất tổng hợp] {rows.Select(m => m.Ticker).Distinct().Count():N0} mã / {rows.Count:N0} kỳ → {Path.ChangeExtension(path, ".xlsx")}");
            SetStatus($"Đã xuất Excel tổng hợp Quý/Năm, lịch sử và chỉ số tài chính ({rows.Count:N0} dòng kỳ).");
        }
        catch (Exception ex)
        {
            Log($"[Lỗi xuất tổng hợp] {ex.Message}");
        }
    }

    private async Task RefreshWatchlistStatsAsync()
    {
        var stats = await _database.GetStatsAsync();
        int periods = stats.GetValueOrDefault("balance_sheets");
        TxtDbInfo.Text = $"{periods:N0} kỳ báo cáo";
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

    private void BtnOpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_storage.BaseDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", _storage.BaseDirectory) { UseShellExecute = true });
    }

    private void BtnClearLogs_Click(object sender, RoutedEventArgs e) => TxtLogs.Clear();

    private void SetStatus(string message) => TxtStatus.Text = message;

    private void Log(string message)
    {
        TxtLogs.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\n");
        TxtLogs.ScrollToEnd();
    }
}

public class FinancialRowModel
{
    public bool IsTotal { get; set; }
    public int Level { get; set; } = 1;
    public Thickness Indent => new(Math.Max(0, Level - 1) * 12, 0, 0, 0);
    public string ItemName { get; set; } = string.Empty;
    public string ItemCode { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public decimal? CurrentPeriod { get; set; }
    public decimal? PreviousPeriod { get; set; }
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
