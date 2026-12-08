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

    // v1.4.0 Focused Live HUD (Pit Exit Prediction + Weather/Grip + Presets)
    public HudConfig Hud { get; set; } = new();
}

public sealed class HudWidgetLayout
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Scale { get; set; } = 1.0;
    public bool Visible { get; set; } = true;
    /// <summary>Optional per-widget background opacity override (0.0~1.0). Null = inherit global BackgroundOpacity.</summary>
    public double? Opacity { get; set; }
}

public sealed class HudConfig
{
    public bool DemoMode { get; set; } = true;
    /// <summary>Only display HUD overlay while Le Mans Ultimate is foreground and actively driving on track.</summary>
    public bool OnlyShowWhenGameFocused { get; set; } = true;
    /// <summary>When true, holding left mouse button on any HUD widget for LongPressDragMs enters drag mode.</summary>
    public bool AllowLongPressDrag { get; set; } = true;
    /// <summary>Long-press hold duration in milliseconds before dragging starts.</summary>
    public int LongPressDragMs { get; set; } = 400;
    public bool ClickThroughLocked { get; set; } = true;
    /// <summary>0.0 = fully transparent background, 0.85 = default motorsport dark glass.</summary>
    public double BackgroundOpacity { get; set; } = 0.85;
    public double GlobalScale { get; set; } = 1.0;
    public string ActivePreset { get; set; } = "Race"; // Race | Qualify | Practice | Custom
    public bool AutoSwitchPresetBySession { get; set; } = true;
    public string PracticeAutoPreset { get; set; } = "Practice";
    public string QualifyAutoPreset { get; set; } = "Qualify";
    public string RaceAutoPreset { get; set; } = "Race";
    public Dictionary<string, HudWidgetLayout> Widgets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, HudPresetProfile> SavedPresets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class HudPresetProfile
{
    public string Name { get; set; } = string.Empty;
    public double BackgroundOpacity { get; set; } = 0.85;
    public double GlobalScale { get; set; } = 1.0;
    public Dictionary<string, HudWidgetLayout> Widgets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class SetupAnnotation
{
    public string Tag { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
}
