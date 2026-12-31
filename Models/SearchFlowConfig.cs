using System.Text.Json.Serialization;
using System.Windows.Input;

namespace SearchFlow.Models;

public enum SearchFlowMode
{
    DesktopWidget = 0,
    SpotlightPopup = 1
}

public enum SearchFlowTheme
{
    LiquidGlass = 0,   // Idee A: real wallpaper blur + optical bezel refraction
    FrostedDark = 1,   // Idee C: real wallpaper blur + deep frosted Apple core
    LightGlass = 2,    // Light macOS frosted glass with real wallpaper blur
    SystemAcrylic = 3  // Idee B: native Windows 11 Acrylic blur behind windows
}

public enum SearchFlowSpeechEngine
{
    FasterWhisper = 0,
    Speech8 = 1
}

public class SearchFlowConfig
{
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;

    public SearchFlowMode Mode { get; set; } = SearchFlowMode.DesktopWidget;
    public SearchFlowTheme Theme { get; set; } = SearchFlowTheme.LiquidGlass;

    public double BlurRadius { get; set; } = 22.0;
    public double GlassOpacity { get; set; } = 0.22;
    public double RefractionStrength { get; set; } = 0.0;

    public bool WidgetAlwaysOnTop { get; set; } = false;
    public bool PositionUnlocked { get; set; } = false;
    public bool IncludeDesktopIconsInBlur { get; set; } = true;
    public bool ShowInterestFeed { get; set; } = false;

    // Default hotkey: Alt + Leertaste
    public uint HotkeyModifiers { get; set; } = MOD_ALT;
    public uint HotkeyVirtualKey { get; set; } = 0x20;

    public bool SearchApps { get; set; } = true;
    public bool SearchFiles { get; set; } = true;
    public bool SearchWholeComputer { get; set; } = true;
    public bool EnableCalculator { get; set; } = true;
    public bool EnableSystemCommands { get; set; } = true;
    public bool EnableDisplayFlow { get; set; } = true;
    public bool EnableClipboardHistory { get; set; } = true;
    public bool EnableGlobalClipboardSearch { get; set; } = true;
    public bool EnableNotesAndTimer { get; set; } = true;
    public bool EnableShortcuts { get; set; } = true;
    public bool EnablePlugins { get; set; } = true;
    public bool EnableLivePreview { get; set; } = true;
    public string Language { get; set; } = "de";
    public string? CustomTintHex { get; set; }
    public SearchFlowSpeechEngine SpeechEngine { get; set; } = SearchFlowSpeechEngine.Speech8;
    public string WhisperModel { get; set; } = "base";

    public double? WidgetLeft { get; set; }
    public double? WidgetTop { get; set; }

    public List<string> ExtraSearchFolders { get; set; } = [];

    // Optional portable overrides (auto-discovered when null)
    public string? DisplayFlowPath { get; set; }
    public string? WhisperPythonPath { get; set; }
    public string? WhisperModelCachePath { get; set; }

    [JsonIgnore]
    public string HotkeyDisplay => FormatHotkey(HotkeyModifiers, HotkeyVirtualKey);

    public static string FormatHotkey(uint modifiers, uint virtualKey)
    {
        if (virtualKey == 0)
            return "Keiner";

        var parts = new List<string>();
        if ((modifiers & MOD_CONTROL) != 0) parts.Add("Strg");
        if ((modifiers & MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & MOD_SHIFT) != 0) parts.Add("Umschalt");
        if ((modifiers & MOD_WIN) != 0) parts.Add("Win");

        var key = KeyInterop.KeyFromVirtualKey((int)virtualKey);
        parts.Add(key switch
        {
            Key.Space => "Leertaste",
            Key.Return => "Eingabe",
            Key.Escape => "Esc",
            Key.Back => "Rücktaste",
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            _ => key.ToString()
        });
        return string.Join(" + ", parts);
    }
}
