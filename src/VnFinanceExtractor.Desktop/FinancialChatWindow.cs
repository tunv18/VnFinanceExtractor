using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Infrastructure.Services;

namespace VnFinanceExtractor.Desktop;

/// <summary>One conversation has one frozen data/document scope; switching documents opens a new conversation.</summary>
public sealed class FinancialChatWindow : Window
{
    private readonly FinancialChatContext _context;
    private readonly string _directory;
    private readonly AssistantCredentialStore _keys;
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _request;
    private readonly List<AssistantChatTurn> _history = [];
    private readonly ComboBox _provider = new()
    {
        ItemsSource = new Dictionary<AssistantProvider, string> { [AssistantProvider.Kilo] = "Kilo Gateway", [AssistantProvider.OpenAICompatible] = "API custom (OpenAI compatible)", [AssistantProvider.OpenRouter] = "OpenRouter", [AssistantProvider.Anthropic] = "Anthropic" },
        DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = AssistantProvider.Kilo, Margin = new(0, 5, 0, 10)
    };
    private readonly TextBlock _providerHint = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new(0, 0, 0, 10) };
    private readonly Button _test = new() { Content = "Kiểm tra API / model", Padding = new(10, 7, 10, 7), Margin = new(0, 0, 0, 8) };
    private readonly TextBox _endpoint = new() { Text = "https://ai-gateway.kilo.ai/api/v1", Margin = new(0, 5, 0, 10) };
    private readonly ComboBox _model = new() { IsEditable = true, Text = "kilo-auto/free", Margin = new(0, 5, 0, 10), DisplayMemberPath = "Id" };
    private readonly PasswordBox _key = new() { Margin = new(0, 5, 0, 10) };
    private readonly CheckBox _remember = new() { Content = "Lưu khóa bảo vệ theo tài khoản Windows", Margin = new(0, 0, 0, 10) };
    private readonly CheckBox _free = new() { Content = "Chỉ model miễn phí · không chuyển trả phí", IsChecked = true, Margin = new(0, 0, 0, 10) };
    private readonly TextBlock _status = new() { Text = "Nhập API key Kilo và lấy danh sách model cloud.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray };
    private readonly TextBox _transcript = new() { IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14, BorderThickness = new(0), Padding = new(18), Background = Brushes.White };
    private readonly TextBox _question = new() { AcceptsReturn = true, MaxLength = 3000, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 75, Padding = new(10), FontSize = 14 };
    private readonly Button _send = new() { Content = "Gửi câu hỏi", Padding = new(18, 9, 18, 9), Margin = new(8, 0, 0, 0), Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)), Foreground = Brushes.White };
    private readonly Button _stop = new() { Content = "Dừng", IsEnabled = false, Padding = new(14, 9, 14, 9), Margin = new(8, 0, 0, 0) };
    private bool _loading;
    private readonly Func<CancellationToken, Task<string>>? _dataEditor;

    public FinancialChatWindow(FinancialChatContext context, string directory, Func<CancellationToken, Task<string>>? dataEditor = null)
    {
        _dataEditor = dataEditor; _context = context; _directory = directory; _keys = new(directory);
        Title = "VnFinance — Trợ lý AI"; Width = 1200; Height = 850; MinWidth = 930; MinHeight = 650;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = new SolidColorBrush(Color.FromRgb(244, 247, 252));
        var root = new DockPanel { Margin = new(20) };
        var header = new TextBlock { Text = context.Title, FontSize = 21, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 14) };
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var columns = new Grid(); columns.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); columns.ColumnDefinitions.Add(new() { Width = new(300) });
        var chat = new DockPanel { Margin = new(0, 0, 14, 0) };
        var compose = new DockPanel { Margin = new(0, 10, 0, 0) }; DockPanel.SetDock(compose, Dock.Bottom);
        var sendButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom }; sendButtons.Children.Add(_send); sendButtons.Children.Add(_stop); DockPanel.SetDock(sendButtons, Dock.Right); compose.Children.Add(sendButtons); compose.Children.Add(_question);
        chat.Children.Add(compose); chat.Children.Add(_transcript); columns.Children.Add(chat);
        var tabs = new TabControl(); Grid.SetColumn(tabs, 1);
        var settings = new StackPanel { Margin = new(14) };
        void Label(string text) => settings.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray });
        if (_dataEditor != null)
        {
            var edit = new Button { Content = "Bổ sung / chỉnh dữ liệu BCTC…", Padding = new(10, 7, 10, 7), Margin = new(0, 0, 0, 12) };
            edit.Click += async (_, _) =>
            {
                try { _status.Text = await OpenDataEditorAsync(_lifetime.Token); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException) { _status.Text = ex.Message; }
            };
            settings.Children.Add(edit);
        }
        Label("Nhà cung cấp"); settings.Children.Add(_provider);
        var kiloModel = new Button { Content = "Nhập model khác trong Kilo…", Padding = new(10, 7, 10, 7), Margin = new(0, 0, 0, 10) };
        kiloModel.Click += (_, _) => { _provider.SelectedValue = AssistantProvider.Kilo; _model.Focus(); };
        settings.Children.Add(kiloModel);
        var custom = new Button { Content = "API nhà cung cấp khác…", Padding = new(10, 7, 10, 7), Margin = new(0, 0, 0, 10) };
        custom.Click += (_, _) => { _provider.SelectedValue = AssistantProvider.OpenAICompatible; _endpoint.Focus(); };
        settings.Children.Add(custom); settings.Children.Add(_providerHint);
        Label("Base URL hoặc URL chat/completions (HTTPS)"); settings.Children.Add(_endpoint);
        Label("API key của tài khoản bạn"); settings.Children.Add(_key); settings.Children.Add(_remember);
        Label("Model ID (chọn hoặc nhập tay)"); settings.Children.Add(_model); settings.Children.Add(_free);
        var refresh = new Button { Content = "Lấy danh sách model", Padding = new(10, 7, 10, 7), Margin = new(0, 0, 0, 8) }; refresh.Click += async (_, _) => await ModelsAsync(); settings.Children.Add(refresh);
        _test.Click += async (_, _) => await TestConnectionAsync(); settings.Children.Add(_test);
        var save = new Button { Content = "Lưu cấu hình", Padding = new(10, 7, 10, 7), Margin = new(0, 0, 0, 8) }; save.Click += (_, _) => SaveSettings(); settings.Children.Add(save);
        var export = new Button { Content = "Lưu cuộc trò chuyện…", Padding = new(10, 7, 10, 7), Margin = new(0, 0, 0, 12) }; export.Click += Export_Click; settings.Children.Add(export);
        Label("Kilo/OpenRouter có route miễn phí nhưng vẫn có giới hạn tài khoản. Danh sách lấy trực tiếp từ API, không đảm bảo mọi model luôn sẵn sàng. Với API cloud, câu hỏi và các đoạn BCTC liên quan được gửi đến nhà cung cấp đã chọn. Kilo miễn phí có hạn mức; một số endpoint miễn phí có thể lưu nội dung để cải thiện dịch vụ. Chỉ gửi dữ liệu bạn đồng ý chia sẻ."); settings.Children.Add(_status);
        tabs.Items.Add(new TabItem { Header = "Model & API", Content = new ScrollViewer { Content = settings, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        var source = new DockPanel { Margin = new(10) };
        var sourceBody = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new(0), Background = Brushes.White };
        if (context.Document is { } doc)
        {
            var pagePicker = new ComboBox { ItemsSource = doc.Pages.Select(p => p.PageNumber).ToArray(), Margin = new(0, 0, 0, 10) }; DockPanel.SetDock(pagePicker, Dock.Top); source.Children.Add(pagePicker);
            pagePicker.SelectionChanged += (_, _) => { if (pagePicker.SelectedItem is int number) { var page = doc.Pages.First(p => p.PageNumber == number); sourceBody.Text = $"Trang {number} · {page.CaptureKind}\n" + string.Join("\n", page.Lines.Select((line, i) => $"L{i + 1}: {line}")); } };
            pagePicker.SelectedIndex = 0;
        }
        else sourceBody.Text = "Chưa có toàn văn PDF của kỳ/phạm vi đang chọn. Số hóa thủ công PDF để trò chuyện về thuyết minh. Trợ lý vẫn có thể hướng dẫn phần mềm và sử dụng số liệu đã xác minh được cung cấp.";
        source.Children.Add(sourceBody); tabs.Items.Add(new TabItem { Header = "Nguồn / trang", Content = source }); if (context.Document is { } captured)
        {
            var review = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(12), BorderThickness = new(0),
                Text = $"Đã giữ {captured.Pages.Count}/{captured.TotalPages} trang. Các mục dưới đây cần đối chiếu, không đủ để kết luận gian lận.\n\n"
                    + string.Join("\n", captured.QualityWarnings) + "\n\n" + string.Join("\n\n", captured.Signals.Select(s => $"[PDF:P{s.Page}:L{s.Line}] {s.Topic}\n{s.Assessment}\n{s.Excerpt}")) };
            tabs.Items.Add(new TabItem { Header = "Đối chiếu", Content = review });
        }
        columns.Children.Add(tabs); root.Children.Add(columns); Content = root;
        _send.Click += Send_Click; _stop.Click += (_, _) => _request?.Cancel();
        _question.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Send_Click(this, new RoutedEventArgs()); e.Handled = true; } };
        _provider.SelectionChanged += (_, _) => { if (!_loading) Defaults(); };
        _endpoint.TextChanged += (_, _) => { if (!_loading) { _key.Password = ""; _remember.IsChecked = false; } };
        _transcript.Text = "Trợ lý sẵn sàng. Hỏi về phần mềm, chỉ tiêu theo ngành, dữ liệu đang chọn hoặc các đoạn thuyết minh đã số hóa. Nhấn Ctrl+Enter để gửi. AI chỉ cập nhật dữ liệu qua biểu mẫu kiểm tra; không có quyền sửa mã nguồn/PDF gốc.\n\n";
        LoadSettings(); UpdateProviderHint(); Closed += (_, _) => { _request?.Cancel(); _lifetime.Cancel(); _http.Dispose(); };
    }
    private AssistantConfiguration Config() => new() { Provider = _provider.SelectedValue is AssistantProvider provider ? provider : AssistantProvider.Kilo, BaseUrl = _endpoint.Text.Trim(), Model = _model.Text.Trim(), FreeOnly = _free.IsChecked == true };
    private void Defaults()
    {
        _loading = true;
        var provider = _provider.SelectedValue is AssistantProvider p ? p : AssistantProvider.Kilo;
        _endpoint.Text = provider == AssistantProvider.Kilo ? "https://ai-gateway.kilo.ai/api/v1" : provider == AssistantProvider.Anthropic ? "https://api.anthropic.com/v1" : provider == AssistantProvider.OpenRouter ? "https://openrouter.ai/api/v1" : "";
        _model.ItemsSource = null; _model.Text = provider == AssistantProvider.Kilo ? "kilo-auto/free" : provider == AssistantProvider.OpenRouter ? "openrouter/free" : "";
        _free.IsChecked = provider is AssistantProvider.Kilo or AssistantProvider.OpenRouter;
        _key.Password = ""; _remember.IsChecked = false; _loading = false; UpdateProviderHint(); LoadKey();
    }
    private void UpdateProviderHint()
    {
        bool custom = _provider.SelectedValue is AssistantProvider.OpenAICompatible;
        _providerHint.Text = custom
            ? "Nhập URL HTTPS, API key và Model ID của nhà cung cấp tương thích OpenAI. Không cần API /models; có thể nhập Model ID trực tiếp. Giá/hạn mức theo tài khoản của bạn."
            : "Model trong Kilo: giữ Kilo Gateway, nhập Model ID và dùng khóa Kilo. Không cần chuyển nhà cung cấp. Model miễn phí được kiểm tra theo route hoặc giá catalog; model trả phí cần tắt Chỉ model miễn phí.";
    }
    private void LoadKey()
    {
        try { if (string.IsNullOrWhiteSpace(_endpoint.Text)) return; _key.Password = _keys.Read(AssistantChatClient.NormalizeBaseUrl(Config())); _remember.IsChecked = _key.Password.Length > 0; }
        catch (Exception ex) when (ex is IOException or JsonException or CryptographicException or FormatException or ArgumentException) { _status.Text = "Không mở được khóa đã lưu; nhập lại khóa cho máy/tài khoản Windows này."; }
    }
    private void LoadSettings()
    {
        try
        {
            string path = Path.Combine(_directory, "assistant_settings.json");
            if (!File.Exists(path)) { LoadKey(); return; }
            var config = JsonSerializer.Deserialize<AssistantConfiguration>(File.ReadAllText(path)); if (config == null || !Enum.IsDefined(config.Provider) || !Uri.TryCreate(config.BaseUrl, UriKind.Absolute, out var endpoint) || endpoint.IsLoopback) { Defaults(); return; }
            config.BaseUrl = AssistantChatClient.NormalizeBaseUrl(config);
            _loading = true; _provider.SelectedValue = config.Provider; _endpoint.Text = config.BaseUrl; _model.Text = config.Model; _free.IsChecked = config.FreeOnly; _loading = false; LoadKey();
        }
        catch (Exception ex) when (ex is IOException or JsonException or ArgumentException) { _loading = false; _status.Text = "Không đọc được cấu hình; chọn lại model/API."; }
    }
    private void SaveSettings()
    {
        try
        {
            var config = Config(); AssistantChatClient.ValidateConfiguration(config);
            config.BaseUrl = AssistantChatClient.NormalizeBaseUrl(config);
            Directory.CreateDirectory(_directory); string path = Path.Combine(_directory, "assistant_settings.json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(config)); File.Move(path + ".tmp", path, true);
            _keys.Save(config.BaseUrl, _remember.IsChecked == true ? _key.Password : "");
            _status.Text = _remember.IsChecked == true ? "Đã lưu cấu hình và khóa được bảo vệ trên máy này." : "Đã lưu cấu hình; khóa chỉ giữ trong cửa sổ hiện tại.";
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException or ArgumentException) { _status.Text = "Không lưu được cấu hình/khóa: " + ex.Message; }
    }
    private async Task ModelsAsync()
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); timeout.CancelAfter(TimeSpan.FromSeconds(30));
            _status.Text = "Đang lấy danh sách model từ nhà cung cấp…";
            var config = Config();
            var models = await new AssistantChatClient(_http).ModelsAsync(config, _key.Password, timeout.Token);
            var current = Config();
            if (current.Provider != config.Provider || current.BaseUrl != config.BaseUrl)
            { _status.Text = "Cấu hình API đã đổi; lấy lại danh sách cho nhà cung cấp đang chọn."; return; }
            string selected = _model.Text;
            _model.ItemsSource = models; _model.Text = !string.IsNullOrWhiteSpace(selected) ? selected : models.FirstOrDefault()?.Id ?? "";
            _status.Text = $"Có {models.Count} model theo bộ lọc. Model ID nhập tay được giữ nguyên; giá/hạn mức do nhà cung cấp quản lý.";
        }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed)
        { _status.Text = "API không cung cấp danh sách model. Nhập Model ID trực tiếp rồi bấm Kiểm tra API / model; không cần lấy danh sách."; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or ArgumentException or OperationCanceledException) { _status.Text = "Chưa lấy được model: " + ex.Message + " Model ID nhập tay vẫn được giữ."; }
    }
    private async Task TestConnectionAsync()
    {
        if (_request != null) return;
        var config = Config(); string key = _key.Password;
        _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); _request.CancelAfter(TimeSpan.FromSeconds(45));
        _test.IsEnabled = _send.IsEnabled = false; _stop.IsEnabled = true;
        _status.Text = "Đang kiểm tra đúng API và model đã nhập; chỉ gửi câu thử, không gửi BCTC…";
        try
        {
            await new AssistantChatClient(_http).StreamAsync(config, key, "", [new("user", "Chỉ trả lời OK.")], new DiscardProgress(), _request.Token, maxOutputTokens: 32);
            _status.Text = "Kết nối thành công: " + config.Model + ". Bấm Lưu cấu hình để dùng lại.";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or ArgumentException or InvalidOperationException or OperationCanceledException)
        { _status.Text = ex is OperationCanceledException ? "Đã dừng/hết thời gian kiểm tra API." : "Kiểm tra chưa thành công: " + ex.Message; }
        finally { _request.Dispose(); _request = null; _test.IsEnabled = _send.IsEnabled = true; _stop.IsEnabled = false; }
    }
    private sealed class DiscardProgress : IProgress<string> { public void Report(string value) { } }
    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_request != null || string.IsNullOrWhiteSpace(_question.Text)) return;
        string question = _question.Text.Trim(); var config = Config(); string key = _key.Password;
        _history.Add(new("user", question)); _question.Clear(); _transcript.AppendText("Bạn: " + question + "\n\nAI: ");
        var answer = new StringBuilder();
        _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); _request.CancelAfter(TimeSpan.FromMinutes(3));
        _send.IsEnabled = _test.IsEnabled = false; _stop.IsEnabled = true; _status.Text = "Đang trả lời · " + config.Model;
        try
        {
            int limit = 16000, count = 0;
            var history = _history.AsEnumerable().Reverse().TakeWhile(turn => (count += turn.Content.Length) <= limit).Reverse().ToArray();
            if (history.Length == 0) history = [_history[^1]];
            var progress = new Progress<string>(chunk => { answer.Append(chunk); _transcript.AppendText(chunk); _transcript.ScrollToEnd(); });
            await new AssistantChatClient(_http).StreamAsync(config, key, _context.Build(question), history, progress, _request.Token, _dataEditor != null && System.Text.RegularExpressions.Regex.IsMatch(VnFinanceExtractor.Core.Domain.SectorFinancialCatalog.NormalizeLabel(question), @"\b(CAP NHAT|BO SUNG|SUA|DIEU CHINH|NHAP)\b") ? OpenDataEditorAsync : null);
            // Progress<T> callbacks may be queued behind completion; allow them to reach the UI before closing the turn.
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            _history.Add(new("assistant", answer.ToString())); _transcript.AppendText("\n\n"); _status.Text = "Đã trả lời · đối chiếu trích dẫn tại tab Nguồn / trang.";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or ArgumentException or InvalidOperationException or OperationCanceledException)
        {
            string message = ex is OperationCanceledException ? "Đã dừng/hết thời gian; giữ phần đã nhận." : ex.Message;
            _transcript.AppendText("\n[" + message + "]\n\n"); _history.Add(new("assistant", answer.Length > 0 ? answer.ToString() : "Lượt trước chưa có trả lời do kết nối/cấu hình.")); _status.Text = message;
        }
        finally { _request.Dispose(); _request = null; _send.IsEnabled = _test.IsEnabled = true; _stop.IsEnabled = false; }
    }
    private async Task<string> OpenDataEditorAsync(CancellationToken ct)
    {
        if (_dataEditor == null) return "Chưa có kỳ BCTC để chỉnh sửa.";
        ct.ThrowIfCancellationRequested();
        return await _dataEditor(ct);
    }
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "Markdown (*.md)|*.md|Văn bản (*.txt)|*.txt", FileName = "VnFinance_TroChuyen.md" };
        if (dialog.ShowDialog(this) != true) return;
        try { await File.WriteAllTextAsync(dialog.FileName, _context.Title + "\n\n" + _transcript.Text); _status.Text = "Đã lưu cuộc trò chuyện."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = "Không lưu được: " + ex.Message; }
    }
}
