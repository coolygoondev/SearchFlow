using System.Diagnostics;
using System.IO;
using System.Speech.Recognition;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using SearchFlow.Models;

namespace SearchFlow.Services;

public readonly record struct VoiceCommandResult(string Query, bool AutoExecute);

public sealed partial class VoiceInputService : IDisposable
{
    private readonly string? _whisperPythonPath;
    private readonly string? _whisperModelCachePath;
    private readonly List<string> _customPhrases = [];
    private static readonly List<(string Pattern, string Replacement)> _customAliases = [];

    private SpeechRecognitionEngine? _speechEngine;
    private SpeechRecognitionEngine? _speechEngineEn;
    private float _lastRecognizedConfidence;
    private DateTime _lastRecognizedUtc;
    private Process? _whisperProc;
    private bool _whisperReady;
    private bool _whisperStarting;
    private readonly object _whisperLock = new();

    private readonly DispatcherTimer _autoStopTimer;
    private bool _disposed;
    private List<string> _appHints = [];
    private SearchFlowSpeechEngine _engineMode = SearchFlowSpeechEngine.FasterWhisper;
    private string _whisperModel = "base";

    public bool IsListening { get; private set; }
    public bool IsAvailable { get; private set; }
    public bool IsWhisperAvailable { get; private set; }
    public string ActiveCultureName { get; private set; } = string.Empty;
    public string WhisperModel
    {
        get => _whisperModel;
        set
        {
            var norm = (value ?? "base").Trim().ToLowerInvariant();
            if (norm is not ("tiny" or "base" or "small")) norm = "base";
            if (_whisperModel == norm) return;
            _whisperModel = norm;
            RestartWhisperWorker();
        }
    }
    public SearchFlowSpeechEngine EngineMode
    {
        get => _engineMode;
        set
        {
            if (_engineMode == value) return;
            Stop();
            _engineMode = value;
            if (value == SearchFlowSpeechEngine.FasterWhisper && IsWhisperAvailable)
                WarmUpWhisperInBackground();
        }
    }

    public event Action<string>? PartialText;
    public event Action<VoiceCommandResult>? FinalCommand;
    public event Action<int>? AudioLevelChanged;
    public event Action<bool>? ListeningChanged;
    public event Action<string>? ErrorOccurred;

    public VoiceInputService()
    {
        _autoStopTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _autoStopTimer.Tick += (_, _) =>
        {
            _autoStopTimer.Stop();
            Stop();
        };

        var (customPy, customCache, customPhrases, customAliases) = LoadVoiceHints();
        _whisperPythonPath = ResolveWhisperPython(customPy);
        _whisperModelCachePath = ResolveWhisperModelCache(customCache);
        _customPhrases.AddRange(customPhrases);
        lock (_customAliases)
        {
            _customAliases.Clear();
            _customAliases.AddRange(customAliases);
        }

        var scriptPath = GetWhisperScriptPath();
        IsWhisperAvailable = !string.IsNullOrWhiteSpace(_whisperPythonPath) && File.Exists(_whisperPythonPath) && File.Exists(scriptPath);

        try
        {
            var recs = SpeechRecognitionEngine.InstalledRecognizers();
            IsAvailable = IsWhisperAvailable || recs.Count > 0;
            var preferred = recs.FirstOrDefault(r => r.Culture.Name.Equals("de-DE", StringComparison.OrdinalIgnoreCase))
                            ?? recs.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName.Equals("en", StringComparison.OrdinalIgnoreCase))
                            ?? recs.FirstOrDefault();
            ActiveCultureName = IsWhisperAvailable ? "faster-whisper (de)" : (preferred?.Culture.Name ?? string.Empty);
        }
        catch
        {
            IsAvailable = IsWhisperAvailable;
        }
    }

    public void WarmUpWhisperInBackground()
    {
        if (!IsWhisperAvailable || _disposed) return;
        Task.Run(EnsureWhisperProcess);
    }

    private void RestartWhisperWorker()
    {
        Stop();
        lock (_whisperLock)
        {
            if (_whisperProc is { HasExited: false })
            {
                try { _whisperProc.StandardInput.WriteLine("exit"); _whisperProc.StandardInput.Flush(); } catch { }
                try { if (!_whisperProc.WaitForExit(300)) _whisperProc.Kill(); } catch { }
            }
            _whisperProc?.Dispose();
            _whisperProc = null;
            _whisperReady = false;
        }
        if (_engineMode == SearchFlowSpeechEngine.FasterWhisper && IsWhisperAvailable)
            WarmUpWhisperInBackground();
    }

    private static string GetWhisperScriptPath()
    {
        var baseDir = AppContext.BaseDirectory;
        var p1 = Path.Combine(baseDir, "Services", "whisper_worker.py");
        return p1;
    }

    private static string? ResolveWhisperPython(string? configuredPath)
    {
        string?[] candidates =
        [
            Environment.GetEnvironmentVariable("SEARCHFLOW_PYTHON"),
            configuredPath,
            Path.Combine(AppContext.BaseDirectory, ".venv", "Scripts", "python.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SearchFlow", "whisper", ".venv", "Scripts", "python.exe")
        ];
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c) && File.Exists(c))
                return c;
        }
        return null;
    }

    private static string? ResolveWhisperModelCache(string? configuredCache)
    {
        string?[] candidates =
        [
            Environment.GetEnvironmentVariable("SEARCHFLOW_WHISPER_CACHE"),
            configuredCache,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SearchFlow", "models", "whisper")
        ];
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c))
                return c;
        }
        return null;
    }

    private static (string? PythonPath, string? ModelCache, List<string> Phrases, List<(string Pattern, string Replacement)> Aliases) LoadVoiceHints()
    {
        string? pythonPath = null;
        string? modelCache = null;
        var phrases = new List<string>();
        var aliases = new List<(string, string)>();

        try
        {
            var hintsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SearchFlow",
                "voice_hints.json");
            if (!File.Exists(hintsPath))
                return (null, null, phrases, aliases);

            using var doc = JsonDocument.Parse(File.ReadAllText(hintsPath));
            var root = doc.RootElement;
            if (root.TryGetProperty("whisperPythonPath", out var py)) pythonPath = py.GetString();
            if (root.TryGetProperty("whisperModelCache", out var mc)) modelCache = mc.GetString();
            if (root.TryGetProperty("phrases", out var ph) && ph.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in ph.EnumerateArray())
                {
                    var s = item.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) phrases.Add(s.Trim());
                }
            }
            if (root.TryGetProperty("aliases", out var al) && al.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in al.EnumerateArray())
                {
                    if (item.TryGetProperty("pattern", out var pat) && item.TryGetProperty("replacement", out var rep))
                    {
                        var p = pat.GetString();
                        var r = rep.GetString();
                        if (!string.IsNullOrWhiteSpace(p) && r != null)
                            aliases.Add((p, r));
                    }
                }
            }
        }
        catch { }

        return (pythonPath, modelCache, phrases, aliases);
    }

    public void SetAppHints(IEnumerable<string> appNames)
    {
        var merged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var n in appNames)
        {
            if (!string.IsNullOrWhiteSpace(n) && n.Length <= 56)
                merged.Add(n.Trim());
        }

        // Dynamically scan the user's Desktop, Public Desktop, and any DisplayFlow profile desktop folders
        foreach (var root in DisplayFlowLocator.GetConfiguredDesktopFolders())
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(root))
                {
                    var name = Path.GetFileNameWithoutExtension(entry);
                    if (string.IsNullOrWhiteSpace(name) || name.Equals("desktop", StringComparison.OrdinalIgnoreCase))
                        continue;
                    name = name.Replace(" - Kopie", string.Empty, StringComparison.OrdinalIgnoreCase)
                               .Replace(" - Verknüpfung", string.Empty, StringComparison.OrdinalIgnoreCase)
                               .Trim();
                    if (name.Length is >= 2 and <= 56)
                        merged.Add(name);
                }
            }
            catch { }
        }

        _appHints = merged.Take(420).ToList();
    }

    public void Toggle()
    {
        if (IsListening) Stop();
        else Start();
    }

    public void Start()
    {
        if (IsListening || _disposed) return;

        bool useWhisper = _engineMode == SearchFlowSpeechEngine.FasterWhisper && IsWhisperAvailable;
        if (useWhisper)
        {
            StartWhisper();
        }
        else
        {
            StartSpeech8();
        }
    }

    public void Stop()
    {
        _autoStopTimer.Stop();
        if (!IsListening) return;
        IsListening = false;

        try { _speechEngine?.RecognizeAsyncCancel(); } catch { }
        try { _speechEngineEn?.RecognizeAsyncCancel(); } catch { }
        try
        {
            lock (_whisperLock)
            {
                if (_whisperProc is { HasExited: false })
                {
                    _whisperProc.StandardInput.WriteLine("stop");
                    _whisperProc.StandardInput.Flush();
                }
            }
        }
        catch { }

        AudioLevelChanged?.Invoke(0);
        ListeningChanged?.Invoke(false);
    }

    private void StartWhisper()
    {
        IsListening = true;
        ListeningChanged?.Invoke(true);

        Task.Run(() =>
        {
            if (!EnsureWhisperProcess())
            {
                IsListening = false;
                ListeningChanged?.Invoke(false);
                ErrorOccurred?.Invoke("Faster-Whisper nicht bereit — nutze Speech 8.0");
                return;
            }

            try
            {
                lock (_whisperLock)
                {
                    if (_whisperProc is { HasExited: false } && IsListening)
                    {
                        _whisperProc.StandardInput.WriteLine("start");
                        _whisperProc.StandardInput.Flush();
                    }
                }
            }
            catch (Exception ex)
            {
                IsListening = false;
                ListeningChanged?.Invoke(false);
                ErrorOccurred?.Invoke($"Whisper-Fehler: {ex.Message}");
            }
        });
    }

    private bool EnsureWhisperProcess()
    {
        lock (_whisperLock)
        {
            if (_whisperProc is { HasExited: false })
                return true;
            if (_whisperStarting)
                return false;
            _whisperStarting = true;
        }

        try
        {
            var script = GetWhisperScriptPath();
            if (string.IsNullOrWhiteSpace(_whisperPythonPath) || !File.Exists(_whisperPythonPath) || !File.Exists(script))
                return false;

            var args = string.IsNullOrWhiteSpace(_whisperModelCachePath)
                ? $"-u \"{script}\" {_whisperModel}"
                : $"-u \"{script}\" {_whisperModel} \"{_whisperModelCachePath}\"";

            var psi = new ProcessStartInfo
            {
                FileName = _whisperPythonPath,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardInputEncoding = System.Text.Encoding.UTF8
            };

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => OnWhisperOutputLine(e.Data);
            proc.Start();
            proc.BeginOutputReadLine();

            lock (_whisperLock)
            {
                _whisperProc = proc;
                _whisperReady = false;
            }

            // Wait up to 8s for model load on first startup (afterwards it stays warm in RAM!)
            for (int i = 0; i < 80; i++)
            {
                if (_whisperReady || proc.HasExited) break;
                Thread.Sleep(100);
            }
            return _whisperReady && !proc.HasExited;
        }
        catch
        {
            return false;
        }
        finally
        {
            lock (_whisperLock) _whisperStarting = false;
        }
    }

    private void OnWhisperOutputLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var tProp)) return;
            var type = tProp.GetString();

            switch (type)
            {
                case "ready":
                    _whisperReady = true;
                    break;
                case "level":
                    if (IsListening && root.TryGetProperty("value", out var v))
                        AudioLevelChanged?.Invoke(v.GetInt32());
                    break;
                case "text":
                    if (root.TryGetProperty("text", out var txt))
                    {
                        var raw = txt.GetString() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            var cmd = ParseVoiceCommand(raw);
                            FinalCommand?.Invoke(cmd);
                        }
                    }
                    break;
                case "done":
                    if (IsListening)
                    {
                        IsListening = false;
                        AudioLevelChanged?.Invoke(0);
                        ListeningChanged?.Invoke(false);
                    }
                    break;
                case "error":
                    if (root.TryGetProperty("message", out var msg))
                        ErrorOccurred?.Invoke($"Whisper: {msg.GetString()}");
                    break;
            }
        }
        catch { }
    }

    private void StartSpeech8()
    {
        try
        {
            _lastRecognizedConfidence = 0f;
            _lastRecognizedUtc = DateTime.MinValue;

            EnsureSpeechEngine();
            if (_speechEngine == null && _speechEngineEn == null)
            {
                ErrorOccurred?.Invoke("Kein Spracherkenner installiert");
                return;
            }

            if (_speechEngine != null)
            {
                LoadGrammars(_speechEngine, includeGermanCommands: true);
                _speechEngine.SetInputToDefaultAudioDevice();
                _speechEngine.RecognizeAsync(RecognizeMode.Multiple);
            }

            if (_speechEngineEn != null)
            {
                try
                {
                    LoadGrammars(_speechEngineEn, includeGermanCommands: false);
                    _speechEngineEn.SetInputToDefaultAudioDevice();
                    _speechEngineEn.RecognizeAsync(RecognizeMode.Multiple);
                }
                catch
                {
                    // Non-fatal if dual mic open isn't supported on a specific driver
                }
            }

            IsListening = true;
            ListeningChanged?.Invoke(true);
        }
        catch (Exception ex)
        {
            IsListening = false;
            ListeningChanged?.Invoke(false);
            ErrorOccurred?.Invoke($"Mikrofon-Fehler: {ex.Message}");
        }
    }

    private void EnsureSpeechEngine()
    {
        if (_speechEngine != null || _speechEngineEn != null) return;

        var recs = SpeechRecognitionEngine.InstalledRecognizers();
        var deRec = recs.FirstOrDefault(r => r.Culture.Name.Equals("de-DE", StringComparison.OrdinalIgnoreCase));
        var enRec = recs.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName.Equals("en", StringComparison.OrdinalIgnoreCase));

        if (deRec != null)
        {
            _speechEngine = CreateConfiguredEngine(deRec.Culture, isPrimary: true);
        }
        else if (recs.Count > 0)
        {
            _speechEngine = CreateConfiguredEngine(recs[0].Culture, isPrimary: true);
        }

        // Run en-US in parallel alongside de-DE so English app names (WhatsApp, Chrome, Discord, etc.) hit FIRST TRY!
        if (enRec != null && (_speechEngine == null || !enRec.Culture.Equals(_speechEngine.RecognizerInfo.Culture)))
        {
            _speechEngineEn = CreateConfiguredEngine(enRec.Culture, isPrimary: false);
        }
    }

    private SpeechRecognitionEngine CreateConfiguredEngine(System.Globalization.CultureInfo culture, bool isPrimary)
    {
        var eng = new SpeechRecognitionEngine(culture)
        {
            BabbleTimeout = TimeSpan.FromSeconds(4),
            InitialSilenceTimeout = TimeSpan.FromSeconds(7),
            EndSilenceTimeout = TimeSpan.FromMilliseconds(550),
            EndSilenceTimeoutAmbiguous = TimeSpan.FromMilliseconds(800)
        };

        if (isPrimary)
        {
            eng.AudioLevelUpdated += (_, e) =>
            {
                if (!IsListening) return;
                AudioLevelChanged?.Invoke(e.AudioLevel);
            };
        }

        eng.SpeechHypothesized += (_, e) =>
        {
            if (!IsListening || string.IsNullOrWhiteSpace(e.Result?.Text)) return;
            _autoStopTimer.Stop();
            // Show live partial text from the primary German engine (or EN if high confidence / no DE)
            if (isPrimary || _speechEngine == null || e.Result.Confidence >= 0.45f)
            {
                var cmd = ParseVoiceCommand(e.Result.Text);
                PartialText?.Invoke(cmd.Query);
            }
        };

        eng.SpeechRecognized += (_, e) =>
        {
            if (!IsListening || string.IsNullOrWhiteSpace(e.Result?.Text)) return;
            if (e.Result.Confidence < 0.25f) return;

            var now = DateTime.UtcNow;
            var isExactAppMatch = IsKnownAppPhrase(e.Result.Text);
            float effectiveConf = e.Result.Confidence + (isExactAppMatch ? 0.12f : 0f);

            // Within 450 ms of the other engine firing, only override if this engine is strictly more confident!
            if ((now - _lastRecognizedUtc).TotalMilliseconds < 450 && effectiveConf <= _lastRecognizedConfidence)
                return;

            _lastRecognizedConfidence = effectiveConf;
            _lastRecognizedUtc = now;

            var cmd = ParseVoiceCommand(e.Result.Text);
            FinalCommand?.Invoke(cmd);

            _autoStopTimer.Stop();
            _autoStopTimer.Start();
        };

        if (isPrimary)
        {
            eng.RecognizeCompleted += (_, _) =>
            {
                _autoStopTimer.Stop();
                if (IsListening)
                {
                    IsListening = false;
                    try { _speechEngineEn?.RecognizeAsyncCancel(); } catch { }
                    AudioLevelChanged?.Invoke(0);
                    ListeningChanged?.Invoke(false);
                }
            };
        }

        return eng;
    }

    private bool IsKnownAppPhrase(string text)
    {
        var clean = CleanupSpokenText(text);
        return _appHints.Any(h => string.Equals(h, clean, StringComparison.OrdinalIgnoreCase));
    }

    private void LoadGrammars(SpeechRecognitionEngine engine, bool includeGermanCommands)
    {
        engine.UnloadAllGrammars();

        try
        {
            var allPhrases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in _appHints)
                allPhrases.Add(h);

            // Core universal apps, browsers, dev tools, Windows folders & SearchFlow commands
            // Users can extend this via %LOCALAPPDATA%\SearchFlow\voice_hints.json
            string[] coreVocabulary =
            [
                // Flow Suite
                "DisplayFlow", "Display Flow", "SearchFlow", "Search Flow",
                // Browsers & Daily Apps
                "Chrome", "Google Chrome", "Edge", "Microsoft Edge", "Firefox", "Brave", "Opera GX",
                "Discord", "Spotify", "WhatsApp", "Whats App", "Wots App", "Wotsäpp",
                "Wotz App", "Wotzäpp", "Watz App", "Watzäpp", "Was App", "Wasap",
                "Wat Sapp", "Wotts App", "What's App", "Telegram", "Slack", "Teams", "Thunderbird", "Notion",
                // Dev & Creative Tools
                "Visual Studio", "Visual Studio Code", "VS Code", "IntelliJ", "IntelliJ IDEA", "GitHub", "Terminal",
                "Canva", "CapCut", "DaVinci Resolve", "Figma", "Blender", "OBS Studio", "GIMP", "Photoshop",
                // Gaming & Launchers
                "Steam", "Epic Games", "Epic Games Launcher", "EA", "Ubisoft Connect", "Rockstar Games Launcher",
                // Common Folders & Windows Terms
                "AppData", "App Data", "Local", "Roaming", "Program Files", "Programme",
                "Downloads", "Dokumente", "Documents", "Bilder", "Pictures", "Videos", "Musik",
                "Desktop", "Dieser PC", "Papierkorb", "Systemsteuerung", "Task-Manager", "Task Manager",
                "Einstellungen", "Settings", "Explorer", "Windows", "Benutzer", "Users", "Temp",
                // SearchFlow Commands
                "Clipboard", "Zwischenablage", "Notizen", "Notes", "Timer",
                "Google", "YouTube", "Rechner", "Neu starten", "Herunterfahren", "Sperren",
                "Wechsle auf Desktop", "Geh auf Desktop"
            ];

            foreach (var v in coreVocabulary)
                allPhrases.Add(v);
            foreach (var cp in _customPhrases)
                allPhrases.Add(cp);

            // 1. Direct exact phrase grammar (highest priority for instant app recognition)
            var choices = new Choices(allPhrases.ToArray());
            var gb = new GrammarBuilder(choices) { Culture = engine.RecognizerInfo.Culture };
            engine.LoadGrammar(new Grammar(gb) { Weight = 1.0f, Priority = 12 });

            // 2. Natural launch prefix grammar ("Starte Chrome", "Open WhatsApp")
            var prefixes = includeGermanCommands
                ? new Choices("Starte", "Öffne", "Zeig", "Mach auf", "Such")
                : new Choices("Open", "Start", "Launch", "Show", "Search");
            var launchGb = new GrammarBuilder(prefixes) { Culture = engine.RecognizerInfo.Culture };
            launchGb.Append(choices);
            engine.LoadGrammar(new Grammar(launchGb) { Weight = 0.95f, Priority = 11 });
        }
        catch { }

        // 3. Free dictation fallback for anything else
        try
        {
            var dictation = new DictationGrammar { Weight = 0.65f, Priority = 1 };
            engine.LoadGrammar(dictation);
        }
        catch { }
    }

    public static VoiceCommandResult ParseVoiceCommand(string raw)
    {
        var text = CleanupSpokenText(raw);
        if (string.IsNullOrEmpty(text))
            return new VoiceCommandResult(string.Empty, false);

        if (Regex.IsMatch(text, @"^(?:wechsle|geh|schalte)\s+(?:auf|zu)\s+(?:das\s+)?(rig|desktop|alle drei)$", RegexOptions.IgnoreCase))
        {
            var m = Regex.Match(text, @"(rig|desktop|alle drei)$", RegexOptions.IgnoreCase);
            return new VoiceCommandResult($"DisplayFlow: {m.Groups[1].Value}", AutoExecute: true);
        }

        var launchMatch = LaunchPrefixRegex().Match(text);
        if (launchMatch.Success)
        {
            var target = ApplyDenglishAliases(launchMatch.Groups[1].Value.Trim());
            return new VoiceCommandResult(target, AutoExecute: true);
        }

        var natTimer = NaturalTimerRegex().Match(text);
        if (natTimer.Success)
        {
            var num = natTimer.Groups[1].Value.Replace(',', '.');
            var unitWord = natTimer.Groups[2].Value.ToLowerInvariant();
            string unit = unitWord.StartsWith("sek") ? "s" : unitWord.StartsWith("std") || unitWord.StartsWith("stund") ? "h" : "m";
            var label = natTimer.Groups[3].Value.Trim();
            var q = string.IsNullOrEmpty(label) ? $"/timer {num}{unit}" : $"/timer {num}{unit} {label}";
            return new VoiceCommandResult(q, AutoExecute: true);
        }

        if (text.StartsWith("timer ", StringComparison.OrdinalIgnoreCase))
            return new VoiceCommandResult("/timer " + text[6..].Trim(), AutoExecute: false);

        var noteMatch = NaturalNoteRegex().Match(text);
        if (noteMatch.Success)
            return new VoiceCommandResult("/note " + noteMatch.Groups[1].Value.Trim(), AutoExecute: true);

        if (text.Equals("notizen", StringComparison.OrdinalIgnoreCase) || text.Equals("notes", StringComparison.OrdinalIgnoreCase))
            return new VoiceCommandResult("/notes", AutoExecute: false);

        if (text.StartsWith("such nach ", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("suche nach ", StringComparison.OrdinalIgnoreCase))
        {
            var idx = text.IndexOf("nach ", StringComparison.OrdinalIgnoreCase) + 5;
            return new VoiceCommandResult("/google " + text[idx..].Trim(), AutoExecute: false);
        }

        if (text.StartsWith("google ", StringComparison.OrdinalIgnoreCase))
            return new VoiceCommandResult("/google " + text[7..].Trim(), AutoExecute: false);
        if (text.Equals("google", StringComparison.OrdinalIgnoreCase))
            return new VoiceCommandResult("/google ", AutoExecute: false);

        if (text.StartsWith("youtube ", StringComparison.OrdinalIgnoreCase))
            return new VoiceCommandResult("/yt " + text[8..].Trim(), AutoExecute: false);
        if (text.Equals("youtube", StringComparison.OrdinalIgnoreCase))
            return new VoiceCommandResult("/yt ", AutoExecute: false);

        if (text.Equals("clipboard", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("zwischenablage", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("zeig clipboard", StringComparison.OrdinalIgnoreCase))
            return new VoiceCommandResult("/clip", AutoExecute: false);

        return new VoiceCommandResult(ApplyDenglishAliases(text), AutoExecute: false);
    }

    public static string CleanupSpokenText(string raw)
    {
        var s = raw.Trim();
        s = s.TrimEnd('.', ',', '!', '?', ';', ':');
        s = MultiSpaceRegex().Replace(s, " ").Trim();
        return s;
    }

    public static string ApplyDenglishAliases(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;

        (string Pattern, string Replacement)[] aliases =
        [
            (@"\bdisplay\s+flow\b", "DisplayFlow"),
            (@"\bsearch\s+flow\b", "SearchFlow"),
            (@"\b(?:whats?\s*'?s?\s*app|wots\s*app|wotsäpp|wotz\s*app|wotzäpp|watz\s*app|watzäpp|was\s*app|wasap|wat\s*sapp|wotts\s*app)\b", "WhatsApp"),
            (@"\bapp\s+data\b", "AppData"),
            (@"\bda\s*vinci(?:\s+resolve)?\b", "DaVinci Resolve"),
            (@"\bvisual\s+studio\b", "Visual Studio"),
            (@"\btask\s+manager\b", "Task-Manager")
        ];

        string result = text;
        foreach (var (pattern, replacement) in aliases)
            result = Regex.Replace(result, pattern, replacement, RegexOptions.IgnoreCase);
        lock (_customAliases)
        {
            foreach (var (pattern, replacement) in _customAliases)
            {
                try { result = Regex.Replace(result, pattern, replacement, RegexOptions.IgnoreCase); }
                catch { }
            }
        }

        return result;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        try { _speechEngine?.Dispose(); } catch { }
        _speechEngine = null;
        try { _speechEngineEn?.Dispose(); } catch { }
        _speechEngineEn = null;

        try
        {
            lock (_whisperLock)
            {
                if (_whisperProc is { HasExited: false })
                {
                    try { _whisperProc.StandardInput.WriteLine("exit"); _whisperProc.StandardInput.Flush(); } catch { }
                    if (!_whisperProc.WaitForExit(500))
                        _whisperProc.Kill();
                }
                _whisperProc?.Dispose();
                _whisperProc = null;
            }
        }
        catch { }
    }

    [GeneratedRegex(@"^(?:starte|öffne|mach\s+auf)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex LaunchPrefixRegex();

    [GeneratedRegex(@"^(?:stell(?:e)?\s+(?:einen\s+)?timer\s+auf\s+|timer\s+(?:auf\s+)?)(\d+(?:[.,]\d+)?)\s*(sekunde[n]?|minute[n]?|stunde[n]?|sec|min|std|s|m|h)(?:\s+(.+))?$", RegexOptions.IgnoreCase)]
    private static partial Regex NaturalTimerRegex();

    [GeneratedRegex(@"^(?:merk\s+dir|notier(?:e)?|notiz)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex NaturalNoteRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();
}
