using System.IO;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;

namespace VnFinanceExtractor.Desktop;

/// <summary>Explicit assumptions, actual price imports, source-derived beta/CAPM and auditable valuation scenarios.</summary>
public sealed class CompanyValuationWindow : Window
{
    private readonly MarketSummaryItem _latest;
    private readonly MarketSummaryItem? _previous;
    private readonly IEnumerable<MarketSummaryItem> _history;
    private readonly string _path;
    private readonly bool _financial;
    private readonly Dictionary<string, (TextBox Input, bool Rate)> _inputs = new();
    private readonly TextBox _sources = Box(true), _forecast = Box(true), _output = Box(true), _riskOutput = Box(true), _healthOutput = Box(true);
    private readonly ComboBox _discount = Choice<DiscountRateMethod>(), _fcff = Choice<FcffInputMethod>(), _financialModel = Choice<FinancialValuationMethod>();
    private readonly ComboBox _sampling = Choice<ReturnSampling>(), _basis = Choice<PriceReturnBasis>();
    private readonly DatePicker _reportEnd = new() { Margin = new(0, 5, 0, 10) };
    private readonly DatePicker _date = new() { SelectedDate = DateTime.Today, Margin = new(0, 5, 0, 10) };
    private readonly TextBox _years = new() { Text = "5" }, _minimum = new() { Text = "52" }, _benchmark = new() { Text = "VNINDEX" };
    private readonly CheckBox _confirmed = new() { Content = new TextBlock { Text = "Xác nhận nguồn, giả định, cùng ngày/đơn vị/phạm vi; đã xét CP quỹ, pha loãng, NCI và vốn ưu đãi.", TextWrapping = TextWrapping.Wrap }, Margin = new(0, 12, 0, 12) };
    private readonly CheckBox _adjusted = new() { Content = "Tôi đã đối chiếu hai chuỗi giá cùng VNĐ/cơ sở lợi suất, điều chỉnh chia tách/quyền/cổ tức phù hợp lựa chọn.", Margin = new(0, 8, 0, 12) };
    private MarketRiskHistory? _prices;
    private Dictionary<DateOnly, decimal>? _stockPrices, _indexPrices;
    private string _stockHash = "", _indexHash = "", _stockSource = "", _indexSource = "", _indexSymbol = "";
    public bool Saved { get; private set; }
    private static TextBox Box(bool multi = false) => new() { AcceptsReturn = multi, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(10), FontSize = 14, MinHeight = multi ? 66 : 28 };
    private static ComboBox Choice<T>() where T : struct, Enum => new() { ItemsSource = Enum.GetValues<T>(), SelectedIndex = 0, Margin = new(0, 5, 0, 10) };
    private static void Label(Panel panel, string text) => panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 4) });
    private static void Note(Panel panel, string text) => panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new(0, 6, 0, 12) });
    private void Add(Panel panel, string key, string label, bool rate = false)
    {
        Label(panel, label); var input = Box(); _inputs[key] = (input, rate); panel.Children.Add(input);
    }
    private static void Button(Panel panel, string label, RoutedEventHandler click)
    {
        var button = new Button { Content = label, Padding = new(14, 9, 14, 9), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 5, 0, 8) };
        button.Click += click; panel.Children.Add(button);
    }
    public CompanyValuationWindow(MarketSummaryItem latest, MarketSummaryItem? previous, string path, bool showHealth = false, IEnumerable<MarketSummaryItem>? history = null)
    {
        _latest = latest; _previous = previous; _path = path; _history = history ?? [];
        _financial = FinancialReportingClassifier.IsSpecialized(SectorFinancialAnalyzer.Family(latest));
        Title = $"{latest.Ticker} — Định giá, beta và sức khỏe"; Width = 1240; Height = 900; MinWidth = 980; MinHeight = 680;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = new SolidColorBrush(Color.FromRgb(245, 247, 251));
        var root = new DockPanel { Margin = new(22) };
        var heading = new TextBlock { Text = $"{latest.Ticker} · {latest.PeriodLabel} · {latest.BalanceEvidence.Scope}\n{SectorFinancialAnalyzer.ProfileLabel(latest)}", FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 16) };
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        var tabs = new TabControl(); var form = new StackPanel { Margin = new(14) }; var risk = new StackPanel { Margin = new(14) };
        Note(form, "Tiền: tỷ VNĐ; số CP: triệu CP; tỷ lệ: %. Không có dấu phân tách hàng nghìn. Kết quả là kịch bản theo giả định, không phải giá thị trường hay khuyến nghị mua/bán.");

        var autoBanner = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(28, 16, 185, 129)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var bannerStack = new StackPanel();
        bannerStack.Children.Add(new TextBlock
        {
            Text = $"📊 Đã tự động nạp số liệu từ BCTC kỳ gần nhất: {latest.PeriodLabel} ({latest.BalanceEvidence?.Scope ?? "Hợp nhất"})",
            FontWeight = FontWeights.Bold,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(6, 95, 70))
        });
        bannerStack.Children.Add(new TextBlock
        {
            Text = "Số CP lưu hành, vốn CSH, tiền mặt, nợ vay, FCFF và ROE đã được trích xuất tự động từ BCTC gần nhất. Bạn có thể điều chỉnh bất kỳ số liệu nào bên dưới.",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(4, 120, 87)),
            Margin = new Thickness(0, 3, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
        autoBanner.Child = bannerStack;
        form.Children.Add(autoBanner);

        var resetBtn = new Button
        {
            Content = "⚡ Nạp lại toàn bộ số liệu gốc từ BCTC gần nhất",
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 0, 12),
            Background = new SolidColorBrush(Color.FromRgb(240, 253, 244)),
            Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52)),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        resetBtn.Click += (_, _) =>
        {
            var def = EnterpriseValuation.CreateDefaultAssumptions(_latest);
            ApplyAssumptionsToForm(def);
            Render(EnterpriseValuation.Calculate(_latest, def));
        };
        form.Children.Add(resetBtn);

        _reportEnd.SelectedDate = new ReportPeriod(latest.Year, latest.Quarter).EndOfPeriodDate;
        _date.SelectedDate = DateTime.Today;

        var dateExpander = new Expander
        {
            Header = $"⚙ Tùy chọn ngày BCTC (Tự động theo BCTC: {latest.PeriodLabel} · Ngày định giá: {DateTime.Today:dd/MM/yyyy})",
            FontSize = 11,
            Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 0, 0, 10),
            IsExpanded = false
        };
        var datePanel = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
        Label(datePanel, "Ngày kết thúc kỳ BCTC thực tế (tự động theo kỳ BCTC)");
        datePanel.Children.Add(_reportEnd);
        Label(datePanel, "Ngày định giá (tự động là ngày hôm nay)");
        datePanel.Children.Add(_date);
        dateExpander.Content = datePanel;
        form.Children.Add(dateExpander);

        Label(form, "Số năm dự báo (1–20)"); form.Children.Add(_years);
        Add(form, nameof(ValuationAssumptions.CommonSharesMillions), "CP thường lưu hành tại ngày định giá (triệu CP), xét pha loãng");
        Label(form, "Chi phí vốn: Manual = nhập có nguồn; Capm = tính beta → Ke/WACC ở tab kế tiếp"); form.Children.Add(_discount);
        _discount.SelectedItem = DiscountRateMethod.Manual;
        Add(form, nameof(ValuationAssumptions.DiscountRate), _financial ? "Ke thủ công (%) — dùng khi chọn Manual" : "WACC thủ công (%) — dùng khi chọn Manual", true);
        Add(form, nameof(ValuationAssumptions.TerminalGrowth), "Tăng trưởng dài hạn g (%) < Ke/WACC", true);
        if (_financial)
        {
            Label(form, "StableJustifiedPb = P/B ổn định; ResidualIncome = thu nhập thặng dư nhiều năm"); form.Children.Add(_financialModel);
            _financialModel.SelectedItem = FinancialValuationMethod.ResidualIncome;
            Add(form, nameof(ValuationAssumptions.CommonEquityBillions), "Vốn cổ đông thường đã điều chỉnh (tỷ VNĐ)");
            Add(form, nameof(ValuationAssumptions.SustainableRoe), "ROE bền vững dài hạn (%)", true);
            Add(form, nameof(ValuationAssumptions.InitialForecastRoe), "ROE năm đầu dự báo (%) — ResidualIncome", true);
            Add(form, nameof(ValuationAssumptions.ForecastBookGrowth), "Tăng trưởng vốn trong giai đoạn dự báo (%) — ResidualIncome", true);
            Note(form, "Ngân hàng: kiểm tra NIM, CASA, CoR, nợ xấu, bao phủ và CAR để xây ROE/vốn. Chứng khoán: điều chỉnh NAV, ký quỹ/tự doanh. Bảo hiểm: xét dự phòng/vốn thanh toán; mô hình chưa phải embedded value. Thu nhập thặng dư giả định clean surplus, ROE chuyển dần về mức dài hạn, không tự giả định phát hành thêm.");
        }
        else
        {
            Label(form, "DirectNormalized = FCFF đã chuẩn hóa; OperatingBridge = tính từ EBIT, thuế, khấu hao, Capex, VLĐ"); form.Children.Add(_fcff);
            _fcff.SelectedItem = FcffInputMethod.OperatingBridge;
            Add(form, nameof(ValuationAssumptions.BaseAnnualFcffBillions), "FCFF chuẩn hóa 12 tháng (tỷ VNĐ) — DirectNormalized");
            Add(form, nameof(ValuationAssumptions.NormalizedOperatingEbitBillions), "EBIT hoạt động chuẩn hóa 12 tháng (tỷ VNĐ) — OperatingBridge");
            Add(form, nameof(ValuationAssumptions.OperatingTaxRate), "Thuế suất hoạt động (%) — không tự thay bằng thuế/LNTT", true);
            Add(form, nameof(ValuationAssumptions.AnnualDepreciationBillions), "Khấu hao/phân bổ 12 tháng (tỷ VNĐ)");
            Add(form, nameof(ValuationAssumptions.AnnualCapexBillions), "Capex hoạt động 12 tháng, số chi dương (tỷ VNĐ)");
            Add(form, nameof(ValuationAssumptions.OperatingWorkingCapitalStartBillions), "VLĐ hoạt động đầu 12 tháng, loại tiền/nợ vay (tỷ VNĐ)");
            Add(form, nameof(ValuationAssumptions.OperatingWorkingCapitalEndBillions), "VLĐ hoạt động cuối 12 tháng, cùng định nghĩa (tỷ VNĐ)");
            Add(form, nameof(ValuationAssumptions.ForecastGrowth), "Tăng trưởng FCFF dự báo (%)", true);
            Label(form, "Hoặc nhập FCFF từng năm (tỷ VNĐ), cách nhau bằng dấu ; — ghi đè dự báo tăng trưởng, cho phép năm đầu âm"); form.Children.Add(_forecast);
            Note(form, "FCFF = EBIT hoạt động × (1−thuế) + khấu hao − Capex − ΔVLĐ hoạt động. Không tự lấy LN HĐKD theo mẫu kế toán làm EBIT thuần hoạt động, CFO−Capex làm FCFF hoặc nhân quý × 4. Dự báo tăng trưởng cần tương ứng tái đầu tư; Gordon dùng FCFF năm cuối dương.");
            Add(form, nameof(ValuationAssumptions.InterestBearingDebtBillions), "Giá trị nợ vay/thuê khi chuyển EV sang vốn cổ đông (tỷ VNĐ)");
            Add(form, nameof(ValuationAssumptions.CashBillions), "Tiền ngoài hoạt động, không hạn chế sử dụng (tỷ VNĐ), tránh cộng trùng");
            Add(form, nameof(ValuationAssumptions.NonOperatingInvestmentsBillions), "Giá trị đầu tư ngoài hoạt động (tỷ VNĐ)");
            Add(form, nameof(ValuationAssumptions.MinorityInterestsBillions), "Giá trị NCI / lợi ích không kiểm soát (tỷ VNĐ)");
            Add(form, nameof(ValuationAssumptions.PreferredEquityBillions), "Giá trị vốn ưu đãi (tỷ VNĐ)");
        }
        Label(form, "Nguồn/giải thích giả định: chuẩn hóa lợi nhuận, tái đầu tư, vốn, thời điểm, chiết khấu và quyền cổ đông"); form.Children.Add(_sources); form.Children.Add(_confirmed);
        Button(form, "Tính và lưu giả định", Calculate_Click);
        Note(risk, "Beta từ chuỗi giá thật cùng ngày. Mặc định 52 lợi suất tuần hoàn tất là chính sách mẫu, không phải chuẩn bắt buộc; nên xem lịch sử dài hơn và độ ổn định. Không đặt beta=1 hoặc lấy beta từ BCTC.");
        Label(risk, "Chỉ số tham chiếu đúng nguồn"); risk.Children.Add(_benchmark);
        Label(risk, "Tần suất: Weekly = tuần hoàn tất; Daily = ngày nguồn"); risk.Children.Add(_sampling); _sampling.SelectedItem = ReturnSampling.Weekly;
        _sampling.SelectionChanged += (_, _) => _minimum.Text = _sampling.SelectedItem is ReturnSampling.Daily ? "126" : "52";
        Label(risk, "Số lợi suất tối thiểu (30–5000)"); risk.Children.Add(_minimum);
        Label(risk, "Cơ sở: SplitAndRightsAdjustedPrice = giá điều chỉnh quyền/chia tách; TotalReturn = gồm cổ tức tái đầu tư ở cả hai chuỗi"); risk.Children.Add(_basis);
        Note(risk, "CSV UTF-8, ngày yyyy-MM-dd, số dùng dấu chấm thập phân. Ghép sẵn: Date,StockAdjustedClose,BenchmarkAdjustedClose. Hai CSV riêng: mỗi file Date,AdjustedClose; chỉ ghép ngày thực sự có ở cả hai, không nội suy.");
        Button(risk, "Nạp CSV giá ghép sẵn…", async (_, _) => await ImportPricesAsync("paired"));
        Button(risk, "Nạp CSV giá cổ phiếu…", async (_, _) => await ImportPricesAsync("stock"));
        Button(risk, "Nạp CSV giá chỉ số…", async (_, _) => await ImportPricesAsync("index"));
        _adjusted.Content = new TextBlock { Text = $"Tôi xác nhận đúng mã {_latest.Ticker}/chỉ số đã chọn, cùng VNĐ/cơ sở lợi suất và điều chỉnh quyền/chia tách/cổ tức phù hợp.", TextWrapping = TextWrapping.Wrap };
        _benchmark.TextChanged += (_, _) => _adjusted.IsChecked = false;
        _basis.SelectionChanged += (_, _) => _adjusted.IsChecked = false;
        risk.Children.Add(_adjusted);
        Add(risk, nameof(ValuationAssumptions.RiskFreeRate), "Lãi suất phi rủi ro năm Rf (%) — nguồn VNĐ, kỳ hạn phù hợp", true);
        Add(risk, nameof(ValuationAssumptions.EquityRiskPremium), "Phần bù rủi ro thị trường cổ phiếu năm ERP (%) — tránh tính trùng rủi ro quốc gia", true);
        if (!_financial)
        {
            Add(risk, nameof(ValuationAssumptions.SpotPriceVnd), "Thị giá thực tế tại ngày định giá (VNĐ/CP), không dùng giá lịch sử điều chỉnh thay thị giá");
            Add(risk, nameof(ValuationAssumptions.DebtMarketValueBillions), "Giá trị thị trường nợ vay/thuê cho trọng số WACC (tỷ VNĐ)");
            Add(risk, nameof(ValuationAssumptions.PreTaxDebtCost), "Chi phí nợ trước thuế Kd (%)", true);
            Add(risk, nameof(ValuationAssumptions.MinorityEquityCost), "Chi phí vốn NCI (%) nếu có NCI", true);
            Add(risk, nameof(ValuationAssumptions.PreferredEquityCost), "Chi phí vốn ưu đãi (%) nếu có", true);
            Add(risk, nameof(ValuationAssumptions.MarginalTaxRate), "Thuế suất biên cho lá chắn thuế (%) — xét khả năng khấu trừ/sử dụng", true);
        }
        Button(risk, "Tính beta và Ke / WACC", (_, _) => { try { RenderRisk(CostOfCapital.Calculate(ReadAssumptions(), _financial)); } catch (ArgumentException ex) { _riskOutput.Text = ex.Message; } });
        Note(risk, "CAPM: Ke = Rf + beta × ERP. WACC = Ke×E/(D+E) + Kd×(1−T)×D/(D+E), dùng trọng số giá trị thị trường; Có NCI/vốn ưu đãi thì thêm trọng số và chi phí vốn riêng; D=NCI=vốn ưu đãi=0 thì WACC=Ke. Chuỗi giá cũ quá 31 ngày tại ngày định giá bị chặn. Ngân hàng dùng Ke, không dùng WACC công nghiệp.");
        tabs.Items.Add(new TabItem { Header = "Định giá", Content = Split(form, _output) });
        tabs.Items.Add(new TabItem { Header = "Beta & chi phí vốn", Content = Split(risk, _riskOutput) });
        _healthOutput.IsReadOnly = true; tabs.Items.Add(new TabItem { Header = "Sức khỏe & chỉ tiêu ngành", Content = _healthOutput });
        tabs.SelectedIndex = showHealth ? 2 : 0; root.Children.Add(tabs); Content = root;
        try
        {
            var saved = File.Exists(path) ? JsonSerializer.Deserialize<ValuationAssumptions>(File.ReadAllText(path)) : null;
            if (saved != null)
            {
                ApplyAssumptionsToForm(saved);
                _prices = saved.PriceHistory;
                if (_prices != null) { _benchmark.Text = _prices.Benchmark; _sampling.SelectedItem = _prices.Sampling; _minimum.Text = _prices.MinimumObservations.ToString(); _basis.SelectedItem = _prices.ReturnBasis; _adjusted.IsChecked = _prices.AdjustmentConfirmed; }
                Render(EnterpriseValuation.Calculate(latest, saved));
                if (saved.PriceHistory != null) RenderRisk(CostOfCapital.Calculate(saved, _financial));
            }
            else
            {
                var defaults = EnterpriseValuation.CreateDefaultAssumptions(latest);
                ApplyAssumptionsToForm(defaults);
                Render(EnterpriseValuation.Calculate(latest, defaults));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException) { _output.Text = "Không đọc được giả định: " + ex.Message; }
        RenderHealth(null);
    }

    private void ApplyAssumptionsToForm(ValuationAssumptions a)
    {
        foreach (var (key, input) in _inputs)
        {
            var prop = typeof(ValuationAssumptions).GetProperty(key);
            if (prop == null) continue;
            var value = (decimal?)prop.GetValue(a);
            input.Input.Text = value.HasValue
                ? (value.Value * (input.Rate ? 100 : 1)).ToString("0.##", CultureInfo.InvariantCulture)
                : "";
        }
        _discount.SelectedItem = a.DiscountMethod;
        _fcff.SelectedItem = a.FcffMethod;
        _financialModel.SelectedItem = a.FinancialMethod;
        _years.Text = a.ForecastYears.ToString(CultureInfo.InvariantCulture);
        if (a.ReportEndDate.HasValue) _reportEnd.SelectedDate = a.ReportEndDate.Value.ToDateTime(TimeOnly.MinValue);
        _date.SelectedDate = a.ValuationDate.ToDateTime(TimeOnly.MinValue);
        _sources.Text = a.InputSources;
        _confirmed.IsChecked = a.Confirmed;
        if (a.ExplicitFcffForecastBillions != null && a.ExplicitFcffForecastBillions.Count > 0)
            _forecast.Text = string.Join(";", a.ExplicitFcffForecastBillions.Select(x => x.ToString(CultureInfo.InvariantCulture)));
    }
    private static Grid Split(Panel form, TextBox output)
    {
        var grid = new Grid(); grid.ColumnDefinitions.Add(new() { Width = new(1.15, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        grid.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        output.IsReadOnly = true; output.Margin = new(12); Grid.SetColumn(output, 1); grid.Children.Add(output); return grid;
    }
    private ValuationAssumptions ReadAssumptions()
    {
        if (_date.SelectedDate == null || _reportEnd.SelectedDate == null || !int.TryParse(_years.Text, out int years) || years is < 1 or > 20) throw new ArgumentException("Chọn ngày định giá và số năm dự báo 1–20.");
        var a = new ValuationAssumptions { Ticker = _latest.Ticker, ReportPeriod = _latest.PeriodLabel, Scope = _latest.BalanceEvidence.Scope, BalanceSource = _latest.BalanceSheetSource,
            ReportFingerprint = EnterpriseValuation.ContextFingerprint(_latest), UpdatedAt = DateTime.UtcNow, ReportEndDate = DateOnly.FromDateTime(_reportEnd.SelectedDate!.Value), ValuationDate = DateOnly.FromDateTime(_date.SelectedDate.Value), ForecastYears = years,
            DiscountMethod = (DiscountRateMethod)_discount.SelectedItem, FcffMethod = (FcffInputMethod)_fcff.SelectedItem, FinancialMethod = (FinancialValuationMethod)_financialModel.SelectedItem,
            InputSources = _sources.Text.Trim(), Confirmed = _confirmed.IsChecked == true };
        foreach (var (key, input) in _inputs)
        {
            if (string.IsNullOrWhiteSpace(input.Input.Text)) continue;
            if (!decimal.TryParse(input.Input.Text.Trim().Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)) throw new ArgumentException("Số không hợp lệ: " + key + "; không dùng phân tách hàng nghìn.");
            typeof(ValuationAssumptions).GetProperty(key)!.SetValue(a, input.Rate ? value / 100 : value);
        }
        if (!string.IsNullOrWhiteSpace(_forecast.Text))
        {
            a.ExplicitFcffForecastBillions = [];
            foreach (string token in _forecast.Text.Split(';', StringSplitOptions.TrimEntries))
                if (decimal.TryParse(token.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out decimal amount)) a.ExplicitFcffForecastBillions.Add(amount);
                else throw new ArgumentException("Dự báo FCFF từng năm không hợp lệ; dùng dấu ; giữa các năm.");
        }
        if (_prices != null)
        {
            if (!_prices.Benchmark.Equals(_benchmark.Text.Trim(), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Chỉ số đã đổi; nạp lại chuỗi giá đúng chỉ số trước khi tính beta.");
            if (!int.TryParse(_minimum.Text, out int minimum)) throw new ArgumentException("Nhập số quan sát beta tối thiểu.");
            a.PriceHistory = new() { Ticker = _latest.Ticker, Benchmark = _benchmark.Text.Trim(), Currency = "VND", Source = _prices.Source, SourceSha256 = _prices.SourceSha256,
                Prices = _prices.Prices, ImportWarnings = _prices.ImportWarnings, AdjustmentConfirmed = _adjusted.IsChecked == true,
                Sampling = (ReturnSampling)_sampling.SelectedItem, ReturnBasis = (PriceReturnBasis)_basis.SelectedItem, MinimumObservations = minimum };
        }
        return a;
    }
    private async Task ImportPricesAsync(string kind)
    {
        var dialog = new OpenFileDialog { Filter = "CSV (*.csv)|*.csv", CheckFileExists = true, Title = kind == "stock" ? "Giá thật của " + _latest.Ticker : "Nạp chuỗi giá thật" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 16 * 1024 * 1024) throw new InvalidDataException("CSV vượt 16 MiB.");
            byte[] raw = await File.ReadAllBytesAsync(dialog.FileName); string csv = new UTF8Encoding(false, true).GetString(raw);
            string hash = Convert.ToHexString(SHA256.HashData(raw)); string benchmark = _benchmark.Text.Trim(); _adjusted.IsChecked = false;
            if (kind == "paired")
            {
                _stockPrices = _indexPrices = null; _prices = null;
                _prices = new() { Ticker = _latest.Ticker, Benchmark = benchmark, Source = dialog.FileName, SourceSha256 = hash, Prices = await Task.Run(() => MarketPriceCsv.ReadPaired(csv, _latest.Ticker, benchmark)) };
            }
            else
            {
                var prices = await Task.Run(() => MarketPriceCsv.ReadSingle(csv, kind == "stock" ? _latest.Ticker : benchmark));
                if (kind == "stock") { _stockPrices = prices; _stockHash = hash; _stockSource = dialog.FileName; }
                else { _indexPrices = prices; _indexHash = hash; _indexSource = dialog.FileName; _indexSymbol = benchmark; }
                _prices = null;
                if (_stockPrices != null && _indexPrices != null && _indexSymbol.Equals(benchmark, StringComparison.OrdinalIgnoreCase))
                {
                    var dates = _stockPrices.Keys.Intersect(_indexPrices.Keys).OrderBy(d => d).ToArray();
                    _prices = new() { Ticker = _latest.Ticker, Benchmark = benchmark, Source = _stockSource + " | " + _indexSource,
                        SourceSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_stockHash + "|" + _indexHash))),
                        Prices = dates.Select(d => new PairedMarketPrice(d, _stockPrices[d], _indexPrices[d])).ToList(),
                        ImportWarnings = [$"Nguồn CP {_stockHash}; nguồn chỉ số {_indexHash}; bỏ {_stockPrices.Count + _indexPrices.Count - 2 * dates.Length} mốc không có ngày tương ứng ở nguồn còn lại."] };
                }
            }
            _riskOutput.Text = _prices == null ? "Đã nhận một chuỗi; nạp chuỗi còn lại để ghép cùng ngày." : $"Đã nạp {_prices.Prices.Count} ngày giá cùng nguồn. Xác nhận cơ sở điều chỉnh, chọn tần suất/ngày định giá rồi bấm Tính beta.\nSHA256: {_prices.SourceSha256}";
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { _riskOutput.Text = "Chưa nạp được giá: " + ex.Message; }
    }
    private async void Calculate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var a = ReadAssumptions(); var result = EnterpriseValuation.Calculate(_latest, a); Render(result); RenderHealth(result);
            if (result.CapitalCost != null) RenderRisk(result.CapitalCost);
            if (!a.Confirmed || string.IsNullOrWhiteSpace(a.InputSources)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!); string temporary = _path + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(a, new JsonSerializerOptions { WriteIndented = true })); File.Move(temporary, _path, true);
            Saved = true; _output.Text += "\n\nĐã lưu đầu vào và chuỗi giá để tính lại, kể cả khi còn thiếu đầu vào định giá.\n" + _path;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException) { _output.Text = "Chưa hoàn tất: " + ex.Message; }
    }
    private void RenderHealth(EnterpriseValuationResult? valuation)
    {
        var health = FinancialHealthAnalyzer.Assess(_latest, _previous, _history); _healthOutput.Text = health.Status + "\n\n" + health.Detail;
        var roic = SectorFinancialAnalyzer.Evaluate(_latest, _previous, _history).FirstOrDefault(m => m.Key == "CORP_ROIC")?.Value;
        if (roic.HasValue && valuation?.EffectiveDiscountRate > 0)
            _healthOutput.Text += $"\n\nROIC − WACC theo đầu vào đã chọn: {(roic.Value - valuation.EffectiveDiscountRate.Value):P2}. Chỉ so sánh khi thuế, vốn đầu tư, kỳ và cơ sở danh nghĩa/thực tương thích; không tự gán đạt/không đạt.";
    }
    private void RenderRisk(CostOfCapitalResult r)
    {
        var b = r.Beta;
        _riskOutput.Text = $"{b.Method}\n{b.Status}\nBeta: {b.Beta?.ToString("N4") ?? "-"}\nR²: {b.RSquared?.ToString("P2") ?? "-"}\nSE beta: {b.StandardError?.ToString("N4") ?? "-"}\nSố lợi suất: {b.Observations}\nKỳ: {b.Start} → {b.End}\n\nKe: {r.Ke?.ToString("P2") ?? "-"}\nWACC: {r.Wacc?.ToString("P2") ?? "-"}\n\n"
            + string.Join("\n", r.Missing.Concat(b.Warnings));
    }
    private void Render(EnterpriseValuationResult r)
    {
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        _output.Text = r.Model + "\n\n" + (r.PriceVnd.HasValue ? r.PriceVnd.Value.ToString("N0", culture) + " VNĐ/CP\n\n" : "Chưa có giá ước tính\n\n") + r.Status + "\n\n" + r.Formula
            + "\n\nChiết khấu: " + (r.EffectiveDiscountRate?.ToString("P2", culture) ?? "-")
            + "\nFCFF chuẩn hóa: " + (r.NormalizedFcffBillions?.ToString("N2", culture) ?? "-") + " tỷ VNĐ"
            + "\nEV: " + (r.EnterpriseValueBillions?.ToString("N2", culture) ?? "-") + " tỷ VNĐ"
            + "\nVốn CP thường: " + (r.CommonEquityValueBillions?.ToString("N2", culture) ?? "-") + " tỷ VNĐ"
            + (r.Missing.Count > 0 ? "\n\nCần bổ sung:\n" + string.Join("\n", r.Missing.Select(x => "• " + x)) : "")
            + "\n\nĐộ nhạy (chiết khấu ; g ; VNĐ/CP):\n" + string.Join("\n", r.Sensitivity.Select(x => $"{x.DiscountRate:P2} ; {x.TerminalGrowth:P2} ; {x.PriceVnd?.ToString("N0", culture) ?? "-"}"))
            + "\n\nMô hình chưa bao phủ mọi ngành/dự án/tái cơ cấu, cổ phiếu pha loãng phức tạp hoặc embedded value bảo hiểm. BCTC thay đổi phải xác nhận lại giả định.";
    }
}
