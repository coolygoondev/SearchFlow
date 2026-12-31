using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using SearchFlow.Models;

namespace SearchFlow.Services;

public class SlashPluginDefinition
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Author { get; set; }
    public string? Version { get; set; }
    public string Trigger { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Badge { get; set; } = "Plugin";
    public string Glyph { get; set; } = "✦";
    public string ActionType { get; set; } = "url"; // "url" | "process" | "clipboard" | "script"
    public string TargetTemplate { get; set; } = string.Empty;
    public string? ArgumentsTemplate { get; set; }
    public bool Enabled { get; set; } = true;
}

public class SlashPluginService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _lock = new();
    private List<SlashPluginDefinition> _plugins = [];

    public string PluginsDirectory { get; }

    public SlashPluginService(string? customDirectory = null)
    {
        PluginsDirectory = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SearchFlow",
            "plugins");
        Reload();
    }

    public void EnsureDirectoryWithSample()
    {
        Directory.CreateDirectory(PluginsDirectory);

        var readmePath = Path.Combine(PluginsDirectory, "README.txt");
        if (!File.Exists(readmePath))
        {
            File.WriteAllText(readmePath,
                "SearchFlow Slash-Command Plugins\r\n" +
                "================================\r\n" +
                "Drop *.json files into this folder to register custom /commands.\r\n" +
                "Rename wikipedia.plugin.json.sample to wikipedia.plugin.json to try it.\r\n" +
                "Supported actionType values: url | process | clipboard | script\r\n" +
                "Placeholders: {query} (raw text), {encoded} (URL-encoded text).\r\n",
                Encoding.UTF8);
        }

        var samplePath = Path.Combine(PluginsDirectory, "wikipedia.plugin.json.sample");
        if (!File.Exists(samplePath))
        {
            var sample = new SlashPluginDefinition
            {
                Id = "wikipedia",
                Name = "Wikipedia Search",
                Author = "SearchFlow",
                Version = "1.0.0",
                Trigger = "/wiki",
                Description = "Search Wikipedia directly from SearchFlow",
                Badge = "Wiki",
                Glyph = "W",
                ActionType = "url",
                TargetTemplate = "https://en.wikipedia.org/wiki/Special:Search?search={encoded}",
                Enabled = true
            };
            File.WriteAllText(samplePath, JsonSerializer.Serialize(sample, JsonOptions), Encoding.UTF8);
        }
    }

    public void Reload()
    {
        var loaded = new List<SlashPluginDefinition>();
        try
        {
            if (Directory.Exists(PluginsDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(PluginsDirectory, "*.json"))
                {
                    if (file.EndsWith(".sample", StringComparison.OrdinalIgnoreCase))
                        continue;

                    try
                    {
                        var def = JsonSerializer.Deserialize<SlashPluginDefinition>(File.ReadAllText(file, Encoding.UTF8), JsonOptions);
                        if (def == null || string.IsNullOrWhiteSpace(def.Trigger) || !def.Trigger.StartsWith('/'))
                            continue;
                        if (string.IsNullOrWhiteSpace(def.TargetTemplate))
                            continue;

                        def.Trigger = def.Trigger.Trim().ToLowerInvariant();
                        def.ActionType = (def.ActionType ?? "url").Trim().ToLowerInvariant();
                        if (string.IsNullOrWhiteSpace(def.Id))
                            def.Id = Path.GetFileNameWithoutExtension(file);
                        if (string.IsNullOrWhiteSpace(def.Name))
                            def.Name = def.Trigger;
                        if (string.IsNullOrWhiteSpace(def.Badge))
                            def.Badge = "Plugin";
                        if (string.IsNullOrWhiteSpace(def.Glyph))
                            def.Glyph = "✦";

                        loaded.Add(def);
                    }
                    catch
                    {
                        // Skip malformed plugin files gracefully
                    }
                }
            }
        }
        catch { }

        lock (_lock)
            _plugins = loaded;
    }

    public List<SlashPluginDefinition> GetEnabledPlugins()
    {
        lock (_lock)
            return _plugins.Where(p => p.Enabled).ToList();
    }

    public List<SearchResultItem> Match(string rawQuery)
    {
        var query = rawQuery.Trim();
        if (!query.StartsWith('/'))
            return [];

        List<SlashPluginDefinition> enabled;
        lock (_lock)
            enabled = _plugins.Where(p => p.Enabled).ToList();

        var results = new List<SearchResultItem>();

        foreach (var plugin in enabled)
        {
            bool exact = query.Equals(plugin.Trigger, StringComparison.OrdinalIgnoreCase);
            bool withArg = query.StartsWith(plugin.Trigger + " ", StringComparison.OrdinalIgnoreCase);
            if (!exact && !withArg)
                continue;

            string arg = exact ? string.Empty : query[(plugin.Trigger.Length + 1)..].Trim();
            string encoded = Uri.EscapeDataString(arg);

            if (plugin.ActionType == "script")
            {
                results.AddRange(RunScriptPlugin(plugin, arg, encoded));
                continue;
            }

            string target = plugin.TargetTemplate
                .Replace("{query}", arg, StringComparison.OrdinalIgnoreCase)
                .Replace("{encoded}", encoded, StringComparison.OrdinalIgnoreCase);
            string? args = plugin.ArgumentsTemplate?
                .Replace("{query}", arg, StringComparison.OrdinalIgnoreCase)
                .Replace("{encoded}", encoded, StringComparison.OrdinalIgnoreCase);

            string title = string.IsNullOrWhiteSpace(arg)
                ? plugin.Name
                : $"{plugin.Name}: {arg}";
            string subtitle = string.IsNullOrWhiteSpace(plugin.Description)
                ? target
                : plugin.Description;

            results.Add(new SearchResultItem
            {
                Id = $"plugin:{plugin.Id}:{arg}",
                Title = title,
                Subtitle = subtitle,
                Badge = plugin.Badge,
                Glyph = plugin.Glyph,
                Kind = SearchResultKind.Plugin,
                TargetPath = $"plugin:{plugin.ActionType}:{target}",
                Arguments = args,
                Score = 19500
            });
        }

        return results;
    }

    private static List<SearchResultItem> RunScriptPlugin(SlashPluginDefinition plugin, string arg, string encoded)
    {
        var list = new List<SearchResultItem>();
        try
        {
            string args = (plugin.ArgumentsTemplate ?? string.Empty)
                .Replace("{query}", arg, StringComparison.OrdinalIgnoreCase)
                .Replace("{encoded}", encoded, StringComparison.OrdinalIgnoreCase);

            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = plugin.TargetTemplate,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                }
            };

            if (!proc.Start())
                return list;

            var readTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(1500))
            {
                try { proc.Kill(); } catch { }
                return list;
            }

            string json = readTask.GetAwaiter().GetResult().Trim();
            if (string.IsNullOrWhiteSpace(json))
                return list;

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var el in doc.RootElement.EnumerateArray().Take(10))
            {
                var title = el.TryGetProperty("title", out var t) ? t.GetString() : null;
                var target = el.TryGetProperty("target", out var tgt) ? tgt.GetString() : null;
                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(target))
                    continue;

                var subtitle = el.TryGetProperty("subtitle", out var s) ? s.GetString() : plugin.Description;
                var badge = el.TryGetProperty("badge", out var b) ? b.GetString() : plugin.Badge;
                var glyph = el.TryGetProperty("glyph", out var g) ? g.GetString() : plugin.Glyph;
                var itemArgs = el.TryGetProperty("arguments", out var a) ? a.GetString() : null;

                list.Add(new SearchResultItem
                {
                    Id = $"plugin:{plugin.Id}:{title}",
                    Title = title,
                    Subtitle = subtitle ?? string.Empty,
                    Badge = string.IsNullOrWhiteSpace(badge) ? plugin.Badge : badge,
                    Glyph = string.IsNullOrWhiteSpace(glyph) ? plugin.Glyph : glyph,
                    Kind = SearchResultKind.Plugin,
                    TargetPath = $"plugin:exec:{target}",
                    Arguments = itemArgs,
                    Score = 19500
                });
            }
        }
        catch { }

        return list;
    }

    public static bool IsSafeHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
         uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase));
}
