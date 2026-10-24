using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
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
    private DispatcherTimer? _autoTimer;
    private CancellationTokenSource? _downloadCts;
    private List<string> _tickers = [];
    private ReportBatch? _currentBatch;
    private DateTime _lastSyncAt;
    private bool _isBusy;

    private const string AutoSyncStampFile = "auto_sync_stamp.txt";
    private static readonly TimeSpan InSeasonInterval = TimeSpan.FromHours(6);

    public MainWindow()
    {
        InitializeComponent();

        _storage = StorageConfig.Default;
        _database = new SqliteDatabase(_storage.DatabasePath);
        _pdfParser = new PdfFinancialParser();
        _digitalizer = new PdfDigitalizer(_pdfParser, _database, _storage);
        _downloader = new ReportBatchDownloader(new VnStockApiClient(), _database, _storage, _digitalizer);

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
        TxtPageSubtitle.Text = $"Chỉ tải các mã có trong {Path.GetFileName(universe.WatchlistFilePath)} · Số liệu lưu tại {_storage.BaseDirectory}";

        SetStatus(_tickers.Count == 0
            ? "symbols_whatlists.txt đang trống: chưa có mã nào để tải."
            : $"Đã nạp danh mục {_tickers.Count:N0} mã từ {Path.GetFileName(universe.WatchlistFilePath)}.");
    }

    private void ShowEmptyWatchlistGuidance()
    {
        TxtSeasonState.Text = "THIẾU DANH MỤC MÃ";
        TxtSeasonState.Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11));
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
            (NavDashboard, PanelDashboard, "Tổng quan & Tải báo cáo tài chính"),
            (NavStatements, PanelStatements, "Báo cáo tài chính"),
            (NavRatios, PanelRatios, "Chỉ số tài chính & DuPont"),
            (NavPdf, PanelPdf, "Số hóa PDF BCTC"),
            (NavLogs, PanelLogs, "Nhật ký & Dữ liệu")
        };

        foreach (var (nav, panel, title) in panels)
        {
            bool active = nav.IsChecked == true;
            panel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            if (active) TxtPageTitle.Text = title;
        }
    }

    // ================= MÙA BÁO CÁO TÀI CHÍNH =================

    private void RefreshSeasonPanel()
    {
        var now = DateTime.Now;
        var season = FilingCalendar.GetSeason(now);
        var latest = FilingCalendar.LatestPublished(now);
        var window = FilingCalendar.GetWindow(latest);

        switch (season)
        {
            case FilingCalendar.ReportingSeason.SeasonCollecting:
                TxtSeasonState.Text = "ĐANG TRONG MÙA — TỰ ĐỘNG TẢI";
                TxtSeasonState.Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                break;
            case FilingCalendar.ReportingSeason.SeasonOverdue:
                TxtSeasonState.Text = "QUA HẠN — CHỜ NỘP CHẬM";
                TxtSeasonState.Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11));
                break;
            default:
                TxtSeasonState.Text = "NGOÀI MÙA — BỎ QUA";
                TxtSeasonState.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                break;
        }

        TxtSeasonDetail.Text = $"{window.Label} · hạn {window.Due:dd/MM/yyyy}\n{FilingCalendar.GetSeasonLabel(now)}";
    }

    private void StartAutoSyncTimer()
    {
        _autoTimer = new DispatcherTimer { Interval = InSeasonInterval };
        _autoTimer.Tick += async (_, _) =>
        {
            if (ChkAutoSeason.IsChecked == true && !_isBusy) await RunSeasonalAutoSyncAsync(manual: false);
        };
        _autoTimer.Start();

        if (ChkAutoSeason.IsChecked == true) Dispatcher.InvokeAsync(() => _ = RunSeasonalAutoSyncAsync(manual: false));
        else UpdateAutoStatus();
    }

    private void UpdateAutoStatus()
    {
        if (ChkAutoSeason.IsChecked != true)
        {
            TxtAutoStatus.Text = "Tự động tải đang TẮT.";
            return;
        }

        var now = DateTime.Now;
        if (FilingCalendar.IsInSeason(now))
        {
            TxtAutoStatus.Text = $"Đang bật · kiểm tra mỗi {InSeasonInterval.TotalHours:0} giờ trong mùa.";
        }
        else
        {
            var next = FilingCalendar.NextAutoCheck(now);
            TxtAutoStatus.Text = $"Ngoài mùa: tự động bỏ qua. Lần chạy kế tiếp {next:dd/MM/yyyy HH:mm}.";
        }
    }

    private void ChkAutoSeason_Changed(object sender, RoutedEventArgs e)
    {
        UpdateAutoStatus();
    }

    private async Task RunSeasonalAutoSyncAsync(bool manual)
    {
        if (_isBusy) return;

        var now = DateTime.Now;
        if (!FilingCalendar.IsInSeason(now))
        {
            string skipMessage = $"{FilingCalendar.GetSeasonLabel(now)}. Tự động bỏ qua tải BCTC (báo cáo chỉ công bố trong mùa).";
            Log($"[Mùa BCTC] {skipMessage}");
            if (manual) SetStatus(skipMessage);
            await _database.LogSyncJobAsync("SEASON", "AUTO", FilingCalendar.LatestPublished(now).Code, DateTime.UtcNow, 0, 0, $"SKIP: {skipMessage}");
            await RefreshJobsAsync();
            UpdateAutoStatus();
            return;
        }

        if (!manual && TryLoadAutoSyncStamp(out var last) && now - last < InSeasonInterval)
        {
            Log($"[Mùa BCTC] Lần tự động gần nhất {last:dd/MM HH:mm}, chưa tới chu kỳ {InSeasonInterval.TotalHours:0} giờ.");
            return;
        }

        Log($"[Mùa BCTC] {FilingCalendar.GetSeasonLabel(now)} — bắt đầu tự động tải kỳ mới nhất.");
        await RunDownloadAsync(DownloadPreset.LatestSeason, "AUTO", $"Đang tự động tải BCTC {FilingCalendar.LatestPublished(now).Label} trong mùa công bố...");
        SaveAutoSyncStamp(now);
        UpdateAutoStatus();
    }

    private bool TryLoadAutoSyncStamp(out DateTime stamp)
    {
        stamp = DateTime.MinValue;
        try
        {
            string path = Path.Combine(_storage.BaseDirectory, AutoSyncStampFile);
            return File.Exists(path) && DateTime.TryParse(File.ReadAllText(path).Trim(), out stamp);
        }
        catch
        {
            return false;
        }
    }

    private void SaveAutoSyncStamp(DateTime stamp)
    {
        try
        {
            Directory.CreateDirectory(_storage.BaseDirectory);
            File.WriteAllText(Path.Combine(_storage.BaseDirectory, AutoSyncStampFile), stamp.ToString("o"));
        }
        catch
        {
            // Không ảnh hưởng tới dữ liệu.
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
            "• Bật \"Làm mới dữ liệu khi tải lại\" nếu muốn ghi đè để bắt số liệu đã điều chỉnh.",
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

        bool reset = ChkResetHistory.IsChecked == true;
        _isBusy = true;
        SetBusy(true);
        _downloadCts = new CancellationTokenSource();
        var plan = ReportBatchDownloader.BuildPlan(preset, DateTime.Now);

        Log($"▶ {ReportBatchDownloader.PresetTitle(preset)} — {plan.Description}");
        SetStatus(startMessage);

        try
        {
            if (reset)
            {
                Log("[Làm mới] Ghi đè số liệu đã có của các kỳ trong phạm vi tải...");
            }

            var progress = new Progress<BatchProgress>(p =>
            {
                ProgressDownload.Value = p.Percentage;
                TxtProgressDetail.Text = p.StatusMessage;
                SetStatus($"[{p.CompletedTickers}/{p.TotalTickers} mã] +{p.NewlySavedPeriods} kỳ mới · bỏ qua {p.SkippedExistingPeriods} kỳ đã có");
            });

            var summary = await _downloader.DownloadAsync(
                preset,
                _tickers,
                DateTime.Now,
                maxDegreeOfParallelism: -1,
                mode: mode,
                includePdfLibrary: true,
                progress: progress,
                cancellationToken: _downloadCts.Token);

            ProgressDownload.Value = 100;
            TxtProgressDetail.Text =
                $"Hoàn tất sau {summary.ElapsedText}: {summary.NewlySavedPeriods:N0} kỳ mới · {summary.SkippedExistingPeriods:N0} kỳ đã có · " +
                $"{summary.ExportedWorkbooks:N0} tệp Excel · {summary.FailedTickers:N0} mã lỗi.";

            Log($"[Kế hoạch] {_downloader.LastPlanDescription}");
            Log($"[Hoàn tất] {summary.TickersWithData:N0} mã có dữ liệu, {summary.TickersWithoutData:N0} mã chưa công bố, {summary.FailedTickers:N0} mã lỗi, {summary.QuarterlyPeriods:N0} kỳ quý, {summary.AnnualPeriods:N0} kỳ năm.");
            foreach (var note in summary.Errors.Take(20)) Log($"[Ghi chú] {note}");

            _lastSyncAt = DateTime.Now;
            TxtLastSync.Text = $"Lần tải gần nhất: {_lastSyncAt:dd/MM/yyyy HH:mm}";
            SetStatus($"Hoàn tất: {summary.NewlySavedPeriods:N0} kỳ mới đã số hóa và lưu vào SQLite.");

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
        RefreshSeasonPanel();
        await RefreshWatchlistStatsAsync();
        await RefreshJobsAsync();
        await LoadTickerAsync(SelectedTicker);
    }

    // ================= NẠP SỐ LIỆU CỦA MỘT MÃ =================

    private async void CboTicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CboTicker.SelectedItem is not string ticker || string.IsNullOrEmpty(ticker)) return;
        await LoadTickerAsync(ticker);
    }

    private async void BtnReloadTicker_Click(object sender, RoutedEventArgs e) => await LoadTickerAsync(SelectedTicker);

    private async Task LoadTickerAsync(string ticker)
    {
        if (string.IsNullOrEmpty(ticker)) return;

        try
        {
            TxtStatus.Text = $"Đang đọc dữ liệu {ticker} từ SQLite...";
            _currentBatch = await _database.GetReportBatchAsync(ticker);

            PopulatePeriodCombo(_currentBatch);
            UpdateKpiCards(_currentBatch);
            PopulatePeriodGrid(_currentBatch);
            await RefreshLateFilingsAsync();
            PopulateRatios(_currentBatch, quarterly: RadRatioQuarter.IsChecked == true);
            SelectPeriod(_currentBatch.LatestPeriod);

            TxtDbInfo.Text = $"{_currentBatch.PeriodCount:N0} kỳ · {ticker}";
            SetStatus(_currentBatch.PeriodCount == 0
                ? $"Mã {ticker} chưa có dữ liệu trong SQLite. Dùng một trong ba nút tải ở trên."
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
    }

    private static ObservableCollection<FinancialRowModel> BuildRows(IEnumerable<BctcStandardRow> rows) =>
        new(rows.Select(r => new FinancialRowModel
        {
            ItemName = r.ItemName,
            ItemCode = r.ItemCode,
            Note = r.Note,
            CurrentPeriod = r.CurrentPeriod,
            PreviousPeriod = r.PreviousPeriod
        }));

    private static void BuildFixedSeriesColumns(DataGrid grid, double nameWidth)
    {
        grid.Columns.Clear();
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Chỉ tiêu",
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
            Header = "Số cuối kỳ",
            Binding = new System.Windows.Data.Binding(nameof(FinancialRowModel.FormattedCurrentPeriod)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star)
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Số đầu năm",
            Binding = new System.Windows.Data.Binding(nameof(FinancialRowModel.FormattedPreviousPeriod)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star)
        });
    }

    // ================= KPI, BẢNG KỲ, CHỈ SỐ =================

    private void UpdateKpiCards(ReportBatch batch)
    {
        var latest = batch.LatestPeriod;
        if (latest == null)
        {
            CardRevenue.Text = "—";
            CardProfit.Text = "—";
            CardRoe.Text = "—";
            CardZScore.Text = "—";
            CardRevenueSub.Text = "Chưa có dữ liệu đã tải";
            CardProfitSub.Text = "Nhấn nút tải BCTC để bắt đầu";
            CardRoeSub.Text = "—";
            CardZSub.Text = "—";
            return;
        }

        var v = latest.Value;
        var bs = batch.BalanceSheets.FirstOrDefault(b => b.Year == v.Year && b.Quarter == v.Quarter);
        var inc = batch.IncomeStatements.FirstOrDefault(i => i.Year == v.Year && i.Quarter == v.Quarter);

        CardRevenue.Text = inc != null ? DataExporter.FormatMoney(inc.NetRevenue) : "—";
        CardProfit.Text = inc != null ? DataExporter.FormatMoney(inc.ProfitAfterTax) : "—";
        CardRevenueSub.Text = $"Kỳ {v.Label} · đơn vị VNĐ";
        CardProfitSub.Text = $"Kỳ {v.Label} · đơn vị VNĐ";

        if (bs != null && inc != null)
        {
            var ratios = FinancialRatioCalculator.Compute(bs, inc);
            CardRoe.Text = $"{ratios.ROE:F2}%";
            CardRoeSub.Text = $"ROA {ratios.ROA:F2}% · biên ròng {ratios.NetMargin:F2}%";
            CardZScore.Text = $"{ratios.AltmanZScore:F2}";
            CardZSub.Text = ratios.FinancialHealthRating;
        }
        else
        {
            CardRoe.Text = "—";
            CardZScore.Text = "—";
        }
    }

    private void PopulatePeriodGrid(ReportBatch batch)
    {
        var rows = new List<PeriodRowModel>();
        foreach (var period in batch.Periods)
        {
            var bs = batch.BalanceSheets.FirstOrDefault(b => b.Year == period.Year && b.Quarter == period.Quarter);
            var inc = batch.IncomeStatements.FirstOrDefault(i => i.Year == period.Year && i.Quarter == period.Quarter);
            rows.Add(new PeriodRowModel
            {
                Period = period.Label,
                Kind = period.IsAnnual ? "Năm" : "Quý",
                Revenue = inc != null ? DataExporter.FormatMoney(inc.NetRevenue) : "—",
                Profit = inc != null ? DataExporter.FormatMoney(inc.ProfitAfterTax) : "—",
                Assets = bs != null ? DataExporter.FormatMoney(bs.TotalAssets) : "—"
            });
        }

        GridPeriods.ItemsSource = new ObservableCollection<PeriodRowModel>(rows);
    }

    private void RadRatioKind_Checked(object sender, RoutedEventArgs e)
    {
        if (_currentBatch == null) return;
        PopulateRatios(_currentBatch, quarterly: RadRatioQuarter.IsChecked == true);
    }

    private void PopulateRatios(ReportBatch batch, bool quarterly)
    {
        var filter = new ReportPeriodFilter(quarterly ? PeriodType.Quarter : null, YearlyOnly: !quarterly);
        var periods = batch.Periods.Where(filter.Accept).ToList();

        var rows = new List<RatioRowModel>();
        var byPeriod = new Dictionary<string, FinancialRatios>();
        foreach (var period in periods)
        {
            var bs = batch.BalanceSheets.FirstOrDefault(b => b.Year == period.Year && b.Quarter == period.Quarter);
            var inc = batch.IncomeStatements.FirstOrDefault(i => i.Year == period.Year && i.Quarter == period.Quarter);
            if (bs == null || inc == null) continue;
            byPeriod[period.Label] = FinancialRatioCalculator.Compute(bs, inc);
        }

        var metrics = new (string Group, string Name, Func<FinancialRatios, string> Format, string Benchmark)[]
        {
            ("Sinh lời", "Biên lợi nhuận gộp", r => $"{r.GrossMargin:F2}%", "> 20% (Tốt)"),
            ("Sinh lời", "Biên lợi nhuận ròng", r => $"{r.NetMargin:F2}%", "> 10% (Tốt)"),
            ("Sinh lời", "ROE", r => $"{r.ROE:F2}%", "> 15% (Rất tốt)"),
            ("Sinh lời", "ROA", r => $"{r.ROA:F2}%", "> 7% (Tốt)"),
            ("Thanh khoản", "Thanh toán hiện hành", r => $"{r.CurrentRatio:F2}x", ">= 1.5x"),
            ("Thanh khoản", "Thanh toán nhanh", r => $"{r.QuickRatio:F2}x", ">= 1.0x"),
            ("Thanh khoản", "Hệ số tiền mặt", r => $"{r.CashRatio:F2}x", ">= 0.5x"),
            ("Đòn bẩy", "Nợ vay / Vốn CSH", r => $"{r.DebtToEquity:F2}x", "< 1.0x"),
            ("Đòn bẩy", "Đòn bẩy tài chính", r => $"{r.FinancialLeverage:F2}x", "< 2.5x"),
            ("DuPont", "1. Biên lợi nhuận ròng", r => $"{r.NetMargin:F2}%", "Đòn bẩy lợi nhuận"),
            ("DuPont", "2. Vòng quay tài sản", r => $"{r.AssetTurnover:F2}x", "Hiệu suất tài sản"),
            ("DuPont", "3. Đòn bẩy tài chính", r => $"{r.FinancialLeverage:F2}x", "Khuếch đại ROE"),
            ("Rủi ro", "Altman Z-Score", r => $"{r.AltmanZScore:F2}", "> 2.99 (Vùng Xanh)")
        };

        foreach (var (group, name, format, benchmark) in metrics)
        {
            var row = new RatioRowModel { Group = group, Name = name, Benchmark = benchmark };
            foreach (var period in periods)
            {
                row.Values[period.Label] = byPeriod.TryGetValue(period.Label, out var r) ? format(r) : "—";
            }
            rows.Add(row);
        }

        GridRatios.Columns.Clear();
        GridRatios.Columns.Add(new DataGridTextColumn { Header = "Nhóm", Binding = new System.Windows.Data.Binding(nameof(RatioRowModel.Group)), Width = 105 });
        GridRatios.Columns.Add(new DataGridTextColumn { Header = "Chỉ số", Binding = new System.Windows.Data.Binding(nameof(RatioRowModel.Name)), Width = 210 });
        foreach (var period in periods)
        {
            string label = period.Label;
            GridRatios.Columns.Add(new DataGridTextColumn
            {
                Header = label,
                Binding = new System.Windows.Data.Binding($"Values[{label}]"),
                Width = new DataGridLength(1, DataGridLengthUnitType.Star)
            });
        }
        GridRatios.Columns.Add(new DataGridTextColumn { Header = "Chuẩn tham chiếu", Binding = new System.Windows.Data.Binding(nameof(RatioRowModel.Benchmark)), Width = 150 });

        GridRatios.ItemsSource = new ObservableCollection<RatioRowModel>(rows);
    }

    // ================= NỘP CHẬM / NỘP BÙ =================

    private async Task RefreshLateFilingsAsync()
    {
        var lags = await _downloader.DetectLateFilingsAsync(DateTime.Now);
        GridLate.ItemsSource = new ObservableCollection<LateRowModel>(lags.Select(l => new LateRowModel
        {
            Ticker = l.Ticker,
            Expected = l.ExpectedPeriod.Label,
            Deadline = l.Deadline.ToString("dd/MM/yyyy"),
            Status = l.Status,
            DaysLate = l.DaysLate > 0 ? $"{l.DaysLate} ngày" : "—",
            Detail = l.Detail
        }));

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
                ? new SolidColorBrush(Color.FromRgb(12, 42, 34))
                : new SolidColorBrush(Color.FromRgb(46, 16, 27));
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
                    : BuildRows(StandardBctcMapper.MapCashFlowRows(parsed.CashFlowStatement!));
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
            await RefreshAfterDigitalizeAsync(SelectedTicker);
        }
        catch (Exception ex)
        {
            Log($"[Lỗi số hóa thư mục] {ex.Message}");
        }
    }

    private async Task RefreshAfterDigitalizeAsync(string ticker)
    {
        await RefreshWatchlistStatsAsync();
        if (!string.IsNullOrEmpty(ticker)) await LoadTickerAsync(ticker);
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
            string dir = _storage.GetExtractedDirectory(quarterly);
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

            string dir = _storage.GetExtractedDirectory(batch.BalanceSheets.Any(b => b.Quarter > 0));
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

            string dir = _storage.GetExtractedDirectory(batch.BalanceSheets.Any(b => b.Quarter > 0));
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
            string path = Path.Combine(dir, "BCTC_TongHop_ToanDanhMuc.csv");

            var rows = new List<MarketSummaryItem>();
            foreach (var ticker in _tickers)
            {
                var batch = await _database.GetReportBatchAsync(ticker);
                var bs = batch.BalanceSheets.LastOrDefault();
                if (bs == null) continue;
                var inc = batch.IncomeStatements.LastOrDefault(i => i.Year == bs.Year && i.Quarter == bs.Quarter);
                var cf = batch.CashFlows.LastOrDefault(c => c.Year == bs.Year && c.Quarter == bs.Quarter);

                rows.Add(new MarketSummaryItem
                {
                    Ticker = ticker,
                    CompanyName = ticker,
                    Year = bs.Year,
                    TotalAssets = bs.TotalAssets,
                    Liabilities = bs.Liabilities,
                    Equity = bs.Equity,
                    TotalResources = bs.TotalResources,
                    CashAndEquivalents = bs.CashAndEquivalents,
                    Inventories = bs.Inventories,
                    ShortTermAssets = bs.ShortTermAssets,
                    LongTermAssets = bs.LongTermAssets,
                    FixedAssets = bs.FixedAssets,
                    ShortTermDebt = bs.ShortTermDebt,
                    LongTermDebt = bs.LongTermDebt,
                    ShareCapital = bs.ShareCapital,
                    UndistributedEarnings = bs.UndistributedEarnings,
                    NetRevenue = inc?.NetRevenue ?? 0m,
                    CostOfGoodsSold = inc?.CostOfGoodsSold ?? 0m,
                    GrossProfit = inc?.GrossProfit ?? 0m,
                    OperatingProfit = inc?.OperatingProfit ?? 0m,
                    ProfitBeforeTax = inc?.ProfitBeforeTax ?? 0m,
                    ProfitAfterTax = inc?.ProfitAfterTax ?? 0m,
                    BasicEarningsPerShare = inc?.BasicEarningsPerShare ?? 0m,
                    OperatingCashFlow = cf?.OperatingCashFlow ?? 0m,
                    InvestingCashFlow = cf?.InvestingCashFlow ?? 0m,
                    FinancingCashFlow = cf?.FinancingCashFlow ?? 0m,
                    NetCashFlow = cf?.NetCashFlow ?? 0m,
                    EndingCash = cf?.EndingCash ?? 0m
                });
            }

            await DataExporter.ExportMarketSummaryWorkbookAsync(rows, Path.ChangeExtension(path, ".xlsx"));
            Log($"[Xuất tổng hợp] {rows.Count:N0} mã → {Path.ChangeExtension(path, ".xlsx")}");
            SetStatus($"Đã xuất Excel tổng hợp toàn bộ danh mục ({rows.Count:N0} mã).");
        }
        catch (Exception ex)
        {
            Log($"[Lỗi xuất tổng hợp] {ex.Message}");
        }
    }

    // ================= TIỆN ÍCH =================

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
    public string Period { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Revenue { get; set; } = string.Empty;
    public string Profit { get; set; } = string.Empty;
    public string Assets { get; set; } = string.Empty;
}

public class RatioRowModel
{
    public string Group { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Benchmark { get; set; } = string.Empty;
    public Dictionary<string, string> Values { get; } = new();
}

public class LateRowModel
{
    public string Ticker { get; set; } = string.Empty;
    public string Expected { get; set; } = string.Empty;
    public string Deadline { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string DaysLate { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
}

public class JobRowModel
{
    public string Preset { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string Tickers { get; set; } = string.Empty;
    public string Periods { get; set; } = string.Empty;
    public string Result { get; set; } = string.Empty;
}
