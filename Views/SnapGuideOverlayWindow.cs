using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using SearchFlow.Native;
using Color = System.Windows.Media.Color;

namespace SearchFlow.Views;

/// <summary>
/// Full-monitor click-through alignment guide overlay shown while PositionUnlocked is active.
/// Highlights the exact center/thirds/top line when the SearchFlow bar magnetically snaps to it.
/// </summary>
public sealed class SnapGuideOverlayWindow : Window
{
    private readonly Canvas _canvas = new();
    private readonly Line _vCenter;
    private readonly Line _vThirdLeft;
    private readonly Line _vThirdRight;
    private readonly Line _hCenter;
    private readonly Line _hTopGuide;

    private static readonly SolidColorBrush CenterIdleBrush = CreateFrozenBrush(Color.FromArgb(145, 10, 132, 255));
    private static readonly SolidColorBrush SubtleIdleBrush = CreateFrozenBrush(Color.FromArgb(72, 255, 255, 255));
    private static readonly SolidColorBrush SnappedBrush = CreateFrozenBrush(Color.FromArgb(255, 56, 189, 248));
    private static readonly DropShadowEffect SnapGlow = CreateFrozenGlow();

    public SnapGuideOverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        IsHitTestVisible = false;
        Focusable = false;
        ShowActivated = false;

        _vCenter = CreateLine(CenterIdleBrush, 1.4, dashed: false);
        _vThirdLeft = CreateLine(SubtleIdleBrush, 1.0, dashed: true);
        _vThirdRight = CreateLine(SubtleIdleBrush, 1.0, dashed: true);
        _hCenter = CreateLine(CenterIdleBrush, 1.4, dashed: false);
        _hTopGuide = CreateLine(SubtleIdleBrush, 1.0, dashed: true);

        _canvas.Children.Add(_vThirdLeft);
        _canvas.Children.Add(_vThirdRight);
        _canvas.Children.Add(_hTopGuide);
        _canvas.Children.Add(_vCenter);
        _canvas.Children.Add(_hCenter);
        Content = _canvas;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int ex = ShellInterop.GetWindowLong(hwnd, ShellInterop.GWL_EXSTYLE);
            ShellInterop.SetWindowLong(
                hwnd,
                ShellInterop.GWL_EXSTYLE,
                ex | ShellInterop.WS_EX_TRANSPARENT | ShellInterop.WS_EX_TOOLWINDOW | ShellInterop.WS_EX_NOACTIVATE);
        };
    }

    public void ShowForScreen(Screen screen)
    {
        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        var wa = screen.WorkingArea;
        double w = wa.Width / dpiX;
        double h = wa.Height / dpiY;

        Left = wa.Left / dpiX;
        Top = wa.Top / dpiY;
        Width = w;
        Height = h;

        double cx = w / 2.0;
        double t1 = w / 3.0;
        double t2 = w * 2.0 / 3.0;
        double cy = h / 2.0;
        double topGuide = Math.Min(197.0, h * 0.25); // 169 bar Top + 28 margin = optical bar midline near top

        SetVertical(_vCenter, cx, h);
        SetVertical(_vThirdLeft, t1, h);
        SetVertical(_vThirdRight, t2, h);
        SetHorizontal(_hCenter, cy, w);
        SetHorizontal(_hTopGuide, topGuide, w);

        SetHighlights(snappedXIndex: -1, snappedYIndex: -1);
        if (!IsVisible) Show();
    }

    /// <summary>
    /// snappedXIndex: 0=center, 1=left third, 2=right third, -1=none
    /// snappedYIndex: 0=center, 1=top guide, -1=none
    /// </summary>
    public void SetHighlights(int snappedXIndex, int snappedYIndex)
    {
        ApplyLineState(_vCenter, snappedXIndex == 0, CenterIdleBrush, 1.4);
        ApplyLineState(_vThirdLeft, snappedXIndex == 1, SubtleIdleBrush, 1.0);
        ApplyLineState(_vThirdRight, snappedXIndex == 2, SubtleIdleBrush, 1.0);
        ApplyLineState(_hCenter, snappedYIndex == 0, CenterIdleBrush, 1.4);
        ApplyLineState(_hTopGuide, snappedYIndex == 1, SubtleIdleBrush, 1.0);
    }

    private static void ApplyLineState(Line line, bool snapped, SolidColorBrush idleBrush, double idleThickness)
    {
        line.Stroke = snapped ? SnappedBrush : idleBrush;
        line.StrokeThickness = snapped ? 2.2 : idleThickness;
        line.Effect = snapped ? SnapGlow : null;
    }

    private static void SetVertical(Line line, double x, double height)
    {
        line.X1 = x; line.X2 = x;
        line.Y1 = 0; line.Y2 = height;
    }

    private static void SetHorizontal(Line line, double y, double width)
    {
        line.X1 = 0; line.X2 = width;
        line.Y1 = y; line.Y2 = y;
    }

    private static Line CreateLine(SolidColorBrush brush, double thickness, bool dashed)
    {
        var line = new Line
        {
            Stroke = brush,
            StrokeThickness = thickness,
            SnapsToDevicePixels = true
        };
        if (dashed)
            line.StrokeDashArray = new DoubleCollection([6, 6]);
        return line;
    }

    private static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static DropShadowEffect CreateFrozenGlow()
    {
        var g = new DropShadowEffect
        {
            Color = Color.FromRgb(56, 189, 248),
            BlurRadius = 10,
            ShadowDepth = 0,
            Opacity = 0.95
        };
        g.Freeze();
        return g;
    }
}
