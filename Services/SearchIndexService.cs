using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SearchFlow.Models;
using SearchFlow.Native;

namespace SearchFlow.Services;

public class SearchIndexService : IDisposable
{
    private static readonly HashSet<string> SkipFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", ".venv", "venv", "bin", "obj", "__pycache__", ".vs", ".idea",
        "$RECYCLE.BIN", "System Volume Information", "WinSxS", "DriverStore", "Installer",
        "SoftwareDistribution", "Prefetch", "Code Cache", "GPUCache", "CrashDumps", "Cache",
        "Temp", "WindowsApps", "ProgramData"
    };

    private readonly object _lock = new();
    private readonly ConfigService _configService;
    private readonly ClipboardHistoryService? _clipboardService;
    private readonly NotesService? _notesService;
    private readonly ShortcutsService? _shortcutsService;
    private readonly QuickTimerService? _timerService;
    private readonly SlashPluginService? _pluginService;
    private readonly ThemePresetService? _themePresetService;
    private readonly EverythingIpcService _everything = new();
    private List<SearchResultItem> _apps = [];
    private List<SearchResultItem> _files = [];
    private List<SearchResultItem> _displayProfiles = [];
    private readonly ConcurrentDictionary<string, ImageSource?> _iconCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<FileSystemWatcher> _watchers = [];
    private System.Threading.Timer? _debounceTimer;
    private SearchFlowConfig? _lastConfig;
    private bool _disposed;

    public int AppCount { get { lock (_lock) return _apps.Count; } }
    public int FileCount { get { lock (_lock) return _files.Count; } }
    public bool IsIndexing { get; private set; }

    public List<string> GetAppNames()
    {
        lock (_lock)
            return _apps.Select(a => a.Title).ToList();
    }

    public event Action? IndexUpdated;

    public SearchIndexService(
        ConfigService configService,
        ClipboardHistoryService? clipboardService = null,
        NotesService? notesService = null,
        ShortcutsService? shortcutsService = null,
        QuickTimerService? timerService = null,
        SlashPluginService? pluginService = null,
        ThemePresetService? themePresetService = null)
    {
        _configService = configService;
        _clipboardService = clipboardService;
        _notesService = notesService;
        _shortcutsService = shortcutsService;
        _timerService = timerService;
        _pluginService = pluginService;
        _themePresetService = themePresetService;
    }

    public async Task RebuildIndexAsync(SearchFlowConfig config)
    {
        if (IsIndexing) return;
        IsIndexing = true;
        _lastConfig = config;

        try
        {
            await Task.Run(() =>
            {
                var apps = IndexApps();
                var files = IndexFiles(config.ExtraSearchFolders, config.SearchWholeComputer);
                var profiles = IndexDisplayFlowProfiles();

                lock (_lock)
                {
                    _apps = apps;
                    _files = files;
                    _displayProfiles = profiles;
                }
            }).ConfigureAwait(false);

            SetupWatchers();
            IndexUpdated?.Invoke();
        }
        finally
        {
            IsIndexing = false;
        }
    }

    private void SetupWatchers()
    {
        DisposeWatchers();

        string[] watchDirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        ];

        foreach (var dir in watchDirs)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            try
            {
                var watcher = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
                };
                watcher.Created += OnWatchEvent;
                watcher.Deleted += OnWatchEvent;
                watcher.Renamed += OnWatchEvent;
                _watchers.Add(watcher);
            }
            catch
            {
                // Non-fatal
            }
        }
    }

    private void OnWatchEvent(object sender, FileSystemEventArgs e)
    {
        _debounceTimer?.Dispose();
        _debounceTimer = new System.Threading.Timer(_ =>
        {
            if (_lastConfig != null && !_disposed)
                _ = RebuildIndexAsync(_lastConfig);
        }, null, 2500, Timeout.Infinite);
    }

    public List<SearchResultItem> GetInterestFeed(SearchFlowConfig config, int maxResults = 8)
    {
        List<SearchResultItem> appsSnap;
        List<SearchResultItem> profilesSnap;

        lock (_lock)
        {
            appsSnap = _apps;
            profilesSnap = _displayProfiles;
        }

        var candidates = new List<SearchResultItem>();

        if (config.SearchApps)
        {
            foreach (var a in appsSnap)
            {
                int frecency = _configService.GetFrecencyBoost(a.TargetPath);
                int freshness = 0;
                string badge = "App";

                if (a.InstalledUtc.HasValue)
                {
                    double ageDays = (DateTime.UtcNow - a.InstalledUtc.Value).TotalDays;
                    if (ageDays <= 3) { freshness = 260; badge = "Neu"; }
                    else if (ageDays <= 14) { freshness = 150; badge = "Kürzlich"; }
                    else if (ageDays <= 30) { freshness = 60; }
                }

                int count = _configService.GetLaunchCount(a.TargetPath);
                if (count >= 2) badge = "Häufig";

                int total = frecency + freshness;
                if (total <= 0) continue;

                var clone = CloneWithScore(a, total);
                candidates.Add(new SearchResultItem
                {
                    Id = clone.Id,
                    Title = clone.Title,
                    Subtitle = count > 0
                        ? $"{count}× gestartet  •  {(badge == "Neu" ? "Kürzlich installiert" : "Vorschlag")}"
                        : (a.InstalledUtc.HasValue ? "Kürzlich installiert" : clone.Subtitle),
                    Badge = badge,
                    Kind = clone.Kind,
                    TargetPath = clone.TargetPath,
                    Arguments = clone.Arguments,
                    Icon = clone.Icon,
                    Glyph = clone.Glyph,
                    Score = total,
                    InstalledUtc = clone.InstalledUtc
                });
            }
        }

        if (config.EnableDisplayFlow)
        {
            foreach (var p in profilesSnap)
            {
                int frecency = _configService.GetFrecencyBoost(p.Id);
                var clone = CloneWithScore(p, Math.Max(40, frecency));
                candidates.Add(clone);
            }
        }

        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var top = candidates
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.Title.Length)
            .Where(c => seenTitles.Add(c.Title))
            .Take(maxResults)
            .ToList();

        foreach (var item in top)
        {
            if (item.Icon == null && item.Kind is SearchResultKind.App && !string.IsNullOrEmpty(item.TargetPath))
                item.Icon = GetOrExtractIcon(item.TargetPath, isFolder: false);
        }

        return top;
    }

    public List<SearchResultItem> Search(string rawQuery, SearchFlowConfig config, int maxResults = 12)
    {
        var query = rawQuery.Trim();
        if (string.IsNullOrEmpty(query))
            return [];

        var results = new List<SearchResultItem>();

        // 1. Direct /google or /g command
        if (query.StartsWith("/google", StringComparison.OrdinalIgnoreCase) ||
            query.Equals("/g", StringComparison.OrdinalIgnoreCase) ||
            query.StartsWith("/g ", StringComparison.OrdinalIgnoreCase))
        {
            string term = query.StartsWith("/google", StringComparison.OrdinalIgnoreCase)
                ? query[7..].Trim()
                : query[2..].Trim();

            results.Add(new SearchResultItem
            {
                Title = string.IsNullOrEmpty(term) ? "Auf Google suchen…" : $"Auf Google suchen: „{term}“",
                Subtitle = string.IsNullOrEmpty(term) ? "Suchbegriff nach /google eingeben" : "Öffnet Google im Standardbrowser",
                Badge = "Google",
                Glyph = "⌕",
                Kind = SearchResultKind.WebSearch,
                TargetPath = string.IsNullOrEmpty(term)
                    ? "https://www.google.com"
                    : $"https://www.google.com/search?q={Uri.EscapeDataString(term)}",
                Score = 20000
            });
            return results;
        }

        // 2. Direct /yt command
        if (query.Equals("/yt", StringComparison.OrdinalIgnoreCase) ||
            query.StartsWith("/yt ", StringComparison.OrdinalIgnoreCase))
        {
            string term = query[3..].Trim();
            results.Add(new SearchResultItem
            {
                Title = string.IsNullOrEmpty(term) ? "Auf YouTube suchen…" : $"Auf YouTube suchen: „{term}“",
                Subtitle = string.IsNullOrEmpty(term) ? "Suchbegriff nach /yt eingeben" : "Öffnet YouTube im Standardbrowser",
                Badge = "YouTube",
                Glyph = "▶",
                Kind = SearchResultKind.WebSearch,
                TargetPath = string.IsNullOrEmpty(term)
                    ? "https://www.youtube.com"
                    : $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(term)}",
                Score = 20000
            });
            return results;
        }

        // 2b. Clipboard history (/clip or /c)
        if (config.EnableClipboardHistory && _clipboardService != null &&
            (query.Equals("/clip", StringComparison.OrdinalIgnoreCase) ||
             query.StartsWith("/clip ", StringComparison.OrdinalIgnoreCase) ||
             query.Equals("/c", StringComparison.OrdinalIgnoreCase) ||
             query.StartsWith("/c ", StringComparison.OrdinalIgnoreCase)))
        {
            string filter = query.StartsWith("/clip", StringComparison.OrdinalIgnoreCase)
                ? query[5..].Trim()
                : query[2..].Trim();

            if (filter.Equals("clear", StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new SearchResultItem
                {
                    Title = "Clipboard-Verlauf leeren",
                    Subtitle = "Alle gespeicherten Einträge löschen",
                    Badge = "Clipboard",
                    Glyph = "⌫",
                    Kind = SearchResultKind.Clipboard,
                    TargetPath = "clip:clear",
                    Score = 20000
                });
                return results;
            }

            var entries = _clipboardService.GetEntries();
            if (!string.IsNullOrEmpty(filter))
            {
                entries = entries.Where(e =>
                {
                    if (e.EntryKind == "image")
                    {
                        var imgMeta = $"bild image png screenshot {e.ImageWidth}x{e.ImageHeight} {e.ImageWidth}×{e.ImageHeight}";
                        return imgMeta.Contains(filter, StringComparison.OrdinalIgnoreCase);
                    }
                    return e.Text.Contains(filter, StringComparison.OrdinalIgnoreCase);
                }).ToList();
            }

            foreach (var entry in entries.Take(15))
            {
                if (entry.EntryKind == "image" && !string.IsNullOrWhiteSpace(entry.ImagePath) && File.Exists(entry.ImagePath))
                {
                    results.Add(new SearchResultItem
                    {
                        Id = $"clipimg:{entry.ImageHash ?? entry.CopiedUtc.Ticks.ToString()}",
                        Title = LocalizationService.IsEnglish
                            ? $"Image ({entry.ImageWidth}×{entry.ImageHeight})"
                            : $"Bild ({entry.ImageWidth}×{entry.ImageHeight})",
                        Subtitle = LocalizationService.IsEnglish
                            ? $"Copied {FormatRelativeTime(entry.CopiedUtc)}  •  Enter copies image"
                            : $"Kopiert {FormatRelativeTime(entry.CopiedUtc)}  •  Enter kopiert Bild",
                        Badge = LocalizationService.IsEnglish ? "Image" : "Bild",
                        Glyph = "▣",
                        Kind = SearchResultKind.Clipboard,
                        TargetPath = $"clip:image:{entry.ImagePath}",
                        PreviewImagePath = entry.ImagePath,
                        Icon = ClipboardHistoryService.LoadThumbnail(entry.ImagePath, 48),
                        Score = 19000
                    });
                    continue;
                }

                string singleLine = entry.Text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
                if (singleLine.Length > 72) singleLine = singleLine[..72] + "…";
                results.Add(new SearchResultItem
                {
                    Id = $"clip:{entry.CopiedUtc.Ticks}",
                    Title = singleLine,
                    Subtitle = LocalizationService.IsEnglish
                        ? $"Copied {FormatRelativeTime(entry.CopiedUtc)}  •  Enter copies again"
                        : $"Kopiert {FormatRelativeTime(entry.CopiedUtc)}  •  Enter kopiert erneut",
                    Badge = "Clipboard",
                    Glyph = "⎘",
                    Kind = SearchResultKind.Clipboard,
                    TargetPath = entry.Text,
                    Score = 19000
                });
            }

            if (results.Count == 0)
            {
                results.Add(new SearchResultItem
                {
                    Title = "Kein passender Clipboard-Eintrag",
                    Subtitle = "Kopiere Text oder nutze /clip clear zum Leeren",
                    Badge = "Clipboard",
                    Glyph = "⎘",
                    Kind = SearchResultKind.Clipboard,
                    TargetPath = string.Empty,
                    Score = 1
                });
            }
            return results;
        }

        // 2c. Quick Timer (/timer)
        if (config.EnableNotesAndTimer && _timerService != null &&
            (query.Equals("/timer", StringComparison.OrdinalIgnoreCase) ||
             query.StartsWith("/timer ", StringComparison.OrdinalIgnoreCase)))
        {
            string args = query.Length > 6 ? query[6..].Trim() : string.Empty;

            if (args.Equals("stop", StringComparison.OrdinalIgnoreCase) || args.Equals("cancel", StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new SearchResultItem
                {
                    Title = _timerService.IsRunning ? $"Timer stoppen: {_timerService.ActiveLabel}" : "Kein Timer aktiv",
                    Subtitle = "Enter beendet den laufenden Timer",
                    Badge = "Timer",
                    Glyph = "■",
                    Kind = SearchResultKind.Timer,
                    TargetPath = "timer:stop",
                    Score = 20000
                });
                return results;
            }

            if (QuickTimerService.TryParseTimerArgs(args, out var dur, out var label))
            {
                string lbl = string.IsNullOrEmpty(label) ? "Timer" : label;
                results.Add(new SearchResultItem
                {
                    Title = $"Timer starten: {QuickTimerService.FormatRemaining(dur)}",
                    Subtitle = $"{lbl}  •  Enter startet den Countdown",
                    Badge = "Timer",
                    Glyph = "⏱",
                    Kind = SearchResultKind.Timer,
                    TargetPath = $"timer:start:{(int)Math.Ceiling(dur.TotalSeconds)}|{lbl}",
                    Score = 20000
                });
                return results;
            }

            if (_timerService.IsRunning)
            {
                results.Add(new SearchResultItem
                {
                    Title = $"Läuft: {QuickTimerService.FormatRemaining(_timerService.Remaining)} ({_timerService.ActiveLabel})",
                    Subtitle = "Enter stoppt diesen Timer",
                    Badge = "Aktiv",
                    Glyph = "⏱",
                    Kind = SearchResultKind.Timer,
                    TargetPath = "timer:stop",
                    Score = 19500
                });
            }

            results.Add(new SearchResultItem
            {
                Title = "Beispiel: /timer 5m Tee  •  /timer 30s  •  /timer 1h15m",
                Subtitle = "Nutze s / m / h oder eine Zahl in Minuten",
                Badge = "Timer",
                Glyph = "⏱",
                Kind = SearchResultKind.Timer,
                TargetPath = string.Empty,
                Score = 100
            });
            return results;
        }

        // 2d. Quick Notes (/note, /notes)
        if (config.EnableNotesAndTimer && _notesService != null &&
            (query.Equals("/note", StringComparison.OrdinalIgnoreCase) ||
             query.StartsWith("/note ", StringComparison.OrdinalIgnoreCase) ||
             query.Equals("/notes", StringComparison.OrdinalIgnoreCase) ||
             query.StartsWith("/notes ", StringComparison.OrdinalIgnoreCase)))
        {
            bool isAddCommand = query.StartsWith("/note ", StringComparison.OrdinalIgnoreCase);
            string arg = isAddCommand ? query[6..].Trim() : (query.Length > 6 ? query[6..].Trim() : string.Empty);

            if (isAddCommand && !string.IsNullOrEmpty(arg))
            {
                results.Add(new SearchResultItem
                {
                    Title = $"Notiz speichern: „{arg}“",
                    Subtitle = "Enter speichert lokal in notes.json",
                    Badge = "Notiz +",
                    Glyph = "✎",
                    Kind = SearchResultKind.Note,
                    TargetPath = $"note:add:{arg}",
                    Score = 20000
                });
                return results;
            }

            var notes = _notesService.GetAll();
            if (!string.IsNullOrEmpty(arg))
                notes = notes.Where(n => n.Text.Contains(arg, StringComparison.OrdinalIgnoreCase)).ToList();

            foreach (var note in notes.Take(15))
            {
                string preview = note.Text.Replace("\r\n", " ").Replace('\n', ' ');
                if (preview.Length > 72) preview = preview[..72] + "…";
                results.Add(new SearchResultItem
                {
                    Id = note.Id,
                    Title = preview,
                    Subtitle = $"{FormatRelativeTime(note.CreatedUtc)}  •  Enter kopiert  •  Strg+Enter löscht",
                    Badge = "Notiz",
                    Glyph = "✎",
                    Kind = SearchResultKind.Note,
                    TargetPath = $"note:item:{note.Id}|{note.Text}",
                    Score = 19000
                });
            }

            if (results.Count == 0)
            {
                results.Add(new SearchResultItem
                {
                    Title = "Keine Notizen gespeichert",
                    Subtitle = "Tippe /note Text ein, um eine schnelle Notiz zu speichern",
                    Badge = "Notiz",
                    Glyph = "✎",
                    Kind = SearchResultKind.Note,
                    TargetPath = string.Empty,
                    Score = 1
                });
            }
            return results;
        }

        // 2e. Custom Shortcuts (/sc)
        if (config.EnableShortcuts && _shortcutsService != null &&
            (query.Equals("/sc", StringComparison.OrdinalIgnoreCase) ||
             query.StartsWith("/sc ", StringComparison.OrdinalIgnoreCase)))
        {
            string arg = query.Length > 3 ? query[3..].Trim() : string.Empty;

            if (arg.StartsWith("add ", StringComparison.OrdinalIgnoreCase))
            {
                var parts = arg[4..].Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2)
                {
                    results.Add(new SearchResultItem
                    {
                        Title = $"Shortcut speichern: {parts[0]} → {parts[1]}",
                        Subtitle = "Enter speichert den eigenen Shortcut",
                        Badge = "Shortcut +",
                        Glyph = "⌘",
                        Kind = SearchResultKind.Shortcut,
                        TargetPath = $"sc:add:{parts[0]}|{parts[1]}",
                        Score = 20000
                    });
                    return results;
                }
            }

            if (arg.StartsWith("del ", StringComparison.OrdinalIgnoreCase))
            {
                string trig = arg[4..].Trim();
                results.Add(new SearchResultItem
                {
                    Title = $"Shortcut löschen: {trig}",
                    Subtitle = "Enter entfernt diesen Shortcut",
                    Badge = "Shortcut −",
                    Glyph = "⌫",
                    Kind = SearchResultKind.Shortcut,
                    TargetPath = $"sc:del:{trig}",
                    Score = 20000
                });
                return results;
            }

            foreach (var sc in _shortcutsService.GetAll())
            {
                results.Add(new SearchResultItem
                {
                    Title = sc.Trigger,
                    Subtitle = $"{sc.Target}  •  Enter startet/kopiert  •  Strg+Enter löscht",
                    Badge = "Shortcut",
                    Glyph = "⌘",
                    Kind = SearchResultKind.Shortcut,
                    TargetPath = $"sc:run:{sc.Trigger}|{sc.Target}",
                    Score = 19000
                });
            }

            results.Add(new SearchResultItem
            {
                Title = "Neu: /sc add yt https://youtube.com",
                Subtitle = "Enter öffnet shortcuts.json zum direkten Bearbeiten",
                Badge = "Shortcut",
                Glyph = "⌘",
                Kind = SearchResultKind.Shortcut,
                TargetPath = "sc:open",
                Score = 100
            });
            return results;
        }

        // 2e2. Theme presets (/theme)
        if (_themePresetService != null &&
            (query.Equals("/theme", StringComparison.OrdinalIgnoreCase) ||
             query.StartsWith("/theme ", StringComparison.OrdinalIgnoreCase)))
        {
            string arg = query.Length > 6 ? query[6..].Trim() : string.Empty;

            if (arg.Equals("export", StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new SearchResultItem
                {
                    Title = LocalizationService.IsEnglish ? "Export Theme Share Code" : "Theme-Share-Code exportieren",
                    Subtitle = LocalizationService.IsEnglish ? "Copies sf-theme:... code to clipboard" : "Kopiert sf-theme:... Code in die Zwischenablage",
                    Badge = "Theme",
                    Glyph = "◈",
                    Kind = SearchResultKind.ThemePreset,
                    TargetPath = "theme:export",
                    Score = 20000
                });
                return results;
            }

            if (arg.Equals("import", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("import ", StringComparison.OrdinalIgnoreCase))
            {
                string code = arg.Length > 6 ? arg[6..].Trim() : string.Empty;
                results.Add(new SearchResultItem
                {
                    Title = string.IsNullOrEmpty(code)
                        ? (LocalizationService.IsEnglish ? "Import Theme from Clipboard" : "Theme aus Zwischenablage importieren")
                        : (LocalizationService.IsEnglish ? "Import Theme Share Code" : "Theme-Share-Code importieren"),
                    Subtitle = string.IsNullOrEmpty(code)
                        ? (LocalizationService.IsEnglish ? "Reads sf-theme:... from clipboard and applies it" : "Liest sf-theme:... aus der Zwischenablage und wendet es an")
                        : code[..Math.Min(64, code.Length)],
                    Badge = "Theme",
                    Glyph = "◈",
                    Kind = SearchResultKind.ThemePreset,
                    TargetPath = $"theme:import:{code}",
                    Score = 20000
                });
                return results;
            }

            var presets = _themePresetService.GetAllPresets();
            if (!string.IsNullOrEmpty(arg))
                presets = presets.Where(p => p.Name.Contains(arg, StringComparison.OrdinalIgnoreCase)).ToList();

            foreach (var p in presets)
            {
                results.Add(new SearchResultItem
                {
                    Id = $"theme:{p.Name}",
                    Title = p.Name,
                    Subtitle = $"{p.Theme}  •  Blur {(int)p.BlurRadius} px  •  Tint {(int)Math.Round(p.GlassOpacity * 100)}%" +
                               (string.IsNullOrWhiteSpace(p.CustomTintHex) ? string.Empty : $"  •  {p.CustomTintHex}"),
                    Badge = "Theme",
                    Glyph = "◈",
                    Kind = SearchResultKind.ThemePreset,
                    TargetPath = $"theme:apply:{p.Name}",
                    Score = 19000
                });
            }

            results.Add(new SearchResultItem
            {
                Title = LocalizationService.IsEnglish ? "Copy Share Code (/theme export)" : "Share-Code kopieren (/theme export)",
                Subtitle = LocalizationService.IsEnglish ? "Share your current glass look as a short code" : "Aktuelles Glas-Design als kurzen Code teilen",
                Badge = "Theme",
                Glyph = "↗",
                Kind = SearchResultKind.ThemePreset,
                TargetPath = "theme:export",
                Score = 200
            });
            return results;
        }

        // 2e3. Slash plugins (/plugins + custom /triggers)
        if (config.EnablePlugins && _pluginService != null)
        {
            if (query.Equals("/plugins", StringComparison.OrdinalIgnoreCase) ||
                query.Equals("/plugin", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var pl in _pluginService.GetEnabledPlugins())
                {
                    results.Add(new SearchResultItem
                    {
                        Id = $"plugininfo:{pl.Id}",
                        Title = $"{pl.Trigger}  —  {pl.Name}",
                        Subtitle = string.IsNullOrWhiteSpace(pl.Description) ? pl.ActionType : pl.Description,
                        Badge = pl.Badge,
                        Glyph = pl.Glyph,
                        Kind = SearchResultKind.Plugin,
                        TargetPath = $"plugin:fill:{pl.Trigger} ",
                        Score = 19000
                    });
                }

                results.Add(new SearchResultItem
                {
                    Title = LocalizationService.IsEnglish ? "Open Plugins Folder" : "Plugins-Ordner öffnen",
                    Subtitle = _pluginService.PluginsDirectory,
                    Badge = "Plugin",
                    Glyph = "▤",
                    Kind = SearchResultKind.Plugin,
                    TargetPath = "plugin:openfolder",
                    Score = 100
                });
                return results;
            }

            if (query.StartsWith('/'))
            {
                var pluginMatches = _pluginService.Match(query);
                if (pluginMatches.Count > 0)
                    return pluginMatches;
            }
        }

        // 2f. Match user's custom shortcuts directly in normal search
        if (config.EnableShortcuts && _shortcutsService != null)
        {
            foreach (var sc in _shortcutsService.GetAll())
            {
                if (sc.Trigger.Equals(query, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new SearchResultItem
                    {
                        Title = sc.Trigger,
                        Subtitle = $"Shortcut → {sc.Target}",
                        Badge = "Shortcut",
                        Glyph = "⌘",
                        Kind = SearchResultKind.Shortcut,
                        TargetPath = $"sc:run:{sc.Trigger}|{sc.Target}",
                        Score = 18500
                    });
                }
                else if (sc.Trigger.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new SearchResultItem
                    {
                        Title = sc.Trigger,
                        Subtitle = $"Shortcut → {sc.Target}",
                        Badge = "Shortcut",
                        Glyph = "⌘",
                        Kind = SearchResultKind.Shortcut,
                        TargetPath = $"sc:run:{sc.Trigger}|{sc.Target}",
                        Score = 12000
                    });
                }
            }
        }

        // 3. Live Calculator & Unit Converter
        if (config.EnableCalculator && MathEvaluator.TryEvaluate(query, out string calcValue, out string calcLabel))
        {
            results.Add(new SearchResultItem
            {
                Title = calcValue,
                Subtitle = $"{calcLabel}  •  Enter kopiert in die Zwischenablage",
                Badge = "Rechner",
                Glyph = "=",
                Kind = SearchResultKind.Calculator,
                TargetPath = calcValue,
                IsCalculatorHero = true,
                Score = 15000
            });
        }

        var lower = query.ToLowerInvariant();
        List<SearchResultItem> appsSnap;
        List<SearchResultItem> filesSnap;
        List<SearchResultItem> profilesSnap;

        lock (_lock)
        {
            appsSnap = _apps;
            filesSnap = _files;
            profilesSnap = _displayProfiles;
        }

        // 4. DisplayFlow profiles
        if (config.EnableDisplayFlow)
        {
            foreach (var p in profilesSnap)
            {
                int score = ScoreMatch(p.Title, p.Subtitle, lower, baseBoost: 720);
                if (lower.Contains("display") || lower.Contains("monitor") || lower.Contains("profil"))
                    score = Math.Max(score, 520);
                if (score > 0)
                {
                    score += Math.Min(250, _configService.GetLaunchCount(p.Id) * 30);
                    results.Add(CloneWithScore(p, score));
                }
            }
        }

        // 5. Apps & Programs
        if (config.SearchApps)
        {
            foreach (var a in appsSnap)
            {
                int score = ScoreMatch(a.Title, a.Subtitle, lower, baseBoost: 600);
                if (score > 0)
                {
                    score += _configService.GetFrecencyBoost(a.TargetPath);
                    if (a.InstalledUtc.HasValue && (DateTime.UtcNow - a.InstalledUtc.Value).TotalDays <= 14)
                        score += 90;
                    results.Add(CloneWithScore(a, score));
                }
            }
        }

        // 6. System Commands
        if (config.EnableSystemCommands)
        {
            foreach (var cmd in GetSystemCommands())
            {
                int score = ScoreMatch(cmd.Title, cmd.Subtitle, lower, baseBoost: 450);
                if (score > 0)
                {
                    score += Math.Min(200, _configService.GetLaunchCount(cmd.TargetPath) * 25);
                    results.Add(CloneWithScore(cmd, score));
                }
            }
        }

        // 6b. Global Clipboard Search (recent copied text & images)
        if (config.EnableClipboardHistory && config.EnableGlobalClipboardSearch && _clipboardService != null && lower.Length >= 2)
        {
            int clipAdded = 0;
            bool wantsImage = lower.Contains("bild") || lower.Contains("image") || lower.Contains("screenshot") || lower.Contains("clip") || lower.Contains("png");
            foreach (var entry in _clipboardService.GetEntries())
            {
                if (entry.EntryKind == "image" && wantsImage && !string.IsNullOrWhiteSpace(entry.ImagePath) && File.Exists(entry.ImagePath))
                {
                    results.Add(new SearchResultItem
                    {
                        Id = $"gclipimg:{entry.ImageHash ?? entry.CopiedUtc.Ticks.ToString()}",
                        Title = LocalizationService.IsEnglish
                            ? $"Image ({entry.ImageWidth}×{entry.ImageHeight})"
                            : $"Bild ({entry.ImageWidth}×{entry.ImageHeight})",
                        Subtitle = LocalizationService.IsEnglish
                            ? $"Clipboard • {FormatRelativeTime(entry.CopiedUtc)}"
                            : $"Clipboard • {FormatRelativeTime(entry.CopiedUtc)}",
                        Badge = LocalizationService.IsEnglish ? "Image" : "Bild",
                        Glyph = "▣",
                        Kind = SearchResultKind.Clipboard,
                        TargetPath = $"clip:image:{entry.ImagePath}",
                        PreviewImagePath = entry.ImagePath,
                        Icon = ClipboardHistoryService.LoadThumbnail(entry.ImagePath, 48),
                        Score = 340
                    });
                    if (++clipAdded >= 3) break;
                }
                else if (entry.EntryKind == "text" && entry.Text.Contains(lower, StringComparison.OrdinalIgnoreCase))
                {
                    string singleLine = entry.Text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
                    if (singleLine.Length > 68) singleLine = singleLine[..68] + "…";
                    results.Add(new SearchResultItem
                    {
                        Id = $"gclip:{entry.CopiedUtc.Ticks}",
                        Title = singleLine,
                        Subtitle = $"Clipboard • {FormatRelativeTime(entry.CopiedUtc)}",
                        Badge = "Clipboard",
                        Glyph = "⎘",
                        Kind = SearchResultKind.Clipboard,
                        TargetPath = entry.Text,
                        Score = 340
                    });
                    if (++clipAdded >= 3) break;
                }
            }
        }

        // 7. Files & Folders — use Everything's instant MFT index (100% of C:\ + D:\ in < 5 ms!)
        //    Automatically falls back to SearchFlow's local index if Everything isn't running.
        if (config.SearchFiles && lower.Length >= 2)
        {
            List<EverythingHit>? evHits = config.SearchWholeComputer
                ? _everything.Query(query, maxResults: 30, timeoutMs: 140)
                : null;

            if (evHits != null)
            {
                foreach (var h in evHits)
                {
                    var ext = h.IsFolder ? "Ordner" : Path.GetExtension(h.Name).TrimStart('.').ToUpperInvariant();
                    int score = ScoreMatch(h.Name, h.Directory, lower, baseBoost: 240);
                    if (score <= 0) score = 200;
                    score += Math.Min(120, _configService.GetLaunchCount(h.FullPath) * 20);
                    results.Add(new SearchResultItem
                    {
                        Id = (h.IsFolder ? "dir:" : "file:") + h.FullPath,
                        Title = h.Name,
                        Subtitle = h.Directory,
                        Badge = string.IsNullOrEmpty(ext) ? "Datei" : ext,
                        Glyph = h.IsFolder ? "▤" : "▪",
                        Kind = h.IsFolder ? SearchResultKind.Folder : SearchResultKind.File,
                        TargetPath = h.FullPath,
                        Score = score
                    });
                }
            }
            else
            {
                int added = 0;
                foreach (var f in filesSnap)
                {
                    int score = ScoreMatch(f.Title, f.Subtitle, lower, baseBoost: 140);
                    if (score > 0)
                    {
                        score += Math.Min(120, _configService.GetLaunchCount(f.TargetPath) * 20);
                        results.Add(CloneWithScore(f, score));
                        if (++added >= 80) break;
                    }
                }
            }
        }

        var top = results
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.Title.Length)
            .Take(maxResults)
            .ToList();

        // Lazy icon extraction for top visible rows only
        foreach (var item in top)
        {
            if (item.Icon == null &&
                item.Kind is SearchResultKind.App or SearchResultKind.File or SearchResultKind.Folder &&
                !string.IsNullOrEmpty(item.TargetPath))
            {
                item.Icon = GetOrExtractIcon(item.TargetPath, item.Kind == SearchResultKind.Folder);
            }
        }

        // Subtle Google fallback if few matches
        if (top.Count < 4)
        {
            top.Add(new SearchResultItem
            {
                Title = $"Auf Google suchen: „{query}“",
                Subtitle = "Tipp: /google oder /yt voranstellen",
                Badge = "Web",
                Glyph = "⌕",
                Kind = SearchResultKind.WebSearch,
                TargetPath = $"https://www.google.com/search?q={Uri.EscapeDataString(query)}",
                Score = 1
            });
        }

        return top;
    }

    private static string FormatRelativeTime(DateTime utc)
    {
        var age = DateTime.UtcNow - utc;
        if (age.TotalSeconds < 60) return "gerade eben";
        if (age.TotalMinutes < 60) return $"vor {(int)age.TotalMinutes} Min.";
        if (age.TotalHours < 24) return $"vor {(int)age.TotalHours} Std.";
        return utc.ToLocalTime().ToString("dd.MM. HH:mm");
    }

    private static int ScoreMatch(string title, string subtitle, string lowerQuery, int baseBoost)
    {
        var t = title.ToLowerInvariant();
        if (t == lowerQuery) return baseBoost + 1200;
        if (t.StartsWith(lowerQuery, StringComparison.Ordinal)) return baseBoost + 900;

        // Word-start match
        if (t.Contains(" " + lowerQuery, StringComparison.Ordinal) ||
            t.Contains("-" + lowerQuery, StringComparison.Ordinal) ||
            t.Contains("_" + lowerQuery, StringComparison.Ordinal) ||
            t.Contains(": " + lowerQuery, StringComparison.Ordinal))
        {
            return baseBoost + 650;
        }

        // Acronym match (e.g. "vsc" -> "Visual Studio Code", "fmm" -> "FIFA Mod Manager", "df" -> "DisplayFlow")
        if (lowerQuery.Length >= 2 && lowerQuery.Length <= 6 && lowerQuery.All(char.IsLetterOrDigit))
        {
            string acronym = BuildAcronym(title);
            if (acronym.StartsWith(lowerQuery, StringComparison.OrdinalIgnoreCase))
                return baseBoost + 540;
        }

        if (t.Contains(lowerQuery, StringComparison.Ordinal))
            return baseBoost + 340;

        // Subsequence fuzzy match for short queries on title
        if (lowerQuery.Length >= 3 && IsSubsequence(lowerQuery, t))
            return baseBoost + 180;

        if (subtitle.Contains(lowerQuery, StringComparison.OrdinalIgnoreCase))
            return baseBoost + 90;

        return 0;
    }

    private static string BuildAcronym(string text)
    {
        var chars = new List<char>();
        bool newWord = true;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is ' ' or '-' or '_' or '.' or ':' or '(' or ')')
            {
                newWord = true;
                continue;
            }
            if (newWord || (i > 0 && char.IsUpper(c) && char.IsLower(text[i - 1])))
            {
                chars.Add(char.ToLowerInvariant(c));
                newWord = false;
            }
        }
        return new string(chars.ToArray());
    }

    private static bool IsSubsequence(string needle, string haystack)
    {
        int ni = 0;
        for (int hi = 0; hi < haystack.Length && ni < needle.Length; hi++)
        {
            if (haystack[hi] == needle[ni]) ni++;
        }
        return ni == needle.Length;
    }

    private static SearchResultItem CloneWithScore(SearchResultItem src, int score) => new()
    {
        Id = src.Id,
        Title = src.Title,
        Subtitle = src.Subtitle,
        Badge = src.Badge,
        Kind = src.Kind,
        TargetPath = src.TargetPath,
        Arguments = src.Arguments,
        Icon = src.Icon,
        Glyph = src.Glyph,
        Score = score,
        IsCalculatorHero = src.IsCalculatorHero
    };

    private static List<SearchResultItem> IndexApps()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<SearchResultItem>();

        string[] roots =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        ];

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
                {
                    var ext = Path.GetExtension(file);
                    if (!ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var name = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrWhiteSpace(name) ||
                        name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Deinstall", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!seen.Add(name))
                        continue;

                    DateTime? createdUtc = null;
                    try { createdUtc = File.GetCreationTimeUtc(file); } catch { }

                    list.Add(new SearchResultItem
                    {
                        Id = $"app:{file}",
                        Title = name,
                        Subtitle = ext.Equals(".url", StringComparison.OrdinalIgnoreCase) ? "Spiel / Web-App" : "Programm",
                        Badge = "App",
                        Glyph = "◆",
                        Kind = SearchResultKind.App,
                        TargetPath = file,
                        InstalledUtc = createdUtc
                    });
                }
            }
            catch
            {
                // Skip protected folders
            }
        }

        // Also index ALL installed Steam games & tools directly from libraryfolders.vdf + appmanifest_*.acf
        IndexSteamGames(seen, list);

        return list;
    }

    private static void IndexSteamGames(HashSet<string> seen, List<SearchResultItem> list)
    {
        try
        {
            string steamRoot = @"C:\Program Files (x86)\Steam";
            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(steamRoot))
                libraries.Add(steamRoot);

            string vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                foreach (var line in File.ReadLines(vdfPath))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(line, @"""path""\s+""([^""]+)""");
                    if (m.Success)
                    {
                        var libPath = m.Groups[1].Value.Replace(@"\\", @"\");
                        if (Directory.Exists(libPath))
                            libraries.Add(libPath);
                    }
                }
            }

            foreach (var lib in libraries)
            {
                string steamApps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(steamApps)) continue;

                foreach (var acf in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
                {
                    try
                    {
                        string content = File.ReadAllText(acf);
                        var idMatch = System.Text.RegularExpressions.Regex.Match(content, @"""appid""\s+""(\d+)""");
                        var nameMatch = System.Text.RegularExpressions.Regex.Match(content, @"""name""\s+""([^""]+)""");
                        if (!idMatch.Success || !nameMatch.Success) continue;

                        string appId = idMatch.Groups[1].Value;
                        string name = nameMatch.Groups[1].Value.Trim();
                        if (string.IsNullOrWhiteSpace(name) ||
                            name.Contains("Steamworks", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("Proton ", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (!seen.Add(name))
                            continue;

                        DateTime? createdUtc = null;
                        try { createdUtc = File.GetCreationTimeUtc(acf); } catch { }

                        list.Add(new SearchResultItem
                        {
                            Id = $"steam:{appId}",
                            Title = name,
                            Subtitle = "Steam-Bibliothek",
                            Badge = "Steam",
                            Glyph = "▶",
                            Kind = SearchResultKind.App,
                            TargetPath = $"steam://rungameid/{appId}",
                            InstalledUtc = createdUtc
                        });
                    }
                    catch { }
                }
            }
        }
        catch { }
    }

    private static List<SearchResultItem> IndexFiles(List<string> extraFolders, bool wholeComputer)
    {
        var list = new List<SearchResultItem>();
        int maxFiles = wholeComputer ? 180000 : 30000;
        int maxDepth = wholeComputer ? 6 : 5;

        var roots = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
        };

        if (wholeComputer)
        {
            // Include user profile root + AppData top levels + ALL fixed drives (C:\, D:\, ...)
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType == DriveType.Fixed && d.IsReady)
                        roots.Add(d.RootDirectory.FullName);
                }
                catch { }
            }
        }

        roots.AddRange(extraFolders.Where(f => !string.IsNullOrWhiteSpace(f)));

        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var enumOpts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root) || !seenDirs.Add(root))
                continue;

            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((root, 0));

            while (stack.Count > 0 && list.Count < maxFiles)
            {
                var (current, depth) = stack.Pop();
                if (depth > maxDepth) continue;

                try
                {
                    foreach (var subDir in Directory.EnumerateDirectories(current, "*", enumOpts))
                    {
                        var dirName = Path.GetFileName(subDir);
                        if (string.IsNullOrWhiteSpace(dirName) || SkipFolders.Contains(dirName) || dirName.StartsWith('.'))
                            continue;
                        if (current.Equals(@"C:\Windows", StringComparison.OrdinalIgnoreCase))
                            continue;

                        list.Add(new SearchResultItem
                        {
                            Id = $"dir:{subDir}",
                            Title = dirName,
                            Subtitle = subDir,
                            Badge = "Ordner",
                            Glyph = "▤",
                            Kind = SearchResultKind.Folder,
                            TargetPath = subDir
                        });

                        if (seenDirs.Add(subDir))
                            stack.Push((subDir, depth + 1));
                        if (list.Count >= maxFiles) break;
                    }

                    foreach (var file in Directory.EnumerateFiles(current, "*", enumOpts))
                    {
                        var name = Path.GetFileName(file);
                        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.StartsWith('.'))
                            continue;

                        var ext = Path.GetExtension(file).TrimStart('.').ToUpperInvariant();
                        list.Add(new SearchResultItem
                        {
                            Id = $"file:{file}",
                            Title = name,
                            Subtitle = Path.GetDirectoryName(file) ?? file,
                            Badge = string.IsNullOrEmpty(ext) ? "Datei" : ext,
                            Glyph = "▪",
                            Kind = SearchResultKind.File,
                            TargetPath = file
                        });
                        if (list.Count >= maxFiles) break;
                    }
                }
                catch
                {
                    // Skip inaccessible folders
                }
            }
        }

        return list;
    }

    private static List<SearchResultItem> IndexDisplayFlowProfiles()
    {
        var list = new List<SearchResultItem>();
        var cfgPath = DisplayFlowLocator.ConfigFilePath;
        var exePath = DisplayFlowLocator.FindExecutable();

        if (!File.Exists(cfgPath) || string.IsNullOrWhiteSpace(exePath))
            return list;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath));
            if (doc.RootElement.TryGetProperty("profiles", out var profiles))
            {
                foreach (var p in profiles.EnumerateArray())
                {
                    var id = p.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                    var name = p.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var desc = p.TryGetProperty("description", out var d) ? d.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    list.Add(new SearchResultItem
                    {
                        Id = $"df:{id ?? name}",
                        Title = $"DisplayFlow: {name}",
                        Subtitle = string.IsNullOrWhiteSpace(desc) ? "Direkt umschalten" : desc,
                        Badge = "Profil",
                        Glyph = "▭",
                        Kind = SearchResultKind.DisplayProfile,
                        TargetPath = exePath,
                        Arguments = $"--apply-profile=\"{id ?? name}\""
                    });
                }
            }
        }
        catch
        {
            // Ignore malformed DisplayFlow config
        }

        return list;
    }

    private static IEnumerable<SearchResultItem> GetSystemCommands()
    {
        yield return new SearchResultItem { Id = "cmd:settings", Title = "Einstellungen", Subtitle = "Windows-Einstellungen öffnen (Settings)", Badge = "System", Glyph = "⚙", Kind = SearchResultKind.Command, TargetPath = "ms-settings:" };
        yield return new SearchResultItem { Id = "cmd:taskmgr", Title = "Task-Manager", Subtitle = "Laufende Prozesse verwalten", Badge = "System", Glyph = "▤", Kind = SearchResultKind.Command, TargetPath = "taskmgr.exe" };
        yield return new SearchResultItem { Id = "cmd:lock", Title = "Sperren", Subtitle = "Computer sperren", Badge = "System", Glyph = "⊘", Kind = SearchResultKind.Command, TargetPath = "cmd:lock" };
        yield return new SearchResultItem { Id = "cmd:emptybin", Title = "Papierkorb leeren", Subtitle = "Alle Dateien im Papierkorb löschen", Badge = "System", Glyph = "⌫", Kind = SearchResultKind.Command, TargetPath = "cmd:emptybin" };
        yield return new SearchResultItem { Id = "cmd:restart", Title = "Neu starten", Subtitle = "PC neu starten", Badge = "System", Glyph = "↻", Kind = SearchResultKind.Command, TargetPath = "cmd:restart" };
        yield return new SearchResultItem { Id = "cmd:shutdown", Title = "Herunterfahren", Subtitle = "PC ausschalten", Badge = "System", Glyph = "⏻", Kind = SearchResultKind.Command, TargetPath = "cmd:shutdown" };
        yield return new SearchResultItem { Id = "cmd:explorer", Title = "Explorer", Subtitle = "Datei-Explorer öffnen", Badge = "System", Glyph = "▤", Kind = SearchResultKind.Command, TargetPath = "explorer.exe" };

        // Comprehensive Windows 11 Settings pages (ms-settings:) with German & English keywords
        (string Title, string Sub, string Uri)[] winSettings =
        [
            // System
            ("Bildschirm", "System • Auflösung, Hz, Skalierung, HDR, Display, Monitor", "ms-settings:display"),
            ("Nachtmodus", "System • Blaulichtfilter, Night Light, Bildschirm", "ms-settings:nightlight"),
            ("Sound & Audio", "System • Lautsprecher, Mikrofon, Ausgabe, Eingabe, Ton, Volume", "ms-settings:sound"),
            ("Lautstärkemixer", "System • App-Lautstärke, Volume Mixer, Sound", "ms-settings:apps-volume"),
            ("Benachrichtigungen", "System • Notifications, Fokus, Nicht stören", "ms-settings:notifications"),
            ("Energie & Akku", "System • Energiesparmodus, Standby, Power, Sleep, Battery", "ms-settings:powersleep"),
            ("Speicher", "System • Festplatte, Speicherplatz, Storage, Aufräumen", "ms-settings:storagesense"),
            ("Multitasking", "System • Fenster andocken, Snap, Alt+Tab, Virtuelle Desktops", "ms-settings:multitasking"),
            ("Zwischenablage", "System • Clipboard-Verlauf, Synchronisieren", "ms-settings:clipboard"),
            ("Systeminfo", "System • Info, About, RAM, CPU, Windows-Version, PC-Name", "ms-settings:about"),
            ("Wiederherstellung", "System • Recovery, Zurücksetzen, Reset", "ms-settings:recovery"),

            // Bluetooth & Geräte
            ("Bluetooth & Geräte", "Geräte • Koppeln, Kopfhörer, Controller, Devices", "ms-settings:bluetooth"),
            ("Drucker & Scanner", "Geräte • Printer, Drucken", "ms-settings:printers"),
            ("Maus", "Geräte • Zeigergeschwindigkeit, Mouse, Cursor, Scrollen", "ms-settings:mousetouchpad"),
            ("Tastatur", "Geräte • Keyboard, Eingabe, Tasten", "ms-settings:typing"),
            ("USB", "Geräte • USB-Einstellungen, Benachrichtigungen", "ms-settings:usb"),

            // Netzwerk & Internet
            ("Netzwerk & Internet", "Netzwerk • Verbindung, Network, Ethernet, LAN", "ms-settings:network-status"),
            ("WLAN", "Netzwerk • Wi-Fi, Drahtlos, Hotspot", "ms-settings:network-wifi"),
            ("Ethernet", "Netzwerk • Kabel, LAN, IP, DNS", "ms-settings:network-ethernet"),
            ("VPN", "Netzwerk • Virtual Private Network, Verbindung", "ms-settings:network-vpn"),
            ("Proxy", "Netzwerk • Proxyserver, Internet", "ms-settings:network-proxy"),
            ("Flugzeugmodus", "Netzwerk • Airplane Mode", "ms-settings:network-airplanemode"),
            ("Mobile Hotspot", "Netzwerk • WLAN teilen, Tethering", "ms-settings:network-mobilehotspot"),

            // Personalisierung
            ("Personalisierung", "Design • Personalization, Hintergrund, Optik", "ms-settings:personalization"),
            ("Hintergrundbild", "Personalisierung • Wallpaper, Background, Desktop-Bild", "ms-settings:personalization-background"),
            ("Farben & Dark Mode", "Personalisierung • Dunkelmodus, Hellmodus, Colors, Akzentfarbe, Theme", "ms-settings:colors"),
            ("Designs / Themes", "Personalisierung • Themes, Optik", "ms-settings:themes"),
            ("Sperrbildschirm", "Personalisierung • Lockscreen", "ms-settings:lockscreen"),
            ("Schriftarten", "Personalisierung • Fonts, Typografie", "ms-settings:fonts"),
            ("Startmenü", "Personalisierung • Start, Ordner, Empfehlungen", "ms-settings:personalization-start"),
            ("Taskleiste", "Personalisierung • Taskbar, Uhr, Infobereich, Verhalten", "ms-settings:taskbar"),

            // Apps
            ("Installierte Apps", "Apps • Programme deinstallieren, Apps & Features, Uninstall", "ms-settings:appsfeatures"),
            ("Standard-Apps", "Apps • Default Apps, Browser, Dateizuordnung", "ms-settings:defaultapps"),
            ("Autostart-Apps", "Apps • Startup, Beim Windows-Start ausführen", "ms-settings:startupapps"),
            ("Optionale Features", "Apps • Windows-Funktionen, Optional Features", "ms-settings:optionalfeatures"),

            // Konten
            ("Benutzerkonten", "Konten • Account, Profil, Microsoft-Konto, Your Info", "ms-settings:yourinfo"),
            ("Anmeldeoptionen", "Konten • PIN, Windows Hello, Passwort, Sign-in", "ms-settings:signinoptions"),
            ("E-Mail & Konten", "Konten • Accounts, Mail", "ms-settings:emailandaccounts"),

            // Zeit & Sprache
            ("Datum & Uhrzeit", "Zeit & Sprache • Date & Time, Zeitzone, Synchronisieren", "ms-settings:dateandtime"),
            ("Sprache & Region", "Zeit & Sprache • Language, Region, Tastaturlayout, Deutsch, Englisch", "ms-settings:regionlanguage"),

            // Spielen
            ("Game Mode / Spielmodus", "Spielen • Gaming, Performance, FPS", "ms-settings:gaming-gamemode"),
            ("Xbox Game Bar", "Spielen • Game Bar, Overlay, Aufzeichnung", "ms-settings:gaming-gamebar"),
            ("Aufzeichnungen / Captures", "Spielen • Clips, Screenshots, Captures", "ms-settings:gaming-gamedvr"),

            // Barrierefreiheit
            ("Barrierefreiheit", "Bedienungshilfen • Accessibility, Schriftgröße, Kontrast", "ms-settings:easeofaccess-display"),
            ("Textgröße", "Barrierefreiheit • Schrift größer machen, Skalierung, Text Size", "ms-settings:easeofaccess-display"),
            ("Bildschirmlupe", "Barrierefreiheit • Magnifier, Zoom", "ms-settings:easeofaccess-magnifier"),

            // Datenschutz & Sicherheit
            ("Datenschutz & Sicherheit", "Sicherheit • Privacy, Berechtigungen", "ms-settings:privacy"),
            ("Windows-Sicherheit", "Sicherheit • Defender, Firewall, Virenschutz, Security", "ms-settings:windowsdefender"),
            ("Mikrofon-Berechtigungen", "Datenschutz • Microphone Privacy, Zugriff", "ms-settings:privacy-microphone"),
            ("Kamera-Berechtigungen", "Datenschutz • Camera Privacy, Webcam", "ms-settings:privacy-webcam"),
            ("Standort", "Datenschutz • Location, GPS", "ms-settings:privacy-location"),
            ("Entwickleroptionen", "System • Developer Mode, For Developers, Entwickler", "ms-settings:developers"),

            // Windows Update
            ("Windows Update", "Update • Aktualisierungen, Nach Updates suchen, Version", "ms-settings:windowsupdate"),
            ("Update-Verlauf", "Update • History, Installierte Updates", "ms-settings:windowsupdate-history"),

            // Klassische Tools
            ("Systemsteuerung", "System • Control Panel, Klassische Einstellungen", "control.exe"),
            ("Geräte-Manager", "System • Device Manager, Treiber, Hardware", "devmgmt.msc"),
            ("Datenträgerverwaltung", "System • Disk Management, Partitionen, SSD", "diskmgmt.msc"),
            ("Dienste", "System • Services, Hintergrunddienste", "services.msc"),
            ("Registrierung", "System • Registry Editor, Regedit", "regedit.exe"),
            ("Eingabeaufforderung", "System • CMD, Terminal, Konsole", "cmd.exe"),
            ("PowerShell", "System • Terminal, Shell", "powershell.exe")
        ];

        foreach (var (title, sub, uri) in winSettings)
        {
            yield return new SearchResultItem
            {
                Id = $"winset:{uri}",
                Title = title,
                Subtitle = sub,
                Badge = "Einstellung",
                Glyph = "⚙",
                Kind = SearchResultKind.Command,
                TargetPath = uri
            };
        }
    }

    private ImageSource? GetOrExtractIcon(string path, bool isFolder)
    {
        return _iconCache.GetOrAdd(path, p =>
        {
            try
            {
                uint flags = ShellInterop.SHGFI_ICON | ShellInterop.SHGFI_LARGEICON;
                uint attrs = isFolder ? ShellInterop.FILE_ATTRIBUTE_DIRECTORY : ShellInterop.FILE_ATTRIBUTE_NORMAL;
                if (!File.Exists(p) && !Directory.Exists(p))
                    flags |= ShellInterop.SHGFI_USEFILEATTRIBUTES;

                IntPtr res = ShellInterop.SHGetFileInfo(p, attrs, out ShellInterop.SHFILEINFO shfi, (uint)Marshal.SizeOf<ShellInterop.SHFILEINFO>(), flags);
                if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
                    return null;

                try
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(
                        shfi.hIcon,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(32, 32));
                    src.Freeze();
                    return src;
                }
                finally
                {
                    ShellInterop.DestroyIcon(shfi.hIcon);
                }
            }
            catch
            {
                return null;
            }
        });
    }

    private void DisposeWatchers()
    {
        foreach (var w in _watchers)
        {
            try
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            catch { }
        }
        _watchers.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _debounceTimer?.Dispose();
        _everything.Dispose();
        DisposeWatchers();
    }
}
