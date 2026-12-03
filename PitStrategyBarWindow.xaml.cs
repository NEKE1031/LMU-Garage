using System.Media;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LMUGarage.Models;
using LMUGarage.Services;

namespace LMUGarage;

public partial class PitStrategyBarWindow : Window
{
    private readonly AppConfig _config;
    private readonly Action _saveConfig;
    private readonly LiveRaceTelemetryMonitor _monitor = new();
    private readonly DispatcherTimer _pollTimer;

    private FuelVeCalculationResult? _plan;
    private bool _isPolling = false;
    private int _simulatedLap = 0;
    private int _lastAlertedPitLap = -1;

    public PitStrategyBarWindow(AppConfig config, Action saveConfig)
    {
        _config = config;
        _saveConfig = saveConfig;

        InitializeComponent();

        var workArea = SystemParameters.WorkArea;
        if (_config.PitBarLeft >= 0 && _config.PitBarTop >= 0
            && _config.PitBarLeft < workArea.Right - 100
            && _config.PitBarTop < workArea.Bottom - 40)
        {
            Left = _config.PitBarLeft;
            Top = _config.PitBarTop;
        }
        else
        {
            Left = workArea.Left + (workArea.Width - Width) / 2.0;
            Top = workArea.Top + 26;
        }

        Opacity = Math.Clamp(_config.PitBarOpacity, 0.60, 1.0);
        UpdateSoundButtonVisual();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        _pollTimer.Tick += PollTimer_Tick;

        LocationChanged += (_, _) => SavePosition();
    }

    public void UpdateStrategyPlan(FuelVeCalculationResult? plan)
    {
        _plan = plan;
        _simulatedLap = 0;
        _lastAlertedPitLap = -1;
        RenderState(isConnected: false, isInSession: false, currentLap: 0, liveFuelPct: null, inPitLane: false);
    }

    public void ShowBar()
    {
        Show();
        Topmost = true;
        _pollTimer.Start();
    }

    public void HideBar()
    {
        _pollTimer.Stop();
        Hide();
    }

    public void ShutdownBar()
    {
        _pollTimer.Stop();
        SavePosition();
        Close();
    }

    private void Bar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void ToggleSound_Click(object sender, RoutedEventArgs e)
    {
        _config.PitBarSoundEnabled = !_config.PitBarSoundEnabled;
        _saveConfig();
        UpdateSoundButtonVisual();
    }

    private void SimNextLap_Click(object sender, RoutedEventArgs e)
    {
        if (_plan == null) return;
        _simulatedLap++;
        if (_simulatedLap > Math.Max(1, _plan.BaseRaceLaps))
            _simulatedLap = 1;

        double estFuel = Math.Max(4.0, 100.0 - ((_simulatedLap % Math.Max(1, _plan.MaxLapsPerStint)) * (95.0 / Math.Max(1, _plan.MaxLapsPerStint))));
        RenderState(isConnected: false, isInSession: true, currentLap: _simulatedLap, liveFuelPct: estFuel, inPitLane: false, isPreview: true);
    }

    private void CloseBar_Click(object sender, RoutedEventArgs e)
    {
        HideBar();
    }

    private void UpdateSoundButtonVisual()
    {
        BtnSoundToggle.Content = _config.PitBarSoundEnabled ? "🔔" : "🔕";
        BtnSoundToggle.ToolTip = _config.PitBarSoundEnabled
            ? "临近进站提示音：已开启（点击静音）"
            : "临近进站提示音：已静音（点击开启）";
    }

    private async void PollTimer_Tick(object? sender, EventArgs e)
    {
        if (_isPolling || !IsVisible)
            return;

        _isPolling = true;
        try
        {
            var snap = await _monitor.PollOnceAsync();
            if (!snap.IsConnected)
            {
                if (_pollTimer.Interval.TotalMilliseconds < 2000)
                    _pollTimer.Interval = TimeSpan.FromMilliseconds(2500);

                if (_simulatedLap == 0)
                    RenderState(false, false, 0, null, false);
                return;
            }

            if (_pollTimer.Interval.TotalMilliseconds > 1200)
                _pollTimer.Interval = TimeSpan.FromMilliseconds(1000);

            _simulatedLap = 0; // Real game takes priority over preview
            RenderState(true, snap.IsInSession, snap.CurrentLap, snap.FuelPercent, snap.InPitLane);
        }
        catch
        {
            // Keep polling resilient
        }
        finally
        {
            _isPolling = false;
        }
    }

    private void RenderState(bool isConnected, bool isInSession, int currentLap, double? liveFuelPct, bool inPitLane, bool isPreview = false)
    {
        if (_plan == null)
        {
            ApplyVisualTheme("#38BDF8", "#1E293B", "#7DD3FC", "#EB111827", "#334155");
            TxtBarBadge.Text = "📡 待命";
            TxtBarPrimary.Text = "请先在「赛前策略与诊断」计算本场油量/VE 策略";
            TxtBarSecondary.Text = "算好后策略将自动同步到本浮条";
            return;
        }

        if (!isInSession)
        {
            ApplyVisualTheme("#38BDF8", "#1E293B", "#7DD3FC", "#EB111827", "#334155");
            TxtBarBadge.Text = isConnected ? "📡 已连 LMU" : "📡 待命";
            TxtBarPrimary.Text = _plan.PitStopsNeeded == 0
                ? $"0 停直跑就绪 · 预计 {_plan.BaseRaceLaps} 圈 · 起步油 {_plan.RecommendedStartFuelPct}%"
                : $"策略就绪：{_plan.PitWindowHint}";
            TxtBarSecondary.Text = "进入比赛后自动倒数进站圈（可点右侧「+1圈」提前测试高亮提醒）";
            return;
        }

        string fuelLiveStr = liveFuelPct.HasValue ? $"实时油 {liveFuelPct.Value:F0}%" : "实时油 --";
        string prefix = isPreview ? "[模拟] " : "";

        if (_plan.PitStopsNeeded == 0)
        {
            ApplyVisualTheme("#10B981", "#142923", "#34D399", "#EB111827", "#065F46");
            TxtBarBadge.Text = $"{prefix}0 停直跑";
            TxtBarPrimary.Text = $"第 {currentLap} / {_plan.BaseRaceLaps} 圈 · 无需进站直跑冲线";
            TxtBarSecondary.Text = $"{fuelLiveStr} · 起步推荐油 {_plan.RecommendedStartFuelPct}%{(_plan.UsesVe ? $" / VE {_plan.RecommendedStartVePct}%" : "")}";
            return;
        }

        // Find next scheduled pit stop >= currentLap
        var nextStop = _plan.Stints.FirstOrDefault(s => s.PitLap.HasValue && s.PitLap.Value >= currentLap);
        if (nextStop == null)
        {
            ApplyVisualTheme("#10B981", "#142923", "#34D399", "#EB111827", "#065F46");
            TxtBarBadge.Text = $"{prefix}最后一段";
            TxtBarPrimary.Text = $"第 {currentLap} / {_plan.BaseRaceLaps} 圈 · 已完成所有进站，冲线！🏁";
            TxtBarSecondary.Text = $"{fuelLiveStr} · 保持节奏稳健带回";
            return;
        }

        int pitLap = nextStop.PitLap!.Value;
        int lapsToPit = pitLap - currentLap;
        string stopAction = $"补油 {nextStop.RefuelToAddPct}%{(_plan.UsesVe ? $" · 补VE {nextStop.VeToAddPct}%" : "")} · {(nextStop.ChangeTires ? "换4胎" : "不换胎")}";

        if (inPitLane)
        {
            ApplyVisualTheme("#A855F7", "#2A1838", "#E9D5FF", "#EB1A1226", "#9333EA");
            TxtBarBadge.Text = "🔧 维修区中";
            TxtBarPrimary.Text = $"正在执行 Stint {nextStop.StintIndex} 进站：{stopAction}";
            TxtBarSecondary.Text = $"注意限速器！预计停站约 {nextStop.EstimatedPitSec} 秒";
        }
        else if (lapsToPit <= 1)
        {
            // Urgent pit-now / next-lap alert!
            ApplyVisualTheme("#E11D48", "#3B1320", "#FDA4AF", "#F2241118", "#F43F5E");
            TxtBarBadge.Text = lapsToPit == 0 ? $"{prefix}🚨 本圈进站" : $"{prefix}⚠️ 下圈进站";
            TxtBarPrimary.Text = $"第 {currentLap} 圈 → L{pitLap} 进站！{stopAction}";
            TxtBarSecondary.Text = $"{fuelLiveStr} · 预计耗时 ~{nextStop.EstimatedPitSec}s · 提前在 MFD 确认补油/换胎";

            if (_config.PitBarSoundEnabled && _lastAlertedPitLap != pitLap)
            {
                _lastAlertedPitLap = pitLap;
                try { SystemSounds.Exclamation.Play(); } catch { }
            }
        }
        else if (lapsToPit == 2)
        {
            ApplyVisualTheme("#F59E0B", "#2F2110", "#FCD34D", "#EB1C1710", "#D97706");
            TxtBarBadge.Text = $"{prefix}⏳ 还有 2 圈";
            TxtBarPrimary.Text = $"第 {currentLap} 圈 · 距进站 (L{pitLap}) 剩 2 圈 · 准备 MFD";
            TxtBarSecondary.Text = $"{fuelLiveStr} · 计划：{stopAction}";
        }
        else
        {
            ApplyVisualTheme("#38BDF8", "#172538", "#7DD3FC", "#EB111827", "#334155");
            TxtBarBadge.Text = $"{prefix}Stint {nextStop.StintIndex}";
            TxtBarPrimary.Text = $"第 {currentLap} 圈 · 距进站 (L{pitLap}) 还剩 {lapsToPit} 圈";
            TxtBarSecondary.Text = $"{fuelLiveStr} · 计划：{stopAction}";
        }
    }

    private void ApplyVisualTheme(string accentHex, string badgeBgHex, string badgeFgHex, string rootBgHex, string rootBorderHex)
    {
        LeftAccent.Background = BrushFromHex(accentHex);
        PhaseBadge.Background = BrushFromHex(badgeBgHex);
        PhaseBadge.BorderBrush = BrushFromHex(accentHex);
        TxtBarBadge.Foreground = BrushFromHex(badgeFgHex);
        BarRoot.Background = BrushFromHex(rootBgHex);
        BarRoot.BorderBrush = BrushFromHex(rootBorderHex);
    }

    private static SolidColorBrush BrushFromHex(string hex)
        => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private void SavePosition()
    {
        if (!IsLoaded) return;
        _config.PitBarLeft = Left;
        _config.PitBarTop = Top;
        _saveConfig();
    }
}
