namespace SearchFlow.Services;

public static class LocalizationService
{
    public static string CurrentLanguage { get; private set; } = "de";
    public static bool IsEnglish => string.Equals(CurrentLanguage, "en", StringComparison.OrdinalIgnoreCase);

    public static void SetLanguage(string? lang)
    {
        CurrentLanguage = string.Equals(lang?.Trim(), "en", StringComparison.OrdinalIgnoreCase)
            ? "en"
            : "de";
    }

    public static string T(string key)
    {
        var dict = IsEnglish ? En : De;
        if (dict.TryGetValue(key, out var val))
            return val;
        if (De.TryGetValue(key, out var fallback))
            return fallback;
        return key;
    }

    private static readonly Dictionary<string, string> De = new(StringComparer.Ordinal)
    {
        ["Placeholder"] = "Suchen",
        ["FooterHint"] = "↵ Öffnen  •  /clip  •  /timer  •  /note  •  /sc  •  /theme  •  /plugins",
        ["SettingsTitle"] = "  Einstellungen",
        ["Done"] = "Fertig",

        ["PosSpotlightTitle"] = "Spotlight-Popup aktiv",
        ["PosSpotlightSub"] = "Wechsle zu Desktop-Widget zum Verschieben",
        ["PosLockedBtn"] = "Gesperrt",
        ["PosUnlockedTitle"] = "Leiste ist verschiebbar",
        ["PosUnlockedSub"] = "Ziehe die Bar — Snap-Linien sind aktiv",
        ["PosLockBtn"] = "Fixieren",
        ["PosLockedTitle"] = "Position gesperrt",
        ["PosLockedSub"] = "Tippe auf Verschieben, um sie frei zu ziehen",
        ["PosMoveBtn"] = "Verschieben",

        ["TabDesign"] = "Design",
        ["TabSearch"] = "Suche",
        ["TabSystem"] = "System",

        ["SecGlassStyle"] = "GLAS-STIL",
        ["BlurLabel"] = "Blur-Stärke",
        ["OpacityLabel"] = "Glas-Tönung",
        ["RefractionLabel"] = "Rand-Weichheit",
        ["BtnExportTheme"] = "Export",
        ["BtnImportTheme"] = "Import",
        ["BtnCopyThemeCode"] = "Code kopieren",

        ["SecModeBg"] = "MODUS & HINTERGRUND",
        ["ModeWidget"] = "Desktop-Widget",
        ["ModeSpotlight"] = "Spotlight-Popup",
        ["TogDesktopIcons"] = "Desktop-Icons durchscheinen",
        ["TogAlwaysOnTop"] = "Immer im Vordergrund",
        ["BtnCenter"] = "Zentrieren",
        ["BtnReloadWallpaper"] = "Wallpaper neu",

        ["SecSearchSources"] = "SUCHQUELLEN",
        ["TogApps"] = "Apps & Programme",
        ["TogFiles"] = "Dateien & Ordner",
        ["TogWholePc"] = "Gesamten PC (C:\\, D:\\)",
        ["TogCalc"] = "Rechner & Einheiten",
        ["TogDisplayFlow"] = "DisplayFlow-Profile",
        ["TogSystemCmds"] = "System-Befehle & Einstellungen",

        ["SecExtrasVoice"] = "EXTRAS & SPRACHE",
        ["TogClipboard"] = "Clipboard-Verlauf (/clip)",
        ["TogGlobalClip"] = "Zwischenablage global suchen",
        ["TogNotesTimer"] = "Notizen & Timer (/note, /timer)",
        ["TogShortcuts"] = "Eigene Shortcuts (/sc)",
        ["TogPlugins"] = "Slash-Plugins (/plugins)",
        ["TogLivePreview"] = "Live-Vorschau für Dateien",
        ["TogInterestFeed"] = "Vorschläge bei leerer Bar",
        ["SecSpeech"] = "SPRACHERKENNUNG",
        ["SpeechTip"] = "Tipp: Enter in leerer Bar startet/stoppt die Spracheingabe.",
        ["BtnOpenShortcuts"] = "Shortcuts öffnen",
        ["BtnOpenPlugins"] = "Plugins öffnen",

        ["SecLanguage"] = "SPRACHE / LANGUAGE",
        ["SecHotkey"] = "GLOBALER HOTKEY",
        ["BtnReset"] = "Reset",
        ["HotkeyTip"] = "Klicke ins Feld und drücke die gewünschte Tastenkombination.",
        ["SecIndex"] = "SUCH-INDEX",
        ["BtnReindex"] = "Index neu",
        ["BtnAddFolder"] = "Ordner +",
        ["TogAutostart"] = "Mit Windows starten",
        ["BtnExit"] = "SearchFlow beenden",

        ["TrayToggle"] = "Suche öffnen / fokussieren",
        ["TrayReindex"] = "Index neu aufbauen",
        ["TraySettings"] = "Einstellungen…",
        ["TrayExit"] = "Beenden",

        ["BadgeCopied"] = "Kopiert ✓",
        ["BadgeImageCopied"] = "Bild kopiert ✓",
        ["BadgeCleared"] = "Geleert ✓",
        ["BadgeThemeApplied"] = "Theme aktiv ✓",
        ["BadgeThemeExported"] = "Exportiert ✓",
        ["BadgeThemeCodeCopied"] = "Theme-Code kopiert ✓",
        ["BadgeThemeInvalid"] = "Ungültiges Theme"
    };

    private static readonly Dictionary<string, string> En = new(StringComparer.Ordinal)
    {
        ["Placeholder"] = "Search",
        ["FooterHint"] = "↵ Open  •  /clip  •  /timer  •  /note  •  /sc  •  /theme  •  /plugins",
        ["SettingsTitle"] = "  Settings",
        ["Done"] = "Done",

        ["PosSpotlightTitle"] = "Spotlight popup active",
        ["PosSpotlightSub"] = "Switch to Desktop Widget to reposition",
        ["PosLockedBtn"] = "Locked",
        ["PosUnlockedTitle"] = "Bar is unlocked",
        ["PosUnlockedSub"] = "Drag the bar — snap guides are active",
        ["PosLockBtn"] = "Lock",
        ["PosLockedTitle"] = "Position locked",
        ["PosLockedSub"] = "Click Move to drag the bar freely",
        ["PosMoveBtn"] = "Move",

        ["TabDesign"] = "Design",
        ["TabSearch"] = "Search",
        ["TabSystem"] = "System",

        ["SecGlassStyle"] = "GLASS STYLE",
        ["BlurLabel"] = "Blur radius",
        ["OpacityLabel"] = "Glass tint",
        ["RefractionLabel"] = "Edge softness",
        ["BtnExportTheme"] = "Export",
        ["BtnImportTheme"] = "Import",
        ["BtnCopyThemeCode"] = "Copy code",

        ["SecModeBg"] = "MODE & BACKDROP",
        ["ModeWidget"] = "Desktop widget",
        ["ModeSpotlight"] = "Spotlight popup",
        ["TogDesktopIcons"] = "Show desktop icons through glass",
        ["TogAlwaysOnTop"] = "Always on top",
        ["BtnCenter"] = "Center",
        ["BtnReloadWallpaper"] = "Reload wallpaper",

        ["SecSearchSources"] = "SEARCH SOURCES",
        ["TogApps"] = "Apps & programs",
        ["TogFiles"] = "Files & folders",
        ["TogWholePc"] = "Entire PC (C:\\, D:\\)",
        ["TogCalc"] = "Calculator & units",
        ["TogDisplayFlow"] = "DisplayFlow profiles",
        ["TogSystemCmds"] = "System commands & settings",

        ["SecExtrasVoice"] = "EXTRAS & VOICE",
        ["TogClipboard"] = "Clipboard history (/clip)",
        ["TogGlobalClip"] = "Global clipboard search",
        ["TogNotesTimer"] = "Notes & timer (/note, /timer)",
        ["TogShortcuts"] = "Custom shortcuts (/sc)",
        ["TogPlugins"] = "Slash plugins (/plugins)",
        ["TogLivePreview"] = "Live file preview",
        ["TogInterestFeed"] = "Suggestions on empty bar",
        ["SecSpeech"] = "VOICE RECOGNITION",
        ["SpeechTip"] = "Tip: press Enter on an empty bar to toggle voice input.",
        ["BtnOpenShortcuts"] = "Open shortcuts",
        ["BtnOpenPlugins"] = "Open plugins",

        ["SecLanguage"] = "LANGUAGE / SPRACHE",
        ["SecHotkey"] = "GLOBAL HOTKEY",
        ["BtnReset"] = "Reset",
        ["HotkeyTip"] = "Click the field and press your desired key combination.",
        ["SecIndex"] = "SEARCH INDEX",
        ["BtnReindex"] = "Reindex",
        ["BtnAddFolder"] = "Add folder",
        ["TogAutostart"] = "Launch with Windows",
        ["BtnExit"] = "Quit SearchFlow",

        ["TrayToggle"] = "Open / focus search",
        ["TrayReindex"] = "Rebuild index",
        ["TraySettings"] = "Settings…",
        ["TrayExit"] = "Quit",

        ["BadgeCopied"] = "Copied ✓",
        ["BadgeImageCopied"] = "Image copied ✓",
        ["BadgeCleared"] = "Cleared ✓",
        ["BadgeThemeApplied"] = "Theme applied ✓",
        ["BadgeThemeExported"] = "Exported ✓",
        ["BadgeThemeCodeCopied"] = "Theme code copied ✓",
        ["BadgeThemeInvalid"] = "Invalid theme"
    };
}
