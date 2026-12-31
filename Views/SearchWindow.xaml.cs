using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SearchFlow.Models;
using SearchFlow.Native;
using SearchFlow.Services;
using Application = System.Windows.Application;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Point = System.Windows.Point;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using Rect = System.Windows.Rect;

namespace SearchFlow.Views;

public partial class SearchWindow : Window
{
    private static readonly IEasingFunction EaseOutSmooth = CreateFrozenEaseOut();
    private static readonly IEasingFunction EaseInSmooth = CreateFrozenEaseIn();
    private static readonly IEasingFunction EaseOutBack = CreateFrozenEaseOutBack();

    private static IEasingFunction CreateFrozenEaseOut()
    {
        var e = new QuinticEase { EasingMode = EasingMode.EaseOut };
        e.Freeze();
        return e;
    }

    private static IEasingFunction CreateFrozenEaseIn()
    {
        var e = new CubicEase { EasingMode = EasingMode.EaseIn };
        e.Freeze();
        return e;
    }

    private static IEasingFunction CreateFrozenEaseOutBack()
    {
        var e = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.28 };
        e.Freeze();
        return e;
    }

    private readonly SearchFlowConfig _config;
    private readonly ConfigService _configService;
    private readonly SearchIndexService _indexService;
    private readonly AutostartService _autostartService;
    private readonly HotkeyService _hotkeyService;
    private readonly WallpaperBackdropService _backdropService;
    private readonly ClipboardHistoryService _clipboardService;
    private readonly NotesService _notesService;
    private readonly ShortcutsService _shortcutsService;
    private readonly QuickTimerService _timerService;
    private readonly TrayIconService _trayIconService;
    private readonly VoiceInputService _voiceService;
    private readonly SlashPluginService _pluginService;
    private readonly ThemePresetService _themePresetService;
    private readonly DispatcherTimer _copiedTimer;
    private readonly DispatcherTimer _launchTimer;
    private readonly DispatcherTimer _displayChangeTimer;
    private readonly DispatcherTimer _wallpaperRetryTimer;
    private HwndSource? _hwndSource;
    private bool _clipboardListenerAdded;
    private bool _displayEventSubscribed;

    private bool _allowClose;
    private bool _resultsVisible;
    private bool _popoverOpen;
    private bool _suppressPopoverEvents;
    private bool _recordingHotkey;
    private bool _textFromVoice;
    private bool _settingTextFromVoice;
    private double _targetVoiceLevel;
    private double _smoothedVoiceLevel;
    private readonly DispatcherTimer _voiceVisualTimer;
    private int _activeSettingsTabIndex;

    // Result drag-and-drop state (Desktop -> shortcut icon, Open app -> launch at drop point!)
    private Point _dragStartPoint;
    private SearchResultItem? _dragCandidate;
    private bool _isDraggingResult;
    private bool _justFinishedDrag;
    private Window? _dragGhostWindow;

    // Full-screen alignment guides & magnetic snap during PositionUnlocked mode
    private SnapGuideOverlayWindow? _snapOverlay;
    private bool _isDraggingWidget;
    private BitmapSource? _liveOverlayBackdrop;
    private BitmapSource? _livePopoverBackdrop;
    private bool _isMorphingBar;
    private bool _isBarOpen;
    private int _morphVersion;
    private IntPtr _previousForegroundHwnd;

    public SearchWindow(
        SearchFlowConfig config,
        ConfigService configService,
        SearchIndexService indexService,
        AutostartService autostartService,
        HotkeyService hotkeyService,
        WallpaperBackdropService backdropService,
        ClipboardHistoryService clipboardService,
        NotesService notesService,
        ShortcutsService shortcutsService,
        QuickTimerService timerService,
        TrayIconService trayIconService,
        VoiceInputService voiceService,
        SlashPluginService? pluginService = null,
        ThemePresetService? themePresetService = null)
    {
        _suppressPopoverEvents = true;
        InitializeComponent();

        _config = config;
        _configService = configService;
        _indexService = indexService;
        _autostartService = autostartService;
        _hotkeyService = hotkeyService;
        _backdropService = backdropService;
        _clipboardService = clipboardService;
        _notesService = notesService;
        _shortcutsService = shortcutsService;
        _timerService = timerService;
        _trayIconService = trayIconService;
        _voiceService = voiceService;
        _pluginService = pluginService ?? new SlashPluginService();
        _themePresetService = themePresetService ?? new ThemePresetService();
        LocalizationService.SetLanguage(_config.Language);
        _voiceService.WhisperModel = _config.WhisperModel;
        _voiceService.EngineMode = _config.SpeechEngine;
        if (_config.SpeechEngine == SearchFlowSpeechEngine.FasterWhisper)
            _voiceService.WarmUpWhisperInBackground();

        _voiceService.PartialText += text => Dispatcher.BeginInvoke(new Action(() =>
        {
            _settingTextFromVoice = true;
            _textFromVoice = true;
            QueryTextBox.Text = text;
            QueryTextBox.CaretIndex = text.Length;
            _settingTextFromVoice = false;
        }));
        _voiceService.FinalCommand += cmd => Dispatcher.BeginInvoke(new Action(() =>
        {
            _settingTextFromVoice = true;
            _textFromVoice = true;
            QueryTextBox.Text = cmd.Query;
            QueryTextBox.CaretIndex = cmd.Query.Length;
            _settingTextFromVoice = false;
            if (cmd.AutoExecute && ResultsListBox.Items.Count > 0 && ResultsListBox.Items[0] is SearchResultItem top)
            {
                _voiceService.Stop();
                ExecuteItem(top, revealInExplorer: false);
            }
        }));
        _voiceService.AudioLevelChanged += level => Dispatcher.BeginInvoke(new Action(() => UpdateVoiceAuroraLevel(level)));
        _voiceService.ListeningChanged += listening => Dispatcher.BeginInvoke(new Action(() => UpdateMicVisual(listening)));
        _voiceService.ErrorOccurred += msg => Dispatcher.BeginInvoke(new Action(() => ShowCopiedBadge(msg)));

        _launchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
        _launchTimer.Tick += (_, _) =>
        {
            _launchTimer.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = EaseInSmooth };
            fade.Completed += (_, _) => LaunchBadge.Visibility = Visibility.Collapsed;
            LaunchBadge.BeginAnimation(OpacityProperty, fade);
            LaunchScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.90, TimeSpan.FromMilliseconds(200)) { EasingFunction = EaseInSmooth });
            LaunchScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.90, TimeSpan.FromMilliseconds(200)) { EasingFunction = EaseInSmooth });
        };

        _timerService.Ticked += (rem, label) =>
        {
            TimerBadge.Visibility = Visibility.Visible;
            TimerBadgeText.Text = $"⏱ {QuickTimerService.FormatRemaining(rem)}";
            TimerBadge.ToolTip = $"{label} — klicken zum Stoppen";
        };
        _timerService.Stopped += () => TimerBadge.Visibility = Visibility.Collapsed;
        _timerService.Finished += label => _trayIconService.ShowNotification("SearchFlow Timer fertig", $"„{label}“ ist abgelaufen.");

        _copiedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseInSmooth };
            fade.Completed += (_, _) => CopiedBadge.Visibility = Visibility.Collapsed;
            CopiedBadge.BeginAnimation(OpacityProperty, fade);
            CopiedScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.88, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseInSmooth });
            CopiedScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.88, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseInSmooth });
        };

        _voiceVisualTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _voiceVisualTimer.Tick += OnVoiceVisualTick;

        RootGrid.MouseMove += RootGrid_DragMouseMove;
        RootGrid.MouseLeftButtonUp += RootGrid_DragMouseLeftButtonUp;

        _displayChangeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _displayChangeTimer.Tick += (_, _) =>
        {
            _displayChangeTimer.Stop();
            RefreshForDisplayOrWallpaperChange(recenter: true, scheduleRetry: true);
        };

        _wallpaperRetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
        _wallpaperRetryTimer.Tick += (_, _) =>
        {
            _wallpaperRetryTimer.Stop();
            RefreshForDisplayOrWallpaperChange(recenter: false, scheduleRetry: false);
        };

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnSystemDisplaySettingsChanged;
        _displayEventSubscribed = true;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Deactivated += OnDeactivated;
        Activated += OnActivated;
        LocationChanged += (_, _) => OnGeometryChanged(persist: true, refreshBackdrop: true);
        SizeChanged += (_, _) => OnGeometryChanged(persist: false, refreshBackdrop: false);

        SyncPopoverControls();
        _suppressPopoverEvents = false;

        ApplyTheme();
        ApplyModeSettings();
        RestoreWidgetPosition();
    }

    public void AllowExit() => _allowClose = true;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int exStyle = ShellInterop.GetWindowLong(hwnd, ShellInterop.GWL_EXSTYLE);
        ShellInterop.SetWindowLong(hwnd, ShellInterop.GWL_EXSTYLE, exStyle | ShellInterop.WS_EX_TOOLWINDOW);

        _hwndSource = HwndSource.FromHwnd(hwnd);
        if (_hwndSource != null)
        {
            _hwndSource.AddHook(WndProc);
            _clipboardListenerAdded = ShellInterop.AddClipboardFormatListener(hwnd);
        }
    }

    private void OnSystemDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _displayChangeTimer.Stop();
            _displayChangeTimer.Start();
        }));
    }

    private void RefreshForDisplayOrWallpaperChange(bool recenter, bool scheduleRetry)
    {
        if (recenter && _config.Mode == SearchFlowMode.DesktopWidget)
            CenterOnPrimaryScreen(preserveCurrentTop: true);

        _backdropService.Reload();
        UpdateClipsAndBackdrops();
        SendBehindAllApps();

        if (scheduleRetry)
        {
            _wallpaperRetryTimer.Stop();
            _wallpaperRetryTimer.Start();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == ShellInterop.WM_CLIPBOARDUPDATE && _config.EnableClipboardHistory)
        {
            _clipboardService.CaptureFromClipboard();
        }
        else if (msg == ShellInterop.WM_SETTINGCHANGE && wParam.ToInt32() == ShellInterop.SPI_SETDESKWALLPAPER)
        {
            _wallpaperRetryTimer.Stop();
            _wallpaperRetryTimer.Start();
        }
        else if (msg == ShellInterop.WM_MOVING && _isDraggingWidget && lParam != IntPtr.Zero)
        {
            ApplyLiveMagneticSnap(lParam);
        }
        else if (msg == ShellInterop.WM_WINDOWPOSCHANGING && lParam != IntPtr.Zero &&
                 !_isBarOpen && !_popoverOpen && !_isDraggingWidget &&
                 _config.Mode == SearchFlowMode.DesktopWidget && !_config.WidgetAlwaysOnTop)
        {
            // Hard Z-order guard: while closed, Windows can NEVER place SearchFlow above any normal/windowed app!
            var wp = Marshal.PtrToStructure<ShellInterop.WINDOWPOS>(lParam);
            if (wp.hwndInsertAfter != ShellInterop.HWND_BOTTOM)
            {
                wp.hwndInsertAfter = ShellInterop.HWND_BOTTOM;
                wp.flags &= ~ShellInterop.SWP_NOZORDER;
                Marshal.StructureToPtr(wp, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    private void ApplyLiveMagneticSnap(IntPtr rectPtr)
    {
        var r = Marshal.PtrToStructure<ShellInterop.RECT>(rectPtr);
        var centerPt = new System.Drawing.Point((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
        var screen = Screen.FromPoint(centerPt);
        var wa = screen.WorkingArea;

        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        int winW = r.Right - r.Left;
        int winH = r.Bottom - r.Top;
        int snapPx = (int)Math.Round(18 * dpiX);

        // X snap targets: center, left 1/3, right 2/3
        int[] xTargets = [wa.Left + wa.Width / 2, wa.Left + wa.Width / 3, wa.Left + (wa.Width * 2) / 3];
        int snappedX = -1;
        int barCenterX = (r.Left + r.Right) / 2;
        for (int i = 0; i < xTargets.Length; i++)
        {
            if (Math.Abs(barCenterX - xTargets[i]) <= snapPx)
            {
                r.Left = xTargets[i] - winW / 2;
                r.Right = r.Left + winW;
                snappedX = i;
                break;
            }
        }

        // Y snap targets: screen center Y, top sweet-spot (169 + 28 margin = 197 DIP)
        int topGuideY = wa.Top + (int)Math.Round(197 * dpiY);
        int barMidY = r.Top + (int)Math.Round(55 * dpiY); // 28 margin + 27 half-bar
        int snappedY = -1;
        if (Math.Abs((r.Top + r.Bottom) / 2 - (wa.Top + wa.Height / 2)) <= snapPx)
        {
            r.Top = (wa.Top + wa.Height / 2) - winH / 2;
            r.Bottom = r.Top + winH;
            snappedY = 0;
        }
        else if (Math.Abs(barMidY - topGuideY) <= snapPx)
        {
            r.Top = topGuideY - (int)Math.Round(55 * dpiY);
            r.Bottom = r.Top + winH;
            snappedY = 1;
        }

        if (snappedX >= 0 || snappedY >= 0)
            Marshal.StructureToPtr(r, rectPtr, false);

        _snapOverlay?.SetHighlights(snappedX, snappedY);
    }

    private void UpdateSnapOverlayVisibility()
    {
        bool shouldShow = _config.Mode == SearchFlowMode.DesktopWidget && _config.PositionUnlocked && IsVisible;
        if (shouldShow)
        {
            _snapOverlay ??= new SnapGuideOverlayWindow();
            var screen = Screen.FromPoint(new System.Drawing.Point(
                (int)Math.Round(Left + Width / 2.0),
                (int)Math.Round(Top + 40)));
            _snapOverlay.ShowForScreen(screen);
        }
        else
        {
            _snapOverlay?.Hide();
        }
    }

    private void BringToFrontAboveApps()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Guarantee Topmost is cleared right after raising so we NEVER get stuck above apps!
        Topmost = false;
        ShellInterop.SetWindowPos(hwnd, ShellInterop.HWND_TOP, 0, 0, 0, 0,
            ShellInterop.SWP_NOMOVE | ShellInterop.SWP_NOSIZE | ShellInterop.SWP_SHOWWINDOW);
        ShellInterop.SetWindowPos(hwnd, ShellInterop.HWND_TOPMOST, 0, 0, 0, 0,
            ShellInterop.SWP_NOMOVE | ShellInterop.SWP_NOSIZE | ShellInterop.SWP_SHOWWINDOW);
        ShellInterop.SetWindowPos(hwnd, ShellInterop.HWND_NOTOPMOST, 0, 0, 0, 0,
            ShellInterop.SWP_NOMOVE | ShellInterop.SWP_NOSIZE | ShellInterop.SWP_SHOWWINDOW);
        ShellInterop.SetForegroundWindow(hwnd);
        Activate();
    }

    private void SendBehindAllApps(bool restorePreviousFocus = false)
    {
        if (_config.Mode != SearchFlowMode.DesktopWidget || _config.WidgetAlwaysOnTop || _popoverOpen)
            return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // 1. Explicitly strip WS_EX_TOPMOST FIRST so Windows can NEVER leave SearchFlow above normal apps!
        Topmost = false;
        ShellInterop.SetWindowPos(
            hwnd,
            ShellInterop.HWND_NOTOPMOST,
            0, 0, 0, 0,
            ShellInterop.SWP_NOMOVE | ShellInterop.SWP_NOSIZE | ShellInterop.SWP_NOACTIVATE);

        // 2. Drop strictly to the very bottom of the normal Z-order (behind ALL open apps & games!)
        ShellInterop.SetWindowPos(
            hwnd,
            ShellInterop.HWND_BOTTOM,
            0, 0, 0, 0,
            ShellInterop.SWP_NOMOVE | ShellInterop.SWP_NOSIZE | ShellInterop.SWP_NOACTIVATE);

        if (restorePreviousFocus && _previousForegroundHwnd != IntPtr.Zero &&
            _previousForegroundHwnd != hwnd && ShellInterop.IsWindow(_previousForegroundHwnd))
        {
            ShellInterop.SetForegroundWindow(_previousForegroundHwnd);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateClipsAndBackdrops();
        ApplySystemAcrylicState();
        SendBehindAllApps();
        AnimateStartupClean();
    }

    private void AnimateStartupClean()
    {
        // On startup in DesktopWidget mode, keep _isBarOpen = false so first Alt+Space opens immediately!
        _isBarOpen = false;
        RootGrid.BeginAnimation(OpacityProperty, null);
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        RootSlide.BeginAnimation(TranslateTransform.YProperty, null);
        SearchBarGrid.BeginAnimation(OpacityProperty, null);

        RootGrid.Opacity = 0;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = EaseOutSmooth };
        fade.Completed += (_, _) =>
        {
            RootGrid.BeginAnimation(OpacityProperty, null);
            RootGrid.Opacity = 1;
        };
        RootGrid.BeginAnimation(OpacityProperty, fade);
    }

    private void PrepareInvisibleDotFrame()
    {
        // CRITICAL: Clear HoldEnd animations FIRST — otherwise setting Opacity = 0 is ignored by WPF!
        RootGrid.BeginAnimation(OpacityProperty, null);
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        RootSlide.BeginAnimation(TranslateTransform.YProperty, null);
        SearchBarGrid.BeginAnimation(OpacityProperty, null);

        double fullW = GlassBody.ActualWidth > 1 ? GlassBody.ActualWidth : 592.0;
        GlassBody.Clip = new RectangleGeometry(new Rect((fullW - 54.0) / 2.0, 0, 54.0, 54.0), 27, 27);
        RootGrid.Opacity = 0;
        RootScale.ScaleX = 0.35;
        RootScale.ScaleY = 0.35;
        RootSlide.Y = 0;
        SearchBarGrid.Opacity = 0;
    }

    private void AnimateDotToBar()
    {
        int ver = ++_morphVersion;
        _isMorphingBar = true;
        _isBarOpen = true;
        double fullW = GlassBody.ActualWidth > 1 ? GlassBody.ActualWidth : 592.0;
        double fullH = Math.Max(54.0, GlassBody.ActualHeight > 1 ? GlassBody.ActualHeight : 54.0);
        double dotSize = 54.0;
        double dotX = (fullW - dotSize) / 2.0;
        double radius = _resultsVisible ? 21 : 27;

        PrepareInvisibleDotFrame();
        var clipGeom = new RectangleGeometry(new Rect(dotX, 0, dotSize, dotSize), 27, 27);
        GlassBody.Clip = clipGeom;

        // 1. Snappy dot pop-in at center (0 -> 75 ms)
        var opIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(75)) { EasingFunction = EaseOutSmooth };
        opIn.Completed += (_, _) =>
        {
            if (_morphVersion != ver) return;
            RootGrid.BeginAnimation(OpacityProperty, null);
            RootGrid.Opacity = 1;
        };
        RootGrid.BeginAnimation(OpacityProperty, opIn);

        var sxIn = new DoubleAnimation(0.32, 1.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = EaseOutSmooth };
        var syIn = new DoubleAnimation(0.32, 1.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = EaseOutSmooth };
        sxIn.Completed += (_, _) =>
        {
            if (_morphVersion != ver) return;
            RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            RootScale.ScaleX = 1.0;
            RootScale.ScaleY = 1.0;
        };
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, sxIn);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, syIn);

        // 2. Crisp horizontal expansion from dot to full bar (45 -> 225 ms)
        var expandRect = new RectAnimation
        {
            From = new Rect(dotX, 0, dotSize, dotSize),
            To = new Rect(0, 0, fullW, fullH),
            BeginTime = TimeSpan.FromMilliseconds(45),
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = EaseOutSmooth
        };
        expandRect.Completed += (_, _) =>
        {
            if (_morphVersion != ver) return;
            _isMorphingBar = false;
            GlassBody.Clip = new RectangleGeometry(
                new Rect(0, 0, GlassBody.ActualWidth > 1 ? GlassBody.ActualWidth : fullW, GlassBody.ActualHeight > 1 ? GlassBody.ActualHeight : fullH),
                radius, radius);

            // Once the bar finishes unfolding from the dot, smoothly slide the suggestion feed out!
            if (_isBarOpen && _config.ShowInterestFeed && !_popoverOpen && string.IsNullOrWhiteSpace(QueryTextBox.Text))
            {
                ShowInterestFeedIfEnabled();
            }
        };
        clipGeom.BeginAnimation(RectangleGeometry.RectProperty, expandRect);

        // 3. Fade in icons & "Suchen" cleanly as bar opens (90 -> 215 ms)
        var contentFade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(125))
        {
            BeginTime = TimeSpan.FromMilliseconds(90),
            EasingFunction = EaseOutSmooth
        };
        contentFade.Completed += (_, _) =>
        {
            if (_morphVersion != ver) return;
            SearchBarGrid.BeginAnimation(OpacityProperty, null);
            SearchBarGrid.Opacity = 1;
        };
        SearchBarGrid.BeginAnimation(OpacityProperty, contentFade);
    }

    private void AnimateBarToDot(Action onComplete)
    {
        int ver = ++_morphVersion;
        _isMorphingBar = true;
        _isBarOpen = false;
        double fullW = GlassBody.ActualWidth > 1 ? GlassBody.ActualWidth : 592.0;
        double fullH = Math.Max(54.0, GlassBody.ActualHeight > 1 ? GlassBody.ActualHeight : 54.0);
        double dotSize = 54.0;
        double dotX = (fullW - dotSize) / 2.0;

        RootGrid.BeginAnimation(OpacityProperty, null);
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        SearchBarGrid.BeginAnimation(OpacityProperty, null);

        var clipGeom = new RectangleGeometry(new Rect(0, 0, fullW, fullH), 27, 27);
        GlassBody.Clip = clipGeom;

        // Exact mirror reverse of AnimateDotToBar:
        // 1. Fade out inner content quickly (0 -> 70 ms)
        SearchBarGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(SearchBarGrid.Opacity, 0, TimeSpan.FromMilliseconds(70)) { EasingFunction = EaseInSmooth });

        // 2. Pull the full bar smoothly inward into the 54x54 center dot (0 -> 145 ms)
        var shrinkRect = new RectAnimation
        {
            From = new Rect(0, 0, fullW, fullH),
            To = new Rect(dotX, 0, dotSize, dotSize),
            Duration = TimeSpan.FromMilliseconds(145),
            EasingFunction = EaseInSmooth
        };
        clipGeom.BeginAnimation(RectangleGeometry.RectProperty, shrinkRect);

        // 3. Once formed into the dot, shrink & pop the dot away (115 -> 195 ms)
        var dotScaleX = new DoubleAnimation(1.0, 0.30, TimeSpan.FromMilliseconds(80))
        {
            BeginTime = TimeSpan.FromMilliseconds(115),
            EasingFunction = EaseInSmooth
        };
        var dotScaleY = new DoubleAnimation(1.0, 0.30, TimeSpan.FromMilliseconds(80))
        {
            BeginTime = TimeSpan.FromMilliseconds(115),
            EasingFunction = EaseInSmooth
        };
        var dotFade = new DoubleAnimation(RootGrid.Opacity, 0, TimeSpan.FromMilliseconds(80))
        {
            BeginTime = TimeSpan.FromMilliseconds(115),
            EasingFunction = EaseInSmooth
        };
        dotFade.Completed += (_, _) =>
        {
            if (_morphVersion != ver) return;
            _isMorphingBar = false;
            onComplete();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_morphVersion != ver || _isBarOpen) return;
                RootGrid.BeginAnimation(OpacityProperty, null);
                RootGrid.Opacity = 1;
                RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                RootScale.ScaleX = 1.0;
                RootScale.ScaleY = 1.0;
                SearchBarGrid.BeginAnimation(OpacityProperty, null);
                SearchBarGrid.Opacity = 1;
            }));
        };
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, dotScaleX);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, dotScaleY);
        RootGrid.BeginAnimation(OpacityProperty, dotFade);
    }

    private void OnGeometryChanged(bool persist, bool refreshBackdrop)
    {
        if (!IsLoaded) return;
        if (persist && _config.Mode == SearchFlowMode.DesktopWidget)
        {
            _config.WidgetLeft = Left;
            _config.WidgetTop = Top;
        }
        if (refreshBackdrop)
            UpdateClipsAndBackdrops();
        else
            UpdateClipsOnly();
        if (_config.Theme == SearchFlowTheme.SystemAcrylic)
            ApplySystemAcrylicState();
    }

    private void UpdateClipsOnly()
    {
        if (_isMorphingBar) return;
        double mainRadius = _resultsVisible ? 21 : 27;
        double bodyW = GlassBody.ActualWidth;
        double bodyH = GlassBody.ActualHeight;
        if (bodyW > 1 && bodyH > 1)
            GlassBody.Clip = new RectangleGeometry(new Rect(0, 0, bodyW, bodyH), mainRadius, mainRadius);

        double popW = PopoverBody.ActualWidth;
        double popH = PopoverBody.ActualHeight;
        if (_popoverOpen && popW > 1 && popH > 1)
            PopoverBody.Clip = new RectangleGeometry(new Rect(0, 0, popW, popH), 21, 21);
    }

    private void UpdateClipsAndBackdrops()
    {
        double mainRadius = _resultsVisible ? 21 : 27;
        double bodyW = GlassBody.ActualWidth;
        double bodyH = GlassBody.ActualHeight;

        if (!_isMorphingBar && bodyW > 1 && bodyH > 1)
        {
            GlassBody.Clip = new RectangleGeometry(new Rect(0, 0, bodyW, bodyH), mainRadius, mainRadius);
        }

        double popW = PopoverBody.ActualWidth;
        double popH = PopoverBody.ActualHeight;
        if (_popoverOpen && popW > 1 && popH > 1)
        {
            PopoverBody.Clip = new RectangleGeometry(new Rect(0, 0, popW, popH), 21, 21);
        }

        // Update real live wallpaper blur crops (only for wallpaper-based Liquid Glass modes)
        bool useWallpaperBlur = _config.Theme != SearchFlowTheme.SystemAcrylic;
        BlurBackdropRect.Visibility = useWallpaperBlur ? Visibility.Visible : Visibility.Collapsed;
        RefractionBackdropRect.Visibility = useWallpaperBlur && _liveOverlayBackdrop == null && _config.RefractionStrength > 0.01 ? Visibility.Visible : Visibility.Collapsed;
        PopoverBlurRect.Visibility = useWallpaperBlur ? Visibility.Visible : Visibility.Collapsed;

        if (!useWallpaperBlur || !IsLoaded)
            return;

        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        // Pill backdrop in a fixed-size Canvas (never stretches vertically while results expand/collapse!)
        if (bodyW > 1 && bodyH > 1)
        {
            try
            {
                const double fixedBackdropHeight = 600.0;
                double backdropH = Math.Max(bodyH, fixedBackdropHeight);
                double rectW = bodyW + 80.0;
                double rectH = backdropH + 80.0;

                BlurBackdropRect.Width = rectW;
                BlurBackdropRect.Height = rectH;
                RefractionBackdropRect.Width = rectW;
                RefractionBackdropRect.Height = rectH;

                Point screenTL = GlassBody.PointToScreen(new Point(0, 0));
                var rectPx = new Rect(screenTL.X, screenTL.Y, bodyW * dpiX, backdropH * dpiY);

                if (_liveOverlayBackdrop != null)
                {
                    BlurBackdropRect.Fill = new ImageBrush(_liveOverlayBackdrop)
                    {
                        Stretch = Stretch.Fill
                    };
                }
                else if (_backdropService.TryGetViewboxForScreenRect(rectPx, 40 * dpiX, 1.0, out var img1, out var vb1) && img1 != null)
                {
                    BlurBackdropRect.Fill = new ImageBrush(img1)
                    {
                        Viewbox = vb1,
                        ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                        Stretch = Stretch.Fill
                    };
                }

                // Subtle seamless uniform refraction zoom only when user explicitly turns slider up
                double strength = Math.Clamp(_config.RefractionStrength, 0.0, 1.0);
                if (strength > 0.01)
                {
                    double zoom = 1.0 - (0.04 * strength);
                    if (_backdropService.TryGetViewboxForScreenRect(rectPx, 40 * dpiX, zoom, out var img2, out var vb2) && img2 != null)
                    {
                        RefractionBackdropRect.Fill = new ImageBrush(img2)
                        {
                            Viewbox = vb2,
                            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                            Stretch = Stretch.Fill
                        };
                    }
                }
            }
            catch
            {
                // Window handle may not be realized yet
            }
        }

        // Popover backdrop in fixed-size Canvas (matches the bar's EXACT live blur over apps/games OR desktop!)
        if (_popoverOpen && popW > 1 && popH > 1)
        {
            try
            {
                const double fixedPopH = 560.0;
                double backdropPopH = Math.Max(popH, fixedPopH);
                PopoverBlurRect.Width = popW + 80.0;
                PopoverBlurRect.Height = backdropPopH + 80.0;

                if (_livePopoverBackdrop != null)
                {
                    PopoverBlurRect.Fill = new ImageBrush(_livePopoverBackdrop)
                    {
                        Stretch = Stretch.Fill
                    };
                }
                else
                {
                    Point popTL = PopoverBody.PointToScreen(new Point(0, 0));
                    var popPx = new Rect(popTL.X, popTL.Y, popW * dpiX, backdropPopH * dpiY);
                    if (_backdropService.TryGetViewboxForScreenRect(popPx, 40 * dpiX, 1.0, out var pImg, out var pVb) && pImg != null)
                    {
                        PopoverBlurRect.Fill = new ImageBrush(pImg)
                        {
                            Viewbox = pVb,
                            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                            Stretch = Stretch.Fill
                        };
                    }
                }
            }
            catch { }
        }
    }

    private void ApplySystemAcrylicState()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        bool enableAcrylic = _config.Theme == SearchFlowTheme.SystemAcrylic && !_popoverOpen && !_resultsVisible;

        if (enableAcrylic)
        {
            byte tintAlpha = (byte)Math.Clamp((int)Math.Round(_config.GlassOpacity * 210), 40, 210);
            uint abgr = ((uint)tintAlpha << 24) | 0x00201C1A;

            var accent = new ShellInterop.ACCENT_POLICY
            {
                AccentState = ShellInterop.ACCENT_ENABLE_ACRYLICBLURBEHIND,
                AccentFlags = 2,
                GradientColor = abgr
            };

            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new ShellInterop.WINDOWCOMPOSITIONATTRIBDATA
                {
                    Attribute = ShellInterop.WCA_ACCENT_POLICY,
                    SizeOfData = size,
                    Data = ptr
                };
                ShellInterop.SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }

            // Clip window region cleanly to the pill silhouette
            var source = PresentationSource.FromVisual(this);
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            int x1 = (int)Math.Round(28 * dpiX);
            int y1 = (int)Math.Round(28 * dpiY);
            int x2 = (int)Math.Round((28 + GlassOuterShell.ActualWidth) * dpiX);
            int y2 = (int)Math.Round((28 + GlassOuterShell.ActualHeight) * dpiY);
            int r = (int)Math.Round(56 * dpiX);
            if (x2 > x1 && y2 > y1)
            {
                IntPtr rgn = ShellInterop.CreateRoundRectRgn(x1, y1, x2, y2, r, r);
                ShellInterop.SetWindowRgn(hwnd, rgn, true);
            }
        }
        else
        {
            // Cleanly reset region & accent so transparent WPF Liquid Glass renders without clipping or box artifacts!
            ShellInterop.SetWindowRgn(hwnd, IntPtr.Zero, true);
            var accent = new ShellInterop.ACCENT_POLICY { AccentState = ShellInterop.ACCENT_DISABLED };
            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new ShellInterop.WINDOWCOMPOSITIONATTRIBDATA
                {
                    Attribute = ShellInterop.WCA_ACCENT_POLICY,
                    SizeOfData = size,
                    Data = ptr
                };
                ShellInterop.SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
    }

    public void ApplyTheme()
    {
        double tintOpacity = Math.Clamp(_config.GlassOpacity, 0.06, 0.88);
        byte tintAlpha = (byte)Math.Round(tintOpacity * 255);

        MainBlurEffect.Radius = Math.Clamp(_config.BlurRadius, 4, 44);
        PopoverBlurEffect.Radius = Math.Clamp(_config.BlurRadius, 4, 44);
        RefractionBlurEffect.Radius = Math.Clamp(_config.BlurRadius * 0.65, 6, 22);
        RefractionBackdropRect.Opacity = Math.Clamp(_config.RefractionStrength * 0.72, 0, 0.72);

        Color tintColor, rimTL, rimMid, rimBR, divider, text, muted, selected, hover, iconBg, badgeBg, chipBg, keycapBorder, gearIdle, lensCircle, lensHandle;
        double sheen, bottomRim, shadow;

        switch (_config.Theme)
        {
            case SearchFlowTheme.LightGlass:
                tintColor = Color.FromArgb(tintAlpha, 248, 249, 252);
                rimTL = Color.FromArgb(245, 255, 255, 255);
                rimMid = Color.FromArgb(135, 255, 255, 255);
                rimBR = Color.FromArgb(190, 210, 218, 236);
                divider = Color.FromArgb(30, 0, 0, 0);
                text = Color.FromRgb(20, 22, 28);
                muted = Color.FromRgb(92, 96, 112);
                selected = Color.FromArgb(55, 10, 132, 255);
                hover = Color.FromArgb(18, 0, 0, 0);
                iconBg = Color.FromArgb(18, 0, 0, 0);
                badgeBg = Color.FromArgb(18, 0, 0, 0);
                chipBg = Color.FromArgb(22, 0, 0, 0);
                keycapBorder = Color.FromArgb(36, 0, 0, 0);
                gearIdle = Color.FromArgb(16, 0, 0, 0);
                lensCircle = Color.FromRgb(42, 46, 56);
                lensHandle = Color.FromRgb(239, 68, 68);
                sheen = 0.65;
                bottomRim = 0.50;
                shadow = 0.28;
                break;

            case SearchFlowTheme.FrostedDark:
                byte darkAlpha = (byte)Math.Clamp(Math.Round(tintOpacity * 255) + 45, 70, 245);
                tintColor = Color.FromArgb(darkAlpha, 16, 17, 22);
                rimTL = Color.FromArgb(150, 255, 255, 255);
                rimMid = Color.FromArgb(46, 255, 255, 255);
                rimBR = Color.FromArgb(95, 255, 255, 255);
                divider = Color.FromArgb(34, 255, 255, 255);
                text = Color.FromRgb(248, 248, 252);
                muted = Color.FromRgb(176, 178, 192);
                selected = Color.FromArgb(115, 10, 132, 255);
                hover = Color.FromArgb(26, 255, 255, 255);
                iconBg = Color.FromArgb(26, 255, 255, 255);
                badgeBg = Color.FromArgb(28, 255, 255, 255);
                chipBg = Color.FromArgb(26, 255, 255, 255);
                keycapBorder = Color.FromArgb(48, 255, 255, 255);
                gearIdle = Color.FromArgb(22, 255, 255, 255);
                lensCircle = Color.FromRgb(250, 250, 252);
                lensHandle = Color.FromRgb(239, 68, 68);
                sheen = 0.30;
                bottomRim = 0.24;
                shadow = 0.52;
                break;

            case SearchFlowTheme.SystemAcrylic:
                tintColor = Color.FromArgb(tintAlpha, 28, 28, 36);
                rimTL = Color.FromArgb(175, 255, 255, 255);
                rimMid = Color.FromArgb(55, 255, 255, 255);
                rimBR = Color.FromArgb(110, 255, 255, 255);
                divider = Color.FromArgb(36, 255, 255, 255);
                text = Color.FromRgb(248, 248, 252);
                muted = Color.FromRgb(190, 192, 206);
                selected = Color.FromArgb(115, 10, 132, 255);
                hover = Color.FromArgb(28, 255, 255, 255);
                iconBg = Color.FromArgb(26, 255, 255, 255);
                badgeBg = Color.FromArgb(30, 255, 255, 255);
                chipBg = Color.FromArgb(28, 255, 255, 255);
                keycapBorder = Color.FromArgb(54, 255, 255, 255);
                gearIdle = Color.FromArgb(24, 255, 255, 255);
                lensCircle = Color.FromRgb(255, 255, 255);
                lensHandle = Color.FromRgb(239, 68, 68);
                sheen = 0.34;
                bottomRim = 0.26;
                shadow = 0.42;
                break;

            default: // LiquidGlass (clear, refractive, ultra-subtle optical rim — NO harsh white outline!)
                tintColor = Color.FromArgb(tintAlpha, 22, 24, 34);
                rimTL = Color.FromArgb(95, 255, 255, 255);
                rimMid = Color.FromArgb(20, 255, 255, 255);
                rimBR = Color.FromArgb(62, 255, 255, 255);
                divider = Color.FromArgb(36, 255, 255, 255);
                text = Color.FromRgb(255, 255, 255);
                muted = Color.FromRgb(218, 220, 234);
                selected = Color.FromArgb(120, 10, 132, 255);
                hover = Color.FromArgb(30, 255, 255, 255);
                iconBg = Color.FromArgb(28, 255, 255, 255);
                badgeBg = Color.FromArgb(32, 255, 255, 255);
                chipBg = Color.FromArgb(28, 255, 255, 255);
                keycapBorder = Color.FromArgb(38, 255, 255, 255);
                gearIdle = Color.FromArgb(20, 255, 255, 255);
                lensCircle = Color.FromRgb(255, 255, 255);
                lensHandle = Color.FromRgb(239, 68, 68);
                sheen = 0.42;
                bottomRim = 0.30;
                shadow = 0.46;
                break;
        }

        // Highlight rim subtly in blue when position is unlocked for dragging
        if (!string.IsNullOrWhiteSpace(_config.CustomTintHex))
        {
            try
            {
                if (ColorConverter.ConvertFromString(_config.CustomTintHex) is Color custom)
                    tintColor = Color.FromArgb(tintColor.A, custom.R, custom.G, custom.B);
            }
            catch { }
        }

        LinearGradientBrush rimBrush;
        if (_config.PositionUnlocked && _config.Mode == SearchFlowMode.DesktopWidget)
        {
            rimBrush = new LinearGradientBrush(Color.FromArgb(230, 10, 132, 255), Color.FromArgb(180, 120, 200, 255), 45);
        }
        else
        {
            rimBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            rimBrush.GradientStops.Add(new GradientStop(rimTL, 0.0));
            rimBrush.GradientStops.Add(new GradientStop(rimMid, 0.42));
            rimBrush.GradientStops.Add(new GradientStop(rimMid, 0.62));
            rimBrush.GradientStops.Add(new GradientStop(rimBR, 1.0));
        }

        // ZERO white border around the pill! Only show a clean blue border when unlocked for dragging.
        GlassOuterShell.Background = System.Windows.Media.Brushes.Transparent;
        SettingsPopoverShell.Background = System.Windows.Media.Brushes.Transparent;
        if (_config.PositionUnlocked && _config.Mode == SearchFlowMode.DesktopWidget)
        {
            InnerGlassRim.Visibility = Visibility.Visible;
            InnerGlassRim.BorderThickness = new Thickness(1.5);
            InnerGlassRim.BorderBrush = new SolidColorBrush(Color.FromArgb(220, 10, 132, 255));
        }
        else
        {
            InnerGlassRim.Visibility = Visibility.Collapsed;
            InnerGlassRim.BorderThickness = new Thickness(0);
            InnerGlassRim.BorderBrush = System.Windows.Media.Brushes.Transparent;
        }
        GlassTintLayer.Background = new SolidColorBrush(tintColor);
        PopoverTintLayer.Background = new SolidColorBrush(tintColor);

        TopSpecular.Opacity = sheen;
        BottomRefraction.Opacity = bottomRim;
        OuterShadow.Opacity = shadow;
        PopoverShadow.Opacity = shadow;
        DividerLine.Fill = new SolidColorBrush(divider);
        ClearButton.Foreground = new SolidColorBrush(muted);
        MicButton.Foreground = _voiceService.IsListening
            ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
            : new SolidColorBrush(text);
        SettingsButton.Foreground = new SolidColorBrush(text);
        PlaceholderText.Foreground = new SolidColorBrush(muted);
        QueryTextBox.Foreground = new SolidColorBrush(text);
        QueryTextBox.CaretBrush = new SolidColorBrush(text);
        FooterHintText.Foreground = new SolidColorBrush(muted);

        Resources["BarTextBrush"] = new SolidColorBrush(text);
        Resources["BarMutedBrush"] = new SolidColorBrush(muted);
        Resources["ResultSelectedBrush"] = new SolidColorBrush(selected);
        Resources["ResultHoverBrush"] = new SolidColorBrush(hover);
        Resources["IconBgBrush"] = new SolidColorBrush(iconBg);
        Resources["BadgeBgBrush"] = new SolidColorBrush(badgeBg);
        Resources["ChipIdleBgBrush"] = new SolidColorBrush(chipBg);
        Resources["KeycapBorderBrush"] = new SolidColorBrush(keycapBorder);
        Resources["GearIdleBgBrush"] = new SolidColorBrush(gearIdle);
        Resources["LensCircleBrush"] = new SolidColorBrush(lensCircle);
        Resources["LensHandleBrush"] = new SolidColorBrush(lensHandle);

        UpdateClipsAndBackdrops();
        ApplySystemAcrylicState();
    }

    public void ApplyModeSettings()
    {
        bool isWidget = _config.Mode == SearchFlowMode.DesktopWidget;
        bool unlocked = isWidget && _config.PositionUnlocked;

        UnlockBadge.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
        SearchBarGrid.Cursor = unlocked ? System.Windows.Input.Cursors.SizeAll : System.Windows.Input.Cursors.Arrow;
        QueryTextBox.IsHitTestVisible = !unlocked;

        if (isWidget)
        {
            Topmost = _config.WidgetAlwaysOnTop;
            if (!IsVisible) Show();
        }
        else
        {
            Topmost = true;
            CollapseResults();
        }

        ApplyTheme();
        UpdatePositionCardUi();
        UpdateSnapOverlayVisibility();
    }

    private void UpdatePositionCardUi()
    {
        if (PositionQuickCard == null || _config == null) return;
        bool isWidget = _config.Mode == SearchFlowMode.DesktopWidget;
        bool unlocked = isWidget && _config.PositionUnlocked;

        PositionQuickCard.IsEnabled = isWidget;
        PositionQuickCard.Opacity = isWidget ? 1.0 : 0.45;
        PositionToggleBtn.IsEnabled = isWidget;
        PositionCenterBtn.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;

        if (!isWidget)
        {
            PositionCardTitle.Text = LocalizationService.T("PosSpotlightTitle");
            PositionCardSubtitle.Text = LocalizationService.T("PosSpotlightSub");
            PositionIconGlyph.Text = "\uE72E";
            PositionBtnGlyph.Text = "\uE72E";
            PositionBtnLabel.Text = LocalizationService.T("PosLockedBtn");
            PositionQuickCard.Background = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
            PositionQuickCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            PositionIconBadge.Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
        }
        else if (unlocked)
        {
            PositionCardTitle.Text = LocalizationService.T("PosUnlockedTitle");
            PositionCardSubtitle.Text = LocalizationService.T("PosUnlockedSub");
            PositionIconGlyph.Text = "\uE7C2";
            PositionBtnGlyph.Text = "\uE72E";
            PositionBtnLabel.Text = LocalizationService.T("PosLockBtn");
            PositionQuickCard.Background = new SolidColorBrush(Color.FromArgb(0x38, 0x38, 0xBD, 0xF8));
            PositionQuickCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, 0x7D, 0xD3, 0xFC));
            PositionIconBadge.Background = new SolidColorBrush(Color.FromArgb(0x55, 0x0E, 0xA5, 0xE9));
        }
        else
        {
            PositionCardTitle.Text = LocalizationService.T("PosLockedTitle");
            PositionCardSubtitle.Text = LocalizationService.T("PosLockedSub");
            PositionIconGlyph.Text = "\uE7C2";
            PositionBtnGlyph.Text = "\uE7C2";
            PositionBtnLabel.Text = LocalizationService.T("PosMoveBtn");
            PositionQuickCard.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
            PositionQuickCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF));
            PositionIconBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x60, 0xA5, 0xFA));
        }
    }

    public void ApplyLocalization()
    {
        if (_config == null) return;
        LocalizationService.SetLanguage(_config.Language);

        PlaceholderText.Text = LocalizationService.T("Placeholder");
        FooterHintText.Text = LocalizationService.T("FooterHint");
        SettingsTitleText.Text = LocalizationService.T("SettingsTitle");
        DoneButton.Content = LocalizationService.T("Done");

        TabDesignRadio.Content = LocalizationService.T("TabDesign");
        TabSearchRadio.Content = LocalizationService.T("TabSearch");
        TabSystemRadio.Content = LocalizationService.T("TabSystem");

        SecGlassStyleText.Text = LocalizationService.T("SecGlassStyle");
        BlurLabelText.Text = LocalizationService.T("BlurLabel");
        OpacityLabelText.Text = LocalizationService.T("OpacityLabel");
        RefractionLabelText.Text = LocalizationService.T("RefractionLabel");
        ExportThemeBtn.Content = LocalizationService.T("BtnExportTheme");
        ImportThemeBtn.Content = LocalizationService.T("BtnImportTheme");
        CopyThemeCodeBtn.Content = LocalizationService.T("BtnCopyThemeCode");

        SecModeBgText.Text = LocalizationService.T("SecModeBg");
        WidgetModeRadio.Content = LocalizationService.T("ModeWidget");
        SpotlightModeRadio.Content = LocalizationService.T("ModeSpotlight");
        IncludeIconsToggle.Content = LocalizationService.T("TogDesktopIcons");
        AlwaysOnTopToggle.Content = LocalizationService.T("TogAlwaysOnTop");
        CenterBtn.Content = LocalizationService.T("BtnCenter");
        ReloadWpBtn.Content = LocalizationService.T("BtnReloadWallpaper");

        SecSearchSourcesText.Text = LocalizationService.T("SecSearchSources");
        AppsToggle.Content = LocalizationService.T("TogApps");
        FilesToggle.Content = LocalizationService.T("TogFiles");
        WholePcToggle.Content = LocalizationService.T("TogWholePc");
        CalcToggle.Content = LocalizationService.T("TogCalc");
        DisplayFlowToggle.Content = LocalizationService.T("TogDisplayFlow");
        CmdToggle.Content = LocalizationService.T("TogSystemCmds");

        SecExtrasVoiceText.Text = LocalizationService.T("SecExtrasVoice");
        ClipboardToggle.Content = LocalizationService.T("TogClipboard");
        GlobalClipboardToggle.Content = LocalizationService.T("TogGlobalClip");
        NotesTimerToggle.Content = LocalizationService.T("TogNotesTimer");
        ShortcutsToggle.Content = LocalizationService.T("TogShortcuts");
        PluginsToggle.Content = LocalizationService.T("TogPlugins");
        LivePreviewToggle.Content = LocalizationService.T("TogLivePreview");
        InterestFeedToggle.Content = LocalizationService.T("TogInterestFeed");
        SecSpeechText.Text = LocalizationService.T("SecSpeech");
        SpeechTipText.Text = LocalizationService.T("SpeechTip");
        OpenShortcutsBtn.Content = LocalizationService.T("BtnOpenShortcuts");
        OpenPluginsBtn.Content = LocalizationService.T("BtnOpenPlugins");

        SecLanguageText.Text = LocalizationService.T("SecLanguage");
        SecHotkeyText.Text = LocalizationService.T("SecHotkey");
        ResetHotkeyBtn.Content = LocalizationService.T("BtnReset");
        HotkeyTipText.Text = LocalizationService.T("HotkeyTip");
        SecIndexText.Text = LocalizationService.T("SecIndex");
        ReindexBtn.Content = LocalizationService.T("BtnReindex");
        AddFolderBtn.Content = LocalizationService.T("BtnAddFolder");
        AutostartToggle.Content = LocalizationService.T("TogAutostart");
        ExitAppBtn.Content = LocalizationService.T("BtnExit");

        UpdatePositionCardUi();
        _trayIconService.RefreshLocalization();
    }

    private void SearchBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject))
            return;

        if (_popoverOpen)
            ClosePopover();

        if (_config.Mode != SearchFlowMode.DesktopWidget || !_config.PositionUnlocked)
        {
            QueryTextBox.Focus();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ShowInterestFeedIfEnabled));
            return;
        }

        try
        {
            BarCenterTick.Visibility = Visibility.Visible;
            _isDraggingWidget = true;
            UpdateSnapOverlayVisibility();
            DragMove();
            _configService.Save(_config);
            UpdateClipsAndBackdrops();
        }
        catch { }
        finally
        {
            _isDraggingWidget = false;
            BarCenterTick.Visibility = Visibility.Collapsed;
            _snapOverlay?.SetHighlights(-1, -1);
            UpdateSnapOverlayVisibility();
        }
    }

    private static bool IsInsideButton(DependencyObject? obj)
    {
        while (obj != null)
        {
            if (obj is System.Windows.Controls.Primitives.ButtonBase)
                return true;
            obj = VisualTreeHelper.GetParent(obj);
        }
        return false;
    }

    public void CenterOnPrimaryScreen(bool preserveCurrentTop = false)
    {
        var screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        double targetTopOffset = preserveCurrentTop && _config.WidgetTop.HasValue
            ? Math.Clamp(_config.WidgetTop.Value, 20, Math.Max(100, screen.WorkingArea.Height / dpiY - 140))
            : 169.0;

        Left = (screen.WorkingArea.Left + screen.WorkingArea.Width / 2.0) / dpiX - Width / 2.0;
        Top = screen.WorkingArea.Top / dpiY + targetTopOffset;

        _config.WidgetLeft = Left;
        _config.WidgetTop = targetTopOffset;
        _configService.Save(_config);
        UpdateClipsAndBackdrops();
    }

    private void CaptureLiveBackdropBehindBar()
    {
        if (_config.Theme == SearchFlowTheme.SystemAcrylic)
        {
            _liveOverlayBackdrop = null;
            return;
        }

        try
        {
            var source = PresentationSource.FromVisual(this);
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            double bodyW = GlassBody.ActualWidth > 1 ? GlassBody.ActualWidth : 592.0;
            double backdropH = 600.0;
            double sx = (Left + 28.0) * dpiX;
            double sy = (Top + 28.0) * dpiY;
            var rectPx = new Rect(sx, sy, bodyW * dpiX, backdropH * dpiY);

            _liveOverlayBackdrop = _backdropService.CaptureLiveScreenRegion(rectPx, 40.0 * dpiX);
        }
        catch
        {
            _liveOverlayBackdrop = null;
        }
    }

    public void ToggleOrFocus()
    {
        var selfHwnd = new WindowInteropHelper(this).Handle;

        // Press Alt+Space while open -> close smoothly & return focus to the previous app immediately!
        if (_isBarOpen && IsVisible)
        {
            _voiceService.Stop();
            if (_popoverOpen) ClosePopover();
            if (!string.IsNullOrEmpty(QueryTextBox.Text)) QueryTextBox.Clear();
            CollapseResults();
            Keyboard.ClearFocus();
            AnimateBarToDot(() =>
            {
                _liveOverlayBackdrop = null;
                if (_config.Mode == SearchFlowMode.SpotlightPopup)
                {
                    Hide();
                    if (_previousForegroundHwnd != IntPtr.Zero && _previousForegroundHwnd != selfHwnd && ShellInterop.IsWindow(_previousForegroundHwnd))
                        ShellInterop.SetForegroundWindow(_previousForegroundHwnd);
                }
                else
                {
                    SendBehindAllApps(restorePreviousFocus: true);
                    UpdateClipsAndBackdrops();
                }
            });
            return;
        }

        // Remember whatever app/game had focus so closing returns focus cleanly
        var fg = ShellInterop.GetForegroundWindow();
        if (fg != IntPtr.Zero && fg != selfHwnd)
            _previousForegroundHwnd = fg;

        int openVer = ++_morphVersion;
        _isBarOpen = true;
        _isMorphingBar = true;

        if (_config.Mode == SearchFlowMode.SpotlightPopup)
            PositionOnCursorMonitor();

        // 1. Capture live screen behind bar WHILE SearchFlow is still hidden / behind the active app!
        CaptureLiveBackdropBehindBar();

        // 2. Clear ALL HoldEnd animations & commit an invisible dot frame BEFORE raising the window!
        PrepareInvisibleDotFrame();
        UpdateClipsAndBackdrops();
        UpdateLayout();
        if (!IsVisible) Show();

        // 3. Wait until WPF finishes committing that invisible frame to DWM (Background runs AFTER Render),
        //    THEN raise Z-order above all apps and play the smooth Dot-to-Bar morph — ZERO wallpaper flash EVER!
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_morphVersion != openVer || !_isBarOpen) return;
            BringToFrontAboveApps();
            AnimateDotToBar();
            QueryTextBox.Focus();
            QueryTextBox.SelectAll();
        }));
    }

    public void ToggleSettingsPopover()
    {
        if (!IsVisible) Show();
        Activate();

        if (_popoverOpen)
            ClosePopover();
        else
            OpenPopover();
    }

    private void CaptureLivePopoverBackdrop()
    {
        if (_config.Theme == SearchFlowTheme.SystemAcrylic)
        {
            _livePopoverBackdrop = null;
            return;
        }

        try
        {
            var source = PresentationSource.FromVisual(this);
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            double barW = GlassBody.ActualWidth > 1 ? GlassBody.ActualWidth : 592.0;
            double popW = 368.0;
            double popH = 560.0;
            double sx = (Left + 28.0 + (barW - popW)) * dpiX;
            double sy = (Top + 28.0 + 54.0 + 10.0) * dpiY;
            var rectPx = new Rect(sx, sy, popW * dpiX, popH * dpiY);

            _livePopoverBackdrop = _backdropService.CaptureLiveScreenRegion(rectPx, 40.0 * dpiX);
        }
        catch
        {
            _livePopoverBackdrop = null;
        }
    }

    private void OpenPopover()
    {
        CollapseResults();
        SyncPopoverControls();
        // Capture live screen directly under the popover BEFORE showing it -> matches the search bar 100%!
        CaptureLivePopoverBackdrop();
        _popoverOpen = true;
        SettingsPopoverShell.Visibility = Visibility.Visible;
        ApplySystemAcrylicState();
        AnimateGear(open: true);

        SettingsPopoverShell.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = EaseOutSmooth });
        PopoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(300)) { EasingFunction = EaseOutSmooth });
        PopoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(300)) { EasingFunction = EaseOutSmooth });
        PopoverSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)) { EasingFunction = EaseOutSmooth });

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateClipsAndBackdrops));
    }

    private void ClosePopover()
    {
        if (!_popoverOpen) return;
        _popoverOpen = false;
        AnimateGear(open: false);

        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseInSmooth };
        fade.Completed += (_, _) =>
        {
            if (!_popoverOpen)
            {
                _livePopoverBackdrop = null;
                SettingsPopoverShell.Visibility = Visibility.Collapsed;
                ApplySystemAcrylicState();
            }
        };
        SettingsPopoverShell.BeginAnimation(OpacityProperty, fade);
        PopoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.90, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseInSmooth });
        PopoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.90, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseInSmooth });
        PopoverSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-10, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseInSmooth });
    }

    private void AnimateGear(bool open)
    {
        if (SettingsButton.Template?.FindName("GearSpin", SettingsButton) is RotateTransform spin)
        {
            spin.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(open ? 90 : 0, TimeSpan.FromMilliseconds(340)) { EasingFunction = EaseOutSmooth });
        }
    }

    private void SyncPopoverControls()
    {
        _suppressPopoverEvents = true;
        try
        {
            ThemeLiquidRadio.IsChecked = _config.Theme == SearchFlowTheme.LiquidGlass;
            ThemeFrostedDarkRadio.IsChecked = _config.Theme == SearchFlowTheme.FrostedDark;
            ThemeLightRadio.IsChecked = _config.Theme == SearchFlowTheme.LightGlass;
            ThemeAcrylicRadio.IsChecked = _config.Theme == SearchFlowTheme.SystemAcrylic;

            BlurSlider.Value = Math.Clamp(_config.BlurRadius, 4, 44);
            OpacitySlider.Value = Math.Clamp(_config.GlassOpacity, 0.06, 0.88);
            RefractionSlider.Value = Math.Clamp(_config.RefractionStrength, 0, 1);
            BlurValText.Text = $"{Math.Round(BlurSlider.Value)} px";
            OpacityValText.Text = $"{Math.Round(OpacitySlider.Value * 100)} %";
            RefractionValText.Text = $"{Math.Round(RefractionSlider.Value * 100)} %";

            WidgetModeRadio.IsChecked = _config.Mode == SearchFlowMode.DesktopWidget;
            SpotlightModeRadio.IsChecked = _config.Mode == SearchFlowMode.SpotlightPopup;
            IncludeIconsToggle.IsChecked = _config.IncludeDesktopIconsInBlur;
            InterestFeedToggle.IsChecked = _config.ShowInterestFeed;
            UpdatePositionCardUi();
            AlwaysOnTopToggle.IsChecked = _config.WidgetAlwaysOnTop;
            AlwaysOnTopToggle.IsEnabled = _config.Mode == SearchFlowMode.DesktopWidget;

            HotkeyBox.Text = _config.HotkeyDisplay;

            AppsToggle.IsChecked = _config.SearchApps;
            FilesToggle.IsChecked = _config.SearchFiles;
            WholePcToggle.IsChecked = _config.SearchWholeComputer;
            CalcToggle.IsChecked = _config.EnableCalculator;
            ClipboardToggle.IsChecked = _config.EnableClipboardHistory;
            GlobalClipboardToggle.IsChecked = _config.EnableGlobalClipboardSearch;
            NotesTimerToggle.IsChecked = _config.EnableNotesAndTimer;
            ShortcutsToggle.IsChecked = _config.EnableShortcuts;
            PluginsToggle.IsChecked = _config.EnablePlugins;
            LivePreviewToggle.IsChecked = _config.EnableLivePreview;
            DisplayFlowToggle.IsChecked = _config.EnableDisplayFlow;
            CmdToggle.IsChecked = _config.EnableSystemCommands;
            LangDeRadio.IsChecked = !string.Equals(_config.Language, "en", StringComparison.OrdinalIgnoreCase);
            LangEnRadio.IsChecked = string.Equals(_config.Language, "en", StringComparison.OrdinalIgnoreCase);
            SpeechEngineCombo.SelectedIndex = _config.SpeechEngine == SearchFlowSpeechEngine.Speech8
                ? 3
                : _config.WhisperModel?.ToLowerInvariant() switch
                {
                    "small" => 1,
                    "tiny" => 2,
                    _ => 0
                };

            AutostartToggle.IsChecked = _autostartService.IsEnabled();
            IndexStatsText.Text = $"{_indexService.AppCount} Apps  •  {_indexService.FileCount:N0} Dateien/Ordner";
            ApplyLocalization();
        }
        finally
        {
            _suppressPopoverEvents = false;
        }
    }

    private void PositionOnCursorMonitor()
    {
        var screen = Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        Left = (screen.WorkingArea.Left + screen.WorkingArea.Width / 2.0) / dpiX - Width / 2.0;
        Top = (screen.WorkingArea.Top + screen.WorkingArea.Height * 0.22) / dpiY;
    }

    private void RestoreWidgetPosition()
    {
        var screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        if (_config.WidgetLeft.HasValue && _config.WidgetTop.HasValue)
        {
            double l = _config.WidgetLeft.Value;
            double t = _config.WidgetTop.Value;
            bool onPrimary = l >= screen.WorkingArea.Left - 80 && l + Width <= screen.WorkingArea.Right + 80;
            if (onPrimary)
            {
                Left = l;
                Top = t;
                return;
            }
            // Saved position is off-screen (e.g. different monitor setup) -> center on current primary at same height
            Left = screen.WorkingArea.Left + (screen.WorkingArea.Width - Width) / 2.0;
            Top = Math.Clamp(t, 20, Math.Max(100, screen.WorkingArea.Height - 140));
            return;
        }
        Left = screen.WorkingArea.Left + (screen.WorkingArea.Width - Width) / 2.0;
        Top = screen.WorkingArea.Top + 169;
    }

    private void AnimatePopIn()
    {
        AnimateDotToBar();
    }

    private void ShowInterestFeedIfEnabled()
    {
        if (_config == null || !_config.ShowInterestFeed || _popoverOpen || _isDraggingWidget || _isMorphingBar)
            return;
        if (_config.Mode == SearchFlowMode.DesktopWidget && _config.PositionUnlocked)
            return;
        if (!string.IsNullOrWhiteSpace(QueryTextBox.Text))
            return;
        if (!IsActive && !QueryTextBox.IsKeyboardFocusWithin)
            return;

        var feed = _indexService.GetInterestFeed(_config, maxResults: 8);
        if (feed.Count > 0)
        {
            ResultsListBox.ItemsSource = feed;
            ExpandResults();
            if (ResultsListBox.SelectedIndex < 0)
                ResultsListBox.SelectedIndex = 0;
        }
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        // Ensures suggestions also re-appear when clicking back into an already-focused empty bar
        if (_config != null && _config.ShowInterestFeed && !_popoverOpen && string.IsNullOrWhiteSpace(QueryTextBox.Text))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ShowInterestFeedIfEnabled));
        }
    }

    private void QueryTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (_popoverOpen)
            ClosePopover();

        if (!_config.ShowInterestFeed || !string.IsNullOrWhiteSpace(QueryTextBox.Text))
            return;

        // Show immediately if already active, and always re-check on Input priority
        // because WPF fires GotFocus BEFORE Window.IsActive flips to true when clicking back in!
        if (IsActive)
        {
            ShowInterestFeedIfEnabled();
        }
        else
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ShowInterestFeedIfEnabled));
        }
    }

    private void QueryTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        var text = QueryTextBox.Text;
        if (!_settingTextFromVoice)
            _textFromVoice = false;
        bool hasText = !string.IsNullOrEmpty(text);
        PlaceholderText.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;

        if (hasText && _popoverOpen)
            ClosePopover();

        if (string.IsNullOrWhiteSpace(text))
        {
            if (_config.ShowInterestFeed && (QueryTextBox.IsFocused || IsActive) && !_popoverOpen)
            {
                var feed = _indexService.GetInterestFeed(_config, maxResults: 8);
                if (feed.Count > 0)
                {
                    ResultsListBox.ItemsSource = feed;
                    ExpandResults();
                    ResultsListBox.SelectedIndex = 0;
                    return;
                }
            }
            CollapseResults();
            return;
        }

        var items = _indexService.Search(text, _config);
        ResultsListBox.ItemsSource = items;

        if (items.Count > 0)
        {
            ExpandResults();
            ResultsListBox.SelectedIndex = 0;
        }
        else
        {
            CollapseResults();
        }
    }

    private void QueryTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Back && _textFromVoice && !string.IsNullOrEmpty(QueryTextBox.Text))
        {
            e.Handled = true;
            // Delete the entire last spoken word (or the whole box if only one word was dictated)
            var t = QueryTextBox.Text.TrimEnd();
            int lastSpace = t.LastIndexOf(' ');
            _settingTextFromVoice = true;
            if (lastSpace < 0)
            {
                QueryTextBox.Clear();
                _textFromVoice = false;
            }
            else
            {
                QueryTextBox.Text = t[..lastSpace];
                QueryTextBox.CaretIndex = QueryTextBox.Text.Length;
            }
            _settingTextFromVoice = false;
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_voiceService.IsListening)
            {
                _voiceService.Stop();
                return;
            }
            if (_popoverOpen)
            {
                ClosePopover();
                return;
            }
            if (!string.IsNullOrEmpty(QueryTextBox.Text))
            {
                QueryTextBox.Clear();
                CollapseResults();
            }
            if (_config.Mode == SearchFlowMode.SpotlightPopup)
                Hide();
            return;
        }

        if (e.Key == Key.Down && ResultsListBox.Items.Count > 0)
        {
            e.Handled = true;
            ResultsListBox.SelectedIndex = Math.Min(ResultsListBox.Items.Count - 1, ResultsListBox.SelectedIndex + 1);
            ResultsListBox.ScrollIntoView(ResultsListBox.SelectedItem);
            return;
        }

        if (e.Key == Key.Up && ResultsListBox.Items.Count > 0)
        {
            e.Handled = true;
            ResultsListBox.SelectedIndex = Math.Max(0, ResultsListBox.SelectedIndex - 1);
            ResultsListBox.ScrollIntoView(ResultsListBox.SelectedItem);
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (string.IsNullOrWhiteSpace(QueryTextBox.Text))
            {
                MicButton_Click(this, new RoutedEventArgs());
                return;
            }
            if (ResultsListBox.SelectedItem is SearchResultItem selected)
            {
                bool reveal = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                ExecuteItem(selected, reveal);
            }
        }
    }

    private void ResultsListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _dragCandidate = GetResultItemFromVisual(e.OriginalSource as DependencyObject);
        _justFinishedDrag = false;
    }

    private void ResultsListBox_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate == null)
            return;

        if (!_isDraggingResult)
        {
            var pos = e.GetPosition(null);
            if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance + 4 &&
                Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance + 4)
            {
                return;
            }

            StartResultDrag(_dragCandidate);
            e.Handled = true;
        }
        else
        {
            e.Handled = true;
        }
    }

    private void RootGrid_DragMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDraggingResult || _dragGhostWindow == null) return;
        if (ShellInterop.GetCursorPos(out var pt))
        {
            var source = PresentationSource.FromVisual(this);
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            _dragGhostWindow.Left = (pt.X / dpiX) - 24;
            _dragGhostWindow.Top = (pt.Y / dpiY) - 22;
        }
        e.Handled = true;
    }

    private void RootGrid_DragMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingResult) return;
        CompleteResultDrag();
        e.Handled = true;
    }

    private void ResultsListBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingResult)
        {
            CompleteResultDrag();
            e.Handled = true;
            return;
        }

        if (_justFinishedDrag)
        {
            _justFinishedDrag = false;
            return;
        }

        _dragCandidate = null;
        if (ResultsListBox.SelectedItem is SearchResultItem selected)
        {
            bool reveal = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            ExecuteItem(selected, reveal);
        }
    }

    private void StartResultDrag(SearchResultItem item)
    {
        _isDraggingResult = true;
        // Capture on RootGrid (NOT ResultsListBox!) so ListBox NEVER auto-scrolls while dragging!
        RootGrid.CaptureMouse();

        var pill = new System.Windows.Controls.Border
        {
            Background = new SolidColorBrush(Color.FromArgb(228, 26, 28, 36)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 7, 12, 7)
        };
        var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        if (item.Icon != null)
        {
            row.Children.Add(new System.Windows.Controls.Image
            {
                Source = item.Icon,
                Width = 20,
                Height = 20,
                Margin = new Thickness(0, 0, 8, 0)
            });
        }
        row.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = item.Title,
            Foreground = System.Windows.Media.Brushes.White,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        pill.Child = row;

        _dragGhostWindow = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ShowInTaskbar = false,
            Topmost = true,
            IsHitTestVisible = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = pill,
            Opacity = 0.92
        };

        if (ShellInterop.GetCursorPos(out var pt))
        {
            var source = PresentationSource.FromVisual(this);
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            _dragGhostWindow.Left = (pt.X / dpiX) - 24;
            _dragGhostWindow.Top = (pt.Y / dpiY) - 22;
        }
        _dragGhostWindow.Show();
    }

    private void CompleteResultDrag()
    {
        var item = _dragCandidate;
        _isDraggingResult = false;
        _justFinishedDrag = true;
        _dragCandidate = null;
        RootGrid.ReleaseMouseCapture();

        _dragGhostWindow?.Close();
        _dragGhostWindow = null;

        if (item == null || !ShellInterop.GetCursorPos(out var dropPt))
            return;

        // Ignore drops back inside SearchFlow itself
        if (item.Kind is SearchResultKind.Calculator or SearchResultKind.Clipboard or SearchResultKind.Note or SearchResultKind.Timer)
            return;

        bool onDesktop = DesktopAndWindowHelper.IsPointOnDesktop(dropPt.X, dropPt.Y);
        if (onDesktop)
        {
            if (DesktopAndWindowHelper.CreateDesktopShortcut(item, out var createdPath))
            {
                DesktopAndWindowHelper.PlaceDesktopIconAtPoint(createdPath, dropPt.X, dropPt.Y);
                ShowLaunchFeedback(item.Title);
                ShowCopiedBadge("Icon erstellt ✓");
            }
            return;
        }

        // Dropped over an open app window -> launch item and move its new window to drop point!
        var beforeWindows = DesktopAndWindowHelper.SnapshotVisibleWindows();
        var selfHwnd = new WindowInteropHelper(this).Handle;
        bool ok = ActionExecutor.Execute(item, _configService, revealInExplorer: false);
        if (ok)
        {
            ShowLaunchFeedback(item.Title);
            QueryTextBox.Clear();
            CollapseResults();
            if (_config.Mode == SearchFlowMode.SpotlightPopup)
                Hide();
            else
                SendBehindAllApps();

            _ = DesktopAndWindowHelper.MoveNewWindowToPointAsync(beforeWindows, selfHwnd, dropPt.X, dropPt.Y);
        }
    }

    private void ResultsListBox_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var item = GetResultItemFromVisual(e.OriginalSource as DependencyObject);
        if (item == null) return;

        ResultsListBox.SelectedItem = item;
        e.Handled = true;
        ShowResultContextMenu(item);
    }

    private static SearchResultItem? GetResultItemFromVisual(DependencyObject? obj)
    {
        while (obj != null)
        {
            if (obj is System.Windows.Controls.ListBoxItem lbi && lbi.DataContext is SearchResultItem item)
                return item;
            obj = VisualTreeHelper.GetParent(obj);
        }
        return null;
    }

    private void ShowResultContextMenu(SearchResultItem item)
    {
        var menu = new System.Windows.Controls.ContextMenu
        {
            Style = (Style)FindResource("GlassContextMenu")
        };

        void AddItem(string header, Action onClick, bool bold = false, Color? fg = null)
        {
            var mi = new System.Windows.Controls.MenuItem
            {
                Header = header,
                Style = (Style)FindResource("GlassMenuItem"),
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
            };
            if (fg.HasValue) mi.Foreground = new SolidColorBrush(fg.Value);
            mi.Click += (_, _) => onClick();
            menu.Items.Add(mi);
        }

        void AddSep() => menu.Items.Add(new System.Windows.Controls.Separator { Style = (Style)FindResource("GlassMenuSeparator") });

        switch (item.Kind)
        {
            case SearchResultKind.App:
                AddItem("↵  Öffnen", () => ExecuteItem(item, false), bold: true);
                AddItem("🛡  Als Administrator starten", () =>
                {
                    if (DesktopAndWindowHelper.RunAsAdmin(item))
                    {
                        ShowLaunchFeedback(item.Title);
                        QueryTextBox.Clear();
                        CollapseResults();
                    }
                });
                AddSep();
                AddItem("📂  Speicherort öffnen", () => ExecuteItem(item, revealInExplorer: true));
                AddItem("⧉  Pfad kopieren", () => CopyWithFeedback(item.TargetPath));
                AddItem("➕  Verknüpfung auf Desktop", () => CreateShortcutWithFeedback(item));
                AddItem("⌘  Als Shortcut anlegen…", () => PrefillShortcut(item));
                break;

            case SearchResultKind.File:
            case SearchResultKind.Folder:
                AddItem("↵  Mit Standard-App öffnen", () => ExecuteItem(item, false), bold: true);
                AddItem("📂  Im Explorer zeigen", () => ExecuteItem(item, revealInExplorer: true));
                AddItem("⧉  Pfad kopieren", () => CopyWithFeedback(item.TargetPath));
                AddItem("➕  Verknüpfung auf Desktop", () => CreateShortcutWithFeedback(item));
                if (!string.IsNullOrWhiteSpace(item.TargetPath))
                {
                    AddSep();
                    AddItem("🗑  In Papierkorb", () =>
                    {
                        if (System.Windows.MessageBox.Show(
                            $"„{item.Title}“ wirklich in den Papierkorb verschieben?",
                            "SearchFlow",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Question) == MessageBoxResult.Yes)
                        {
                            if (DesktopAndWindowHelper.MoveToRecycleBin(item.TargetPath))
                            {
                                ShowCopiedBadge("Gelöscht");
                                _ = _indexService.RebuildIndexAsync(_config);
                                QueryTextBox.Clear();
                                CollapseResults();
                            }
                        }
                    }, fg: Color.FromRgb(252, 165, 165));
                }
                break;

            case SearchResultKind.DisplayProfile:
                AddItem("▭  Profil anwenden", () => ExecuteItem(item, false), bold: true);
                AddItem("➕  Profil-Verknüpfung auf Desktop", () => CreateShortcutWithFeedback(item));
                break;

            case SearchResultKind.WebSearch:
                AddItem("↗  Im Browser öffnen", () => ExecuteItem(item, false), bold: true);
                AddItem("⧉  Link kopieren", () => CopyWithFeedback(item.TargetPath));
                AddItem("➕  Verknüpfung auf Desktop", () => CreateShortcutWithFeedback(item));
                break;

            case SearchResultKind.Note:
                AddItem("⧉  Notiz kopieren", () => ExecuteItem(item, false), bold: true);
                AddItem("🗑  Notiz löschen", () => ExecuteItem(item, revealInExplorer: true), fg: Color.FromRgb(252, 165, 165));
                break;

            case SearchResultKind.Shortcut:
                AddItem("↵  Ausführen / Kopieren", () => ExecuteItem(item, false), bold: true);
                AddItem("🗑  Shortcut löschen", () => ExecuteItem(item, revealInExplorer: true), fg: Color.FromRgb(252, 165, 165));
                break;

            default:
                AddItem("⧉  Kopieren", () => ExecuteItem(item, false), bold: true);
                break;
        }

        menu.PlacementTarget = ResultsListBox;
        menu.IsOpen = true;
    }

    private void CopyWithFeedback(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        _clipboardService.SuppressNext(text);
        Clipboard.SetText(text);
        ShowCopiedBadge("Kopiert ✓");
    }

    private void CreateShortcutWithFeedback(SearchResultItem item)
    {
        if (DesktopAndWindowHelper.CreateDesktopShortcut(item, out _))
            ShowCopiedBadge("Icon erstellt ✓");
        else
            ShowCopiedBadge("Fehler");
    }

    private void PrefillShortcut(SearchResultItem item)
    {
        string shortTrigger = new string(item.Title.ToLowerInvariant().Where(char.IsLetterOrDigit).Take(6).ToArray());
        QueryTextBox.Text = $"/sc add {shortTrigger} {item.TargetPath}";
        QueryTextBox.CaretIndex = QueryTextBox.Text.Length;
        QueryTextBox.Focus();
    }

    private void ResultsListBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        UpdateLivePreview(ResultsListBox.SelectedItem as SearchResultItem);
    }

    private void UpdateLivePreview(SearchResultItem? item)
    {
        if (!_config.EnableLivePreview || item == null)
        {
            PreviewPanel.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            if (item.Kind == SearchResultKind.Clipboard && !string.IsNullOrEmpty(item.PreviewImagePath) && File.Exists(item.PreviewImagePath))
            {
                var thumb = ClipboardHistoryService.LoadThumbnail(item.PreviewImagePath, 220);
                if (thumb != null)
                {
                    PreviewImage.Source = thumb;
                    PreviewImageWrap.Visibility = Visibility.Visible;
                    PreviewMetaText.Text = item.Title;
                    PreviewContentText.Text = item.Subtitle;
                    PreviewPanel.Visibility = Visibility.Visible;
                    return;
                }
            }

            if (item.Kind == SearchResultKind.Clipboard && !string.IsNullOrWhiteSpace(item.TargetPath) && item.TargetPath != "clip:clear" && !item.TargetPath.StartsWith("clip:image:", StringComparison.Ordinal))
            {
                PreviewImageWrap.Visibility = Visibility.Collapsed;
                PreviewMetaText.Text = $"Clipboard  •  {item.TargetPath.Length} Zeichen";
                PreviewContentText.Text = item.TargetPath;
                PreviewPanel.Visibility = Visibility.Visible;
                return;
            }

            if (item.Kind == SearchResultKind.Note && item.TargetPath?.StartsWith("note:item:", StringComparison.Ordinal) == true)
            {
                var payload = item.TargetPath["note:item:".Length..];
                int sep = payload.IndexOf('|');
                var text = sep >= 0 ? payload[(sep + 1)..] : payload;
                PreviewImageWrap.Visibility = Visibility.Collapsed;
                PreviewMetaText.Text = "Gespeicherte Notiz";
                PreviewContentText.Text = text;
                PreviewPanel.Visibility = Visibility.Visible;
                return;
            }

            if (item.Kind == SearchResultKind.File && !string.IsNullOrWhiteSpace(item.TargetPath) && File.Exists(item.TargetPath))
            {
                var info = new FileInfo(item.TargetPath);
                string ext = info.Extension.ToLowerInvariant();
                string sizeStr = info.Length >= 1_048_576
                    ? $"{info.Length / 1_048_576.0:0.0} MB"
                    : $"{Math.Max(1, info.Length / 1024)} KB";
                string meta = $"{info.Extension.TrimStart('.').ToUpperInvariant()}  •  {sizeStr}  •  {info.LastWriteTime:dd.MM.yyyy HH:mm}";

                if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".gif")
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(item.TargetPath);
                    bmp.DecodePixelWidth = 176;
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.EndInit();
                    bmp.Freeze();

                    PreviewImage.Source = bmp;
                    PreviewImageWrap.Visibility = Visibility.Visible;
                    PreviewMetaText.Text = meta;
                    PreviewContentText.Text = info.Name;
                    PreviewPanel.Visibility = Visibility.Visible;
                    return;
                }

                if (ext is ".txt" or ".md" or ".json" or ".cs" or ".xml" or ".xaml" or ".log" or ".ini" or ".csv" or ".py" or ".js" or ".ts" or ".html" or ".css" && info.Length <= 2_000_000)
                {
                    var lines = File.ReadLines(item.TargetPath).Take(4).ToArray();
                    PreviewImageWrap.Visibility = Visibility.Collapsed;
                    PreviewMetaText.Text = meta;
                    PreviewContentText.Text = string.Join(Environment.NewLine, lines);
                    PreviewPanel.Visibility = Visibility.Visible;
                    return;
                }
            }
        }
        catch { }

        PreviewPanel.Visibility = Visibility.Collapsed;
    }

    private void TimerBadge_Click(object sender, MouseButtonEventArgs e)
    {
        _timerService.Stop();
    }

    private void OpenShortcuts_Click(object sender, RoutedEventArgs e)
    {
        _shortcutsService.EnsureFileExists();
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _shortcutsService.FilePath, UseShellExecute = true });
        }
        catch { }
    }

    private void OpenPlugins_Click(object sender, RoutedEventArgs e)
    {
        _pluginService.EnsureDirectoryWithSample();
        _pluginService.Reload();
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _pluginService.PluginsDirectory, UseShellExecute = true });
        }
        catch { }
    }

    private void ExportTheme_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Export SearchFlow Theme Preset",
            Filter = "SearchFlow Theme (*.sf-theme.json)|*.sf-theme.json|JSON (*.json)|*.json",
            FileName = "my-theme.sf-theme.json",
            DefaultExt = ".json"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                var name = Path.GetFileNameWithoutExtension(dlg.FileName).Replace(".sf-theme", string.Empty, StringComparison.OrdinalIgnoreCase);
                ThemePresetService.ExportToFile(_config, dlg.FileName, name);
                ShowCopiedBadge(LocalizationService.T("BadgeThemeExported"));
            }
            catch { }
        }
    }

    private void ImportTheme_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import SearchFlow Theme Preset",
            Filter = "SearchFlow Theme (*.sf-theme.json;*.json)|*.sf-theme.json;*.json|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            var preset = ThemePresetService.ImportFromFile(dlg.FileName);
            if (preset != null)
            {
                ThemePresetService.ApplyToConfig(preset, _config);
                _configService.Save(_config);
                SyncPopoverControls();
                ApplyTheme();
                ShowCopiedBadge(LocalizationService.T("BadgeThemeApplied"));
            }
            else
            {
                ShowCopiedBadge(LocalizationService.T("BadgeThemeInvalid"));
            }
        }
    }

    private void CopyThemeCode_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var code = ThemePresetService.ExportShareCode(_config, _config.Theme.ToString());
            _clipboardService.SuppressNext(code);
            Clipboard.SetText(code);
            ShowCopiedBadge(LocalizationService.T("BadgeThemeCodeCopied"));
        }
        catch { }
    }

    private void ExecuteItem(SearchResultItem item, bool revealInExplorer)
    {
        if (item.Kind == SearchResultKind.Clipboard)
        {
            if (item.TargetPath == "clip:clear")
            {
                _clipboardService.Clear();
                ShowCopiedBadge(LocalizationService.T("BadgeCleared"));
            }
            else if (item.TargetPath?.StartsWith("clip:image:", StringComparison.Ordinal) == true)
            {
                var imgPath = item.TargetPath["clip:image:".Length..];
                if (_clipboardService.RestoreImageToClipboard(imgPath))
                    ShowCopiedBadge(LocalizationService.T("BadgeImageCopied"));
            }
            else if (!string.IsNullOrEmpty(item.TargetPath))
            {
                _clipboardService.SuppressNext(item.TargetPath);
                Clipboard.SetText(item.TargetPath);
                ShowCopiedBadge(LocalizationService.T("BadgeCopied"));
            }
            QueryTextBox.Clear();
            CollapseResults();
            return;
        }

        if (item.Kind == SearchResultKind.ThemePreset)
        {
            var tp = item.TargetPath ?? string.Empty;
            if (tp == "theme:export")
            {
                CopyThemeCode_Click(this, new RoutedEventArgs());
            }
            else if (tp.StartsWith("theme:import:", StringComparison.Ordinal))
            {
                var raw = tp["theme:import:".Length..].Trim();
                if (string.IsNullOrEmpty(raw))
                {
                    try { raw = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty; } catch { }
                }

                if (ThemePresetService.TryParseShareCode(raw, out var imported) && imported != null)
                {
                    ThemePresetService.ApplyToConfig(imported, _config);
                    _configService.Save(_config);
                    SyncPopoverControls();
                    ApplyTheme();
                    ShowCopiedBadge(LocalizationService.T("BadgeThemeApplied"));
                }
                else
                {
                    ShowCopiedBadge(LocalizationService.T("BadgeThemeInvalid"));
                }
            }
            else if (tp.StartsWith("theme:apply:", StringComparison.Ordinal))
            {
                var name = tp["theme:apply:".Length..].Trim();
                var preset = _themePresetService.GetAllPresets()
                    .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                if (preset != null)
                {
                    ThemePresetService.ApplyToConfig(preset, _config);
                    _configService.Save(_config);
                    SyncPopoverControls();
                    ApplyTheme();
                    ShowCopiedBadge(LocalizationService.T("BadgeThemeApplied"));
                }
            }
            QueryTextBox.Clear();
            CollapseResults();
            return;
        }

        if (item.Kind == SearchResultKind.Plugin)
        {
            var tp = item.TargetPath ?? string.Empty;
            if (tp == "plugin:openfolder")
            {
                OpenPlugins_Click(this, new RoutedEventArgs());
                QueryTextBox.Clear();
                CollapseResults();
                return;
            }
            if (tp.StartsWith("plugin:fill:", StringComparison.Ordinal))
            {
                QueryTextBox.Text = tp["plugin:fill:".Length..];
                QueryTextBox.CaretIndex = QueryTextBox.Text.Length;
                QueryTextBox.Focus();
                return;
            }
            if (tp.StartsWith("plugin:url:", StringComparison.Ordinal))
            {
                var url = tp["plugin:url:".Length..];
                if (SlashPluginService.IsSafeHttpUrl(url))
                {
                    try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
                    ShowLaunchFeedback(item.Title);
                }
            }
            else if (tp.StartsWith("plugin:clipboard:", StringComparison.Ordinal))
            {
                var text = tp["plugin:clipboard:".Length..];
                _clipboardService.SuppressNext(text);
                Clipboard.SetText(text);
                ShowCopiedBadge(LocalizationService.T("BadgeCopied"));
                QueryTextBox.Clear();
                CollapseResults();
                return;
            }
            else if (tp.StartsWith("plugin:process:", StringComparison.Ordinal) || tp.StartsWith("plugin:exec:", StringComparison.Ordinal))
            {
                int idx = tp.IndexOf(':', "plugin:".Length);
                var target = idx >= 0 ? tp[(idx + 1)..] : string.Empty;
                if (!string.IsNullOrWhiteSpace(target))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = target,
                            Arguments = item.Arguments ?? string.Empty,
                            UseShellExecute = true
                        });
                    }
                    catch { }
                    ShowLaunchFeedback(item.Title);
                }
            }
            QueryTextBox.Clear();
            CollapseResults();
            SendBehindAllApps();
            return;
        }

        if (item.Kind == SearchResultKind.Timer)
        {
            if (item.TargetPath == "timer:stop")
            {
                _timerService.Stop();
                ShowCopiedBadge("Gestoppt");
            }
            else if (item.TargetPath?.StartsWith("timer:start:", StringComparison.Ordinal) == true)
            {
                var payload = item.TargetPath["timer:start:".Length..];
                int sep = payload.IndexOf('|');
                if (sep > 0 && int.TryParse(payload[..sep], out int sec) && sec > 0)
                {
                    string lbl = payload[(sep + 1)..];
                    _timerService.Start(TimeSpan.FromSeconds(sec), lbl);
                    ShowCopiedBadge("Timer läuft");
                }
            }
            QueryTextBox.Clear();
            CollapseResults();
            return;
        }

        if (item.Kind == SearchResultKind.Note)
        {
            if (item.TargetPath?.StartsWith("note:add:", StringComparison.Ordinal) == true)
            {
                _notesService.Add(item.TargetPath["note:add:".Length..]);
                ShowCopiedBadge("Gespeichert ✓");
            }
            else if (item.TargetPath?.StartsWith("note:item:", StringComparison.Ordinal) == true)
            {
                var payload = item.TargetPath["note:item:".Length..];
                int sep = payload.IndexOf('|');
                if (sep >= 0)
                {
                    string id = payload[..sep];
                    string text = payload[(sep + 1)..];
                    if (revealInExplorer)
                    {
                        _notesService.Delete(id);
                        ShowCopiedBadge("Gelöscht");
                    }
                    else
                    {
                        _clipboardService.SuppressNext(text);
                        Clipboard.SetText(text);
                        ShowCopiedBadge("Kopiert ✓");
                    }
                }
            }
            QueryTextBox.Clear();
            CollapseResults();
            return;
        }

        if (item.Kind == SearchResultKind.Shortcut)
        {
            if (item.TargetPath == "sc:open")
            {
                OpenShortcuts_Click(this, new RoutedEventArgs());
            }
            else if (item.TargetPath?.StartsWith("sc:add:", StringComparison.Ordinal) == true)
            {
                var payload = item.TargetPath["sc:add:".Length..];
                int sep = payload.IndexOf('|');
                if (sep > 0)
                {
                    _shortcutsService.AddOrUpdate(payload[..sep], payload[(sep + 1)..]);
                    ShowCopiedBadge("Gespeichert ✓");
                }
            }
            else if (item.TargetPath?.StartsWith("sc:del:", StringComparison.Ordinal) == true)
            {
                _shortcutsService.Remove(item.TargetPath["sc:del:".Length..]);
                ShowCopiedBadge("Gelöscht");
            }
            else if (item.TargetPath?.StartsWith("sc:run:", StringComparison.Ordinal) == true)
            {
                var payload = item.TargetPath["sc:run:".Length..];
                int sep = payload.IndexOf('|');
                if (sep > 0)
                {
                    string trig = payload[..sep];
                    string target = payload[(sep + 1)..];
                    if (revealInExplorer)
                    {
                        _shortcutsService.Remove(trig);
                        ShowCopiedBadge("Gelöscht");
                    }
                    else if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                             target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                             target.Contains("://", StringComparison.Ordinal) ||
                             target.StartsWith("ms-", StringComparison.OrdinalIgnoreCase) ||
                             File.Exists(target) || Directory.Exists(target))
                    {
                        try { Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true }); } catch { }
                        SendBehindAllApps();
                    }
                    else
                    {
                        _clipboardService.SuppressNext(target);
                        Clipboard.SetText(target);
                        ShowCopiedBadge("Kopiert ✓");
                    }
                }
            }
            QueryTextBox.Clear();
            CollapseResults();
            return;
        }

        bool ok = ActionExecutor.Execute(item, _configService, revealInExplorer);
        if (ok && item.Kind == SearchResultKind.Calculator)
        {
            if (!string.IsNullOrEmpty(item.TargetPath))
                _clipboardService.SuppressNext(item.TargetPath);
            ShowCopiedBadge("Kopiert ✓");
            QueryTextBox.Clear();
            CollapseResults();
            return;
        }

        if (ok && item.Kind is SearchResultKind.App or SearchResultKind.File or SearchResultKind.Folder or SearchResultKind.DisplayProfile or SearchResultKind.WebSearch or SearchResultKind.Command)
        {
            string label = item.Kind == SearchResultKind.DisplayProfile
                ? item.Title.Replace("DisplayFlow: ", string.Empty)
                : item.Title;
            ShowLaunchFeedback(label);
        }

        _voiceService.Stop();
        QueryTextBox.Clear();
        CollapseResults();
        Keyboard.ClearFocus();
        _isBarOpen = false;
        _morphVersion++;
        _isMorphingBar = false;

        if (_config.Mode == SearchFlowMode.SpotlightPopup)
        {
            _liveOverlayBackdrop = null;
            Hide();
        }
        else
        {
            // Immediately drop behind ALL open apps so SearchFlow can NEVER sit on top of windowed/fullscreen apps!
            _liveOverlayBackdrop = null;
            if (_popoverOpen) ClosePopover();
            SendBehindAllApps(restorePreviousFocus: true);
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!_isBarOpen)
                {
                    SendBehindAllApps(restorePreviousFocus: false);
                    UpdateClipsAndBackdrops();
                }
            }));
            // Extra safety guard after delayed app window creation (e.g. Electron/WPF splash screens)
            _ = Task.Run(async () =>
            {
                await Task.Delay(500).ConfigureAwait(false);
                await Dispatcher.InvokeAsync(() => { if (!_isBarOpen) SendBehindAllApps(restorePreviousFocus: false); });
                await Task.Delay(900).ConfigureAwait(false);
                await Dispatcher.InvokeAsync(() => { if (!_isBarOpen) SendBehindAllApps(restorePreviousFocus: false); });
            });
        }
    }

    private void ShowLaunchFeedback(string appName)
    {
        _ = appName;
        // Hide text badge completely — pure visual light-sweep animation across the glass pill!
        LaunchBadge.Visibility = Visibility.Collapsed;

        // Crisp left-to-right glowing shimmer sweep across the entire bar
        double startX = -260;
        double endX = Math.Max(640, GlassBody.ActualWidth + 80);
        LaunchSweepX.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(startX, endX, TimeSpan.FromMilliseconds(520)) { EasingFunction = EaseOutSmooth });

        var sweepOp = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(520) };
        sweepOp.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
        sweepOp.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.22), EaseOutSmooth));
        sweepOp.KeyFrames.Add(new EasingDoubleKeyFrame(0.95, KeyTime.FromPercent(0.65)));
        sweepOp.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0), EaseInSmooth));
        LaunchSweepBar.BeginAnimation(OpacityProperty, sweepOp);

        // Tactile confirm pulse on the whole bar (1.0 -> 0.982 -> 1.0)
        var barPulse = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(260) };
        barPulse.KeyFrames.Add(new EasingDoubleKeyFrame(0.982, KeyTime.FromPercent(0.32), EaseInSmooth));
        barPulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0), EaseOutSmooth));
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, barPulse);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, barPulse);
    }

    private void MicButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_voiceService.IsAvailable)
        {
            ShowCopiedBadge("Keine Spracherkennung");
            return;
        }
        _voiceService.SetAppHints(_indexService.GetAppNames());
        _voiceService.Toggle();
        QueryTextBox.Focus();
    }

    private void UpdateVoiceAuroraLevel(int level)
    {
        if (!_voiceService.IsListening) return;
        // System.Speech normal speaking range is ~2..20 — scale sensitively so real voice peaks visibly pop!
        double normalized = Math.Clamp(level / 16.0, 0.0, 1.0);
        _targetVoiceLevel = Math.Pow(normalized, 0.72);
    }

    private void OnVoiceVisualTick(object? sender, EventArgs e)
    {
        if (!_voiceService.IsListening)
        {
            _voiceVisualTimer.Stop();
            return;
        }

        // Fast attack, smooth decay (no BeginAnimation restart stutter!)
        double rate = _targetVoiceLevel > _smoothedVoiceLevel ? 0.45 : 0.16;
        _smoothedVoiceLevel += (_targetVoiceLevel - _smoothedVoiceLevel) * rate;
        _targetVoiceLevel *= 0.90;

        double n = Math.Clamp(_smoothedVoiceLevel, 0.0, 1.0);
        VoiceAuroraLayer.Opacity = 0.46 + (n * 0.54);

        double orbSy = 0.72 + (n * 0.85);
        double orbSx = 0.98 + (n * 0.24);
        OrbBlueScale.ScaleY = orbSy;
        OrbVioletScale.ScaleY = orbSy * 1.08;
        OrbRedScale.ScaleY = orbSy * 0.96;
        OrbGoldScale.ScaleY = orbSy * 1.04;

        OrbBlueScale.ScaleX = orbSx;
        OrbVioletScale.ScaleX = orbSx;
        OrbRedScale.ScaleX = orbSx;
        OrbGoldScale.ScaleX = orbSx;

        VoiceEdgeScale.ScaleX = 0.58 + (n * 0.48);
        VoiceEdgeScale.ScaleY = 0.9 + (n * 1.45);
    }

    private void UpdateMicVisual(bool listening)
    {
        if (listening)
        {
            _targetVoiceLevel = 0;
            _smoothedVoiceLevel = 0;
            MicButton.Foreground = new SolidColorBrush(Color.FromRgb(239, 68, 68));
            MicButton.ToolTip = "Zuhören… (Klicken zum Stoppen)";
            MicPulseRing.Opacity = 0.85;
            var scaleAnim = new DoubleAnimation(1.0, 1.32, TimeSpan.FromMilliseconds(900))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = EaseOutSmooth
            };
            var opAnim = new DoubleAnimation(0.85, 0.0, TimeSpan.FromMilliseconds(900))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = EaseOutSmooth
            };
            MicPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
            MicPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
            MicPulseRing.BeginAnimation(OpacityProperty, opAnim);

            // Clear any prior animation locks before 60/30Hz direct audio-level updates
            VoiceAuroraLayer.BeginAnimation(OpacityProperty, null);
            VoiceAuroraLayer.Opacity = 0.48;
            _voiceVisualTimer.Start();

            var easeIO = new SineEase { EasingMode = EasingMode.EaseInOut };
            easeIO.Freeze();

            OrbBlueX.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-18, 95, TimeSpan.FromMilliseconds(2600)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = easeIO });
            OrbVioletX.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(45, -55, TimeSpan.FromMilliseconds(3100)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = easeIO });
            OrbRedX.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-40, 55, TimeSpan.FromMilliseconds(2850)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = easeIO });
            OrbGoldX.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(20, -85, TimeSpan.FromMilliseconds(2450)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = easeIO });
        }
        else
        {
            _voiceVisualTimer.Stop();
            _targetVoiceLevel = 0;
            _smoothedVoiceLevel = 0;
            MicButton.Foreground = Resources["BarTextBrush"] as SolidColorBrush ?? System.Windows.Media.Brushes.White;
            MicButton.ToolTip = "Spracheingabe starten/stoppen";
            MicPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            MicPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            MicPulseRing.BeginAnimation(OpacityProperty, null);
            MicPulseRing.Opacity = 0;

            var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(300)) { EasingFunction = EaseInSmooth };
            fadeOut.Completed += (_, _) =>
            {
                if (!_voiceService.IsListening)
                {
                    OrbBlueX.BeginAnimation(TranslateTransform.XProperty, null);
                    OrbVioletX.BeginAnimation(TranslateTransform.XProperty, null);
                    OrbRedX.BeginAnimation(TranslateTransform.XProperty, null);
                    OrbGoldX.BeginAnimation(TranslateTransform.XProperty, null);
                }
            };
            VoiceAuroraLayer.BeginAnimation(OpacityProperty, fadeOut);
        }
    }

    private (FrameworkElement Panel, ScaleTransform Scale, TranslateTransform Slide) GetTabVisual(int idx) => idx switch
    {
        1 => (TabSearchPanel, TabSearchScale, TabSearchSlide),
        2 => (TabSystemPanel, TabSystemScale, TabSystemSlide),
        _ => (TabDesignPanel, TabDesignScale, TabDesignSlide)
    };

    private void SettingsTab_Changed(object sender, RoutedEventArgs e)
    {
        if (TabDesignPanel == null || TabSearchPanel == null || TabSystemPanel == null)
            return;

        int oldIdx = _activeSettingsTabIndex;
        int newIdx = TabSearchRadio.IsChecked == true ? 1 : TabSystemRadio.IsChecked == true ? 2 : 0;
        if (oldIdx == newIdx) return;

        int dir = newIdx > oldIdx ? 1 : -1;
        _activeSettingsTabIndex = newIdx;

        // 1. Liquid springy glide + mid-flight stretch on the active tab pill
        double colWidth = TabBarGrid.ActualWidth > 1 ? TabBarGrid.ActualWidth / 3.0 : 112.0;
        var pillMove = new DoubleAnimation(newIdx * colWidth, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = EaseOutBack
        };
        TabIndicatorX.BeginAnimation(TranslateTransform.XProperty, pillMove);

        var pillStretch = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(300) };
        pillStretch.KeyFrames.Add(new EasingDoubleKeyFrame(1.13, KeyTime.FromPercent(0.35), EaseOutSmooth));
        pillStretch.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0), EaseOutSmooth));
        TabIndicatorScale.BeginAnimation(ScaleTransform.ScaleXProperty, pillStretch);

        var oldTab = GetTabVisual(oldIdx);
        var newTab = GetTabVisual(newIdx);

        // 2. Smoothly morph TabContentHost height between old & new tab (no height snap!)
        double fromH = TabContentHost.ActualHeight;
        double availableW = TabContentHost.ActualWidth > 1 ? TabContentHost.ActualWidth : 340.0;

        newTab.Panel.Visibility = Visibility.Visible;
        newTab.Panel.IsHitTestVisible = true;
        newTab.Panel.Measure(new System.Windows.Size(availableW, double.PositiveInfinity));
        double toH = newTab.Panel.DesiredSize.Height;

        if (fromH > 1 && toH > 1)
        {
            TabContentHost.Height = fromH;
            var hAnim = new DoubleAnimation(fromH, toH, TimeSpan.FromMilliseconds(300)) { EasingFunction = EaseOutSmooth };
            hAnim.Completed += (_, _) =>
            {
                if (_activeSettingsTabIndex == newIdx)
                {
                    TabContentHost.BeginAnimation(HeightProperty, null);
                    TabContentHost.Height = double.NaN;
                    UpdateClipsOnly();
                }
            };
            TabContentHost.BeginAnimation(HeightProperty, hAnim);
        }

        // 3. Cross-slide + subtle scale + fade OUT the old tab
        oldTab.Panel.IsHitTestVisible = false;
        var outFade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseInSmooth };
        int capturedOld = oldIdx;
        outFade.Completed += (_, _) =>
        {
            if (_activeSettingsTabIndex != capturedOld)
                oldTab.Panel.Visibility = Visibility.Collapsed;
        };
        oldTab.Panel.BeginAnimation(OpacityProperty, outFade);
        oldTab.Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-dir * 26, TimeSpan.FromMilliseconds(220)) { EasingFunction = EaseInSmooth });
        oldTab.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, TimeSpan.FromMilliseconds(200)) { EasingFunction = EaseInSmooth });
        oldTab.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, TimeSpan.FromMilliseconds(200)) { EasingFunction = EaseInSmooth });

        // 4. Cross-slide + subtle scale + fade IN the new tab
        newTab.Panel.Opacity = 0;
        newTab.Slide.X = dir * 28;
        newTab.Scale.ScaleX = 0.97;
        newTab.Scale.ScaleY = 0.97;

        newTab.Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(260)) { EasingFunction = EaseOutSmooth });
        newTab.Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(320)) { EasingFunction = EaseOutSmooth });
        newTab.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(300)) { EasingFunction = EaseOutSmooth });
        newTab.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(300)) { EasingFunction = EaseOutSmooth });
    }

    private void ShowCopiedBadge(string text = "Kopiert ✓")
    {
        if (CopiedBadge.Child is System.Windows.Controls.TextBlock tb)
            tb.Text = text;
        CopiedBadge.Visibility = Visibility.Visible;
        CopiedBadge.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseOutSmooth });
        CopiedScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = EaseOutBack });
        CopiedScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = EaseOutBack });
        _copiedTimer.Stop();
        _copiedTimer.Start();
    }

    private void ExpandResults()
    {
        if (_resultsVisible) return;
        _resultsVisible = true;
        GlassOuterShell.CornerRadius = new CornerRadius(22);
        InnerGlassRim.CornerRadius = new CornerRadius(21);
        TopSpecular.CornerRadius = new CornerRadius(20, 20, 12, 12);
        BottomRefraction.CornerRadius = new CornerRadius(0, 0, 20, 20);
        ResultsContainer.BeginAnimation(OpacityProperty, null);
        ResultsLayoutScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ResultsSlide.BeginAnimation(TranslateTransform.YProperty, null);
        ResultsContainer.Opacity = 0;
        ResultsLayoutScale.ScaleY = 0.0;
        ResultsSlide.Y = -10;
        ResultsContainer.Visibility = Visibility.Visible;
        ApplySystemAcrylicState();

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = EaseOutSmooth };
        var height = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(270)) { EasingFunction = EaseOutSmooth };
        height.Completed += (_, _) =>
        {
            if (_resultsVisible)
                UpdateClipsAndBackdrops();
        };
        ResultsContainer.BeginAnimation(OpacityProperty, fade);
        ResultsLayoutScale.BeginAnimation(ScaleTransform.ScaleYProperty, height);
        ResultsSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(270)) { EasingFunction = EaseOutSmooth });
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateClipsAndBackdrops));
    }

    private void CollapseResults()
    {
        if (!_resultsVisible && ResultsContainer.Visibility == Visibility.Collapsed)
            return;

        _resultsVisible = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(150)) { EasingFunction = EaseInSmooth };
        fade.Completed += (_, _) =>
        {
            if (!_resultsVisible)
            {
                ResultsContainer.Visibility = Visibility.Collapsed;
                ResultsListBox.ItemsSource = null;
                GlassOuterShell.CornerRadius = new CornerRadius(28);
                InnerGlassRim.CornerRadius = new CornerRadius(27);
                TopSpecular.CornerRadius = new CornerRadius(26, 26, 18, 18);
                BottomRefraction.CornerRadius = new CornerRadius(0, 0, 26, 26);
                ApplySystemAcrylicState();
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateClipsAndBackdrops));
            }
        };
        ResultsContainer.BeginAnimation(OpacityProperty, fade);
        ResultsLayoutScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseInSmooth });
        ResultsSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, TimeSpan.FromMilliseconds(150)) { EasingFunction = EaseInSmooth });
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        QueryTextBox.Clear();
        CollapseResults();
        QueryTextBox.Focus();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => ToggleSettingsPopover();
    private void ClosePopover_Click(object sender, RoutedEventArgs e) => ClosePopover();

    private void SpeechEngineCombo_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_suppressPopoverEvents || _config == null) return;
        if (SpeechEngineCombo.SelectedItem is not System.Windows.Controls.ComboBoxItem item) return;
        var tag = item.Tag?.ToString() ?? "whisper:base";

        if (tag == "speech8")
        {
            _config.SpeechEngine = SearchFlowSpeechEngine.Speech8;
            _voiceService.EngineMode = SearchFlowSpeechEngine.Speech8;
        }
        else
        {
            var model = tag.StartsWith("whisper:", StringComparison.Ordinal) ? tag["whisper:".Length..] : "base";
            _config.SpeechEngine = SearchFlowSpeechEngine.FasterWhisper;
            _config.WhisperModel = model;
            _voiceService.WhisperModel = model;
            _voiceService.EngineMode = SearchFlowSpeechEngine.FasterWhisper;
        }
        _configService.Save(_config);
    }

    private void ThemeRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressPopoverEvents || _config == null) return;
        _config.CustomTintHex = null;
        if (ThemeFrostedDarkRadio.IsChecked == true) _config.Theme = SearchFlowTheme.FrostedDark;
        else if (ThemeLightRadio.IsChecked == true) _config.Theme = SearchFlowTheme.LightGlass;
        else if (ThemeAcrylicRadio.IsChecked == true) _config.Theme = SearchFlowTheme.SystemAcrylic;
        else _config.Theme = SearchFlowTheme.LiquidGlass;

        _configService.Save(_config);
        ApplyTheme();
    }

    private void LanguageRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressPopoverEvents || _config == null) return;
        _config.Language = LangEnRadio.IsChecked == true ? "en" : "de";
        _configService.Save(_config);
        ApplyLocalization();
    }

    private void GlassSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressPopoverEvents || _config == null || BlurValText == null || OpacityValText == null || RefractionValText == null)
            return;

        _config.BlurRadius = Math.Round(BlurSlider.Value);
        _config.GlassOpacity = Math.Round(OpacitySlider.Value, 2);
        _config.RefractionStrength = Math.Round(RefractionSlider.Value, 2);

        BlurValText.Text = $"{(int)_config.BlurRadius} px";
        OpacityValText.Text = $"{Math.Round(_config.GlassOpacity * 100)} %";
        RefractionValText.Text = $"{Math.Round(_config.RefractionStrength * 100)} %";

        _configService.Save(_config);
        ApplyTheme();
    }

    private void ModeRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressPopoverEvents || _config == null) return;
        _config.Mode = SpotlightModeRadio.IsChecked == true ? SearchFlowMode.SpotlightPopup : SearchFlowMode.DesktopWidget;
        UpdatePositionCardUi();
        AlwaysOnTopToggle.IsEnabled = _config.Mode == SearchFlowMode.DesktopWidget;
        _configService.Save(_config);
        ApplyModeSettings();
    }

    private async void WholePcToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressPopoverEvents || _config == null) return;
        _config.SearchWholeComputer = WholePcToggle.IsChecked == true;
        _configService.Save(_config);
        IndexStatsText.Text = "Index wird neu aufgebaut…";
        await _indexService.RebuildIndexAsync(_config);
        IndexStatsText.Text = $"{_indexService.AppCount} Apps  •  {_indexService.FileCount:N0} Dateien/Ordner";
    }

    private void IncludeIconsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressPopoverEvents || _config == null) return;
        _config.IncludeDesktopIconsInBlur = IncludeIconsToggle.IsChecked == true;
        _backdropService.IncludeDesktopIcons = _config.IncludeDesktopIconsInBlur;
        _configService.Save(_config);
        _backdropService.Reload();
        UpdateClipsAndBackdrops();
    }

    private void PositionToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_config == null || _config.Mode != SearchFlowMode.DesktopWidget) return;
        _config.PositionUnlocked = !_config.PositionUnlocked;
        _configService.Save(_config);
        ApplyModeSettings();
    }

    private void Toggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressPopoverEvents || _config == null) return;
        _config.ShowInterestFeed = InterestFeedToggle.IsChecked == true;
        _config.WidgetAlwaysOnTop = AlwaysOnTopToggle.IsChecked == true;
        _config.SearchApps = AppsToggle.IsChecked == true;
        _config.SearchFiles = FilesToggle.IsChecked == true;
        _config.EnableCalculator = CalcToggle.IsChecked == true;
        _config.EnableClipboardHistory = ClipboardToggle.IsChecked == true;
        _config.EnableGlobalClipboardSearch = GlobalClipboardToggle.IsChecked == true;
        _config.EnableNotesAndTimer = NotesTimerToggle.IsChecked == true;
        _config.EnableShortcuts = ShortcutsToggle.IsChecked == true;
        _config.EnablePlugins = PluginsToggle.IsChecked == true;
        _config.EnableLivePreview = LivePreviewToggle.IsChecked == true;
        _config.EnableDisplayFlow = DisplayFlowToggle.IsChecked == true;
        _config.EnableSystemCommands = CmdToggle.IsChecked == true;
        _configService.Save(_config);
        ApplyModeSettings();
        SendBehindAllApps();
    }

    private void CenterWidget_Click(object sender, RoutedEventArgs e) => CenterOnPrimaryScreen();

    private void ReloadWallpaper_Click(object sender, RoutedEventArgs e)
    {
        _backdropService.Reload();
        UpdateClipsAndBackdrops();
    }

    private void HotkeyBox_GotFocus(object sender, RoutedEventArgs e)
    {
        _recordingHotkey = true;
        HotkeyBox.Text = "Tasten drücken…";
    }

    private void HotkeyBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _recordingHotkey = false;
        HotkeyBox.Text = _config.HotkeyDisplay;
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_recordingHotkey) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { Keyboard.ClearFocus(); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        uint mods = 0;
        var pressed = Keyboard.Modifiers;
        if ((pressed & ModifierKeys.Control) != 0) mods |= SearchFlowConfig.MOD_CONTROL;
        if ((pressed & ModifierKeys.Alt) != 0) mods |= SearchFlowConfig.MOD_ALT;
        if ((pressed & ModifierKeys.Shift) != 0) mods |= SearchFlowConfig.MOD_SHIFT;
        if ((pressed & ModifierKeys.Windows) != 0) mods |= SearchFlowConfig.MOD_WIN;

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;

        _config.HotkeyModifiers = mods;
        _config.HotkeyVirtualKey = vk;
        _configService.Save(_config);
        HotkeyBox.Text = _config.HotkeyDisplay;
        _hotkeyService.Register(mods, vk);
        Keyboard.ClearFocus();
    }

    private void ResetHotkey_Click(object sender, RoutedEventArgs e)
    {
        _config.HotkeyModifiers = SearchFlowConfig.MOD_ALT;
        _config.HotkeyVirtualKey = 0x20;
        _configService.Save(_config);
        HotkeyBox.Text = _config.HotkeyDisplay;
        _hotkeyService.Register(_config.HotkeyModifiers, _config.HotkeyVirtualKey);
    }

    private async void Reindex_Click(object sender, RoutedEventArgs e)
    {
        IndexStatsText.Text = "Index wird neu aufgebaut…";
        await _indexService.RebuildIndexAsync(_config);
        IndexStatsText.Text = $"{_indexService.AppCount} Apps  •  {_indexService.FileCount:N0} Dateien/Ordner";
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Zusätzlichen Suchordner auswählen",
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            if (!_config.ExtraSearchFolders.Contains(dialog.SelectedPath, StringComparer.OrdinalIgnoreCase))
            {
                _config.ExtraSearchFolders.Add(dialog.SelectedPath);
                _configService.Save(_config);
                IndexStatsText.Text = "Ordner hinzugefügt, indexiere…";
                await _indexService.RebuildIndexAsync(_config);
                IndexStatsText.Text = $"{_indexService.AppCount} Apps  •  {_indexService.FileCount:N0} Dateien/Ordner";
            }
        }
    }

    private void Autostart_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressPopoverEvents) return;
        _autostartService.SetEnabled(AutostartToggle.IsChecked == true);
    }

    private void ExitApp_Click(object sender, RoutedEventArgs e)
    {
        AllowExit();
        _hotkeyService.Dispose();
        Close();
        Application.Current.Shutdown(0);
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (_recordingHotkey || _isDraggingResult || (_isMorphingBar && _isBarOpen)) return;
        _isBarOpen = false;
        _voiceService.Stop();
        _liveOverlayBackdrop = null;
        if (!string.IsNullOrEmpty(QueryTextBox.Text))
            QueryTextBox.Clear();
        Keyboard.ClearFocus();
        PreviewPanel.Visibility = Visibility.Collapsed;
        CollapseResults();
        if (_popoverOpen)
            ClosePopover();
        if (_config.Mode == SearchFlowMode.SpotlightPopup)
            Hide();
        else
        {
            // Send behind ALL apps FIRST while still showing the live blur, THEN swap back to desktop wallpaper blur
            SendBehindAllApps();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!_isBarOpen)
                    UpdateClipsAndBackdrops();
            }));
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (_displayEventSubscribed)
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnSystemDisplaySettingsChanged;
            _displayEventSubscribed = false;
        }
        _displayChangeTimer.Stop();
        _wallpaperRetryTimer.Stop();
        _launchTimer.Stop();
        _voiceVisualTimer.Stop();
        _voiceService.Stop();
        _snapOverlay?.Close();
        _snapOverlay = null;
        if (_clipboardListenerAdded && _hwndSource != null)
        {
            ShellInterop.RemoveClipboardFormatListener(_hwndSource.Handle);
            _hwndSource.RemoveHook(WndProc);
            _clipboardListenerAdded = false;
        }
        base.OnClosing(e);
    }
}
