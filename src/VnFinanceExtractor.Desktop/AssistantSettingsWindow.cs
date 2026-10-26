using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VnFinanceExtractor.Desktop;

/// <summary>VS Code/Kilo-style navigation for the capabilities actually supported by this financial assistant.</summary>
internal sealed class AssistantSettingsWindow : Window
{
    public AssistantSettingsWindow(IReadOnlyDictionary<string, FrameworkElement> sections, Action save, Action reload, TextBlock statusSource)
    {
        Title = "VNFinance · Cài đặt trợ lý"; Width = 980; Height = 740; MinWidth = 760; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = Brushes.White; FontFamily = new("Segoe UI");
        var root = new Grid(); root.RowDefinitions.Add(new() { Height = GridLength.Auto }); root.RowDefinitions.Add(new()); root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new DockPanel { Margin = new(22, 18, 22, 18) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(actions, Dock.Right);
        var reloadButton = new Button { Content = "Nạp lại", Padding = new(14, 7, 14, 7), Margin = new(0, 0, 8, 0) }; reloadButton.Click += (_, _) => reload(); actions.Children.Add(reloadButton);
        var saveButton = new Button { Content = "Lưu cấu hình", Padding = new(14, 7, 14, 7), Background = new SolidColorBrush(Color.FromRgb(18, 127, 117)), Foreground = Brushes.White }; saveButton.Click += (_, _) => save(); actions.Children.Add(saveButton);
        header.Children.Add(actions); header.Children.Add(new TextBlock { Text = "Cài đặt trợ lý", FontSize = 23, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }); root.Children.Add(header);
        var columns = new Grid(); Grid.SetRow(columns, 1); columns.ColumnDefinitions.Add(new() { Width = new(220) }); columns.ColumnDefinitions.Add(new());
        var navigation = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(247, 249, 252)) };
        var search = new TextBox { Margin = new(12), Padding = new(8), ToolTip = "Tìm mục cài đặt", MaxLength = 100 }; DockPanel.SetDock(search, Dock.Top); navigation.Children.Add(search);
        var menu = new ListBox { BorderThickness = new(0), Background = Brushes.Transparent, Padding = new(8), FontSize = 14 };
        navigation.Children.Add(menu); columns.Children.Add(navigation);
        var body = new ContentControl { Margin = new(24, 12, 24, 20) }; var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Grid.SetColumn(scroll, 1); columns.Children.Add(scroll);
        menu.SelectionChanged += (_, _) => { body.Content = null; if (menu.SelectedItem is ListBoxItem { Tag: string key }) body.Content = sections[key]; };
        void Filter()
        {
            body.Content = null; menu.Items.Clear();
            foreach (var key in sections.Keys.Where(k => k.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)))
                menu.Items.Add(new ListBoxItem { Content = key, Tag = key, Padding = new(12, 12, 12, 12) });
            menu.SelectedIndex = menu.Items.Count > 0 ? 0 : -1;
        }
        search.TextChanged += (_, _) => Filter(); Filter(); root.Children.Add(columns);
        var status = new TextBlock { Margin = new(22, 10, 22, 14), TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray };
        status.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = statusSource });
        Grid.SetRow(status, 2); root.Children.Add(status); Content = root;
        // Release the selected section so the same live controls can be reused next time settings opens.
        Closed += (_, _) => body.Content = null;
    }
}
