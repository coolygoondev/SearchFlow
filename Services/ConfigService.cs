using System.IO;
using System.Text.Json;
using SearchFlow.Models;

namespace SearchFlow.Services;

public class LaunchHistoryEntry
{
    public int Count { get; set; }
    public DateTime LastUsedUtc { get; set; }
}

public class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private Dictionary<string, LaunchHistoryEntry> _history = new(StringComparer.OrdinalIgnoreCase);

    public string ConfigDirectory { get; }
    public string ConfigFilePath { get; }
    public string HistoryFilePath { get; }

    public ConfigService(string? customDirectory = null)
    {
        ConfigDirectory = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SearchFlow");
        ConfigFilePath = Path.Combine(ConfigDirectory, "config.json");
        HistoryFilePath = Path.Combine(ConfigDirectory, "history_v2.json");
        LoadHistory();
    }

    public SearchFlowConfig Load()
    {
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                var cfg = JsonSerializer.Deserialize<SearchFlowConfig>(File.ReadAllText(ConfigFilePath), JsonOptions);
                if (cfg != null)
                {
                    cfg.GlassOpacity = Math.Clamp(cfg.GlassOpacity, 0.06, 0.88);
                    return cfg;
                }
            }
        }
        catch
        {
            // Fall through to defaults
        }

        var defaults = new SearchFlowConfig();
        Save(defaults);
        return defaults;
    }

    public void Save(SearchFlowConfig config)
    {
        Directory.CreateDirectory(ConfigDirectory);
        var tmp = ConfigFilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, JsonOptions));
        File.Move(tmp, ConfigFilePath, overwrite: true);
    }

    public static string Serialize(SearchFlowConfig config) => JsonSerializer.Serialize(config, JsonOptions);
    public static SearchFlowConfig? Deserialize(string json) => JsonSerializer.Deserialize<SearchFlowConfig>(json, JsonOptions);

    public int GetLaunchCount(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return 0;
        return _history.TryGetValue(key, out var e) ? e.Count : 0;
    }

    public DateTime? GetLastUsedUtc(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        return _history.TryGetValue(key, out var e) ? e.LastUsedUtc : null;
    }

    public int GetFrecencyBoost(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || !_history.TryGetValue(key, out var e))
            return 0;

        int boost = Math.Min(420, e.Count * 60);
        double daysAgo = (DateTime.UtcNow - e.LastUsedUtc).TotalDays;
        if (daysAgo <= 1) boost += 300;
        else if (daysAgo <= 7) boost += 180;
        else if (daysAgo <= 30) boost += 80;
        return boost;
    }

    public void RecordLaunch(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        if (!_history.TryGetValue(key, out var e))
        {
            e = new LaunchHistoryEntry();
            _history[key] = e;
        }
        e.Count++;
        e.LastUsedUtc = DateTime.UtcNow;
        SaveHistory();
    }

    private void LoadHistory()
    {
        try
        {
            if (File.Exists(HistoryFilePath))
            {
                var data = JsonSerializer.Deserialize<Dictionary<string, LaunchHistoryEntry>>(File.ReadAllText(HistoryFilePath), JsonOptions);
                if (data != null)
                {
                    _history = new Dictionary<string, LaunchHistoryEntry>(data, StringComparer.OrdinalIgnoreCase);
                    return;
                }
            }

            // Migrate legacy history.json if present
            var legacyPath = Path.Combine(ConfigDirectory, "history.json");
            if (File.Exists(legacyPath))
            {
                var legacy = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(legacyPath));
                if (legacy != null)
                {
                    foreach (var kv in legacy)
                    {
                        _history[kv.Key] = new LaunchHistoryEntry { Count = kv.Value, LastUsedUtc = DateTime.UtcNow };
                    }
                }
            }
        }
        catch
        {
            _history = new Dictionary<string, LaunchHistoryEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveHistory()
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            var tmp = HistoryFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_history, JsonOptions));
            File.Move(tmp, HistoryFilePath, overwrite: true);
        }
        catch
        {
            // Best effort
        }
    }
}
