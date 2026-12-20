using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace ChessAssistant;

internal sealed record OverlayArrow(int FromScreen, int ToScreen, Brush Brush, double Thickness);

internal sealed class BoardOverlay : Window
{
    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private IReadOnlyList<OverlayArrow> _arrows = Array.Empty<OverlayArrow>();
    private ScreenRect _bounds;
    private IntPtr _hwnd;

    public bool HiddenFromCapture { get; private set; }

    public BoardOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -20000; Top = -20000; Width = 100; Height = 100;
        Content = _canvas;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            int ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GwlExStyle);
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GwlExStyle,
                ex | NativeMethods.WsExTransparent | NativeMethods.WsExLayered |
                NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate);
            HiddenFromCapture = NativeMethods.SetWindowDisplayAffinity(_hwnd, NativeMethods.WdaExcludeFromCapture);
            ApplyBounds();
        };
        SizeChanged += (_, _) => Redraw();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(ApplyBounds));
    }

    public void SetBounds(ScreenRect board)
    {
        _bounds = board;
        ApplyBounds();
    }

    public void SetArrows(IReadOnlyList<OverlayArrow> arrows)
    {
        _arrows = arrows;
        Redraw();
    }

    private void ApplyBounds()
    {
        if (_hwnd == IntPtr.Zero || _bounds.Width <= 0) return;
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HwndTopmost, _bounds.X, _bounds.Y,
            _bounds.Width, _bounds.Height, NativeMethods.SwpNoActivate);
    }

    private void Redraw()
    {
        _canvas.Children.Clear();
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        double sq = size / 8;
        for (int i = _arrows.Count - 1; i >= 0; i--)
        {
            var a = _arrows[i];
            ArrowDrawing.Add(_canvas, ArrowDrawing.Center(a.FromScreen, size), ArrowDrawing.Center(a.ToScreen, size),
                a.Brush, sq * a.Thickness);
        }
    }
}
