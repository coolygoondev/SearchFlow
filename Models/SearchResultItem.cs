using System.Windows.Media;

namespace SearchFlow.Models;

public enum SearchResultKind
{
    App,
    File,
    Folder,
    Calculator,
    WebSearch,
    Command,
    DisplayProfile,
    Clipboard,
    Timer,
    Note,
    Shortcut,
    Plugin,
    ThemePreset
}

public class SearchResultItem
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string Badge { get; init; } = string.Empty;
    public SearchResultKind Kind { get; init; }
    public string? TargetPath { get; init; }
    public string? Arguments { get; init; }
    public ImageSource? Icon { get; set; }
    public string Glyph { get; init; } = "●";
    public int Score { get; set; }
    public bool IsCalculatorHero { get; init; }
    public DateTime? InstalledUtc { get; init; }
    public string? PreviewImagePath { get; init; }
}
