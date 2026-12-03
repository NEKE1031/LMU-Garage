using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LMUGarage.Models;
using LMUGarage.Services;

namespace LMUGarage;

public partial class GarageOverlayWindow : Window
{
    private const int VkLButton = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectStruct { public int Left; public int Top; public int Right; public int Bottom; }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RectStruct rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointStruct pt);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private readonly AppConfig _config;
    private readonly Action _saveConfig;
    private readonly Action? _onRequestEditHotkey;
    private readonly LiveGarageMonitor _monitor;
    private readonly List<GuideParamItem> _allItems;
    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _tabClickTimer;

    private GarageTabId _currentTab = GarageTabId.Basic;
    private GarageTabId? _lastNavDetectedTab = null;
    private bool _isPolling = false;
    private bool _isGameConnected = false;
    private bool _isDrivingOnTrack = false;
    private bool _wasLeftMouseDown = false;
    private bool _hiddenByTrackAutoHide = false;
    private bool _userWantsOverlayOpen = false;

    public GarageOverlayWindow(AppConfig config, Action saveConfig, string appDataDir, Action? onRequestEditHotkey = null)
    {
        _config = config;
        _saveConfig = saveConfig;
        _onRequestEditHotkey = onRequestEditHotkey;
        _monitor = new LiveGarageMonitor(appDataDir, config.LmuGamePath);
        _allItems = GarageGuideCatalog.CreateAllItems();

        InitializeComponent();
        UpdateHotkeyHint(HotkeyHelper.FormatHotkey(_config.OverlayHotkeyModifiers, _config.OverlayHotkeyKey));

        // Restore saved overlay geometry & settings
        var workArea = SystemParameters.WorkArea;
        Width = Math.Clamp(_config.OverlayWidth, 340, workArea.Width * 0.6);
        Height = Math.Clamp(_config.OverlayHeight, 380, workArea.Height * 0.9);

        if (_config.OverlayLeft >= 0 && _config.OverlayTop >= 0
            && _config.OverlayLeft < workArea.Right - 80
            && _config.OverlayTop < workArea.Bottom - 80)
        {
            Left = _config.OverlayLeft;
            Top = _config.OverlayTop;
        }
        else
        {
            Left = workArea.Right - Width - 20;
            Top = workArea.Top + 110;
        }

        double op = Math.Clamp(_config.OverlayOpacity, 0.55, 1.0);
        SliderOpacity.Value = op;
        Opacity = op;
        ChkAutoHideOnTrack.IsChecked = _config.OverlayAutoHideOnTrack;

        RefreshVisibleTabList();

        // Populate quick diagnosis & tire cheat sheet tabs inside the overlay
        var symptoms = RaceStrategyCatalog.GetDiagnosisSymptoms();
        ComboOverlaySymptom.ItemsSource = symptoms;
        if (symptoms.Count > 0)
            ComboOverlaySymptom.SelectedIndex = 0;
        OverlayTireList.ItemsSource = RaceStrategyCatalog.GetTireWindowSpecs();
        OverlayRuleList.ItemsSource = RaceStrategyCatalog.GetLmuRuleCards();

        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _pollTimer.Tick += PollTimer_Tick;

        // Lightweight read-only click watcher for LMU's 6 in-game Pit Garage tabs
        _tabClickTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(45)
        };
        _tabClickTimer.Tick += TabClickTimer_Tick;

        LocationChanged += (_, _) => SaveOverlayBounds();
        SizeChanged += (_, _) => SaveOverlayBounds();
    }

    public bool IsUserActive => _userWantsOverlayOpen;

    public void ShowOverlay()
    {
        _userWantsOverlayOpen = true;
        _hiddenByTrackAutoHide = false;
        _monitor.ResetBaseline();
        Show();
        Topmost = true;
        _pollTimer.Start();
        _tabClickTimer.Start();
    }

    public void HideOverlay()
    {
        _userWantsOverlayOpen = false;
        _hiddenByTrackAutoHide = false;
        _pollTimer.Stop();
        _tabClickTimer.Stop();
        Hide();
    }

    public void ToggleOverlay()
    {
        if (_userWantsOverlayOpen && (IsVisible || _hiddenByTrackAutoHide))
            HideOverlay();
        else
            ShowOverlay();
    }

    public void ShutdownOverlay()
    {
        _pollTimer.Stop();
        _tabClickTimer.Stop();
        SaveOverlayBounds();
        Close();
    }

    private void TabClickTimer_Tick(object? sender, EventArgs e)
    {
        bool isDown = (GetAsyncKeyState(VkLButton) & 0x8000) != 0;
        bool freshClick = isDown && !_wasLeftMouseDown;
        _wasLeftMouseDown = isDown;

        if (!freshClick || !_isGameConnected || _isDrivingOnTrack)
            return;

        // Only react when Le Mans Ultimate is the foreground window
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return;

        var sb = new StringBuilder(128);
        if (GetWindowText(fg, sb, sb.Capacity) <= 0) return;
        if (!sb.ToString().Contains("Le Mans Ultimate", StringComparison.OrdinalIgnoreCase))
            return;

        if (!GetWindowRect(fg, out var rect) || !GetCursorPos(out var pt))
            return;

        double winW = rect.Right - rect.Left;
        double winH = rect.Bottom - rect.Top;
        if (winW < 640 || winH < 360) return;

        // LMU centers its 16:9 UI canvas horizontally on ultrawide displays
        double uiW = Math.Min(winW, winH * (16.0 / 9.0));
        double uiLeft = rect.Left + (winW - uiW) / 2.0;

        double relX = (pt.X - uiLeft) / uiW;
        double relY = (pt.Y - rect.Top) / winH;

        // Vertical band of the 6 Pit Garage setup tabs ("基础 | 动力总成 | 轮胎和刹车 | 悬架 | 避震器 | 车架和空气动力")
        if (relY < 0.085 || relY > 0.145)
            return;

        GarageTabId? clickedTab = relX switch
        {
            >= 0.19 and < 0.305 => GarageTabId.Basic,
            >= 0.305 and < 0.415 => GarageTabId.Powertrain,
            >= 0.415 and < 0.530 => GarageTabId.TiresAndBrakes,
            >= 0.530 and < 0.618 => GarageTabId.Suspension,
            >= 0.618 and < 0.708 => GarageTabId.Dampers,
            >= 0.708 and <= 0.840 => GarageTabId.ChassisAndAero,
            _ => null
        };

        if (clickedTab.HasValue)
        {
            SelectTabProgrammatically(clickedTab.Value);
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void SliderOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        Opacity = SliderOpacity.Value;
        _config.OverlayOpacity = SliderOpacity.Value;
        _saveConfig();
    }

    private void ChkAutoHideOnTrack_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _config.OverlayAutoHideOnTrack = ChkAutoHideOnTrack.IsChecked == true;
        _saveConfig();
    }

    private void CloseOverlay_Click(object sender, RoutedEventArgs e)
    {
        HideOverlay();
    }

    public void UpdateHotkeyHint(string hotkeyText)
    {
        if (TxtOverlayHotkeyFooter != null)
            TxtOverlayHotkeyFooter.Text = $"快捷键 {hotkeyText} 显隐 ✎";
        if (BtnCloseOverlay != null)
            BtnCloseOverlay.ToolTip = $"隐藏悬浮窗（随时按 {hotkeyText} 重新呼出）";
    }

    private void OpenHotkeySettings_Click(object sender, MouseButtonEventArgs e)
    {
        _onRequestEditHotkey?.Invoke();
    }

    private string _activeSpecialTab = string.Empty; // "" | "diag" | "tire"

    private void GarageTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not RadioButton rb || rb.Tag == null)
            return;

        // If user clicks a tab manually while searching, clear the search box so the tab takes effect immediately
        if (TxtOverlaySearch != null && !string.IsNullOrEmpty(TxtOverlaySearch.Text))
            TxtOverlaySearch.Text = string.Empty;

        var tagStr = rb.Tag.ToString();
        if (tagStr == "diag")
        {
            _activeSpecialTab = "diag";
            GuideScrollViewer.Visibility = Visibility.Collapsed;
            OverlayDiagnosisPanel.Visibility = Visibility.Visible;
            OverlayTirePanel.Visibility = Visibility.Collapsed;
            return;
        }
        if (tagStr == "tire")
        {
            _activeSpecialTab = "tire";
            GuideScrollViewer.Visibility = Visibility.Collapsed;
            OverlayDiagnosisPanel.Visibility = Visibility.Collapsed;
            OverlayTirePanel.Visibility = Visibility.Visible;
            return;
        }

        if (int.TryParse(tagStr, out int tabInt))
        {
            _activeSpecialTab = string.Empty;
            GuideScrollViewer.Visibility = Visibility.Visible;
            OverlayDiagnosisPanel.Visibility = Visibility.Collapsed;
            OverlayTirePanel.Visibility = Visibility.Collapsed;
            _currentTab = (GarageTabId)tabInt;
            RefreshVisibleTabList();
        }
    }

    private void OverlaySearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;

        string keyword = TxtOverlaySearch.Text?.Trim() ?? string.Empty;
        bool hasQuery = !string.IsNullOrEmpty(keyword);

        TxtOverlaySearchPlaceholder.Visibility = hasQuery ? Visibility.Collapsed : Visibility.Visible;
        BtnClearOverlaySearch.Visibility = hasQuery ? Visibility.Visible : Visibility.Collapsed;

        if (!hasQuery)
        {
            TxtOverlaySearchCount.Visibility = Visibility.Collapsed;
            if (_activeSpecialTab == "diag")
            {
                GuideScrollViewer.Visibility = Visibility.Collapsed;
                OverlayDiagnosisPanel.Visibility = Visibility.Visible;
                OverlayTirePanel.Visibility = Visibility.Collapsed;
            }
            else if (_activeSpecialTab == "tire")
            {
                GuideScrollViewer.Visibility = Visibility.Collapsed;
                OverlayDiagnosisPanel.Visibility = Visibility.Collapsed;
                OverlayTirePanel.Visibility = Visibility.Visible;
            }
            else
            {
                GuideScrollViewer.Visibility = Visibility.Visible;
                OverlayDiagnosisPanel.Visibility = Visibility.Collapsed;
                OverlayTirePanel.Visibility = Visibility.Collapsed;
                RefreshVisibleTabList();
            }
            return;
        }

        // Cross-tab instant search across all 6 garage tabs (matches CN name, English SVM key, tip, or tab name)
        GuideScrollViewer.Visibility = Visibility.Visible;
        OverlayDiagnosisPanel.Visibility = Visibility.Collapsed;
        OverlayTirePanel.Visibility = Visibility.Collapsed;

        var matched = _allItems.Where(i =>
            i.NameCn.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || i.SvmKey.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || i.PlainTip.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || i.TabLabel.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .ToList();

        GuideItemsList.ItemsSource = matched;
        GuideScrollViewer?.ScrollToTop();
        TxtOverlaySearchCount.Text = $"匹配 {matched.Count} 项";
        TxtOverlaySearchCount.Visibility = Visibility.Visible;
    }

    private void ClearOverlaySearch_Click(object sender, RoutedEventArgs e)
    {
        TxtOverlaySearch.Text = string.Empty;
        TxtOverlaySearch.Focus();
    }

    private void OverlaySymptom_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ComboOverlaySymptom.SelectedItem is DiagnosisSymptom symptom)
            OverlayDiagnosisList.ItemsSource = symptom.Steps;
    }

    private void SelectTabProgrammatically(GarageTabId tab)
    {
        GuideScrollViewer.Visibility = Visibility.Visible;
        OverlayDiagnosisPanel.Visibility = Visibility.Collapsed;
        OverlayTirePanel.Visibility = Visibility.Collapsed;

        _currentTab = tab;
        RadioButton target = tab switch
        {
            GarageTabId.Basic => TabBasic,
            GarageTabId.Powertrain => TabPowertrain,
            GarageTabId.TiresAndBrakes => TabTiresBrakes,
            GarageTabId.Suspension => TabSuspension,
            GarageTabId.Dampers => TabDampers,
            GarageTabId.ChassisAndAero => TabChassisAero,
            _ => TabBasic
        };
        target.IsChecked = true;
        RefreshVisibleTabList();
    }

    private void RefreshVisibleTabList()
    {
        GuideItemsList.ItemsSource = _allItems.Where(i => i.Tab == _currentTab).ToList();
        GuideScrollViewer?.ScrollToTop();
    }

    private async void PollTimer_Tick(object? sender, EventArgs e)
    {
        if (_isPolling || !_userWantsOverlayOpen)
            return;

        _isPolling = true;
        try
        {
            var snap = await _monitor.PollOnceAsync();
            _isGameConnected = snap.IsConnected;
            _isDrivingOnTrack = snap.IsDrivingOnTrack;

            if (!snap.IsConnected)
            {
                if (_pollTimer.Interval.TotalMilliseconds < 1500)
                    _pollTimer.Interval = TimeSpan.FromMilliseconds(2000);
                LiveDot.Fill = new SolidColorBrush(Color.FromRgb(107, 114, 128));
                LiveStatusText.Text = " · 等待游戏";
                CurrentCarText.Text = "🏎️ 当前车型：未检测到运行中的 LMU（仍可手动点标签查说明）";
                return;
            }

            if (_pollTimer.Interval.TotalMilliseconds > 600)
                _pollTimer.Interval = TimeSpan.FromMilliseconds(450);

            LiveDot.Fill = new SolidColorBrush(Color.FromRgb(16, 185, 129));
            LiveStatusText.Text = snap.IsDrivingOnTrack ? " · 赛道驾驶中" : " · 已连接 LMU 车库";

            if (!string.IsNullOrWhiteSpace(snap.CarDisplayName))
            {
                CurrentCarText.Text = string.IsNullOrWhiteSpace(snap.ActiveSetupName)
                    ? $"🏎️ 当前车型：{snap.CarDisplayName}"
                    : $"🏎️ 当前车型：{snap.CarDisplayName}  ·  {snap.ActiveSetupName}";
            }

            // Auto-hide when driving on track, auto-restore when back in garage
            if (_config.OverlayAutoHideOnTrack)
            {
                if (snap.IsDrivingOnTrack && IsVisible)
                {
                    _hiddenByTrackAutoHide = true;
                    Hide();
                    return;
                }
                if (!snap.IsDrivingOnTrack && _hiddenByTrackAutoHide && _userWantsOverlayOpen)
                {
                    _hiddenByTrackAutoHide = false;
                    Show();
                    Topmost = true;
                }
            }

            // 1. Auto-switch tab if LMU /navigation/state reports a specific setup sub-tab
            if (snap.DetectedNavTab.HasValue && snap.DetectedNavTab != _lastNavDetectedTab)
            {
                _lastNavDetectedTab = snap.DetectedNavTab;
                SelectTabProgrammatically(snap.DetectedNavTab.Value);
            }

            // 2. Update live values & ranges on all matching catalog items
            if (snap.Parameters.Count > 0)
            {
                var bySvm = snap.Parameters.Values
                    .GroupBy(p => p.SvmKey, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                foreach (var item in _allItems)
                {
                    if (bySvm.TryGetValue(item.SvmKey, out var live))
                    {
                        item.LiveValueText = live.StringValue;
                        item.LiveRangeText = live.MaxInclusive > live.MinValue
                            ? $"当前档位：{live.Value}  |  本车范围：{live.MinValue} ~ {live.MaxInclusive}"
                            : (live.RawKey.StartsWith("SVM::", StringComparison.Ordinal)
                                ? $"当前档位：{live.Value}（来自当前调校文件）"
                                : $"当前档位：{live.Value}（不可调）");

                        bool changedFromOrig = !string.IsNullOrWhiteSpace(live.OriginalStringValue)
                                               && !string.Equals(live.StringValue, live.OriginalStringValue, StringComparison.Ordinal);
                        if (changedFromOrig)
                        {
                            int delta = live.Value - live.OriginalValue;
                            string deltaStr = delta == 0 ? string.Empty : (delta > 0 ? $" (+{delta} 档)" : $" ({delta} 档)");
                            item.OriginalValueText = $"↩ 原来数值：{live.OriginalStringValue} → 当前：{live.StringValue}{deltaStr}";
                        }
                        else
                        {
                            item.OriginalValueText = string.Empty;
                        }
                    }
                }
            }

            // 3. Spotlight & auto-jump whenever the player clicks < / > on any parameter in LMU!
            if (snap.LastChangedParameter != null)
            {
                var ch = snap.LastChangedParameter;
                var meta = SvmDictionary.GetParamMeta(ch.SvmKey);
                var cornerPrefix = string.IsNullOrWhiteSpace(ch.CornerLabel) ? string.Empty : $"（{ch.CornerLabel}）";

                SpotlightCard.Visibility = Visibility.Visible;
                SpotlightTitleText.Text = $"🎯 正在调整：{meta.NameCn}{cornerPrefix}";
                SpotlightValueText.Text = ch.StringValue;

                int delta = ch.Value - ch.OriginalValue;
                if (!string.Equals(ch.StringValue, ch.OriginalStringValue, StringComparison.Ordinal))
                {
                    string deltaStr = delta == 0 ? string.Empty : (delta > 0 ? $"  [+{delta} 档]" : $"  [{delta} 档]");
                    SpotlightOriginalText.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                    SpotlightOriginalText.Text = $"↩ 原来数值：{ch.OriginalStringValue}  →  当前：{ch.StringValue}{deltaStr}";
                }
                else
                {
                    SpotlightOriginalText.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
                    SpotlightOriginalText.Text = $"✓ 已回调回原来数值：{ch.OriginalStringValue}";
                }

                SpotlightRangeText.Text = ch.MaxInclusive > ch.MinValue
                    ? $"当前档位：{ch.Value}  /  本车精确范围：{ch.MinValue} ~ {ch.MaxInclusive}"
                    : $"当前档位：{ch.Value}";
                SpotlightTipText.Text = meta.PlainTip;

                foreach (var item in _allItems)
                    item.IsHighlighted = item.SvmKey.Equals(ch.SvmKey, StringComparison.OrdinalIgnoreCase);

                var targetTab = GarageGuideCatalog.MapSvmKeyToPrimaryTab(ch.SvmKey);
                if (targetTab.HasValue)
                    SelectTabProgrammatically(targetTab.Value);
            }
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

    private void SaveOverlayBounds()
    {
        if (!IsLoaded) return;
        _config.OverlayLeft = Left;
        _config.OverlayTop = Top;
        _config.OverlayWidth = Width;
        _config.OverlayHeight = Height;
        _saveConfig();
    }
}
