using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace VnFinanceExtractor.Desktop;

/// <summary>Lightweight vector companion: shared across workspaces, movable, with no background model/process.</summary>
internal sealed class AssistantRobot : Border
{
    public event EventHandler? Activated;
    private readonly Canvas _canvas;
    private readonly string _positionPath;
    private readonly TextBlock _label;
    private readonly Ellipse _indicator;
    private readonly ScaleTransform _eyes = new(1, 1);
    private readonly TranslateTransform _float = new();
    private bool _dragging, _moved;
    private Point _start, _origin;
    private double _x = .97, _y = .88;
    private sealed record Position(double X, double Y);
    private static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));

    public AssistantRobot(Canvas canvas, string directory)
    {
        _canvas = canvas; _positionPath = System.IO.Path.Combine(directory, "robot_position.json");
        Width = 86; Height = 112; CornerRadius = new(18); Background = Brush("#F8FCFF"); BorderBrush = Brush("#C7E5E2"); BorderThickness = new(1);
        Padding = new(8); Cursor = Cursors.Hand; Focusable = true;
        ToolTip = "Trợ lý AI · Bấm để trò chuyện · Kéo để đổi vị trí";
        AutomationProperties.SetName(this, "Mở trợ lý AI VNFinance");
        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var art = new Canvas { Width = 66, Height = 73, RenderTransform = _float };
        void Shape(FrameworkElement shape, double x, double y) { Canvas.SetLeft(shape, x); Canvas.SetTop(shape, y); art.Children.Add(shape); }
        Shape(new Rectangle { Width = 3, Height = 12, Fill = Brush("#8FAFC7"), RadiusX = 1.5, RadiusY = 1.5 }, 31.5, 0);
        _indicator = new Ellipse { Width = 8, Height = 8, Fill = Brush("#19C9A1") }; Shape(_indicator, 29, 0);
        Shape(new Border { Width = 48, Height = 38, CornerRadius = new(14), Background = Brush("#203C5F"), BorderBrush = Brush("#76DCD0"), BorderThickness = new(1.4) }, 9, 11);
        var eyes = new Canvas { Width = 34, Height = 12, RenderTransform = _eyes, RenderTransformOrigin = new(.5, .5) };
        var left = new Ellipse { Width = 7, Height = 9, Fill = Brush("#69F2CF") }; Canvas.SetLeft(left, 5);
        var right = new Ellipse { Width = 7, Height = 9, Fill = Brush("#69F2CF") }; Canvas.SetLeft(right, 23);
        eyes.Children.Add(left); eyes.Children.Add(right); Shape(eyes, 16, 23);
        Shape(new Border { Width = 30, Height = 23, CornerRadius = new(7, 7, 10, 10), Background = Brush("#E1EDF5"), BorderBrush = Brush("#9BC9D5"), BorderThickness = new(1) }, 18, 49);
        Shape(new Border { Width = 16, Height = 4, CornerRadius = new(2), Background = Brush("#19C9A1") }, 25, 56);
        Shape(new Border { Width = 5, Height = 16, CornerRadius = new(2.5), Background = Brush("#9BC9D5"), RenderTransform = new RotateTransform(15) }, 10, 52);
        Shape(new Border { Width = 5, Height = 16, CornerRadius = new(2.5), Background = Brush("#9BC9D5"), RenderTransform = new RotateTransform(-15) }, 52, 52);
        _label = new TextBlock { Text = "Trợ lý AI", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Brush("#173D53"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 7, 0, 0) };
        content.Children.Add(art); content.Children.Add(_label); Child = content;
        try
        {
            if (File.Exists(_positionPath) && new FileInfo(_positionPath).Length < 4096)
            { var p = JsonSerializer.Deserialize<Position>(File.ReadAllText(_positionPath)); if (p != null && double.IsFinite(p.X) && double.IsFinite(p.Y)) { _x = Math.Clamp(p.X, 0, 1); _y = Math.Clamp(p.Y, 0, 1); } }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        Loaded += (_, _) => { Place(); Animate(); };
        Unloaded += (_, _) => { _float.BeginAnimation(TranslateTransform.YProperty, null); _eyes.BeginAnimation(ScaleTransform.ScaleYProperty, null); };
        canvas.SizeChanged += (_, _) => { if (!_dragging) Place(); };
        MouseLeftButtonDown += (_, e) => { Focus(); _dragging = true; _moved = false; _start = e.GetPosition(_canvas); _origin = new(Canvas.GetLeft(this), Canvas.GetTop(this)); CaptureMouse(); e.Handled = true; };
        MouseMove += (_, e) =>
        {
            if (!_dragging) return;
            var point = e.GetPosition(_canvas); var delta = point - _start;
            _moved |= Math.Abs(delta.X) + Math.Abs(delta.Y) > 6;
            if (_moved) { Canvas.SetLeft(this, Math.Clamp(_origin.X + delta.X, 0, Math.Max(0, _canvas.ActualWidth - Width))); Canvas.SetTop(this, Math.Clamp(_origin.Y + delta.Y, 4, Math.Max(4, _canvas.ActualHeight - Height))); }
        };
        MouseLeftButtonUp += (_, e) =>
        {
            if (!_dragging) return; _dragging = false; ReleaseMouseCapture();
            if (_moved) SavePosition(); else Activated?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        };
        LostMouseCapture += (_, _) => _dragging = false;
        KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { Activated?.Invoke(this, EventArgs.Empty); e.Handled = true; } };
    }
    private void Place()
    {
        Canvas.SetLeft(this, Math.Max(0, _canvas.ActualWidth - Width) * _x);
        Canvas.SetTop(this, Math.Max(4, (_canvas.ActualHeight - Height) * _y));
    }
    private void SavePosition()
    {
        _x = Math.Clamp(Canvas.GetLeft(this) / Math.Max(1, _canvas.ActualWidth - Width), 0, 1);
        _y = Math.Clamp(Canvas.GetTop(this) / Math.Max(1, _canvas.ActualHeight - Height), 0, 1);
        try { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_positionPath)!); File.WriteAllText(_positionPath + ".tmp", JsonSerializer.Serialize(new Position(_x, _y))); File.Move(_positionPath + ".tmp", _positionPath, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    private void Animate()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var bob = new DoubleAnimation(0, -3, TimeSpan.FromSeconds(2.4)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        Timeline.SetDesiredFrameRate(bob, 20); _float.BeginAnimation(TranslateTransform.YProperty, bob);
        var blink = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(5.2), RepeatBehavior = RepeatBehavior.Forever };
        blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        blink.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.8))));
        blink.KeyFrames.Add(new LinearDoubleKeyFrame(.12, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.95))));
        blink.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(5.1))));
        Timeline.SetDesiredFrameRate(blink, 20); _eyes.BeginAnimation(ScaleTransform.ScaleYProperty, blink);
    }
    public void SetThinking(bool thinking)
    {
        _indicator.Fill = Brush(thinking ? "#F5B34C" : "#19C9A1");
        _label.Text = thinking ? "Đang trả lời" : "Trợ lý AI";
    }
}
