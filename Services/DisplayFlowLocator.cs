using System.IO;
using System.Text.Json;
using SearchFlow.Models;

namespace SearchFlow.Services;

/// <summary>
/// Discovers an optional sibling or installed DisplayFlow companion executable and config
/// without relying on any machine-specific hardcoded paths.
/// </summary>
public static class DisplayFlowLocator
{
    public static string ConfigFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DisplayFlow",
        "config.json");

    public static string? FindExecutable(SearchFlowConfig? config = null)
    {
        var candidates = new List<string?>
        {
            config?.DisplayFlowPath,
            Environment.GetEnvironmentVariable("DISPLAYFLOW_EXE"),
            Path.Combine(AppContext.BaseDirectory, "DisplayFlow.exe"),
            Path.Combine(AppContext.BaseDirectory, "..", "DisplayFlow", "DisplayFlow.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayFlow", "DisplayFlow.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DisplayFlow", "DisplayFlow.exe")
        };

        // Check parent directories for a sibling repo/build layout (useful during local dev)
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
            {
                candidates.Add(Path.Combine(dir.FullName, "DisplayFlow", "bin", "Release", "net10.0-windows", "DisplayFlow.exe"));
                candidates.Add(Path.Combine(dir.FullName, "DisplayFlow", "DisplayFlow.exe"));
            }
        }
        catch { }

        foreach (var raw in candidates)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                var full = Path.GetFullPath(raw);
                if (File.Exists(full))
                    return full;
            }
            catch { }
        }

        // Finally check PATH
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var part in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(part, "DisplayFlow.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch { }
            }
        }

        return null;
    }

    public static IReadOnlyList<string> GetConfiguredDesktopFolders()
    {
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var defaultDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!string.IsNullOrWhiteSpace(defaultDesktop)) folders.Add(defaultDesktop);

        var commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        if (!string.IsNullOrWhiteSpace(commonDesktop)) folders.Add(commonDesktop);

        if (!File.Exists(ConfigFilePath))
            return folders.ToList();

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(ConfigFilePath));
            if (doc.RootElement.TryGetProperty("defaultDesktopFolderPath", out var defProp))
            {
                var defPath = defProp.GetString();
                if (!string.IsNullOrWhiteSpace(defPath) && Directory.Exists(defPath))
                    folders.Add(defPath);
            }

            if (doc.RootElement.TryGetProperty("profiles", out var profiles))
            {
                foreach (var p in profiles.EnumerateArray())
                {
                    if (p.TryGetProperty("desktopFolderPath", out var dp))
                    {
                        var path = dp.GetString();
                        if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                        {
                            folders.Add(path);
                            try
                            {
                                foreach (var sub in Directory.EnumerateDirectories(path))
                                    folders.Add(sub);
                            }
                            catch { }
                        }
                    }
                }
            }
        }
        catch { }

        return folders.ToList();
    }
}
