namespace LMUGarage.Models;

public sealed class AppConfig
{
    public string LmuGamePath { get; set; } = string.Empty;
    public string CustomUserName { get; set; } = string.Empty;
    public bool PrivacyMode { get; set; } = false;
    public double WindowWidth { get; set; } = 1480;
    public double WindowHeight { get; set; } = 840;
    public bool IsMaximized { get; set; } = false;
    public bool MainWindowTopmost { get; set; } = false;
    public double OverlayLeft { get; set; } = -1;
    public double OverlayTop { get; set; } = -1;
    public double OverlayWidth { get; set; } = 440;
    public double OverlayHeight { get; set; } = 560;
    public double OverlayOpacity { get; set; } = 0.92;
    public bool OverlayAutoHideOnTrack { get; set; } = true;
    public uint OverlayHotkeyModifiers { get; set; } = 0x0001; // MOD_ALT
    public uint OverlayHotkeyKey { get; set; } = 0x47; // VK_G
    public double ResultsSplitRatio { get; set; } = 0.28;
    public int CurrentAiStrengthPercent { get; set; } = 95;
    public double UiFontScale { get; set; } = 1.0;
    public Dictionary<string, int> SessionAiStrengthOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public double PitBarLeft { get; set; } = -1;
    public double PitBarTop { get; set; } = -1;
    public double PitBarOpacity { get; set; } = 0.92;
    public bool PitBarSoundEnabled { get; set; } = true;
    public string LastSetupAPath { get; set; } = string.Empty;
    public string LastSetupBPath { get; set; } = string.Empty;
    public Dictionary<string, SetupAnnotation> SetupAnnotations { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class SetupAnnotation
{
    public string Tag { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
}
