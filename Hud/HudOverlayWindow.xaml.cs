using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LMUGarage.Models;

namespace LMUGarage.Hud;

public partial class HudOverlayWindow : Window
{
    private HudConfig? _hudConfig;
    private Action? _saveConfig;
    private Action<bool>? _onVisibilityChanged;

    private readonly DispatcherTimer _interactionTimer;
    private bool _overlayActive;
    private readonly System.Diagnostics.Stopwatch _slowTierWatch = System.Diagnostics.Stopwatch.StartNew();
    private bool _forceSlowTierNext = true;

    private static readonly Dictionary<string, SolidColorBrush> FrozenBrushCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, (double Left, double Top)> DefaultPositions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Weather"]    = (1568, 28),
        ["PitPredict"] = (1508, 862)
    };

    private static readonly Dictionary<string, string> WidgetDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Weather"]    = "天气 / 湿度 / 抓地力",
        ["PitPredict"] = "进出站落点预测"
    };

    public HudOverlayWindow()
    {
        InitializeComponent();
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;

        _interactionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        _interactionTimer.Tick += InteractionTimer_Tick;

        SourceInitialized += (_, _) => ApplyAlwaysClickThroughStyle();
        Closed += (_, _) => _interactionTimer.Stop();
    }

    private static SolidColorBrush BrushOf(string hex)
    {
        if (FrozenBrushCache.TryGetValue(hex, out var cached))
            return cached;
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        FrozenBrushCache[hex] = brush;
        return brush;
    }

    public void BindConfig(HudConfig hudConfig, Action saveConfig, Action<bool>? onVisibilityChanged = null)
    {
        _hudConfig = hudConfig;
        _saveConfig = saveConfig;
        _onVisibilityChanged = onVisibilityChanged;
        ApplyConfig();
    }

    public void StartOverlay()
    {
        _overlayActive = true;
        _lastCheckedFgHwnd = IntPtr.Zero;
        _forceSlowTierNext = true;
        CancelLongPressOrDrag(restoreStyle: true);
        UpdateVisibilityByGameFocus();
        _interactionTimer.Start();
    }

    public void StopOverlay()
    {
        _overlayActive = false;
        _interactionTimer.Stop();
        CancelLongPressOrDrag(restoreStyle: true);
        if (IsVisible)
        {
            Hide();
            _onVisibilityChanged?.Invoke(false);
        }
    }

    private Dictionary<string, Border> GetWidgetMap() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Weather"]    = WidgetWeather,
        ["PitPredict"] = WidgetPitPredict
    };

    public void ApplyConfig()
    {
        if (_hudConfig == null) return;
        _hudConfig.Widgets ??= new Dictionary<string, HudWidgetLayout>(StringComparer.OrdinalIgnoreCase);

        double globalScale = Math.Clamp(_hudConfig.GlobalScale <= 0 ? 1.0 : _hudConfig.GlobalScale, 0.70, 1.45);
        var map = GetWidgetMap();
        foreach (var (key, border) in map)
        {
            if (!_hudConfig.Widgets.TryGetValue(key, out var layout))
            {
                var def = DefaultPositions.TryGetValue(key, out var d) ? d : (Left: 40.0, Top: 40.0);
                layout = new HudWidgetLayout { Left = def.Left, Top = def.Top, Scale = 1.0, Visible = true };
                _hudConfig.Widgets[key] = layout;
            }

            Canvas.SetLeft(border, layout.Left);
            Canvas.SetTop(border, layout.Top);
            border.Visibility = layout.Visible ? Visibility.Visible : Visibility.Collapsed;
            double combinedScale = Math.Clamp(globalScale * (layout.Scale <= 0 ? 1.0 : layout.Scale), 0.65, 1.55);
            border.LayoutTransform = Math.Abs(combinedScale - 1.0) < 0.01
                ? Transform.Identity
                : new ScaleTransform(combinedScale, combinedScale);
            ApplyNormalWidgetStyle(border, key);
        }

        _forceSlowTierNext = true;
        if (_overlayActive)
            UpdateVisibilityByGameFocus();
    }

    private void ApplyNormalWidgetStyle(Border border, string? widgetKey = null)
    {
        if (_hudConfig == null) return;
        double rawAlpha = _hudConfig.BackgroundOpacity;
        if (!string.IsNullOrEmpty(widgetKey)
            && _hudConfig.Widgets != null
            && _hudConfig.Widgets.TryGetValue(widgetKey, out var wl)
            && wl.Opacity.HasValue)
        {
            rawAlpha = wl.Opacity.Value;
        }
        else if (string.IsNullOrEmpty(widgetKey) && _hudConfig.Widgets != null)
        {
            foreach (var (k, b) in GetWidgetMap())
            {
                if (ReferenceEquals(b, border) && _hudConfig.Widgets.TryGetValue(k, out var found) && found.Opacity.HasValue)
                {
                    rawAlpha = found.Opacity.Value;
                    break;
                }
            }
        }

        double bgAlpha = Math.Clamp(rawAlpha, 0.0, 0.95);
        byte a = (byte)Math.Round(bgAlpha * 255.0);
        if (bgAlpha <= 0.03)
        {
            border.Background = Brushes.Transparent;
            border.BorderBrush = Brushes.Transparent;
            border.BorderThickness = new Thickness(0);
        }
        else
        {
            border.Background = new SolidColorBrush(Color.FromArgb(a, 14, 19, 30));
            border.BorderBrush = new SolidColorBrush(Color.FromArgb((byte)Math.Min(160, a + 20), 59, 73, 102));
            border.BorderThickness = new Thickness(1);
        }
    }

    public void ApplyPreset(string presetName)
    {
        if (_hudConfig == null) return;
        _hudConfig.ActivePreset = presetName;
        _hudConfig.SavedPresets ??= new Dictionary<string, HudPresetProfile>(StringComparer.OrdinalIgnoreCase);
        _hudConfig.Widgets ??= new Dictionary<string, HudWidgetLayout>(StringComparer.OrdinalIgnoreCase);

        if (_hudConfig.SavedPresets.TryGetValue(presetName, out var saved))
        {
            _hudConfig.BackgroundOpacity = Math.Clamp(saved.BackgroundOpacity, 0.0, 0.95);
            _hudConfig.GlobalScale = Math.Clamp(saved.GlobalScale <= 0 ? 1.0 : saved.GlobalScale, 0.70, 1.45);

            foreach (var key in DefaultPositions.Keys)
            {
                if (saved.Widgets.TryGetValue(key, out var sl))
                {
                    _hudConfig.Widgets[key] = new HudWidgetLayout
                    {
                        Left = sl.Left,
                        Top = sl.Top,
                        Scale = sl.Scale <= 0 ? 1.0 : sl.Scale,
                        Visible = sl.Visible,
                        Opacity = sl.Opacity
                    };
                }
            }
        }
        else
        {
            foreach (var key in DefaultPositions.Keys)
            {
                if (!_hudConfig.Widgets.TryGetValue(key, out var layout))
                {
                    var def = DefaultPositions[key];
                    layout = new HudWidgetLayout { Left = def.Left, Top = def.Top, Scale = 1.0, Visible = true };
                    _hudConfig.Widgets[key] = layout;
                }

                if (presetName.Equals("Qualify", StringComparison.OrdinalIgnoreCase))
                    layout.Visible = key == "Weather";
                else
                    layout.Visible = true; // Race & Practice show Weather + PitPredict
            }
        }

        _saveConfig?.Invoke();
        ApplyConfig();
    }

    public void ResetDefaultLayout()
    {
        if (_hudConfig == null) return;
        foreach (var (key, pos) in DefaultPositions)
        {
            if (!_hudConfig.Widgets.TryGetValue(key, out var layout))
            {
                layout = new HudWidgetLayout();
                _hudConfig.Widgets[key] = layout;
            }
            layout.Left = pos.Left;
            layout.Top = pos.Top;
            layout.Scale = 1.0;
        }
        _saveConfig?.Invoke();
        ApplyConfig();
    }

    public void ApplyFrame(HudTelemetryFrame frame)
    {
        bool runSlowTier = _forceSlowTierNext || _slowTierWatch.ElapsedMilliseconds >= 100;
        if (runSlowTier)
        {
            _forceSlowTierNext = false;
            _slowTierWatch.Restart();
        }

        // Fast tier: Pit lane speed limiter updates at full refresh rate when in pit lane
        if (WidgetPitPredict.Visibility == Visibility.Visible && (runSlowTier || frame.PitPrediction.InPitLane))
            RenderPitPrediction(frame.PitPrediction);

        if (runSlowTier && WidgetWeather.Visibility == Visibility.Visible)
            RenderWeather(frame.Weather, frame.SessionPresetKind);
    }

    public static void RenderPreviewImage(string outputPngPath)
    {
        var win = new HudOverlayWindow { Width = 1920, Height = 1080 };
        win.BindConfig(new HudConfig { DemoMode = true, OnlyShowWhenGameFocused = false }, () => { });
        win.ApplyFrame(HudSampleDataFactory.CreateDemoFrame());
        win.Measure(new Size(1920, 1080));
        win.Arrange(new Rect(0, 0, 1920, 1080));
        win.UpdateLayout();

        var rtb = new RenderTargetBitmap(1920, 1080, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(win.HudCanvas);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        Directory.CreateDirectory(Path.GetDirectoryName(outputPngPath)!);
        using var fs = File.Create(outputPngPath);
        encoder.Save(fs);
    }
}
