namespace SearchFlow.Models;

public class ThemePreset
{
    public string Name { get; set; } = "Custom";
    public string? Author { get; set; }
    public SearchFlowTheme Theme { get; set; } = SearchFlowTheme.LiquidGlass;
    public double BlurRadius { get; set; } = 22.0;
    public double GlassOpacity { get; set; } = 0.22;
    public double RefractionStrength { get; set; } = 0.0;
    public bool IncludeDesktopIconsInBlur { get; set; } = true;
    public string? CustomTintHex { get; set; }
}
