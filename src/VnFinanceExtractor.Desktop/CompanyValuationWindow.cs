using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Desktop;

/// <summary>Reviewable valuation assumptions; never invents market prices, share counts or a discount rate.</summary>
public sealed class CompanyValuationWindow : Window
{
    private readonly MarketSummaryItem _latest;
    private readonly string _path;
    private readonly Dictionary<string, (TextBox Input, bool Rate)> _inputs = new();
    private readonly TextBox _sources = new() { MinHeight = 66, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _output = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Background = Brushes.White, BorderThickness = new(0), Padding = new(14), FontSize = 14 };
    private readonly CheckBox _confirmed = new() { Content = "Tôi xác nhận đầu vào, đơn vị và nguồn giả định; đã loại cổ phiếu quỹ/NCI/vốn ưu đãi phù hợp.", Margin = new(0, 12, 0, 12) };
    public bool Saved { get; private set; }

    public CompanyValuationWindow(MarketSummaryItem latest, MarketSummaryItem? previous, string path, bool showHealth = false)
    {
        _latest = latest; _path = path;
        Title = $"{latest.Ticker} — Định giá và sức khỏe doanh nghiệp";
        Width = 1120; Height = 820; MinWidth = 920; MinHeight = 650;
        Background = new SolidColorBrush(Color.FromRgb(245, 247, 251)); WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new(24) };
        var heading = new TextBlock { Text = $"{latest.Ticker}  ·  {latest.PeriodLabel}  ·  {latest.BalanceEvidence.Scope}\n{SectorFinancialAnalyzer.ProfileLabel(latest)}",
            FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 18) };
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        var tabs = new TabControl();
        var valuation = new TabItem { Header = "Định giá theo giá trị doanh nghiệp" };
        var health = new TabItem { Header = "Sức khỏe từ BCTC mới nhất" };
        var healthResult = FinancialHealthAnalyzer.Assess(latest, previous);
        health.Content = new TextBox { Text = healthResult.Status + "\n\n" + healthResult.Detail, IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14, Padding = new(20), Background = Brushes.White, BorderThickness = new(0) };
        var columns = new Grid { Margin = new(14) };
        columns.ColumnDefinitions.Add(new() { Width = new(1.1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        var form = new StackPanel { Margin = new(0, 0, 18, 0) };
        bool financial = FinancialReportingClassifier.IsSpecialized(SectorFinancialAnalyzer.Family(latest));
        form.Children.Add(new TextBlock { Text = financial ? "P/B hợp lý theo ROE bền vững và chi phí vốn chủ" : "DCF FCFF — dòng tiền tự do cho toàn doanh nghiệp",
            FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) });
        string sectorNote = SectorFinancialAnalyzer.Family(latest) switch
        {
            FinancialReportingFamily.CreditInstitution => "Ngân hàng/công ty tài chính: ROE năm bền vững phải phản ánh chi phí tín dụng và vốn cần giữ theo đối tượng. Không dùng nợ vay/FCFF của doanh nghiệp công nghiệp.",
            FinancialReportingFamily.Securities => "Chứng khoán: điều chỉnh NAV theo tài sản tự doanh/cho vay ký quỹ và chất lượng tài sản; ROE bền vững loại lãi tự doanh đột biến. Chưa có dữ liệu để lập SOTP thì không tự dựng SOTP.",
            FinancialReportingFamily.Insurance => "Bảo hiểm: vốn điều chỉnh phải phản ánh đủ dự phòng kỹ thuật, tài sản và vốn thanh toán. Thiếu dữ liệu dự phòng/định phí thì kết quả P/B chỉ là kịch bản, chưa phải định giá actuarial/embedded value.",
            _ => "Doanh nghiệp phi tài chính: FCFF phải phản ánh chu kỳ ngành, tái đầu tư và vốn lưu động; không lấy lợi nhuận kế toán thay dòng tiền. DCF một giai đoạn tăng trưởng không thay được mô hình dự án/SOTP khi ngành cần."
        };
        form.Children.Add(new TextBlock { Text = sectorNote, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new(0, 0, 0, 12) });
        form.Children.Add(new TextBlock { Text = "Nhập tiền theo TỶ VNĐ; cổ phiếu theo TRIỆU CP; tỷ lệ theo %. Không nhập dấu phân cách hàng nghìn. Ô chưa có số liệu để trống; không tự thay bằng 0.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 12) });
        Add(nameof(ValuationAssumptions.CommonSharesMillions), "CP thường lưu hành tại ngày định giá (triệu CP)");
        if (financial)
        {
            Add(nameof(ValuationAssumptions.CommonEquityBillions), "VCSH thuộc cổ đông thường đã điều chỉnh (tỷ VNĐ)");
            Add(nameof(ValuationAssumptions.SustainableRoe), "ROE năm bền vững kỳ vọng (%)", true);
        }
        else
        {
            Add(nameof(ValuationAssumptions.BaseAnnualFcffBillions), "FCFF cả năm chuẩn hóa (tỷ VNĐ)");
            Add(nameof(ValuationAssumptions.ForecastGrowth), "Tăng trưởng FCFF trong 5 năm dự báo (%)", true);
            form.Children.Add(new TextBlock { Text = "FCFF = EBIT × (1 − thuế suất) + khấu hao − Capex − tăng vốn lưu động. CFO − Capex không tự được coi là FCFF; không nhân BCTC quý × 4.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new(0, 4, 0, 10) });
            Add(nameof(ValuationAssumptions.InterestBearingDebtBillions), "Nợ vay chịu lãi, gồm nợ thuê phù hợp (tỷ VNĐ)");
            Add(nameof(ValuationAssumptions.CashBillions), "Tiền không hạn chế sử dụng (tỷ VNĐ)");
            Add(nameof(ValuationAssumptions.NonOperatingInvestmentsBillions), "Giá trị đầu tư ngoài hoạt động (tỷ VNĐ)");
            Add(nameof(ValuationAssumptions.MinorityInterestsBillions), "Giá trị lợi ích không kiểm soát / NCI (tỷ VNĐ)");
            Add(nameof(ValuationAssumptions.PreferredEquityBillions), "Giá trị quyền lợi vốn ưu đãi (tỷ VNĐ)");
        }
        Add(nameof(ValuationAssumptions.DiscountRate), financial ? "Chi phí vốn chủ sở hữu Ke (%)" : "Chi phí vốn bình quân WACC (%)", true);
        Add(nameof(ValuationAssumptions.TerminalGrowth), "Tăng trưởng dài hạn g (%) — phải thấp hơn chiết khấu", true);
        form.Children.Add(new TextBlock { Text = "Nguồn số cổ phiếu, ngày định giá, cơ sở FCFF/ROE, chiết khấu và điều chỉnh vốn (bắt buộc)", TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 5) });
        form.Children.Add(_sources); form.Children.Add(_confirmed);
        var calculate = new Button { Content = "Tính và lưu giả định", Padding = new(18, 10), HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Color.FromRgb(44, 130, 63)), Foreground = Brushes.White };
        calculate.Click += Calculate_Click; form.Children.Add(calculate);
        var scroll = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        columns.Children.Add(scroll); Grid.SetColumn(_output, 1); columns.Children.Add(_output);
        valuation.Content = columns; tabs.Items.Add(valuation); tabs.Items.Add(health); tabs.SelectedIndex = showHealth ? 1 : 0; root.Children.Add(tabs); Content = root;
        try
        {
            var saved = File.Exists(path) ? JsonSerializer.Deserialize<ValuationAssumptions>(File.ReadAllText(path)) : null;
            if (saved != null)
            {
                foreach (var (key, input) in _inputs)
                {
                    var value = (decimal?)typeof(ValuationAssumptions).GetProperty(key)!.GetValue(saved);
                    input.Input.Text = value.HasValue ? (value.Value * (input.Rate ? 100 : 1)).ToString("0.############################", CultureInfo.InvariantCulture) : "";
                }
                _sources.Text = saved.InputSources;
                Render(EnterpriseValuation.Calculate(latest, saved));
            }
            else Render(EnterpriseValuation.Calculate(latest, null));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { _output.Text = "Không đọc được giả định đã lưu: " + ex.Message; }

        void Add(string key, string label, bool rate = false)
        {
            form.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 4) });
            var input = new TextBox { Padding = new(8, 5), FontSize = 14 };
            _inputs[key] = (input, rate); form.Children.Add(input);
        }
    }

    private async void Calculate_Click(object sender, RoutedEventArgs e)
    {
        var a = new ValuationAssumptions { Ticker = _latest.Ticker, ReportPeriod = _latest.PeriodLabel, Scope = _latest.BalanceEvidence.Scope,
            BalanceSource = _latest.BalanceSheetSource, ReportFingerprint = EnterpriseValuation.ContextFingerprint(_latest), UpdatedAt = DateTime.UtcNow,
            InputSources = _sources.Text.Trim(), Confirmed = _confirmed.IsChecked == true };
        foreach (var (key, input) in _inputs)
        {
            string text = input.Input.Text.Trim();
            if (text.Length == 0) continue;
            if (!decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value))
            { _output.Text = "Số không hợp lệ; dùng dấu phẩy hoặc chấm thập phân, không có dấu phân cách hàng nghìn: " + text; input.Input.Focus(); return; }
            typeof(ValuationAssumptions).GetProperty(key)!.SetValue(a, input.Rate ? value / 100 : value);
        }
        var result = EnterpriseValuation.Calculate(_latest, a); Render(result);
        if (!a.Confirmed || string.IsNullOrWhiteSpace(a.InputSources)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temporary = _path + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(a, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, _path, true); Saved = true;
            _output.Text += "\n\nĐã lưu giả định tại: " + _path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _output.Text += "\nKhông lưu được giả định: " + ex.Message; }
    }

    private void Render(EnterpriseValuationResult result)
    {
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        _output.Text = result.Model + "\n\n" + (result.PriceVnd.HasValue ? result.PriceVnd.Value.ToString("N0", culture) + " VNĐ/CP\n\n" : "Chưa có giá ước tính\n\n")
            + result.Status + "\n\n" + result.Formula
            + (result.EnterpriseValueBillions.HasValue ? "\n\nEV: " + result.EnterpriseValueBillions.Value.ToString("N2", culture) + " tỷ VNĐ" : "")
            + (result.CommonEquityValueBillions.HasValue ? "\nGiá trị vốn CP thường: " + result.CommonEquityValueBillions.Value.ToString("N2", culture) + " tỷ VNĐ" : "")
            + (result.Missing.Count > 0 ? "\n\nCần bổ sung:\n" + string.Join("\n", result.Missing.Select(x => "• " + x)) : "")
            + "\n\nĐây là giá trị theo mô hình và giả định, không phải giá giao dịch. Kết quả được khóa theo kỳ/phạm vi và dữ liệu BCTC; báo cáo thay đổi phải xác nhận lại.";
    }
}
