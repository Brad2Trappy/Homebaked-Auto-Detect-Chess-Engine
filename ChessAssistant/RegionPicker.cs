using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace ChessAssistant;

internal static class RegionPicker
{
    public static Task<ScreenRect?> PickAsync()
    {
        var tcs = new TaskCompletionSource<ScreenRect?>();
        var overlays = new List<RegionOverlay>();

        void Finish(ScreenRect? result)
        {
            if (tcs.Task.IsCompleted) return;
            foreach (var o in overlays) o.Close();
            tcs.TrySetResult(result);
        }

        foreach (var monitor in NativeMethods.Monitors())
        {
            var overlay = new RegionOverlay(monitor);
            overlay.Selected += r => Finish(r);
            overlay.Cancelled += () => Finish(null);
            overlays.Add(overlay);
        }
        foreach (var o in overlays) o.Show();
        overlays.FirstOrDefault()?.Activate();
        return tcs.Task;
    }
}

internal sealed class RegionOverlay : Window
{
    private readonly ScreenRect _monitor;
    private readonly Canvas _canvas = new();
    private readonly System.Windows.Shapes.Rectangle _selection = new()
    {
        Stroke = new SolidColorBrush(Color.FromRgb(0, 170, 255)),
        StrokeThickness = 2,
        Fill = new SolidColorBrush(Color.FromArgb(40, 0, 170, 255)),
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock _sizeLabel = new()
    {
        Foreground = Brushes.White,
        FontSize = 13,
        Background = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)),
        Padding = new Thickness(6, 2, 6, 2),
        Visibility = Visibility.Collapsed,
    };

    private Point _startScreen;
    private bool _dragging;

    public event Action<ScreenRect>? Selected;
    public event Action? Cancelled;

    public RegionOverlay(ScreenRect monitor)
    {
        _monitor = monitor;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0));
        Topmost = true;
        ShowInTaskbar = false;
        Cursor = Cursors.Cross;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = 0; Top = 0; Width = 200; Height = 200;

        var hint = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(225, 30, 30, 30)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 10, 16, 10),
            Child = new TextBlock
            {
                Foreground = Brushes.White,
                FontSize = 15,
                Text = "Drag a square around the chess board (just the 8×8 squares — it will snap to the edges).\n" +
                       "Esc or right-click to cancel.",
            },
        };
        Canvas.SetLeft(hint, 24);
        Canvas.SetTop(hint, 24);
        _canvas.Children.Add(hint);
        _canvas.Children.Add(_selection);
        _canvas.Children.Add(_sizeLabel);
        _canvas.Background = Brushes.Transparent;
        Content = _canvas;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HwndTopmost, _monitor.X + 20, _monitor.Y + 20, 200, 200,
                NativeMethods.SwpNoActivate);
        };
        Loaded += (_, _) => WindowState = WindowState.Maximized;

        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        MouseRightButtonDown += (_, _) => Cancelled?.Invoke();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Cancelled?.Invoke(); };
        MouseEnter += (_, _) => Activate();
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        _startScreen = PointToScreen(e.GetPosition(this));
        _dragging = true;
        CaptureMouse();
        _selection.Visibility = Visibility.Visible;
        _sizeLabel.Visibility = Visibility.Visible;
        UpdateSelection(_startScreen);
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_dragging) UpdateSelection(PointToScreen(e.GetPosition(this)));
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        var r = SquareFrom(_startScreen, PointToScreen(e.GetPosition(this)));
        if (r.Width < 80)
        {
            _selection.Visibility = Visibility.Collapsed;
            _sizeLabel.Visibility = Visibility.Collapsed;
            return;
        }
        Selected?.Invoke(r);
    }

    private static ScreenRect SquareFrom(Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        int side = (int)Math.Round(Math.Max(Math.Abs(dx), Math.Abs(dy)));
        int x = (int)Math.Round(dx < 0 ? a.X - side : a.X);
        int y = (int)Math.Round(dy < 0 ? a.Y - side : a.Y);
        return new ScreenRect(x, y, side, side);
    }

    private void UpdateSelection(Point currentScreen)
    {
        var r = SquareFrom(_startScreen, currentScreen);
        var tl = PointFromScreen(new Point(r.X, r.Y));
        var br = PointFromScreen(new Point(r.Right, r.Bottom));
        Canvas.SetLeft(_selection, tl.X);
        Canvas.SetTop(_selection, tl.Y);
        _selection.Width = Math.Max(0, br.X - tl.X);
        _selection.Height = Math.Max(0, br.Y - tl.Y);
        _sizeLabel.Text = $"{r.Width} × {r.Height}";
        Canvas.SetLeft(_sizeLabel, tl.X);
        Canvas.SetTop(_sizeLabel, Math.Max(0, tl.Y - 26));
    }
}
