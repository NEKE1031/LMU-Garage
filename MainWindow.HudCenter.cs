using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LMUGarage.Hud;
using LMUGarage.Models;
using LMUGarage.Services;
using Microsoft.Win32;

namespace LMUGarage;

public partial class MainWindow
{
    private HudOverlayWindow? _hudOverlay;
    private readonly LmuLiveHudService _liveHudService = new();
    private CancellationTokenSource? _hudSampleCts;
    private Thread? _hudSampleThread;
    private bool _isHudRunning;
    private volatile HudTelemetryFrame? _latestHudFrame;
    private volatile bool _latestIsLiveGame;
    private long _hudFrameSeq;
    private long _lastRenderedFrameSeq = -1;
    private readonly System.Diagnostics.Stopwatch _hudMetaWatch = System.Diagnostics.Stopwatch.StartNew();
    private string? _lastAutoPresetKind;
    private bool _highResTimerEnabled;
    private string _lastTelemetrySourceBadge = string.Empty;

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    private sealed record HudPresetComboEntry(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    private void InitializeHudAndVoiceCenter()
    {
        _config.Hud ??= new HudConfig();
        _config.Hud.SavedPresets ??= new Dictionary<string, HudPresetProfile>(StringComparer.OrdinalIgnoreCase);

        _isInitializing = true;
        SyncAllHudUiFromConfig();
        RefreshHudPresetCombo(_config.Hud.ActivePreset);
        UpdateHudLockButtonVisual();
        _isInitializing = false;

        UpdateHudStrategyLinkSummary();
    }

    private void ShutdownHudAndVoiceCenter()
    {
        StopHud240HzLoop();
        _liveHudService.Dispose();
        if (_hudOverlay != null)
        {
            _hudOverlay.StopOverlay();
            _hudOverlay.Close();
            _hudOverlay = null;
        }
    }

    private void SetHighResTimer(bool enable)
    {
        if (enable && !_highResTimerEnabled)
        {
            try { timeBeginPeriod(1); _highResTimerEnabled = true; } catch { }
        }
        else if (!enable && _highResTimerEnabled)
        {
            try { timeEndPeriod(1); } catch { }
            _highResTimerEnabled = false;
        }
    }

    private void StartHud240HzLoop()
    {
        StopHud240HzLoop();
        _isHudRunning = true;
        _lastAutoPresetKind = null;
        SetHighResTimer(true);
        _lastRenderedFrameSeq = -1;
        _hudSampleCts = new CancellationTokenSource();
        var ct = _hudSampleCts.Token;

        _hudSampleThread = new Thread(() => Hud240HzSamplerLoop(ct))
        {
            Name = "LMU-240Hz-Telemetry",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        _hudSampleThread.Start();
        CompositionTarget.Rendering += HudOverlay_CompositionRendering;
    }

    private void StopHud240HzLoop()
    {
        _isHudRunning = false;
        CompositionTarget.Rendering -= HudOverlay_CompositionRendering;
        try { _hudSampleCts?.Cancel(); } catch { }
        try { _hudSampleThread?.Join(150); } catch { }
        try { _hudSampleCts?.Dispose(); } catch { }
        _hudSampleCts = null;
        _hudSampleThread = null;
        SetHighResTimer(false);
    }

    private void Hud240HzSamplerLoop(CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        const double targetPeriodMs = 1000.0 / 240.0; // 4.166ms = true 240Hz

        while (!ct.IsCancellationRequested)
        {
            double startMs = sw.Elapsed.TotalMilliseconds;
            try
            {
                var fastFrame = _liveHudService.TryPollSharedMemoryFast(_config.Hud, _lastStrategyPlan, _config.PrivacyMode);
                if (fastFrame != null)
                {
                    _latestHudFrame = fastFrame;
                    _latestIsLiveGame = true;
                    Interlocked.Increment(ref _hudFrameSeq);

                    if (!fastFrame.IsDrivingOnTrack)
                    {
                        if (ct.WaitHandle.WaitOne(100)) break;
                        continue;
                    }

                    double elapsed = sw.Elapsed.TotalMilliseconds - startMs;
                    double remain = targetPeriodMs - elapsed;
                    if (remain > 2.2)
                        Thread.Sleep((int)(remain - 1.5));
                    while (!ct.IsCancellationRequested && (sw.Elapsed.TotalMilliseconds - startMs) < targetPeriodMs)
                        Thread.SpinWait(40);
                }
                else
                {
                    var (frame, isLive) = _liveHudService.PollFrameAsync(_config.Hud, _lastStrategyPlan, _config.PrivacyMode, ct)
                        .GetAwaiter().GetResult();
                    _latestHudFrame = frame;
                    _latestIsLiveGame = isLive;
                    Interlocked.Increment(ref _hudFrameSeq);
                    if (ct.WaitHandle.WaitOne(100)) break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.WaitHandle.WaitOne(100)) break;
            }
        }
    }

    private void HudOverlay_CompositionRendering(object? sender, EventArgs e)
    {
        if (!_isHudRunning || _hudOverlay == null)
            return;

        long seq = Volatile.Read(ref _hudFrameSeq);
        if (seq == _lastRenderedFrameSeq)
            return;
        _lastRenderedFrameSeq = seq;

        var frame = _latestHudFrame;
        bool isLiveGame = _latestIsLiveGame;
        bool isOnTrack = isLiveGame && frame?.IsDrivingOnTrack == true;
        _hudOverlay.UpdateTrackDrivingState(isOnTrack, isLiveGame);

        if (frame != null && _hudOverlay.IsVisible)
            _hudOverlay.ApplyFrame(frame);

        if (_hudMetaWatch.ElapsedMilliseconds < 100)
            return;
        _hudMetaWatch.Restart();

        if (frame != null)
        {
            string modeZh = frame.SessionPresetKind switch
            {
                "Practice" => "练习赛",
                "Qualify"  => "排位赛",
                _          => "正赛"
            };

            if (frame.IsLiveSharedMemory)
            {
                string stateText = frame.IsDrivingOnTrack ? $"{modeZh} · 赛道驾驶中" : $"{modeZh} · 菜单/设置/车库待命";
                UpdateTelemetrySourceBadge($"🟢 240Hz {frame.TelemetrySourceLabel} · {stateText}", "#34D399");
                if (BannerSmmpGuide != null) BannerSmmpGuide.Visibility = Visibility.Collapsed;
            }
            else if (isLiveGame)
            {
                string stateText = frame.IsDrivingOnTrack ? $"{modeZh} · 赛道驾驶中" : "菜单/设置/车库待命";
                UpdateTelemetrySourceBadge($"🟡 REST 实时连接 · {stateText}", "#FBBF24");
                if (BannerSmmpGuide != null) BannerSmmpGuide.Visibility = Visibility.Visible;
            }
            else
            {
                UpdateTelemetrySourceBadge("🔵 离线演示模式", "#38BDF8");
                if (BannerSmmpGuide != null) BannerSmmpGuide.Visibility = Visibility.Collapsed;
            }

            if (isOnTrack && _config.Hud.AutoSwitchPresetBySession
                && !string.Equals(_lastAutoPresetKind, frame.SessionPresetKind, StringComparison.OrdinalIgnoreCase))
            {
                _lastAutoPresetKind = frame.SessionPresetKind;
                string targetPreset = ResolveAutoPresetForSession(frame.SessionPresetKind);
                ApplyHudPreset(targetPreset, showFeedback: false);
                SetPresetFeedback($"🔄 检测到{modeZh}，已自动切换预设「{FormatPresetDisplayName(targetPreset)}」", "#38BDF8");
            }
        }
        else
        {
            UpdateTelemetrySourceBadge("⚪ 等待进入 LMU 赛道...", "#94A3B8");
        }
    }

    private void SyncAllHudUiFromConfig()
    {
        ChkHudOnlyInGame.IsChecked = _config.Hud.OnlyShowWhenGameFocused;
        ChkHudAutoSwitchPreset.IsChecked = _config.Hud.AutoSwitchPresetBySession;
        if (PanelAutoSwitchMapping != null)
            PanelAutoSwitchMapping.IsEnabled = _config.Hud.AutoSwitchPresetBySession;
        ChkHudDemoMode.IsChecked = _config.Hud.DemoMode;
        SliderHudBgOpacity.Value = Math.Clamp(_config.Hud.BackgroundOpacity, 0.0, 0.95) * 100.0;
        TxtHudBgOpacityVal.Text = $"{(int)Math.Round(SliderHudBgOpacity.Value)}%";
        SliderHudGlobalScale.Value = Math.Clamp((_config.Hud.GlobalScale <= 0 ? 1.0 : _config.Hud.GlobalScale) * 100.0, 75.0, 135.0);
        TxtHudGlobalScaleVal.Text = $"{(int)Math.Round(SliderHudGlobalScale.Value)}%";

        SyncHudWidgetCheckboxesFromConfig();
        SyncSelectedWidgetOpacityUi();
    }

    private void SyncHudWidgetCheckboxesFromConfig()
    {
        bool IsVis(string key) => !_config.Hud.Widgets.TryGetValue(key, out var l) || l.Visible;
        ChkWidgetWeather.IsChecked = IsVis("Weather");
        ChkWidgetPitPredict.IsChecked = IsVis("PitPredict");
    }

    private string GetSelectedOpacityWidgetKey()
    {
        if (ComboWidgetOpacityTarget?.SelectedItem is ComboBoxItem item && item.Tag is string key && !string.IsNullOrEmpty(key))
            return key;
        return "PitPredict";
    }

    private void SyncSelectedWidgetOpacityUi()
    {
        if (SliderWidgetOpacity == null || TxtWidgetOpacityVal == null) return;
        string key = GetSelectedOpacityWidgetKey();
        bool prev = _isInitializing;
        _isInitializing = true;
        if (_config.Hud.Widgets.TryGetValue(key, out var layout) && layout.Opacity.HasValue)
        {
            double pct = Math.Clamp(layout.Opacity.Value, 0.0, 0.95) * 100.0;
            SliderWidgetOpacity.Value = pct;
            TxtWidgetOpacityVal.Text = $"{(int)Math.Round(pct)}%（独立）";
        }
        else
        {
            double pct = Math.Clamp(_config.Hud.BackgroundOpacity, 0.0, 0.95) * 100.0;
            SliderWidgetOpacity.Value = pct;
            TxtWidgetOpacityVal.Text = $"跟随全局 ({(int)Math.Round(pct)}%)";
        }
        _isInitializing = prev;
    }

    private void WidgetOpacityTarget_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        SyncSelectedWidgetOpacityUi();
    }

    private void WidgetOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing || !IsLoaded) return;
        string key = GetSelectedOpacityWidgetKey();
        if (!_config.Hud.Widgets.TryGetValue(key, out var layout))
        {
            layout = new HudWidgetLayout { Visible = true };
            _config.Hud.Widgets[key] = layout;
        }
        layout.Opacity = Math.Round(SliderWidgetOpacity.Value / 100.0, 2);
        TxtWidgetOpacityVal.Text = $"{(int)Math.Round(SliderWidgetOpacity.Value)}%（独立）";
        _store.SaveConfig(_config);
        _hudOverlay?.ApplyConfig();
    }

    private void ResetWidgetOpacity_Click(object sender, RoutedEventArgs e)
    {
        string key = GetSelectedOpacityWidgetKey();
        if (_config.Hud.Widgets.TryGetValue(key, out var layout))
        {
            layout.Opacity = null;
            _store.SaveConfig(_config);
            _hudOverlay?.ApplyConfig();
        }
        SyncSelectedWidgetOpacityUi();
    }

    private void UpdateHudStrategyLinkSummary()
    {
        if (TxtHudLinkedStrategy == null) return;
        if (_lastStrategyPlan == null)
        {
            TxtHudLinkedStrategy.Text = "尚未计算赛前策略：点击右侧「前往调整赛前策略」自动联动进出站预测与停站耗时。";
            return;
        }
        var nextPit = _lastStrategyPlan.Stints.FirstOrDefault(s => s.PitLap.HasValue);
        TxtHudLinkedStrategy.Text = nextPit != null
            ? $"已联动当前策略：预计 {_lastStrategyPlan.PitStopsNeeded} 停 · 首个窗口 L{nextPit.PitLap}（{nextPit.ActionSummary}）"
            : $"已联动当前策略：0 停直跑（起步油 {_lastStrategyPlan.RecommendedStartFuelPct}% / VE {_lastStrategyPlan.RecommendedStartVePct}%）。";
    }

    private void ToggleLiveHud_Click(object sender, RoutedEventArgs e)
    {
        if (_isHudRunning)
        {
            StopHud240HzLoop();
            _hudOverlay?.StopOverlay();
            UpdateLiveHudButtonVisual(isShowingNow: false);
            UpdateTelemetrySourceBadge("⚪ 遥测待机（HUD 已关闭）", "#94A3B8");
            return;
        }

        if (_hudOverlay == null)
        {
            _hudOverlay = new HudOverlayWindow();
            _hudOverlay.BindConfig(_config.Hud, () => _store.SaveConfig(_config), visible =>
            {
                Dispatcher.BeginInvoke(() => UpdateLiveHudButtonVisual(visible));
            });
        }
        else
        {
            _hudOverlay.ApplyConfig();
        }

        _hudOverlay.StartOverlay();
        StartHud240HzLoop();
        UpdateLiveHudButtonVisual(_hudOverlay.IsVisible);
        UpdateHudLockButtonVisual();
    }

    private void UpdateLiveHudButtonVisual(bool isShowingNow)
    {
        if (BtnToggleLiveHud == null) return;
        if (!_isHudRunning)
            BtnToggleLiveHud.Content = "📡 开启赛中实时 HUD";
        else if (isShowingNow)
            BtnToggleLiveHud.Content = "📡 关闭赛中实时 HUD（覆盖中）";
        else
            BtnToggleLiveHud.Content = "📡 关闭赛中实时 HUD（等待进入赛道）";
    }

    private void ToggleHudLock_Click(object sender, RoutedEventArgs e)
    {
        _config.Hud.AllowLongPressDrag = !_config.Hud.AllowLongPressDrag;
        _store.SaveConfig(_config);
        _hudOverlay?.ApplyConfig();
        UpdateHudLockButtonVisual();
    }

    private void UpdateHudLockButtonVisual()
    {
        if (BtnToggleHudLock == null) return;
        BtnToggleHudLock.Content = _config.Hud.AllowLongPressDrag
            ? "✋ 长按拖动：已开启 (0.4秒)"
            : "🔒 位置已锁定（禁止拖动）";
    }

    private void ResetHudLayout_Click(object sender, RoutedEventArgs e)
    {
        if (_hudOverlay != null)
        {
            _hudOverlay.ResetDefaultLayout();
        }
        else
        {
            _config.Hud.Widgets.Clear();
            _store.SaveConfig(_config);
        }
        SyncHudWidgetCheckboxesFromConfig();
        SyncSelectedWidgetOpacityUi();
    }

    private void HudPresetRace_Click(object sender, RoutedEventArgs e) => ApplyHudPreset("Race", showFeedback: true);
    private void HudPresetQualify_Click(object sender, RoutedEventArgs e) => ApplyHudPreset("Qualify", showFeedback: true);
    private void HudPresetPractice_Click(object sender, RoutedEventArgs e) => ApplyHudPreset("Practice", showFeedback: true);

    private void ApplyHudPreset(string preset, bool showFeedback = false)
    {
        _config.Hud.SavedPresets ??= new Dictionary<string, HudPresetProfile>(StringComparer.OrdinalIgnoreCase);
        _config.Hud.ActivePreset = preset;

        if (_hudOverlay != null)
        {
            _hudOverlay.ApplyPreset(preset);
        }
        else if (_config.Hud.SavedPresets.TryGetValue(preset, out var saved))
        {
            ApplyPresetProfileToConfig(saved);
            _store.SaveConfig(_config);
        }
        else
        {
            foreach (var key in new[] { "Weather", "PitPredict" })
            {
                if (!_config.Hud.Widgets.TryGetValue(key, out var layout))
                {
                    layout = new HudWidgetLayout();
                    _config.Hud.Widgets[key] = layout;
                }
                layout.Visible = !preset.Equals("Qualify", StringComparison.OrdinalIgnoreCase) || key == "Weather";
            }
            _store.SaveConfig(_config);
        }

        _isInitializing = true;
        SyncAllHudUiFromConfig();
        RefreshHudPresetCombo(preset);
        _isInitializing = false;

        if (showFeedback)
            SetPresetFeedback($"✅ 已加载预设「{FormatPresetDisplayName(preset)}」", "#34D399");
    }

    private void ApplyPresetProfileToConfig(HudPresetProfile saved)
    {
        _config.Hud.BackgroundOpacity = Math.Clamp(saved.BackgroundOpacity, 0.0, 0.95);
        _config.Hud.GlobalScale = Math.Clamp(saved.GlobalScale <= 0 ? 1.0 : saved.GlobalScale, 0.70, 1.45);
        _config.Hud.Widgets ??= new Dictionary<string, HudWidgetLayout>(StringComparer.OrdinalIgnoreCase);

        foreach (var (key, sl) in saved.Widgets)
        {
            if (key is not ("Weather" or "PitPredict")) continue;
            _config.Hud.Widgets[key] = new HudWidgetLayout
            {
                Left = sl.Left,
                Top = sl.Top,
                Scale = sl.Scale <= 0 ? 1.0 : sl.Scale,
                Visible = sl.Visible,
                Opacity = sl.Opacity
            };
        }
    }

    private HudPresetProfile CaptureCurrentHudPreset(string name)
    {
        var profile = new HudPresetProfile
        {
            Name = name,
            BackgroundOpacity = _config.Hud.BackgroundOpacity,
            GlobalScale = _config.Hud.GlobalScale
        };

        foreach (var (k, v) in _config.Hud.Widgets)
        {
            if (k is not ("Weather" or "PitPredict")) continue;
            profile.Widgets[k] = new HudWidgetLayout
            {
                Left = v.Left,
                Top = v.Top,
                Scale = v.Scale <= 0 ? 1.0 : v.Scale,
                Visible = v.Visible,
                Opacity = v.Opacity
            };
        }
        return profile;
    }

    private void RefreshHudPresetCombo(string? selectKey = null)
    {
        if (ComboHudPresets == null) return;
        _config.Hud.SavedPresets ??= new Dictionary<string, HudPresetProfile>(StringComparer.OrdinalIgnoreCase);

        var builtIns = new[] { "Race", "Qualify", "Practice" };
        var entries = new List<HudPresetComboEntry>();
        foreach (var k in builtIns)
        {
            string suffix = _config.Hud.SavedPresets.ContainsKey(k) ? "（已自定义）" : "";
            entries.Add(new HudPresetComboEntry(k, $"{FormatPresetDisplayName(k)}{suffix}"));
        }

        foreach (var customKey in _config.Hud.SavedPresets.Keys
                     .Where(k => !builtIns.Contains(k, StringComparer.OrdinalIgnoreCase))
                     .OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            entries.Add(new HudPresetComboEntry(customKey, $"⭐ {customKey}"));
        }

        ComboHudPresets.ItemsSource = entries;
        string target = string.IsNullOrWhiteSpace(selectKey) ? _config.Hud.ActivePreset : selectKey;
        var match = entries.FirstOrDefault(x => x.Key.Equals(target, StringComparison.OrdinalIgnoreCase)) ?? entries[0];
        ComboHudPresets.SelectedItem = match;
        if (TxtHudPresetName != null)
            TxtHudPresetName.Text = match.Key;

        SyncAutoPresetMappingCombo(ComboAutoPresetPractice, entries, _config.Hud.PracticeAutoPreset, "Practice");
        SyncAutoPresetMappingCombo(ComboAutoPresetQualify, entries, _config.Hud.QualifyAutoPreset, "Qualify");
        SyncAutoPresetMappingCombo(ComboAutoPresetRace, entries, _config.Hud.RaceAutoPreset, "Race");
    }

    private static void SyncAutoPresetMappingCombo(ComboBox? combo, List<HudPresetComboEntry> entries, string? configuredKey, string fallbackKey)
    {
        if (combo == null) return;
        combo.ItemsSource = entries;
        string key = string.IsNullOrWhiteSpace(configuredKey) ? fallbackKey : configuredKey;
        combo.SelectedItem = entries.FirstOrDefault(x => x.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            ?? entries.FirstOrDefault(x => x.Key.Equals(fallbackKey, StringComparison.OrdinalIgnoreCase))
            ?? entries[0];
    }

    private string ResolveAutoPresetForSession(string sessionPresetKind) => sessionPresetKind switch
    {
        "Practice" => string.IsNullOrWhiteSpace(_config.Hud.PracticeAutoPreset) ? "Practice" : _config.Hud.PracticeAutoPreset,
        "Qualify"  => string.IsNullOrWhiteSpace(_config.Hud.QualifyAutoPreset) ? "Qualify" : _config.Hud.QualifyAutoPreset,
        _          => string.IsNullOrWhiteSpace(_config.Hud.RaceAutoPreset) ? "Race" : _config.Hud.RaceAutoPreset
    };

    private void AutoPresetMapping_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || !IsLoaded) return;
        if (ComboAutoPresetPractice?.SelectedItem is HudPresetComboEntry p) _config.Hud.PracticeAutoPreset = p.Key;
        if (ComboAutoPresetQualify?.SelectedItem is HudPresetComboEntry q) _config.Hud.QualifyAutoPreset = q.Key;
        if (ComboAutoPresetRace?.SelectedItem is HudPresetComboEntry r) _config.Hud.RaceAutoPreset = r.Key;
        _lastAutoPresetKind = null;
        _store.SaveConfig(_config);
    }

    private static string FormatPresetDisplayName(string key) => key.ToLowerInvariant() switch
    {
        "race" => "🏁 正赛预设 (Race)",
        "qualify" => "⚡ 排位预设 (Qualify)",
        "practice" => "🧪 练习赛预设 (Practice)",
        _ => key
    };

    private void SetPresetFeedback(string text, string colorHex)
    {
        if (TxtHudPresetFeedback == null) return;
        TxtHudPresetFeedback.Text = text;
        TxtHudPresetFeedback.Foreground = (SolidColorBrush)new BrushConverter().ConvertFromString(colorHex)!;
    }

    private void HudPresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || !IsLoaded) return;
        if (ComboHudPresets.SelectedItem is HudPresetComboEntry entry && TxtHudPresetName != null)
            TxtHudPresetName.Text = entry.Key;
    }

    private void LoadHudPreset_Click(object sender, RoutedEventArgs e)
    {
        if (ComboHudPresets.SelectedItem is HudPresetComboEntry entry)
            ApplyHudPreset(entry.Key, showFeedback: true);
    }

    private void SaveHudPreset_Click(object sender, RoutedEventArgs e)
    {
        _config.Hud.SavedPresets ??= new Dictionary<string, HudPresetProfile>(StringComparer.OrdinalIgnoreCase);

        string name = (TxtHudPresetName?.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = (ComboHudPresets.SelectedItem as HudPresetComboEntry)?.Key ?? _config.Hud.ActivePreset;
        if (string.IsNullOrWhiteSpace(name))
            name = "Custom";

        var profile = CaptureCurrentHudPreset(name);
        _config.Hud.SavedPresets[name] = profile;
        _config.Hud.ActivePreset = name;
        _store.SaveConfig(_config);

        _isInitializing = true;
        RefreshHudPresetCombo(name);
        _isInitializing = false;

        SetPresetFeedback($"💾 已保存预设「{FormatPresetDisplayName(name)}」", "#34D399");
    }

    private void DeleteHudPreset_Click(object sender, RoutedEventArgs e)
    {
        if (ComboHudPresets.SelectedItem is not HudPresetComboEntry entry)
            return;

        _config.Hud.SavedPresets ??= new Dictionary<string, HudPresetProfile>(StringComparer.OrdinalIgnoreCase);
        bool isBuiltIn = entry.Key.Equals("Race", StringComparison.OrdinalIgnoreCase)
                      || entry.Key.Equals("Qualify", StringComparison.OrdinalIgnoreCase)
                      || entry.Key.Equals("Practice", StringComparison.OrdinalIgnoreCase);

        if (!_config.Hud.SavedPresets.Remove(entry.Key))
        {
            SetPresetFeedback("ℹ️ 当前内置预设尚未自定义，无需重置", "#94A3B8");
            return;
        }

        _store.SaveConfig(_config);
        if (isBuiltIn)
        {
            ApplyHudPreset(entry.Key, showFeedback: false);
            SetPresetFeedback($"↩ 已将「{FormatPresetDisplayName(entry.Key)}」恢复为出厂默认", "#38BDF8");
        }
        else
        {
            _isInitializing = true;
            RefreshHudPresetCombo("Race");
            _isInitializing = false;
            SetPresetFeedback($"🗑️ 已删除自定义预设「{entry.Key}」", "#FBBF24");
        }
    }

    private void ExportHudPreset_Click(object sender, RoutedEventArgs e)
    {
        string presetName = (TxtHudPresetName?.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(presetName))
            presetName = _config.Hud.ActivePreset;

        var dlg = new SaveFileDialog
        {
            Title = "导出 HUD 预设文件",
            Filter = "HUD 预设 (*.json)|*.json",
            FileName = $"LMUGarage_HUD_{presetName}.json"
        };
        if (dlg.ShowDialog(this) != true)
            return;

        try
        {
            var profile = CaptureCurrentHudPreset(presetName);
            string json = JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(dlg.FileName, json);
            SetPresetFeedback($"📤 已导出预设至 {Path.GetFileName(dlg.FileName)}", "#34D399");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出预设失败：{ex.Message}", "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ImportHudPreset_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入 HUD 预设文件 (.json)",
            Filter = "HUD 预设 (*.json)|*.json|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true)
            return;

        try
        {
            var profile = JsonSerializer.Deserialize<HudPresetProfile>(File.ReadAllText(dlg.FileName));
            if (profile == null || profile.Widgets == null)
            {
                MessageBox.Show("预设文件格式无效。", "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string name = string.IsNullOrWhiteSpace(profile.Name)
                ? Path.GetFileNameWithoutExtension(dlg.FileName)
                : profile.Name.Trim();
            profile.Name = name;

            _config.Hud.SavedPresets ??= new Dictionary<string, HudPresetProfile>(StringComparer.OrdinalIgnoreCase);
            _config.Hud.SavedPresets[name] = profile;
            _store.SaveConfig(_config);

            ApplyHudPreset(name, showFeedback: false);
            SetPresetFeedback($"📥 已导入并加载预设「{FormatPresetDisplayName(name)}」", "#34D399");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导入预设失败：{ex.Message}", "导入失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void HudBgOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing || !IsLoaded) return;
        _config.Hud.BackgroundOpacity = Math.Round(SliderHudBgOpacity.Value / 100.0, 2);
        TxtHudBgOpacityVal.Text = $"{(int)Math.Round(SliderHudBgOpacity.Value)}%";
        _store.SaveConfig(_config);
        _hudOverlay?.ApplyConfig();
        SyncSelectedWidgetOpacityUi();
    }

    private void SetHudBgTransparent_Click(object sender, RoutedEventArgs e) => SliderHudBgOpacity.Value = 0;
    private void SetHudBgGlass_Click(object sender, RoutedEventArgs e) => SliderHudBgOpacity.Value = 85;

    private void HudGlobalScale_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing || !IsLoaded) return;
        _config.Hud.GlobalScale = Math.Round(SliderHudGlobalScale.Value / 100.0, 2);
        TxtHudGlobalScaleVal.Text = $"{(int)Math.Round(SliderHudGlobalScale.Value)}%";
        _store.SaveConfig(_config);
        _hudOverlay?.ApplyConfig();
    }

    private void HudOnlyInGame_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || !IsLoaded) return;
        _config.Hud.OnlyShowWhenGameFocused = ChkHudOnlyInGame.IsChecked == true;
        _store.SaveConfig(_config);
        _hudOverlay?.ApplyConfig();
        if (_hudOverlay != null)
            UpdateLiveHudButtonVisual(_hudOverlay.IsVisible);
    }

    private void HudAutoSwitchPreset_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || !IsLoaded) return;
        _config.Hud.AutoSwitchPresetBySession = ChkHudAutoSwitchPreset.IsChecked == true;
        if (PanelAutoSwitchMapping != null)
            PanelAutoSwitchMapping.IsEnabled = _config.Hud.AutoSwitchPresetBySession;
        _lastAutoPresetKind = null;
        _store.SaveConfig(_config);
    }

    private void HudDemoMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || !IsLoaded) return;
        _config.Hud.DemoMode = ChkHudDemoMode.IsChecked == true;
        _store.SaveConfig(_config);
    }

    private void HudWidgetToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || !IsLoaded || sender is not CheckBox cb || cb.Tag is not string key)
            return;

        if (!_config.Hud.Widgets.TryGetValue(key, out var layout))
        {
            layout = new HudWidgetLayout();
            _config.Hud.Widgets[key] = layout;
        }
        layout.Visible = cb.IsChecked == true;
        _store.SaveConfig(_config);
        _hudOverlay?.ApplyConfig();
    }

    private void UpdateTelemetrySourceBadge(string text, string colorHex)
    {
        if (TxtHudTelemetrySource == null || _lastTelemetrySourceBadge == text)
            return;
        _lastTelemetrySourceBadge = text;
        TxtHudTelemetrySource.Text = text;
        TxtHudTelemetrySource.Foreground = (SolidColorBrush)new BrushConverter().ConvertFromString(colorHex)!;
    }
}
