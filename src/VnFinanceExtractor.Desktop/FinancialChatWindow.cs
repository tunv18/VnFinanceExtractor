using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Automation;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Desktop;

/// <summary>Cloud assistant with research tools, separate settings and locally archived conversations.</summary>
public sealed class FinancialChatWindow : Window
{
    public event EventHandler? NewConversationRequested;
    public event EventHandler<bool>? RequestStateChanged;
    public bool IsRequestRunning => _request != null;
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
    private readonly CheckBox _free = new() { Content = "Chỉ hiển thị / dùng model được xác nhận miễn phí", IsChecked = false, Margin = new(0, 0, 0, 10) };
    private readonly TextBlock _status = new() { Text = "Nhập API key Kilo và lấy danh sách model cloud.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray };
    private readonly TextBox _transcript = new() { IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14, BorderThickness = new(0), Padding = new(18), Background = Brushes.White };
    private readonly TextBox _question = new() { AcceptsReturn = true, MaxLength = 3000, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 75, Padding = new(10), FontSize = 14 };
    private readonly Button _send = new() { Content = "Gửi câu hỏi", Padding = new(18, 9, 18, 9), Margin = new(8, 0, 0, 0), Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)), Foreground = Brushes.White };
    private readonly Button _stop = new() { Content = "Dừng", IsEnabled = false, Padding = new(14, 9, 14, 9), Margin = new(8, 0, 0, 0) };
    private readonly StackPanel _messages = new() { Margin = new(22, 18, 22, 18) };
    private readonly ScrollViewer _conversation = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Button _newChat = new() { Content = "Phiên mới", Padding = new(12, 7, 12, 7) };
    private readonly TextBlock _scopeTitle = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, Margin = new(0, 5, 16, 0) };
    private readonly TextBox _sourceBody = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new(0) };
    private readonly CheckBox _useTools = new() { Content = "Cho trợ lý tra cứu BCTC các mã khác", IsChecked = true, Margin = new(0, 10, 0, 10) };
    private readonly CheckBox _useWeb = new() { Content = "Cho phép tìm nguồn trên web", IsChecked = true, Margin = new(0, 10, 0, 10) };
    private readonly Button _historyButton = new() { Content = "Lịch sử", Padding = new(12, 7, 12, 7), Margin = new(0, 0, 7, 0) };
    private readonly Dictionary<string, FrameworkElement> _settingsSections = new();
    private readonly List<UIElement> _pdfContextViews = [];
    private readonly IReadOnlyList<AssistantTool> _researchTools;
    private readonly AssistantConversationStore _conversations;
    private readonly DispatcherTimer _checkpoint = new() { Interval = TimeSpan.FromSeconds(1) };
    private AssistantSettingsWindow? _settingsWindow;
    private string _conversationId = Guid.NewGuid().ToString("N"), _scope = "";
    private string? _restoredContext;
    private StringBuilder? _activeAnswer;
    private bool _dirty, _closed, _interrupted;
    private readonly string _initialContext;
    private Task _saveQueue = Task.CompletedTask;
    private static SolidColorBrush Ink(string value) => new((Color)ColorConverter.ConvertFromString(value));
    private bool _loading;
    private readonly Func<CancellationToken, Task<string>>? _dataEditor;
    private readonly SqliteDatabase? _db;

    public FinancialChatWindow(FinancialChatContext context, string directory, Func<CancellationToken, Task<string>>? dataEditor = null,
        IReadOnlyList<AssistantTool>? researchTools = null, bool resumeRecent = true, SqliteDatabase? database = null)
    {
        _db = database;
        _dataEditor = dataEditor; _context = context; _directory = directory; _keys = new(directory);
        _researchTools = researchTools ?? []; _conversations = new(directory); _scope = context.Title; _initialContext = context.Build("");
        Title = "VNFinance — Trợ lý AI"; Width = 1140; Height = 800; MinWidth = 840; MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = Ink("#F2F6FA"); FontFamily = new("Segoe UI");
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/app_icon.png"));
        ConfigureTheme();
        var root = new Grid(); root.RowDefinitions.Add(new() { Height = GridLength.Auto }); root.RowDefinitions.Add(new()); root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new Border { Background = Ink("#122D48"), Padding = new(22, 16, 22, 16) };
        var headerContent = new DockPanel();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _newChat.Margin = new(0, 0, 7, 0); _newChat.Click += async (_, _) => { if (!IsRequestRunning) { await SaveConversationAsync(); if (_dirty) return; if (NewConversationRequested != null) NewConversationRequested.Invoke(this, EventArgs.Empty); else StartLocalConversation(); } }; actions.Children.Add(_newChat);
        _historyButton.Click += (_, _) => ShowHistory(); actions.Children.Add(_historyButton);
        var settingsToggle = new Button { Content = "\uE713", FontFamily = new("Segoe MDL2 Assets"), FontSize = 17, Padding = new(10), Margin = new(0, 0, 7, 0), ToolTip = "Cài đặt trợ lý" };
        AutomationProperties.SetName(settingsToggle, "Cài đặt trợ lý");
        settingsToggle.Click += (_, _) => OpenSettings(); actions.Children.Add(settingsToggle);
        var hide = new Button { Content = "Thu gọn", Padding = new(12, 7, 12, 7), ToolTip = "Ẩn vào robot; cuộc trò chuyện vẫn được giữ" }; hide.Click += (_, _) => { _settingsWindow?.Hide(); Hide(); }; actions.Children.Add(hide);
        DockPanel.SetDock(actions, Dock.Right); headerContent.Children.Add(actions);
        var brand = new StackPanel(); brand.Children.Add(new TextBlock { Text = "VNFINANCE  /  TRỢ LÝ TÀI CHÍNH", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Ink("#72E6CA") });
        _scopeTitle.Text = "Ngữ cảnh ban đầu · " + context.Title; brand.Children.Add(_scopeTitle);
        headerContent.Children.Add(brand); header.Child = headerContent; root.Children.Add(header);
        var columns = new Grid { Margin = new(0, 1, 0, 0) }; Grid.SetRow(columns, 1);
        columns.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        var chat = new DockPanel();
        var compose = new Border { Margin = new(22, 8, 22, 14), Background = Brushes.White, BorderBrush = Ink("#CBDDE7"), BorderThickness = new(1), CornerRadius = new(14), Padding = new(14) };
        DockPanel.SetDock(compose, Dock.Bottom);
        var composer = new DockPanel();
        var toolbar = new DockPanel { Margin = new(0, 8, 0, 0) }; DockPanel.SetDock(toolbar, Dock.Bottom);
        var sendButtons = new StackPanel { Orientation = Orientation.Horizontal };
        _send.Content = "Gửi ↗"; _send.Background = Ink("#127F75"); _send.Foreground = Brushes.White;
        _stop.Content = "Dừng"; _stop.Foreground = Ink("#B13D4B"); sendButtons.Children.Add(_stop); sendButtons.Children.Add(_send);
        DockPanel.SetDock(sendButtons, Dock.Right); toolbar.Children.Add(sendButtons);
        toolbar.Children.Add(new TextBlock { Text = "Ctrl + Enter để gửi · Tự lưu hội thoại", Foreground = Ink("#778CA0"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        composer.Children.Add(toolbar); _question.BorderThickness = new(0); _question.Background = Brushes.Transparent; _question.Padding = new(0); _question.ToolTip = "Nhập câu hỏi về dữ liệu BCTC hoặc cách sử dụng phần mềm"; composer.Children.Add(_question); compose.Child = composer; chat.Children.Add(compose);
        var prompts = new WrapPanel { Margin = new(22, 4, 16, 0) }; DockPanel.SetDock(prompts, Dock.Bottom);
        var quickActions = new (string Label, string Cmd)[]
        {
            ("📄 Tearsheet (/tearsheet)", "/tearsheet"),
            ("📊 So sánh ngành (/comps)", "/comps"),
            ("🔬 Phân tích DuPont (/dupont)", "/dupont"),
            ("🛡️ Sức khỏe Z-Score (/health)", "/health"),
            ("💰 Định giá DCF (/dcf)", "/dcf"),
            ("❓ Trợ giúp (/help)", "/help")
        };
        foreach (var (lbl, cmd) in quickActions)
        {
            var chip = new Button { Content = lbl, FontSize = 11, Padding = new(10, 6, 10, 6), Margin = new(0, 0, 7, 6) };
            chip.Click += (_, _) => { _question.Text = cmd; Send_Click(this, new RoutedEventArgs()); };
            prompts.Children.Add(chip);
        }
        chat.Children.Add(prompts); _conversation.Content = _messages; chat.Children.Add(_conversation); columns.Children.Add(chat);
        StackPanel Section(string name, string help)
        {
            var panel = new StackPanel { Margin = new(0, 6, 0, 12) };
            panel.Children.Add(new TextBlock { Text = name, FontSize = 23, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 12) });
            panel.Children.Add(new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new(0, 0, 0, 16) });
            _settingsSections[name] = panel; return panel;
        }
        var settings = Section("Nhà cung cấp · Providers", "Dùng API cloud trả phí hoặc miễn phí theo tài khoản của bạn. API key được lưu bảo vệ riêng theo Windows.");
        void Label(string text) => settings.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray });
        if (_dataEditor != null)
        {
            var edit = new Button { Content = "Bổ sung / chỉnh dữ liệu BCTC…", Padding = new(10, 7, 10, 7), Margin = new(0, 0, 0, 12) };
            edit.Click += async (_, _) =>
            {
                try { _status.Text = await OpenDataEditorAsync(_lifetime.Token); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or KeyNotFoundException or OperationCanceledException) { _status.Text = ex.Message; }
            };
            settings.Children.Add(edit);
        }
        Label("Nhà cung cấp"); settings.Children.Add(_provider);
        settings.Children.Add(_providerHint);
        Label("Base URL hoặc URL chat/completions (HTTPS)"); settings.Children.Add(_endpoint);
        Label("API key của tài khoản bạn"); settings.Children.Add(_key); settings.Children.Add(_remember);
        var modelSettings = Section("Model · Models", "Chọn hoặc nhập Model ID do nhà cung cấp cấp. Có thể dùng model trả phí; ứng dụng giữ nguyên model bạn chọn.");
        modelSettings.Children.Add(new TextBlock { Text = "Model chính cho cuộc trò chuyện", FontWeight = FontWeights.SemiBold }); modelSettings.Children.Add(_model); modelSettings.Children.Add(_free);
        var refresh = new Button { Content = "Lấy danh sách model", Padding = new(10, 7, 10, 7), Margin = new(0, 0, 0, 8) }; refresh.Click += async (_, _) => await ModelsAsync(); modelSettings.Children.Add(refresh);
        _test.Click += async (_, _) => await TestConnectionAsync(); modelSettings.Children.Add(_test);
        var behaviour = Section("Hành vi trợ lý · Agent Behaviour", "Trợ lý có thể trao đổi kiến thức chung và đọc dữ liệu nhiều mã. Số liệu mới phải có nguồn; công cụ chỉnh dữ liệu vẫn qua biểu mẫu xác nhận. Không có quyền sửa code, chạy lệnh hoặc giao dịch."); behaviour.Children.Add(_useTools);
        var webSettings = Section("Web Tools", "Tìm nguồn công khai bằng Bing RSS, đưa URL/đoạn trích về model API bạn đã cấu hình. Kết quả tìm kiếm không phải toàn văn BCTC hoặc số liệu đã xác minh. Nhà cung cấp/model cần hỗ trợ function tools. Tắt tại đây nếu không muốn gửi truy vấn web."); webSettings.Children.Add(_useWeb);
        var archiveSettings = Section("Hội thoại · History", "Tự lưu sau câu hỏi, trong lúc nhận câu trả lời và khi đóng cửa sổ. Khi mở lại sẽ khôi phục phiên gần nhất; không tự gửi lại câu hỏi bị ngắt.");
        archiveSettings.Children.Add(new TextBox { Text = Path.Combine(directory, "conversations"), IsReadOnly = true, BorderThickness = new(0), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 12) });
        var export = new Button { Content = "Xuất hội thoại ra Markdown / văn bản…", Padding = new(10, 7, 10, 7) }; export.Click += Export_Click; archiveSettings.Children.Add(export);
        var contextSettings = Section("Ngữ cảnh · Context", "Mã/kỳ trên tiêu đề là ngữ cảnh ban đầu. Khi hỏi mã khác, trợ lý dùng công cụ tra cứu đúng mã đó. Hội thoại đã lưu giữ ngữ cảnh và thời điểm cũ; không mặc định là số mới nhất.");
        var source = new DockPanel { Margin = new(10) };
        var sourceBody = _sourceBody; sourceBody.MinHeight = 200; sourceBody.MaxHeight = 600;
        if (context.Document is { } doc)
        {
            var pagePicker = new ComboBox { ItemsSource = doc.Pages.Select(p => p.PageNumber).ToArray(), Margin = new(0, 0, 0, 10) }; DockPanel.SetDock(pagePicker, Dock.Top); source.Children.Add(pagePicker); _pdfContextViews.Add(pagePicker);
            pagePicker.SelectionChanged += (_, _) => { if (pagePicker.SelectedItem is int number) { var page = doc.Pages.First(p => p.PageNumber == number); sourceBody.Text = $"Trang {number} · {page.CaptureKind}\n" + string.Join("\n", page.Lines.Select((line, i) => $"L{i + 1}: {line}")); } };
            pagePicker.SelectedIndex = 0;
        }
        else sourceBody.Text = context.Build("Liệt kê nguồn và dữ liệu BCTC đang có");
        source.Children.Add(sourceBody); contextSettings.Children.Add(source); if (context.Document is { } captured)
        {
            var review = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(12), BorderThickness = new(0),
                Text = $"Đã giữ {captured.Pages.Count}/{captured.TotalPages} trang. Các mục dưới đây cần đối chiếu, không đủ để kết luận gian lận.\n\n"
                    + string.Join("\n", captured.QualityWarnings) + "\n\n" + string.Join("\n\n", captured.Signals.Select(s => $"[PDF:P{s.Page}:L{s.Line}] {s.Topic}\n{s.Assessment}\n{s.Excerpt}")) };
            contextSettings.Children.Add(review); _pdfContextViews.Add(review);
        }
        root.Children.Add(columns);
        var footer = new Border { Padding = new(22, 10, 22, 10), Background = Brushes.White, BorderBrush = Ink("#DFE8EF"), BorderThickness = new(0, 1, 0, 0) }; Grid.SetRow(footer, 2);
        var status = new TextBlock { Foreground = Ink("#5E7388"), FontSize = 11, TextWrapping = TextWrapping.Wrap };
        status.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = _status }); footer.Child = status; root.Children.Add(footer); Content = root;
        _send.Click += Send_Click; _stop.Click += (_, _) => _request?.Cancel();
        _question.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Send_Click(this, new RoutedEventArgs()); e.Handled = true; } };
        _provider.SelectionChanged += (_, _) => { if (!_loading) Defaults(); };
        _endpoint.TextChanged += (_, _) => { if (!_loading) { _key.Password = ""; _remember.IsChecked = false; } };
        _transcript.Text = "Trợ lý sẵn sàng. Hỏi về phần mềm, chỉ tiêu theo ngành, dữ liệu đang chọn hoặc các đoạn thuyết minh đã số hóa. Nhấn Ctrl+Enter để gửi. AI chỉ cập nhật dữ liệu qua biểu mẫu kiểm tra; không có quyền sửa mã nguồn/PDF gốc.\n\n";
        AddMessage("Trợ lý VNFinance", @"Tôi có thể cùng bạn đọc BCTC đang chọn, đối chiếu số liệu, phân tích theo ngành và giải thích chỉ số.

Bạn có thể hỏi mã khác hoặc tìm nguồn trực tuyến. Nút bánh răng mở cài đặt model/API; hội thoại được tự lưu và mở lại từ Lịch sử.", false);
        LoadSettings(); UpdateProviderHint();
        _status.Text = _key.Password.Length == 0 ? "Bấm bánh răng để cấu hình API và model của bạn." : "Đã nạp cấu hình · " + _model.Text + " · Hội thoại tự lưu.";
        if (resumeRecent)
        {
            try { if (_conversations.List().FirstOrDefault() is { } recent && _conversations.Load(recent.Id) is { } saved) RestoreConversation(saved); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { _status.Text = "Không mở được lịch sử: " + ex.Message; }
        }
        _checkpoint.Tick += async (_, _) => { if (_dirty) await SaveConversationAsync(); };
        Loaded += (_, _) => _checkpoint.Start();
        Closing += (_, _) =>
        {
            _closed = true; _checkpoint.Stop(); _request?.Cancel();
            try { try { _saveQueue.GetAwaiter().GetResult(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { } if (_history.Count > 0) _conversations.Save(SnapshotConversation()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { MessageBox.Show(this, "Không lưu được hội thoại: " + ex.Message); }
            _settingsWindow?.Close();
        };
        Closed += (_, _) => { _lifetime.Cancel(); _http.Dispose(); };
    }

    private void StartLocalConversation()
    {
        _conversationId = Guid.NewGuid().ToString("N"); _scope = _context.Title; _restoredContext = null;
        _interrupted = _dirty = false; _history.Clear(); _messages.Children.Clear(); _transcript.Clear();
        _scopeTitle.Text = "Ngữ cảnh ban đầu · " + _scope; _sourceBody.Text = _initialContext;
        foreach (var view in _pdfContextViews) view.Visibility = Visibility.Visible;
        AddMessage("Trợ lý VNFinance", "Phiên mới đã sẵn sàng. Bạn có thể hỏi mã khác hoặc tra nguồn web.", false);
        _status.Text = "Phiên mới · Hội thoại tự lưu.";
    }
    private void OpenSettings()
    {
        if (_settingsWindow != null) { _settingsWindow.Show(); _settingsWindow.Activate(); return; }
        _settingsWindow = new AssistantSettingsWindow(_settingsSections, SaveSettings, LoadSettings, _status) { Owner = this };
        _settingsWindow.Resources[typeof(Button)] = FindResource(typeof(Button));
        _settingsWindow.Closed += (_, _) => _settingsWindow = null; _settingsWindow.Show();
    }
    private AssistantConversation SnapshotConversation()
    {
        var turns = _history.ToList();
        if (_activeAnswer is { Length: > 0 }) turns.Add(new("assistant", _activeAnswer.ToString()));
        string title = turns.FirstOrDefault(t => t.Role == "user")?.Content ?? _scope;
        if (title.Length > 80) title = title[..80] + "…";
        return new(_conversationId, title, _scope, _restoredContext ?? _initialContext, turns, DateTimeOffset.UtcNow, _activeAnswer != null || _interrupted);
    }
    private async Task SaveConversationAsync()
    {
        if (_closed || _history.Count == 0) return;
        var snapshot = SnapshotConversation(); _dirty = false;
        _saveQueue = _saveQueue.ContinueWith(_ => _conversations.Save(snapshot), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        try { await _saveQueue; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { _dirty = true; if (!_closed) _status.Text = "Chưa tự lưu được hội thoại: " + ex.Message; }
    }
    private void RestoreConversation(AssistantConversation saved)
    {
        _conversationId = saved.Id; _scope = saved.ScopeTitle; _interrupted = saved.Interrupted;
        _restoredContext = saved.Context.StartsWith("[ARCHIVE:", StringComparison.Ordinal) ? saved.Context : $"[ARCHIVE:{saved.UpdatedAtUtc:O}] Ngữ cảnh lịch sử; không mặc định số mới nhất.\n" + saved.Context;
        _scopeTitle.Text = "Hội thoại đã lưu · " + saved.ScopeTitle;
        _history.Clear(); _history.AddRange(saved.Turns); _messages.Children.Clear(); _transcript.Clear();
        foreach (var turn in saved.Turns)
        {
            AddMessage(turn.Role == "user" ? "Bạn" : "Trợ lý VNFinance", turn.Content, turn.Role == "user");
            _transcript.AppendText((turn.Role == "user" ? "Bạn: " : "AI: ") + turn.Content + "\n\n");
        }
        _sourceBody.Text = saved.Context; _dirty = false;
        foreach (var view in _pdfContextViews) view.Visibility = Visibility.Collapsed;
        _status.Text = saved.Interrupted ? "Đã khôi phục phiên bị ngắt và phần trả lời đã lưu; hỏi tiếp để tiếp tục."
            : "Đã khôi phục hội thoại · " + saved.UpdatedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm") + " · Ngữ cảnh lịch sử, có thể tra lại nguồn mới.";
    }
    private void ShowHistory()
    {
        if (IsRequestRunning) return;
        var menu = new ContextMenu { MaxHeight = 500 };
        try
        {
            foreach (var saved in _conversations.List().Take(30))
            {
                var item = new MenuItem { Header = saved.UpdatedAtUtc.ToLocalTime().ToString("dd/MM HH:mm") + " · " + saved.Title, ToolTip = saved.ScopeTitle };
                item.Click += async (_, _) =>
                {
                    if (IsRequestRunning) return; await SaveConversationAsync(); if (_dirty) return;
                    try { if (_conversations.Load(saved.Id) is { } conversation) RestoreConversation(conversation); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { _status.Text = "Không mở được hội thoại: " + ex.Message; }
                };
                menu.Items.Add(item);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Chưa có hội thoại đã lưu", IsEnabled = false });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { _status.Text = "Không đọc được lịch sử: " + ex.Message; return; }
        menu.PlacementTarget = _historyButton; menu.IsOpen = true;
    }
    public void CopySessionFrom(FinancialChatWindow previous)
    {
        _loading = true;
        _provider.SelectedValue = previous._provider.SelectedValue; _endpoint.Text = previous._endpoint.Text;
        _model.ItemsSource = previous._model.ItemsSource; _model.Text = previous._model.Text; _free.IsChecked = previous._free.IsChecked;
        _key.Password = previous._key.Password; _remember.IsChecked = previous._remember.IsChecked;
        _useTools.IsChecked = previous._useTools.IsChecked; _useWeb.IsChecked = previous._useWeb.IsChecked; _loading = false; UpdateProviderHint();
    }
    private void ConfigureTheme()
    {
        var button = new Style(typeof(Button));
        button.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White)); button.Setters.Add(new Setter(Control.ForegroundProperty, Ink("#244158")));
        button.Setters.Add(new Setter(Control.BorderBrushProperty, Ink("#D7E3EB"))); button.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        button.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand)); button.Setters.Add(new Setter(Control.FontSizeProperty, 12d));
        var border = new FrameworkElementFactory(typeof(Border)); border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter)); presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center); presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center); border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true }; hover.Setters.Add(new Setter(OpacityProperty, .86)); template.Triggers.Add(hover);
        var disabled = new Trigger { Property = IsEnabledProperty, Value = false }; disabled.Setters.Add(new Setter(OpacityProperty, .45)); template.Triggers.Add(disabled);
        button.Setters.Add(new Setter(Control.TemplateProperty, template)); Resources.Add(typeof(Button), button);
    }
    private TextBox AddMessage(string role, string text, bool user)
    {
        var body = new TextBox { Text = text, IsReadOnly = true, IsUndoEnabled = false, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            FontSize = 14, BorderThickness = new(0), Padding = new(0), Background = Brushes.Transparent, Foreground = user ? Brushes.White : Ink("#243B50") };
        var layout = new StackPanel();
        var heading = new DockPanel { Margin = new(0, 0, 0, 8) };
        var copy = new Button { Content = "Sao chép", Padding = new(6, 2, 6, 2), FontSize = 10, Opacity = .8 };
        copy.Click += (_, _) => { try { Clipboard.SetText(body.Text); _status.Text = "Đã sao chép nội dung."; } catch (System.Runtime.InteropServices.ExternalException) { _status.Text = "Clipboard đang bận; thử lại sau."; } };
        DockPanel.SetDock(copy, Dock.Right); heading.Children.Add(copy);
        heading.Children.Add(new TextBlock { Text = role, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = user ? Ink("#CCE9FF") : Ink("#128875"), VerticalAlignment = VerticalAlignment.Center });
        layout.Children.Add(heading); layout.Children.Add(body);
        _messages.Children.Add(new Border { Child = layout, Background = user ? Ink("#254D72") : Brushes.White, BorderBrush = Ink("#DDE8F0"), BorderThickness = new(user ? 0 : 1),
            CornerRadius = new(14), Padding = new(16), Margin = user ? new(65, 0, 0, 14) : new(0, 0, 40, 14) });
        _conversation.ScrollToEnd(); return body;
    }
    private void SetRequestState(bool busy)
    {
        _send.IsEnabled = _test.IsEnabled = _newChat.IsEnabled = _historyButton.IsEnabled = !busy; _stop.IsEnabled = busy;
        _provider.IsEnabled = _endpoint.IsEnabled = _model.IsEnabled = _key.IsEnabled = _free.IsEnabled = !busy;
        RequestStateChanged?.Invoke(this, busy);
    }

    private AssistantConfiguration Config() => new() { Provider = _provider.SelectedValue is AssistantProvider provider ? provider : AssistantProvider.Kilo, BaseUrl = _endpoint.Text.Trim(), Model = _model.Text.Trim(), FreeOnly = _free.IsChecked == true, EnableDataTools = _useTools.IsChecked == true, EnableWebTools = _useWeb.IsChecked == true };
    private void Defaults()
    {
        _loading = true;
        var provider = _provider.SelectedValue is AssistantProvider p ? p : AssistantProvider.Kilo;
        _endpoint.Text = provider == AssistantProvider.Kilo ? "https://ai-gateway.kilo.ai/api/v1" : provider == AssistantProvider.Anthropic ? "https://api.anthropic.com/v1" : provider == AssistantProvider.OpenRouter ? "https://openrouter.ai/api/v1" : "";
        _model.ItemsSource = null; _model.Text = provider == AssistantProvider.Kilo ? "kilo-auto/free" : provider == AssistantProvider.OpenRouter ? "openrouter/free" : "";
        _free.IsChecked = false;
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
            _loading = true; _provider.SelectedValue = config.Provider; _endpoint.Text = config.BaseUrl; _model.Text = config.Model; _free.IsChecked = config.FreeOnly; _useTools.IsChecked = config.EnableDataTools; _useWeb.IsChecked = config.EnableWebTools; _loading = false; LoadKey();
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
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException or OperationCanceledException) { _status.Text = "Chưa lấy được model: " + ex.Message + " Model ID nhập tay vẫn được giữ."; }
    }
    private async Task TestConnectionAsync()
    {
        if (_request != null) return;
        var config = Config(); string key = _key.Password;
        _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); _request.CancelAfter(TimeSpan.FromSeconds(45));
        SetRequestState(true);
        _status.Text = "Đang kiểm tra đúng API và model đã nhập; chỉ gửi câu thử, không gửi BCTC…";
        try
        {
            await new AssistantChatClient(_http).StreamAsync(config, key, "", [new("user", "Chỉ trả lời OK.")], new DiscardProgress(), _request.Token, maxOutputTokens: 32);
            _status.Text = "Kết nối thành công: " + config.Model + ". Bấm Lưu cấu hình để dùng lại.";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or ArgumentException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
        { _status.Text = ex is OperationCanceledException ? "Đã dừng/hết thời gian kiểm tra API." : "Kiểm tra chưa thành công: " + ex.Message; }
        finally { _request.Dispose(); _request = null; SetRequestState(false); }
    }
    private sealed class DiscardProgress : IProgress<string> { public void Report(string value) { } }
    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_request != null || string.IsNullOrWhiteSpace(_question.Text)) return;
        string question = _question.Text.Trim();

        if (question.StartsWith("/"))
        {
            _history.Add(new("user", question));
            _question.Clear();
            _transcript.AppendText("Bạn: " + question + "\n\n");
            AddMessage("Bạn", question, true);
            var slashReply = AddMessage("Trợ lý VNFinance", "Đang xử lý...", false);
            _status.Text = "Đang thực thi lệnh phân tích: " + question;
            try
            {
                string output = await ExecuteSlashCommandAsync(question);
                slashReply.Text = output;
                _transcript.AppendText("AI:\n" + output + "\n\n");
                _history.Add(new("assistant", output));
                _status.Text = "Đã thực thi thành công từ dữ liệu máy.";
                await SaveConversationAsync();
            }
            catch (Exception ex)
            {
                string err = "Lỗi thực thi lệnh: " + ex.Message;
                slashReply.Text = err;
                _transcript.AppendText("AI: " + err + "\n\n");
                _history.Add(new("assistant", err));
                _status.Text = err;
            }
            return;
        }

        var config = Config(); string key = _key.Password;
        if (string.IsNullOrWhiteSpace(key)) { _status.Text = "Bấm bánh răng và nhập API key trước khi gửi (hoặc gõ /help để dùng các lệnh nhanh)."; return; }
        _history.Add(new("user", question)); _question.Clear(); _transcript.AppendText("Bạn: " + question + "\n\nAI: ");
        AddMessage("Bạn", question, true); var reply = AddMessage("Trợ lý VNFinance", "", false);
        var answer = new StringBuilder(); _activeAnswer = answer; _dirty = true; _interrupted = false;
        _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); _request.CancelAfter(TimeSpan.FromMinutes(3));
        SetRequestState(true); _status.Text = "Đang trả lời · " + config.Model;
        try
        {
            await SaveConversationAsync();
            int limit = 32000, count = 0;
            var history = _history.AsEnumerable().Reverse().TakeWhile(turn => (count += turn.Content.Length) <= limit).Reverse().ToArray();
            if (history.Length == 0) history = [_history[^1]];
            var progress = new Progress<string>(chunk =>
            {
                if (_closed) return;
                _dirty = true;
                bool follow = _conversation.ScrollableHeight - _conversation.VerticalOffset < 70;
                answer.Append(chunk); _transcript.AppendText(chunk); reply.AppendText(chunk);
                if (follow) _conversation.ScrollToEnd();
            });
            var enabled = _researchTools.Where(t => t.Name == "search_web" ? config.EnableWebTools : config.EnableDataTools).ToArray();
            var researchStatus = new Progress<string>(message => { if (!_closed) _status.Text = message; });
            string contextText = _restoredContext ?? _context.Build(question);
            await new AssistantChatClient(_http).StreamAsync(config, key, contextText, history, progress, _request.Token,
                _dataEditor != null && _scope == _context.Title && System.Text.RegularExpressions.Regex.IsMatch(VnFinanceExtractor.Core.Domain.SectorFinancialCatalog.NormalizeLabel(question), @"\b(CAP NHAT|BO SUNG|SUA|DIEU CHINH|NHAP)\b") ? OpenDataEditorAsync : null,
                researchTools: enabled, researchStatus: researchStatus);
            // Progress<T> callbacks may be queued behind completion; allow them to reach the UI before closing the turn.
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            _history.Add(new("assistant", answer.ToString())); _transcript.AppendText("\n\n"); _status.Text = "Đã trả lời · xem trích dẫn trong câu trả lời và bánh răng → Ngữ cảnh.";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or ArgumentException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
        {
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            _interrupted = true;
            string message = ex is OperationCanceledException ? "Đã dừng/hết thời gian; giữ phần đã nhận." : ex.Message;
            reply.AppendText("\n\n" + message); _transcript.AppendText("\n[" + message + "]\n\n"); _history.Add(new("assistant", answer.Length > 0 ? answer + "\n[Lượt bị ngắt: " + message + "]" : "Lượt trước chưa có trả lời do kết nối/cấu hình: " + message)); _status.Text = message;
        }
        finally
        {
            _activeAnswer = null; _dirty = true; _request.Dispose(); _request = null;
            if (!_closed) { SetRequestState(false); await SaveConversationAsync(); }
        }
    }

    private async Task<string> ExecuteSlashCommandAsync(string text)
    {
        string[] parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string cmd = parts[0].ToLowerInvariant();
        string ticker = parts.Length > 1 ? parts[1].Trim().ToUpperInvariant() : (_context.Report?.Ticker ?? _context.Document?.Ticker ?? "");

        if (cmd == "/help")
        {
            var sb = new StringBuilder();
            sb.AppendLine("# CÁC LỆNH PHÂN TÍCH TÀI CHÍNH NHANH (INSTANT SLASH COMMANDS)");
            sb.AppendLine("*Thực thi tức thì trực tiếp từ dữ liệu máy (không cần API key, không mất phí):*");
            sb.AppendLine("- `/tearsheet [MÃ]` (hoặc `/ts`): Báo cáo tóm tắt 1 trang chuẩn tổ chức: Z-Score, DuPont, DCF/Comps, diễn biến BCTC.");
            sb.AppendLine("- `/comps [MÃ]` (hoặc `/peer`): So sánh chỉ số P/E, P/B, biên ròng, ROE, đòn bẩy với nhóm cùng ngành.");
            sb.AppendLine("- `/dupont [MÃ]`: Bóc tách nguồn gốc ROE 3 nhân tố, 5 nhân tố và thẩm định chất lượng dòng tiền CFO/LNST.");
            sb.AppendLine("- `/dcf [MÃ]` (hoặc `/val`): Định giá nội tại DCF FCFF / Justified P/B kèm ma trận độ nhạy WACC và tăng trưởng.");
            sb.AppendLine("- `/health [MÃ]` (hoặc `/zscore`): Đánh giá sức khỏe tài chính & mô hình phá sản Altman Z-Score.");
            sb.AppendLine("- `/help`: Hiển thị bảng trợ giúp các lệnh.");
            return sb.ToString();
        }

        if (string.IsNullOrWhiteSpace(ticker))
            return "Vui lòng chỉ định mã cổ phiếu kèm theo lệnh (ví dụ: `/comps HPG` hoặc `/tearsheet VNM`), hoặc chọn một mã trong ứng dụng trước.";

        var allItems = _db != null ? await _db.GetMarketSummaryItemsAsync(pdfOnly: false) : (_context.History?.ToList() ?? []);

        switch (cmd)
        {
            case "/comps":
            case "/peer":
            {
                var result = ComparableCompanyAnalyzer.Analyze(ticker, allItems, _context.Valuation);
                return result.MarkdownReport;
            }
            case "/dupont":
            {
                var tickerItems = allItems.Where(x => string.Equals(x.Ticker, ticker, StringComparison.OrdinalIgnoreCase)).ToList();
                var latest = tickerItems.OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey).FirstOrDefault()
                    ?? (_context.Report?.Ticker == ticker ? _context.Report : null);
                if (latest == null) return $"Không tìm thấy dữ liệu cho mã {ticker} trong cơ sở dữ liệu.";
                var prior = tickerItems.OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey).Skip(1).FirstOrDefault();
                var result = DuPontAnalyzer.Analyze(latest, prior, tickerItems.Count > 0 ? tickerItems : _context.History);
                return result.MarkdownReport;
            }
            case "/dcf":
            case "/val":
            case "/valuation":
            {
                var tickerItems = allItems.Where(x => string.Equals(x.Ticker, ticker, StringComparison.OrdinalIgnoreCase)).ToList();
                var latest = tickerItems.OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey).FirstOrDefault()
                    ?? (_context.Report?.Ticker == ticker ? _context.Report : null);
                if (latest == null) return $"Không tìm thấy dữ liệu cho mã {ticker} trong cơ sở dữ liệu.";
                var assumptions = _context.Valuation ?? EnterpriseValuation.CreateDefaultAssumptions(latest);
                var val = EnterpriseValuation.Calculate(latest, assumptions);
                var sb = new StringBuilder();
                sb.AppendLine($"# ĐỊNH GIÁ GIÁ TRỊ NỘI TẠI CỔ PHIẾU ({ticker}) (/dcf)");
                sb.AppendLine($"**Mô hình áp dụng:** `{val.Model}` | **Kỳ BCTC:** {latest.PeriodLabel}");
                sb.AppendLine($"**Giá trị nội tại:** **`{(val.PriceVnd.HasValue ? val.PriceVnd.Value.ToString("N0") + " VNĐ/CP" : "Chưa đủ dữ liệu")}`**");
                sb.AppendLine($"**Trạng thái:** {val.Status}");
                sb.AppendLine($"**Công thức:** {val.Formula}");
                if (val.EffectiveDiscountRate.HasValue) sb.AppendLine($"- Chi phí chiết khấu WACC / Ke: {val.EffectiveDiscountRate.Value * 100:N2}%");
                if (val.NormalizedFcffBillions.HasValue) sb.AppendLine($"- Dòng tiền FCFF cơ sở: {val.NormalizedFcffBillions.Value:N2} Tỷ đồng");
                if (val.Sensitivity.Count > 0)
                {
                    sb.AppendLine("\n### Ma trận độ nhạy định giá theo Chi phí vốn & Tăng trưởng dài hạn (g)");
                    sb.AppendLine("| Chi phí vốn (%) | Tăng trưởng dài hạn (%) | Giá mục tiêu (VNĐ/CP) |");
                    sb.AppendLine("|---:|---:|---:|");
                    foreach (var s in val.Sensitivity)
                        sb.AppendLine($"| {s.DiscountRate * 100:N2}% | {s.TerminalGrowth * 100:N2}% | {(s.PriceVnd.HasValue ? s.PriceVnd.Value.ToString("N0") : "-")} |");
                }
                return sb.ToString();
            }
            case "/health":
            case "/zscore":
            {
                var tickerItems = allItems.Where(x => string.Equals(x.Ticker, ticker, StringComparison.OrdinalIgnoreCase)).ToList();
                var latest = tickerItems.OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey).FirstOrDefault()
                    ?? (_context.Report?.Ticker == ticker ? _context.Report : null);
                if (latest == null) return $"Không tìm thấy dữ liệu cho mã {ticker} trong cơ sở dữ liệu.";
                var prior = tickerItems.OrderByDescending(x => new ReportPeriod(x.Year, x.Quarter).SortKey).Skip(1).FirstOrDefault();
                var h = FinancialHealthAnalyzer.Assess(latest, prior, tickerItems.Count > 0 ? tickerItems : _context.History);
                var sb = new StringBuilder();
                sb.AppendLine($"# ĐÁNH GIÁ SỨC KHỎE TÀI CHÍNH & MÔ HÌNH ALTMAN Z-SCORE ({ticker}) (/health)");
                sb.AppendLine($"**Doanh nghiệp:** {latest.CompanyName ?? ticker} | **Kỳ BCTC:** {latest.PeriodLabel}");
                string icon = (h.AltmanZScore ?? 0) >= 2.99m ? "🟢" : (h.AltmanZScore ?? 0) >= 1.81m ? "🟡" : "🔴";
                sb.AppendLine($"**Điểm số Altman Z-Score:** {icon} **`{(h.AltmanZScore.HasValue ? h.AltmanZScore.Value.ToString("N2") : "-")}`** ({h.HealthRating})");
                sb.AppendLine($"**Kết luận:** {h.Status}");
                sb.AppendLine("\n### Bóc tách các thành phần chỉ số Z-Score:");
                sb.AppendLine("| Thành phần | Ý nghĩa | Công thức chuẩn |");
                sb.AppendLine("|:---|:---|:---|");
                sb.AppendLine("| $X_1$: Vốn lưu động / Tổng tài sản | Khả năng thanh khoản ngắn hạn | $\\text{Tài sản ngắn hạn} - \\text{Nợ ngắn hạn} / \\text{TTS}$ |");
                sb.AppendLine("| $X_2$: LN giữ lại / Tổng tài sản | Tích lũy lợi nhuận từ khi thành lập | $\\text{Lợi nhuận chưa phân phối} / \\text{TTS}$ |");
                sb.AppendLine("| $X_3$: EBIT / Tổng tài sản | Năng suất sinh lời trước thuế và lãi vay | $\\text{EBIT} / \\text{TTS}$ |");
                sb.AppendLine("| $X_4$: Vốn chủ sở hữu / Nợ phải trả | Mức độ an toàn vốn trước áp lực nợ | $\\text{VCSH} / \\text{Nợ phải trả}$ |");
                sb.AppendLine("| $X_5$: Doanh thu thuần / Tổng tài sản | Vòng quay tổng tài sản | $\\text{Doanh thu thuần} / \\text{TTS}$ |");
                sb.AppendLine("\n> **Ngưỡng Altman Z-Score:**\n> - $Z \\ge 2.99$: Vùng Xanh (Rất an toàn, nguy cơ phá sản cực thấp)\n> - $1.81 \\le Z < 2.99$: Vùng Xám (Cảnh báo, cần theo dõi cơ cấu nợ và dòng tiền)\n> - $Z < 1.81$: Vùng Đỏ (Rủi ro cao, nguy cơ mất an toàn tài chính)");
                return sb.ToString();
            }
            case "/tearsheet":
            case "/ts":
            {
                var ts = ExecutiveTearsheetGenerator.Generate(ticker, allItems, _context.Valuation);
                return ts.MarkdownTearsheet;
            }
            default:
                return $"Lệnh `{cmd}` không được nhận diện. Gõ `/help` để xem danh sách các lệnh hỗ trợ.";
        }
    }
    private async Task<string> OpenDataEditorAsync(CancellationToken ct)
    {
        if (_dataEditor == null || _scope != _context.Title) return "Mở phiên mới theo mã/kỳ đang chọn để chỉnh sửa dữ liệu; phiên lưu cũ chỉ dùng trao đổi/tra cứu.";
        ct.ThrowIfCancellationRequested();
        return await _dataEditor(ct);
    }
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "Markdown (*.md)|*.md|Văn bản (*.txt)|*.txt", FileName = "VnFinance_TroChuyen.md" };
        if (dialog.ShowDialog(this) != true) return;
        try { await File.WriteAllTextAsync(dialog.FileName, _scope + "\n\n" + _transcript.Text); _status.Text = "Đã lưu cuộc trò chuyện."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = "Không lưu được: " + ex.Message; }
    }
}
