using System.IO;
using System.Text;
using System.Windows;
using SearchFlow.Models;
using SearchFlow.Services;
using SearchFlow.Views;
using Application = System.Windows.Application;

namespace SearchFlow;

public partial class App : Application
{
    private const string MutexName = @"Local\SearchFlow_SingleInstance_v2";
    private const string FocusEventName = @"Local\SearchFlow_Focus_Event";

    private Mutex? _mutex;
    private EventWaitHandle? _focusEvent;
    private RegisteredWaitHandle? _registeredWait;

    private ConfigService? _configService;
    private SearchFlowConfig? _config;
    private SearchIndexService? _indexService;
    private AutostartService? _autostartService;
    private HotkeyService? _hotkeyService;
    private WallpaperBackdropService? _backdropService;
    private ClipboardHistoryService? _clipboardService;
    private NotesService? _notesService;
    private ShortcutsService? _shortcutsService;
    private QuickTimerService? _timerService;
    private SlashPluginService? _pluginService;
    private ThemePresetService? _themePresetService;
    private TrayIconService? _trayIconService;
    private VoiceInputService? _voiceService;
    private SearchWindow? _searchWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var verifyArg = e.Args.FirstOrDefault(a => a.StartsWith("--verify", StringComparison.OrdinalIgnoreCase));
        if (verifyArg != null)
        {
            string? reportPath = null;
            int eq = verifyArg.IndexOf('=');
            if (eq > 0) reportPath = verifyArg[(eq + 1)..].Trim('"');
            int code = await RunVerifyAsync(reportPath);
            Shutdown(code);
            return;
        }

        _mutex = new Mutex(true, MutexName, out bool isFirst);
        if (!isFirst)
        {
            try
            {
                using var evt = EventWaitHandle.OpenExisting(FocusEventName);
                evt.Set();
            }
            catch { }
            Shutdown(0);
            return;
        }

        _focusEvent = new EventWaitHandle(false, EventResetMode.AutoReset, FocusEventName);
        _registeredWait = ThreadPool.RegisterWaitForSingleObject(
            _focusEvent,
            (_, _) => Dispatcher.Invoke(() => _searchWindow?.ToggleOrFocus()),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        _configService = new ConfigService();
        _config = _configService.Load();
        LocalizationService.SetLanguage(_config.Language);
        _clipboardService = new ClipboardHistoryService();
        _notesService = new NotesService();
        _shortcutsService = new ShortcutsService();
        _timerService = new QuickTimerService();
        _pluginService = new SlashPluginService();
        _themePresetService = new ThemePresetService();
        _indexService = new SearchIndexService(_configService, _clipboardService, _notesService, _shortcutsService, _timerService, _pluginService, _themePresetService);
        _autostartService = new AutostartService();
        _hotkeyService = new HotkeyService();
        _backdropService = new WallpaperBackdropService { IncludeDesktopIcons = _config.IncludeDesktopIconsInBlur };
        _backdropService.Reload();
        _trayIconService = new TrayIconService();
        _voiceService = new VoiceInputService();

        _searchWindow = new SearchWindow(
            _config,
            _configService,
            _indexService,
            _autostartService,
            _hotkeyService,
            _backdropService,
            _clipboardService,
            _notesService,
            _shortcutsService,
            _timerService,
            _trayIconService,
            _voiceService,
            _pluginService,
            _themePresetService);
        MainWindow = _searchWindow;

        _hotkeyService.Triggered += () => Dispatcher.Invoke(() => _searchWindow.ToggleOrFocus());
        if (_config.Mode == SearchFlowMode.DesktopWidget)
            _searchWindow.Show();

        // Register hotkey AFTER window handle exists so Alt+Space attaches cleanly to the top-level window
        _hotkeyService.AttachToWindow(new System.Windows.Interop.WindowInteropHelper(_searchWindow).EnsureHandle());
        _hotkeyService.Register(_config.HotkeyModifiers, _config.HotkeyVirtualKey);

        _trayIconService.ToggleRequested += () => Dispatcher.Invoke(() => _searchWindow.ToggleOrFocus());
        _trayIconService.SettingsRequested += () => Dispatcher.Invoke(() => _searchWindow.ToggleSettingsPopover());
        _trayIconService.ReindexRequested += () => Dispatcher.Invoke(async () => await _indexService.RebuildIndexAsync(_config));
        _trayIconService.ExitRequested += () => Dispatcher.Invoke(() =>
        {
            _searchWindow.AllowExit();
            _searchWindow.Close();
            Shutdown(0);
        });

        await _indexService.RebuildIndexAsync(_config);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _registeredWait?.Unregister(null);
        _focusEvent?.Dispose();
        _indexService?.Dispose();
        _hotkeyService?.Dispose();
        _trayIconService?.Dispose();
        _voiceService?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }

    private static async Task<int> RunVerifyAsync(string? reportPath)
    {
        var sb = new StringBuilder();
        bool ok = true;

        void Check(string label, bool pass, string detail)
        {
            sb.AppendLine($"[{(pass ? "OK" : "FAIL")}] {label}: {detail}");
            if (!pass) ok = false;
        }

        sb.AppendLine($"SearchFlow Liquid Glass Verification ({DateTime.Now:yyyy-MM-dd HH:mm:ss})");
        sb.AppendLine("==============================================================");

        try
        {
            var tmpDir = Path.Combine(Path.GetTempPath(), "SearchFlowVerifyTmp");
            var cfgSvc = new ConfigService(tmpDir);
            var cfg = new SearchFlowConfig();

            // Config roundtrip
            var round = ConfigService.Deserialize(ConfigService.Serialize(cfg));
            Check("Config Roundtrip",
                round != null && round.Theme == SearchFlowTheme.LiquidGlass && round.BlurRadius == 22.0 && !round.PositionUnlocked,
                $"Theme={round?.Theme}, Blur={round?.BlurRadius}, Refraction={round?.RefractionStrength}, Unlocked={round?.PositionUnlocked}");

            // WallpaperBackdropService (read-only COM check)
            var backdrop = new WallpaperBackdropService();
            backdrop.Reload();
            Check("WallpaperBackdropService", backdrop.LoadedMonitorCount > 0, $"{backdrop.LoadedMonitorCount} monitor wallpaper(s) rendered");

            // Math & unit tests
            bool m1 = MathEvaluator.TryEvaluate("2560*1.5", out var r1, out _) && r1 == "3.840";
            bool m2 = MathEvaluator.TryEvaluate("sqrt(144) + 2^3", out var r2, out _) && r2 == "20";
            bool m3 = MathEvaluator.TryEvaluate("100 km in mi", out var r3, out _) && r3.StartsWith("62,");
            Check("MathEvaluator", m1 && m2 && m3, $"2560*1.5={r1}, sqrt+pow={r2}, km->mi={r3}");

            // Indexer + new feature services
            var clip = new ClipboardHistoryService(tmpDir);
            clip.AddText("Hallo SearchFlow Clipboard");
            var notes = new NotesService(tmpDir);
            notes.Add("Testnotiz");
            var sc = new ShortcutsService(tmpDir);
            sc.AddOrUpdate("gh", "https://github.com");
            var timer = new QuickTimerService();

            // Minimal valid 1x1 PNG for clipboard image thumbnail test
            byte[] tinyPng = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");
            var imgEntry = clip.AddImageBytes(tinyPng, 1, 1);

            // Plugin test setup
            var pluginDir = Path.Combine(tmpDir, "plugins");
            Directory.CreateDirectory(pluginDir);
            File.WriteAllText(Path.Combine(pluginDir, "wiki.json"),
                """{"id":"wiki","name":"Wikipedia","trigger":"/wiki","actionType":"url","targetTemplate":"https://en.wikipedia.org/wiki/Special:Search?search={encoded}","enabled":true}""");
            var plugins = new SlashPluginService(pluginDir);
            var themes = new ThemePresetService(Path.Combine(tmpDir, "themes"));

            using var idx = new SearchIndexService(cfgSvc, clip, notes, sc, timer, plugins, themes);
            await idx.RebuildIndexAsync(cfg);
            Check("Index Rebuild", idx.AppCount > 0 && idx.FileCount > 0, $"{idx.AppCount} apps, {idx.FileCount} files/folders");

            // Commands
            var g = idx.Search("/google test", cfg);
            Check("/google Command", g.Count > 0 && g[0].Kind == SearchResultKind.WebSearch, g.FirstOrDefault()?.TargetPath ?? "none");

            var yt = idx.Search("/yt simracing", cfg);
            Check("/yt Command", yt.Count > 0 && yt[0].Kind == SearchResultKind.WebSearch, yt.FirstOrDefault()?.TargetPath ?? "none");

            var clipRes = idx.Search("/clip", cfg);
            bool clipTextOk = clipRes.Any(r => r.Kind == SearchResultKind.Clipboard && r.TargetPath == "Hallo SearchFlow Clipboard");
            bool clipImgOk = imgEntry != null && clipRes.Any(r => r.Kind == SearchResultKind.Clipboard && !string.IsNullOrEmpty(r.PreviewImagePath) && File.Exists(r.PreviewImagePath));
            Check("/clip Command", clipTextOk && clipImgOk, $"Text={clipTextOk}, ImageThumb={clipImgOk}");

            var gClipRes = idx.Search("SearchFlow Clipboard", cfg);
            Check("Global Clipboard Search", gClipRes.Any(r => r.Kind == SearchResultKind.Clipboard), $"Hits={gClipRes.Count(r => r.Kind == SearchResultKind.Clipboard)}");

            var plugRes = idx.Search("/wiki searchflow", cfg);
            Check("Slash Plugin API", plugRes.Count > 0 && plugRes[0].Kind == SearchResultKind.Plugin && (plugRes[0].TargetPath?.Contains("wikipedia.org") ?? false), plugRes.FirstOrDefault()?.TargetPath ?? "none");

            var shareCode = ThemePresetService.ExportShareCode(cfg, "VerifyTheme");
            bool shareOk = ThemePresetService.TryParseShareCode(shareCode, out var parsedTheme) && parsedTheme?.Name == "VerifyTheme";
            var themeFile = Path.Combine(tmpDir, "verify.sf-theme.json");
            ThemePresetService.ExportToFile(cfg, themeFile, "FileTheme");
            bool fileThemeOk = ThemePresetService.ImportFromFile(themeFile)?.Name == "FileTheme";
            var themeCmdRes = idx.Search("/theme", cfg);
            Check("Theme Presets Import/Export", shareOk && fileThemeOk && themeCmdRes.Count > 0, $"ShareCode={shareOk}, File={fileThemeOk}, Presets={themeCmdRes.Count}");

            LocalizationService.SetLanguage("en");
            bool enOk = LocalizationService.T("Placeholder") == "Search";
            LocalizationService.SetLanguage("de");
            bool deOk = LocalizationService.T("Placeholder") == "Suchen";
            Check("Localization DE/EN", enOk && deOk, $"EN={enOk}, DE={deOk}");

            var timerOk = QuickTimerService.TryParseTimerArgs("1m30s Tee", out var td, out var tl) && (int)td.TotalSeconds == 90 && tl == "Tee";
            Check("/timer Parser", timerOk, $"90s/{tl}");

            var noteRes = idx.Search("/notes", cfg);
            Check("/notes Command", noteRes.Count > 0 && noteRes[0].Kind == SearchResultKind.Note, noteRes.FirstOrDefault()?.Title ?? "none");

            var scRes = idx.Search("gh", cfg);
            Check("Custom Shortcut Match", scRes.Count > 0 && scRes[0].Kind == SearchResultKind.Shortcut, scRes.FirstOrDefault()?.Subtitle ?? "none");

            // DisplayFlow integration
            var df = idx.Search("displayflow", cfg);
            bool hasDfApply = df.Any(x => x.Kind == SearchResultKind.DisplayProfile && (x.Arguments?.Contains("--apply-profile=") ?? false));
            Check("DisplayFlow Integration", hasDfApply, $"Found {df.Count(x => x.Kind == SearchResultKind.DisplayProfile)} profile(s)");

            // Everything MFT IPC check (instant 100% C:\ + D:\ search!)
            using var evTest = new EverythingIpcService();
            var evHits = evTest.Query("SearchFlow.exe", maxResults: 5);
            Check("Everything IPC (Full PC)", EverythingIpcService.IsEverythingRunning && (evHits?.Count ?? 0) > 0,
                $"Running={EverythingIpcService.IsEverythingRunning}, Hits={evHits?.Count ?? 0}");

            // XAML load check (SearchWindow incl. inline settings popover + symmetric gear icon + preview card)
            var auto = new AutostartService();
            using var hk = new HotkeyService();
            using var tray = new TrayIconService();
            using var voice = new VoiceInputService();
            var win = new SearchWindow(cfg, cfgSvc, idx, auto, hk, backdrop, clip, notes, sc, timer, tray, voice, plugins, themes);
            win.AllowExit();
            win.Close();
            var v1 = VoiceInputService.ParseVoiceCommand("starte anti gravity.");
            var v2 = VoiceInputService.ParseVoiceCommand("stell einen timer auf 5 minuten");
            var v3 = VoiceInputService.ParseVoiceCommand("wechsle auf rig");
            var v4 = VoiceInputService.ParseVoiceCommand("merk dir testnotiz!");
            bool vOk = v1.Query == "Antigravity" && v1.AutoExecute &&
                       v2.Query == "/timer 5m" && v2.AutoExecute &&
                       v3.Query.Contains("rig", StringComparison.OrdinalIgnoreCase) && v3.AutoExecute &&
                       v4.Query == "/note testnotiz" && v4.AutoExecute;
            Check("VoiceInputService", voice.IsAvailable && vOk, $"Culture={voice.ActiveCultureName}, NaturalCmds={vOk}");
            Check("SearchWindow Liquid Glass XAML Load", true, "Constructed and closed cleanly");
        }
        catch (Exception ex)
        {
            Check("Verify Exception", false, ex.ToString());
        }

        sb.AppendLine($"RESULT: {(ok ? "PASS" : "FAIL")}");
        if (!string.IsNullOrWhiteSpace(reportPath))
            File.WriteAllText(reportPath, sb.ToString(), Encoding.UTF8);

        return ok ? 0 : 1;
    }
}
