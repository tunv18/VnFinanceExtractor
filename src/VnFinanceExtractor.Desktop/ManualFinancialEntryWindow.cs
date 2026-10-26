using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Desktop;

/// <summary>Edits only missing/user-entered fields; original PDF values remain immutable.</summary>
public sealed class ManualFinancialEntryWindow : Window
{
    private sealed class InputRow : System.ComponentModel.INotifyPropertyChanged
    {
        public int Index { get; init; }
        public string Statement { get; init; } = "";
        public string Field { get; init; } = "";
        public string Label { get; init; } = "";
        public string Unit { get; set; } = "Chưa chọn";
        public string PeriodBasis { get; set; } = "Chưa chọn";
        private string _valueText = "";
        public string ValueText { get => _valueText; set { _valueText = value; PropertyChanged?.Invoke(this, new(nameof(ValueText))); PropertyChanged?.Invoke(this, new(nameof(Preview))); } }
        public string Preview => decimal.TryParse(ValueText.Trim().Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out decimal amount) ? amount.ToString("#,0.############################", CultureInfo.GetCultureInfo("vi-VN")) : "Chưa nhập / không hợp lệ";
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public string Existing { get; init; } = "Chưa có số liệu";
    }
    private readonly SqliteDatabase _db;
    private readonly string _ticker;
    private readonly ComboBox _year = new() { Width = 110, Margin = new(0, 0, 10, 0) };
    private readonly ComboBox _quarter = new() { Width = 120, Margin = new(0, 0, 10, 0) };
    private readonly ComboBox _scope = new() { Width = 140, ItemsSource = new[] { "Hợp nhất", "Riêng lẻ" }, SelectedIndex = 0, Margin = new(0, 0, 10, 0) };
    private readonly ComboBox _bulkUnit = new() { Width = 125, Margin = new(0, 0, 8, 0) };
    private readonly ComboBox _isBasis = new() { Width = 160, ItemsSource = new[] { "Chưa chọn", "Quý đơn lẻ", "Lũy kế" }, SelectedIndex = 0, Margin = new(0, 0, 8, 0), ToolTip = "Cơ sở KQKD" };
    private readonly ComboBox _cfBasis = new() { Width = 160, ItemsSource = new[] { "Chưa chọn", "Quý đơn lẻ", "Lũy kế" }, SelectedIndex = 0, Margin = new(0, 0, 8, 0), ToolTip = "Cơ sở LCTT" };
    private readonly Dictionary<string, decimal> _pendingValues = new();
    private readonly TextBox _source = new() { MaxLength = 4000, MinWidth = 500, Padding = new(8), Margin = new(0, 4, 0, 8) };
    private readonly CheckBox _confirm = new() { Content = "Tôi xác nhận số nhập cùng mã, kỳ, phạm vi và cơ sở cột số liệu của báo cáo đang bổ sung.", Margin = new(0, 6, 0, 10) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 5, 0, 8) };
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 34, Background = Brushes.White, SelectionMode = DataGridSelectionMode.Single };
    private readonly ComboBox _family = new() { Width = 205, Margin = new(10, 0, 0, 0),
        ItemsSource = Enum.GetValues<FinancialReportingFamily>().Select(f => new KeyValuePair<FinancialReportingFamily, string>(f, FinancialReportingClassifier.Label(f))).ToArray(),
        DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = FinancialReportingFamily.Unknown };
    private bool _settingFamily, _familyInitialized;
    private int _loadVersion;
    private List<InputRow> _rows = [];
    private bool _loading = true;
    public bool Saved { get; private set; }
    public int SelectedYear => _year.SelectedItem is int value ? value : 0;
    public int SelectedQuarter => _quarter.SelectedIndex;
    private static readonly Dictionary<string, decimal> Units = new() { ["Chưa chọn"] = 0m, ["VNĐ"] = 1m, ["VNĐ/CP"] = 1m, ["Nghìn VNĐ"] = 1000m, ["Triệu VNĐ"] = 1000000m, ["Tỷ VNĐ"] = 1000000000m };

    public ManualFinancialEntryWindow(SqliteDatabase db, string ticker, int year, int quarter)
    {
        _db = db; _ticker = ticker;
        Title = $"{ticker} — Bổ sung BCTC bằng tay";
        Width = 1120; Height = 800; MinWidth = 900; MinHeight = 650;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = new SolidColorBrush(Color.FromRgb(245, 245, 248));
        var root = new DockPanel { Margin = new(20) };
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top);
        top.Children.Add(new TextBlock { Text = $"{ticker} · Bổ sung các chỉ tiêu còn thiếu", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 12) });
        var filters = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (int value in Enumerable.Range(2000, Math.Max(DateTime.Now.Year, year) - 1999).Reverse()) _year.Items.Add(value);
        _year.SelectedItem = year; _quarter.ItemsSource = new[] { "BCTC năm", "Quý 1", "Quý 2", "Quý 3", "Quý 4" }; _quarter.SelectedIndex = quarter;
        filters.Children.Add(_year); filters.Children.Add(_quarter); filters.Children.Add(_scope); filters.Children.Add(_family); top.Children.Add(filters);
        top.Children.Add(new TextBlock { Text = "Nguồn đối chiếu / trang PDF / URL / ghi chú người nhập (bắt buộc)", Margin = new(0, 12, 0, 0) });
        top.Children.Add(_source);
        top.Children.Add(new TextBlock { Text = "Nhập số theo đơn vị từng dòng. Không dùng dấu phân tách hàng nghìn; dùng dấu phẩy hoặc chấm cho phần thập phân. Chỉ số tài chính được tính tự động.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray });
        var pending = new Button { Content = "Nạp các ô nguồn đang chờ xác minh", Padding = new(10, 6, 10, 6), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 10, 0, 8) };
        pending.Click += (_, _) =>
        {
            int count = 0;
            foreach (var row in _rows.Where(r => r.ValueText.Length == 0 && _pendingValues.ContainsKey(r.Field)))
            { row.ValueText = _pendingValues[row.Field].ToString(CultureInfo.InvariantCulture); count++; }
            _status.Text = $"Đã nạp {count} ô nguồn. Chọn đúng ĐVT và cơ sở KQKD/LCTT riêng; đối chiếu nguồn rồi xác nhận để lưu. Chưa thay đổi BCTC.";
        };
        top.Children.Add(pending);
        var bulk = new WrapPanel { Margin = new(0, 0, 0, 8) };
        _bulkUnit.ItemsSource = Units.Keys.Where(k => k != "VNĐ/CP").ToArray(); _bulkUnit.SelectedItem = "Chưa chọn";
        bulk.Children.Add(new TextBlock { Text = "ĐVT chung: ", VerticalAlignment = VerticalAlignment.Center }); bulk.Children.Add(_bulkUnit);
        bulk.Children.Add(new TextBlock { Text = "KQKD: ", VerticalAlignment = VerticalAlignment.Center }); bulk.Children.Add(_isBasis);
        bulk.Children.Add(new TextBlock { Text = "LCTT: ", VerticalAlignment = VerticalAlignment.Center }); bulk.Children.Add(_cfBasis);
        var apply = new Button { Content = "Áp dụng lựa chọn", Padding = new(8, 5, 8, 5) };
        apply.Click += (_, _) =>
        {
            foreach (var row in _rows)
            {
                if (row.Field != "BasicEarningsPerShare" && _bulkUnit.SelectedItem is string unit && unit != "Chưa chọn") row.Unit = unit;
                if (SelectedQuarter > 0 && row.Statement == "IS" && _isBasis.SelectedItem is string ib && ib != "Chưa chọn") row.PeriodBasis = ib;
                if (SelectedQuarter > 0 && row.Statement == "CF" && _cfBasis.SelectedItem is string cb && cb != "Chưa chọn") row.PeriodBasis = cb;
            }
            _grid.Items.Refresh();
        };
        bulk.Children.Add(apply); top.Children.Add(bulk);
        top.Children.Add(_status); root.Children.Add(top);
        var bottom = new StackPanel(); DockPanel.SetDock(bottom, Dock.Bottom); bottom.Children.Add(_confirm);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = new Button { Content = "Lưu & đồng bộ file", Padding = new(18, 9, 18, 9), Background = new SolidColorBrush(Color.FromRgb(44, 160, 28)), Foreground = Brushes.White, Margin = new(0, 0, 10, 0) };
        save.Click += Save_Click;
        var close = new Button { Content = "Đóng", Padding = new(18, 9, 18, 9) }; close.Click += (_, _) => Close();
        buttons.Children.Add(save); buttons.Children.Add(close); bottom.Children.Add(buttons); root.Children.Add(bottom);
        void ReadOnly(string header, string property, double width) => _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(property), IsReadOnly = true, Width = width });
        ReadOnly("STT", nameof(InputRow.Index), 50); ReadOnly("Bảng", nameof(InputRow.Statement), 60); ReadOnly("Chỉ tiêu", nameof(InputRow.Label), 340); ReadOnly("Hiện trạng", nameof(InputRow.Existing), 150);
        _grid.Columns.Add(new DataGridComboBoxColumn { Header = "Đơn vị nhập", ItemsSource = Units.Keys.ToArray(), SelectedItemBinding = new Binding(nameof(InputRow.Unit)) { Mode = BindingMode.TwoWay }, Width = 120 });
        _grid.Columns.Add(new DataGridComboBoxColumn { Header = "Cơ sở riêng từng dòng", ItemsSource = new[] { "Chưa chọn", "Cuối kỳ", "Năm", "Quý đơn lẻ", "Lũy kế" }, SelectedItemBinding = new Binding(nameof(InputRow.PeriodBasis)) { Mode = BindingMode.TwoWay }, Width = 140 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Giá trị xác nhận / nhập tay", Binding = new Binding(nameof(InputRow.ValueText)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        ReadOnly("Xem trước số sẽ lưu", nameof(InputRow.Preview), 160);
        root.Children.Add(_grid); Content = root;
        _family.SelectionChanged += (sender, args) => { if (!_settingFamily) Reload_Changed(sender, args); };
        _year.SelectionChanged += (sender, args) => { _familyInitialized = false; Reload_Changed(sender, args); };
        _quarter.SelectionChanged += (sender, args) => { _familyInitialized = false; Reload_Changed(sender, args); };
        Loaded += async (_, _) => { _loading = false; await LoadRowsAsync(); };
    }

    private async void Reload_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) await LoadRowsAsync();
    }

    private async Task LoadRowsAsync()
    {
        try
        {
            int version = ++_loadVersion;
            int year = SelectedYear, quarter = SelectedQuarter;
            _isBasis.IsEnabled = _cfBasis.IsEnabled = quarter > 0;
            var data = await _db.GetMarketSummaryItemsAsync(year, _ticker);
            if (version != _loadVersion || year != SelectedYear || quarter != SelectedQuarter) return;
            var report = data.FirstOrDefault(x => x.Quarter == quarter) ?? new MarketSummaryItem { Ticker = _ticker, Year = year, Quarter = quarter };
            if (!_familyInitialized)
            {
                var family = SectorFinancialAnalyzer.Family(report);
                _settingFamily = true; _family.SelectedValue = family; _settingFamily = false; _familyInitialized = true;
            }
            var selectedFamily = _family.SelectedValue is FinancialReportingFamily value ? value : FinancialReportingFamily.Unknown;
            _rows = []; _pendingValues.Clear();
            foreach (var field in FinancialFieldCatalog.EditableFields(selectedFamily))
            {
                var proof = field.Statement == "BS" ? report.BalanceEvidence : field.Statement == "IS" ? report.IncomeEvidence : report.CashFlowEvidence;
                var property = typeof(MarketSummaryItem).GetProperty(field.Field);
                var existing = property != null ? (decimal?)property.GetValue(report) : VerifiedFinancialData.Has(proof, field.Field) && proof.Values.TryGetValue(field.Field, out var exact) ? exact : (decimal?)null;
                bool editableManual = proof.SupplementarySources.TryGetValue(field.Field, out var reference) && reference.StartsWith("MANUAL:");
                if (existing.HasValue && !editableManual) continue;
                string unit = field.Field == "BasicEarningsPerShare" ? "VNĐ/CP" : Units.FirstOrDefault(x => x.Key != "VNĐ/CP" && x.Value == proof.UnitMultiplier).Key ?? "Chưa chọn";
                if (proof.UnverifiedFields.Contains(field.Field) && proof.Values.TryGetValue(field.Field, out var pendingAmount)) _pendingValues[field.Field] = pendingAmount;
                _rows.Add(new() { PeriodBasis = field.Statement == "BS" ? "Cuối kỳ" : quarter == 0 ? "Năm" : proof.PeriodBasis is "Quý đơn lẻ" or "Lũy kế" ? proof.PeriodBasis : "Chưa chọn", Index = _rows.Count + 1, Field = field.Field, Statement = field.Statement, Label = field.Label, Unit = unit,
                    Existing = editableManual ? "Đã nhập tay; có thể sửa" : proof.UnverifiedFields.Contains(field.Field) && proof.Values.TryGetValue(field.Field, out var ocr) ? "Nguồn chờ xác minh: " + ocr.ToString(CultureInfo.InvariantCulture) : "Chưa có số liệu", ValueText = editableManual ? existing!.Value.ToString(CultureInfo.InvariantCulture) : "" });
            }
            if (report.BalanceEvidence.Scope is "Hợp nhất" or "Riêng lẻ") _scope.SelectedItem = report.BalanceEvidence.Scope;
            _grid.ItemsSource = _rows;
            _status.Text = $"Năm {year}, {(quarter == 0 ? "cả năm" : "quý " + quarter)}: {_rows.Count} ô thiếu/nhập tay có thể bổ sung. Số PDF đã xác minh không được ghi đè.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_confirm.IsChecked != true || string.IsNullOrWhiteSpace(_source.Text))
        { MessageBox.Show("Cần ghi nguồn đối chiếu và xác nhận cơ sở số liệu trước khi lưu."); return; }
        _grid.CommitEdit(DataGridEditingUnit.Cell, true); _grid.CommitEdit(DataGridEditingUnit.Row, true);
        try
        {
            var entries = new List<FinancialSupplement>();
            foreach (var row in _rows.Where(r => !string.IsNullOrWhiteSpace(r.ValueText)))
            {
                if (row.Field != "BasicEarningsPerShare" && row.Unit == "VNĐ/CP") throw new ArgumentException("Đơn vị VNĐ/CP chỉ dùng cho EPS.");
                if (row.Field == "BasicEarningsPerShare" && row.Unit != "VNĐ/CP") throw new ArgumentException("EPS cần đơn vị VNĐ/CP, độc lập đơn vị tiền toàn bảng.");
                string text = row.ValueText.Trim().Replace(',', '.');
                if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value))
                    throw new ArgumentException($"{row.Label}: nhập số không có phân tách hàng nghìn.");
                entries.Add(new(_ticker, SelectedYear, SelectedQuarter, row.Field, value, row.Unit, Units[row.Unit],
                    _scope.SelectedItem!.ToString()!, row.PeriodBasis,
                    "MANUAL", _source.Text.Trim(), DateTime.UtcNow, true,
                    ReportingFamily: _family.SelectedValue is FinancialReportingFamily family ? family : FinancialReportingFamily.Unknown));
            }
            if (entries.Count == 0) throw new ArgumentException("Chưa nhập giá trị nào.");
            IsEnabled = false;
            await _db.SaveSupplementsAsync(entries);
            Saved = true; DialogResult = true;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Chưa lưu được", MessageBoxButton.OK, MessageBoxImage.Warning); IsEnabled = true; }
    }
}
