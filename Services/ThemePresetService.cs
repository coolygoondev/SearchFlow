using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SearchFlow.Models;

namespace SearchFlow.Services;

public partial class ThemePresetService
{
    public const string ShareCodePrefix = "sf-theme:";

    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ThemesDirectory { get; }

    public ThemePresetService(string? customDirectory = null)
    {
        ThemesDirectory = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SearchFlow",
            "themes");
    }

    public static List<ThemePreset> GetBuiltInPresets() =>
    [
        new ThemePreset
        {
            Name = "Liquid Glass",
            Author = "SearchFlow",
            Theme = SearchFlowTheme.LiquidGlass,
            BlurRadius = 22.0,
            GlassOpacity = 0.22,
            RefractionStrength = 0.0,
            IncludeDesktopIconsInBlur = true,
            CustomTintHex = null
        },
        new ThemePreset
        {
            Name = "Midnight Frost",
            Author = "SearchFlow",
            Theme = SearchFlowTheme.FrostedDark,
            BlurRadius = 28.0,
            GlassOpacity = 0.42,
            RefractionStrength = 0.25,
            IncludeDesktopIconsInBlur = true,
            CustomTintHex = null
        },
        new ThemePreset
        {
            Name = "Crystal Light",
            Author = "SearchFlow",
            Theme = SearchFlowTheme.LightGlass,
            BlurRadius = 24.0,
            GlassOpacity = 0.26,
            RefractionStrength = 0.15,
            IncludeDesktopIconsInBlur = true,
            CustomTintHex = null
        },
        new ThemePreset
        {
            Name = "Aurora Deep",
            Author = "SearchFlow",
            Theme = SearchFlowTheme.LiquidGlass,
            BlurRadius = 30.0,
            GlassOpacity = 0.30,
            RefractionStrength = 0.20,
            IncludeDesktopIconsInBlur = true,
            CustomTintHex = "#121830"
        },
        new ThemePreset
        {
            Name = "Ultra Minimal",
            Author = "SearchFlow",
            Theme = SearchFlowTheme.SystemAcrylic,
            BlurRadius = 14.0,
            GlassOpacity = 0.14,
            RefractionStrength = 0.0,
            IncludeDesktopIconsInBlur = true,
            CustomTintHex = null
        }
    ];

    public List<ThemePreset> GetAllPresets()
    {
        var list = GetBuiltInPresets();
        try
        {
            if (Directory.Exists(ThemesDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(ThemesDirectory, "*.sf-theme.json"))
                {
                    var imported = ImportFromFile(file);
                    if (imported != null && !string.IsNullOrWhiteSpace(imported.Name))
                    {
                        list.RemoveAll(p => string.Equals(p.Name, imported.Name, StringComparison.OrdinalIgnoreCase));
                        list.Add(imported);
                    }
                }
            }
        }
        catch { }

        return list;
    }

    public static ThemePreset FromConfig(SearchFlowConfig cfg, string name = "Custom") => new()
    {
        Name = string.IsNullOrWhiteSpace(name) ? "Custom" : name.Trim(),
        Author = "User",
        Theme = cfg.Theme,
        BlurRadius = Math.Clamp(cfg.BlurRadius, 4.0, 44.0),
        GlassOpacity = Math.Clamp(cfg.GlassOpacity, 0.06, 0.88),
        RefractionStrength = Math.Clamp(cfg.RefractionStrength, 0.0, 1.0),
        IncludeDesktopIconsInBlur = cfg.IncludeDesktopIconsInBlur,
        CustomTintHex = NormalizeHex(cfg.CustomTintHex)
    };

    public static void ApplyToConfig(ThemePreset preset, SearchFlowConfig cfg)
    {
        cfg.Theme = preset.Theme;
        cfg.BlurRadius = Math.Clamp(preset.BlurRadius, 4.0, 44.0);
        cfg.GlassOpacity = Math.Clamp(preset.GlassOpacity, 0.06, 0.88);
        cfg.RefractionStrength = Math.Clamp(preset.RefractionStrength, 0.0, 1.0);
        cfg.IncludeDesktopIconsInBlur = preset.IncludeDesktopIconsInBlur;
        cfg.CustomTintHex = NormalizeHex(preset.CustomTintHex);
    }

    public static void ExportToFile(SearchFlowConfig cfg, string filePath, string name = "Custom")
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        var preset = FromConfig(cfg, name);
        File.WriteAllText(filePath, JsonSerializer.Serialize(preset, PrettyOptions), Encoding.UTF8);
    }

    public static ThemePreset? ImportFromFile(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return null;
            var preset = JsonSerializer.Deserialize<ThemePreset>(File.ReadAllText(filePath, Encoding.UTF8), PrettyOptions);
            return Validate(preset);
        }
        catch
        {
            return null;
        }
    }

    public static string ExportShareCode(SearchFlowConfig cfg, string name = "Custom")
    {
        var preset = FromConfig(cfg, name);
        var json = JsonSerializer.Serialize(preset, CompactOptions);
        var bytes = Encoding.UTF8.GetBytes(json);
        var b64Url = Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return ShareCodePrefix + b64Url;
    }

    public static bool TryParseShareCode(string? input, out ThemePreset? preset)
    {
        preset = null;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var trimmed = input.Trim();
        if (!trimmed.StartsWith(ShareCodePrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            var token = trimmed[ShareCodePrefix.Length..].Trim()
                .Replace('-', '+')
                .Replace('_', '/');
            int mod = token.Length % 4;
            if (mod == 2) token += "==";
            else if (mod == 3) token += "=";
            else if (mod == 1) return false;

            var json = Encoding.UTF8.GetString(Convert.FromBase64String(token));
            var parsed = JsonSerializer.Deserialize<ThemePreset>(json, CompactOptions);
            preset = Validate(parsed);
            return preset != null;
        }
        catch
        {
            return false;
        }
    }

    public static string? NormalizeHex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        return HexRegex().IsMatch(s) ? s.ToUpperInvariant() : null;
    }

    private static ThemePreset? Validate(ThemePreset? preset)
    {
        if (preset == null) return null;
        if (!Enum.IsDefined(typeof(SearchFlowTheme), preset.Theme))
            preset.Theme = SearchFlowTheme.LiquidGlass;
        preset.BlurRadius = Math.Clamp(preset.BlurRadius, 4.0, 44.0);
        preset.GlassOpacity = Math.Clamp(preset.GlassOpacity, 0.06, 0.88);
        preset.RefractionStrength = Math.Clamp(preset.RefractionStrength, 0.0, 1.0);
        preset.CustomTintHex = NormalizeHex(preset.CustomTintHex);
        if (string.IsNullOrWhiteSpace(preset.Name))
            preset.Name = "Imported";
        return preset;
    }

    [GeneratedRegex(@"^#(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")]
    private static partial Regex HexRegex();
}
