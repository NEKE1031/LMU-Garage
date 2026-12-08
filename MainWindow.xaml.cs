using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using LMUGarage.Models;
using LMUGarage.Services;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace LMUGarage;

public partial class MainWindow : Window
{
    private const string BaseWindowTitle = "LMU 车库管家 - Le Mans Ultimate 轻量中文助手";
    private const int HotkeyIdToggleOverlay = 0x5101;
    private const int WmHotkey = 0x0312;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly LocalStoreService _store = new();
    private readonly CarRangeSyncService _rangeSync;
    private AppConfig _config = new();
    private GarageOverlayWindow? _overlay;
    private PitStrategyBarWindow? _pitBar;
    private FuelVeCalculationResult? _lastStrategyPlan;
    private HwndSource? _hwndSource;

    private List<SetupFile> _allSetups = new();
    private List<SetupComparisonRow> _currentComparisonRows = new();
    private List<RaceSessionResult> _allSessions = new();
    private List<RaceSessionResult> _validSessions = new();
    private List<RaceSessionResult> _archivedSessions = new();
    private List<TrackCarPb> _allPbs = new();
    private List<FuelVeComboProfile> _fuelProfiles = new();
    private List<DiagnosisSymptom> _diagnosisSymptoms = new();

    private SetupFile? _activeSetupA;
    private FileSystemWatcher? _resultsWatcher;
    private string _watchedResultsDir = string.Empty;
    private readonly DispatcherTimer _resultsDebounceTimer;
    private bool _isInitializing = true;
    private bool _suppressSetupSelectionChange = false;
    private bool _suppressProgressFilterChange = false;
    private bool _suppressFuelInputChange = false;
    private bool _isRefreshing = false;
    private bool _isRecordingHotkey = false;

    public MainWindow()
    {
        _rangeSync = new CarRangeSyncService(_store.DataDirectory);
        InitializeComponent();

        _resultsDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(2000)
        };
        _resultsDebounceTimer.Tick += ResultsDebounceTimer_Tick;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!ConfirmUnsavedSetupChanges("关闭软件"))
        {
            e.Cancel = true;
            return;
        }

        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                UnregisterHotKey(hwnd, HotkeyIdToggleOverlay);
            }
            _hwndSource?.RemoveHook(WndProc);
        }
        catch
        {
            // Ignore
        }

        _overlay?.ShutdownOverlay();
        _overlay = null;
        _pitBar?.ShutdownBar();
        _pitBar = null;
        ShutdownHudAndVoiceCenter();
        DisposeResultsWatcher();

        // Remember window size & maximized state for next launch
        try
        {
            _config.IsMaximized = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Normal)
            {
                _config.WindowWidth = Width;
                _config.WindowHeight = Height;
            }
            else if (RestoreBounds.Width > 400 && RestoreBounds.Height > 300)
            {
                _config.WindowWidth = RestoreBounds.Width;
                _config.WindowHeight = RestoreBounds.Height;
            }
            _store.SaveConfig(_config);
        }
        catch
        {
            // Ignore save errors on close
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int useDark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int));

                _hwndSource = HwndSource.FromHwnd(hwnd);
                _hwndSource?.AddHook(WndProc);
            }
        }
        catch
        {
            // Ignore on older Windows versions
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyIdToggleOverlay)
            {
                if (!_isRecordingHotkey)
                    ToggleGarageOverlay();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void ToggleGarageOverlay()
    {
        _overlay ??= new GarageOverlayWindow(
            _config,
            () => _store.SaveConfig(_config),
            _store.DataDirectory,
            OpenOverlayHotkeySettingsFromOverlay);
        _overlay.ToggleOverlay();
    }

    private void OpenOverlayHotkeySettingsFromOverlay()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Show();
            Activate();
            NavSettings.IsChecked = true;
            BeginHotkeyRecording();
        });
    }

    private bool ApplyOverlayHotkey(uint modifiers, uint vk, bool showErrorOnConflict, bool persistConfig)
    {
        if (vk == 0)
        {
            modifiers = HotkeyHelper.DefaultModifiers;
            vk = HotkeyHelper.DefaultKey;
        }

        uint prevMods = _config.OverlayHotkeyModifiers;
        uint prevVk = _config.OverlayHotkeyKey == 0 ? HotkeyHelper.DefaultKey : _config.OverlayHotkeyKey;

        var hwnd = new WindowInteropHelper(this).Handle;
        bool registered = true;
        if (hwnd != IntPtr.Zero)
        {
            try
            {
                UnregisterHotKey(hwnd, HotkeyIdToggleOverlay);
                registered = RegisterHotKey(hwnd, HotkeyIdToggleOverlay, modifiers, vk);
                if (!registered)
                {
                    // Restore previous working hotkey if new one is occupied
                    RegisterHotKey(hwnd, HotkeyIdToggleOverlay, prevMods, prevVk);
                }
            }
            catch
            {
                registered = false;
            }
        }

        if (!registered)
        {
            string conflictText = HotkeyHelper.FormatHotkey(modifiers, vk);
            TxtOverlayHotkeyHint.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
            TxtOverlayHotkeyHint.Text = $"⚠️ 快捷键 {conflictText} 已被其他软件占用，请换一个组合（已保留原来的 {HotkeyHelper.FormatHotkey(prevMods, prevVk)}）。";
            if (showErrorOnConflict)
                MessageBox.Show($"快捷键 {conflictText} 已被系统或其他程序占用，请尝试换一个组合键。", "快捷键冲突", MessageBoxButton.OK, MessageBoxImage.Warning);
            UpdateHotkeyUiLabels();
            return false;
        }

        _config.OverlayHotkeyModifiers = modifiers;
        _config.OverlayHotkeyKey = vk;
        if (persistConfig)
            _store.SaveConfig(_config);

        UpdateHotkeyUiLabels();
        return true;
    }

    private void UpdateHotkeyUiLabels()
    {
        string text = HotkeyHelper.FormatHotkey(_config.OverlayHotkeyModifiers, _config.OverlayHotkeyKey);
        if (BtnToggleOverlay != null)
        {
            BtnToggleOverlay.Content = $"✨ 悬浮说明窗 ({text})";
            BtnToggleOverlay.ToolTip = $"浮在游戏调校界面最前方的迷你说明窗，按 {text} 可随时一键呼出/隐藏";
        }
        if (BtnHomeToggleOverlay != null)
            BtnHomeToggleOverlay.Content = $"✨ 打开游戏悬浮说明 ({text})";
        if (TxtOverlayHotkey != null && !_isRecordingHotkey)
        {
            TxtOverlayHotkey.Text = text;
            TxtOverlayHotkey.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
        }
        _overlay?.UpdateHotkeyHint(text);
    }

    private void BeginHotkeyRecording()
    {
        if (_isRecordingHotkey) return;
        _isRecordingHotkey = true;

        // Temporarily unregister active global hotkey so pressing the old combo won't pop the overlay
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            try { UnregisterHotKey(hwnd, HotkeyIdToggleOverlay); } catch { }
        }

        TxtOverlayHotkey.Text = "🎙️ 请直接按下新快捷键组合（按 Esc 取消）...";
        TxtOverlayHotkey.Foreground = new SolidColorBrush(Color.FromRgb(253, 164, 175));
        BtnRecordHotkey.Content = "⏳ 等待按键...";
        TxtOverlayHotkeyHint.Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253));
        TxtOverlayHotkeyHint.Text = "正在录制：请按下想要的组合键（如 Alt+F1、Ctrl+Shift+G，或单按 F8），按 Esc 取消。";
        TxtOverlayHotkey.Focus();
    }

    private void EndHotkeyRecording(bool reRegisterCurrent)
    {
        if (!_isRecordingHotkey) return;
        _isRecordingHotkey = false;
        BtnRecordHotkey.Content = "🎹 修改快捷键";

        if (reRegisterCurrent)
            ApplyOverlayHotkey(_config.OverlayHotkeyModifiers, _config.OverlayHotkeyKey, showErrorOnConflict: false, persistConfig: false);
        else
            UpdateHotkeyUiLabels();
    }

    private void StartRecordHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (_isRecordingHotkey)
            EndHotkeyRecording(reRegisterCurrent: true);
        else
            BeginHotkeyRecording();
    }

    private void TxtOverlayHotkey_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        BeginHotkeyRecording();
        e.Handled = true;
    }

    private void TxtOverlayHotkey_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isRecordingHotkey)
            EndHotkeyRecording(reRegisterCurrent: true);
    }

    private void TxtOverlayHotkey_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_isRecordingHotkey) return;

        e.Handled = true;
        var rawKey = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        if (rawKey == System.Windows.Input.Key.Escape)
        {
            TxtOverlayHotkeyHint.Foreground = (Brush)FindResource("TextSecondaryBrush");
            TxtOverlayHotkeyHint.Text = "已取消修改，继续使用原快捷键。";
            EndHotkeyRecording(reRegisterCurrent: true);
            return;
        }

        if (!HotkeyHelper.TryCaptureFromKeyEvent(e, out uint mods, out uint vk, out string? rejectReason))
        {
            if (!string.IsNullOrWhiteSpace(rejectReason))
            {
                TxtOverlayHotkeyHint.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                TxtOverlayHotkeyHint.Text = $"⚠️ {rejectReason}";
            }
            return;
        }

        _isRecordingHotkey = false;
        BtnRecordHotkey.Content = "🎹 修改快捷键";

        if (ApplyOverlayHotkey(mods, vk, showErrorOnConflict: true, persistConfig: true))
        {
            string formatted = HotkeyHelper.FormatHotkey(mods, vk);
            TxtOverlayHotkeyHint.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
            TxtOverlayHotkeyHint.Text = $"✅ 悬浮窗快捷键已更新为 {formatted} 并立即生效！";
        }
    }

    private void ResetHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (_isRecordingHotkey)
            _isRecordingHotkey = false;
        BtnRecordHotkey.Content = "🎹 修改快捷键";

        if (ApplyOverlayHotkey(HotkeyHelper.DefaultModifiers, HotkeyHelper.DefaultKey, showErrorOnConflict: true, persistConfig: true))
        {
            TxtOverlayHotkeyHint.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
            TxtOverlayHotkeyHint.Text = "✅ 已恢复默认快捷键 Alt+G。";
        }
    }

    private void ToggleOverlay_Click(object sender, RoutedEventArgs e)
    {
        ToggleGarageOverlay();
    }

    private void ChkMainTopmost_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        Topmost = ChkMainTopmost.IsChecked == true;
        _config.MainWindowTopmost = Topmost;
        _store.SaveConfig(_config);
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _config = _store.LoadConfig();
        ChkPrivacyMode.IsChecked = _config.PrivacyMode;
        ChkMainTopmost.IsChecked = _config.MainWindowTopmost;
        TxtCustomUserName.Text = _config.CustomUserName;
        TxtCurrentAiStrength.Text = Math.Clamp(_config.CurrentAiStrengthPercent, 70, 120).ToString(CultureInfo.InvariantCulture);
        ApplyUiFontScale(_config.UiFontScale, persistConfig: false);
        Topmost = _config.MainWindowTopmost;

        // Apply saved (or spacious P2-style default) window size, clamped to current screen work area
        var workArea = SystemParameters.WorkArea;
        double targetW = _config.WindowWidth >= 960 ? _config.WindowWidth : 1480;
        double targetH = _config.WindowHeight >= 600 ? _config.WindowHeight : 840;

        Width = Math.Min(targetW, workArea.Width * 0.96);
        Height = Math.Min(targetH, workArea.Height * 0.94);
        Left = workArea.Left + (workArea.Width - Width) / 2;
        Top = workArea.Top + (workArea.Height - Height) / 2;

        if (_config.IsMaximized)
            WindowState = WindowState.Maximized;

        // Restore saved split ratio between Sessions list and Lap details
        ApplySavedResultsSplitRatio();

        // Register user's saved (or default Alt+G) global overlay hotkey and sync all UI labels
        ApplyOverlayHotkey(_config.OverlayHotkeyModifiers, _config.OverlayHotkeyKey, showErrorOnConflict: false, persistConfig: false);
        InitializeHudAndVoiceCenter();

        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath))
        {
            var detected = LmuPathDetector.DetectLmuGamePath();
            if (!string.IsNullOrWhiteSpace(detected))
            {
                _config.LmuGamePath = detected;
                _store.SaveConfig(_config);
            }
        }

        _isInitializing = false;

        var args = Environment.GetCommandLineArgs();
        int hudPrevIdx = Array.FindIndex(args, a => a.Equals("--render-hud-preview", StringComparison.OrdinalIgnoreCase));
        if (hudPrevIdx >= 0 && hudPrevIdx + 1 < args.Length)
        {
            LMUGarage.Hud.HudOverlayWindow.RenderPreviewImage(args[hudPrevIdx + 1]);
            Application.Current.Shutdown();
            return;
        }

        int brandIdx = Array.FindIndex(args, a => a.Equals("--render-brands", StringComparison.OrdinalIgnoreCase));
        if (brandIdx >= 0 && brandIdx + 1 < args.Length)
        {
            ManufacturerBadgeCatalog.RenderPreviewSheet(args[brandIdx + 1]);
            Application.Current.Shutdown();
            return;
        }

        int capIdx = Array.FindIndex(args, a => a.Equals("--capture-docs", StringComparison.OrdinalIgnoreCase));
        if (capIdx >= 0 && capIdx + 1 < args.Length)
        {
            _ = RunCaptureAfterLoadAsync(args[capIdx + 1]);
        }
        else
        {
            _ = RefreshAllDataAsync();
        }
    }

    private async Task RunCaptureAfterLoadAsync(string outDir)
    {
        await RefreshAllDataAsync();
        await CaptureDocScreenshotsAsync(outDir);
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_isRecordingHotkey)
            return;

        if (e.Key == System.Windows.Input.Key.F5)
        {
            RefreshAll_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (e.Key == System.Windows.Input.Key.S
            && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == System.Windows.Input.ModifierKeys.Control
            && NavSetup.IsChecked == true)
        {
            if (GetUnsavedEditCount() > 0 && _activeSetupA != null)
            {
                TrySaveCurrentSetupEdits(showSuccessDialog: true);
                e.Handled = true;
            }
        }
    }

    private async Task CaptureDocScreenshotsAsync(string outDir)
    {
        try
        {
            Directory.CreateDirectory(outDir);
            WindowState = WindowState.Normal;
            Width = 1440;
            Height = 820;

            // Enable Privacy Mode temporarily (without saving to user config) & mask local drive path
            _isInitializing = true;
            ChkPrivacyMode.IsChecked = true;
            UpdateDriverNameDisplay();
            UpdateHomeWelcomeUser();
            StatusSubText.Text = @"Steam\steamapps\common\Le Mans Ultimate";
            _isInitializing = false;

            async Task SnapMainAsync(string fileName)
            {
                await Task.Delay(260);
                UpdateLayout();
                if (Content is FrameworkElement fe)
                {
                    int w = Math.Max(1, (int)Math.Round(fe.ActualWidth));
                    int h = Math.Max(1, (int)Math.Round(fe.ActualHeight));
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                    rtb.Render(fe);
                    ShareCardRenderer.SaveBitmapToPng(rtb, Path.Combine(outDir, fileName));
                }
            }

            // 1. Home Overview
            NavHome.IsChecked = true;
            await SnapMainAsync("01-home.png");

            // 2. Setup Compare & Edit
            NavSetup.IsChecked = true;
            await SnapMainAsync("02-setup-diff.png");

            // 3. Results: Session Detail + Class Benchmark + Lap Chart
            NavResults.IsChecked = true;
            TabSessionHistory.IsChecked = true;
            if (_validSessions.Count > 0)
            {
                var bestSample = _validSessions.OrderByDescending(s => s.ValidLaps).First();
                GridSessions.SelectedItem = bestSample;
                GridSessions.ScrollIntoView(bestSample);
            }
            await SnapMainAsync("03-results-detail.png");

            // 4. Long-Term PB Progress Chart
            TabProgressChart.IsChecked = true;
            await SnapMainAsync("04-progress-chart.png");

            // 10. Pace Strength & AI Difficulty Recommendation (v1.3.0)
            NavPaceAndAi.IsChecked = true;
            await SnapMainAsync("10-pace-ai.png");

            // 11. Live HUD, Voice Engineer & Peripheral Control Center (v1.4.0)
            NavHudCenter.IsChecked = true;
            await SnapMainAsync("11-hud-center.png");

            // 5. High-Res Share Card (Privacy Mode ON!)
            if (_allPbs.Count > 0)
            {
                var pbCard = ShareCardRenderer.RenderPbCard(_allPbs[0], privacyMode: true);
                ShareCardRenderer.SaveBitmapToPng(pbCard, Path.Combine(outDir, "05-share-card.png"));
            }
            else if (_validSessions.Count > 0)
            {
                var sessCard = ShareCardRenderer.RenderSessionCard(_validSessions[0], privacyMode: true);
                ShareCardRenderer.SaveBitmapToPng(sessCard, Path.Combine(outDir, "05-share-card.png"));
            }

            // 6. Fuel & VE Strategy Calculator
            NavStrategy.IsChecked = true;
            TabFuelCalc.IsChecked = true;
            await SnapMainAsync("06-fuel-ve-calc.png");

            // 7. Handling Diagnosis Doctor
            TabDiagnosis.IsChecked = true;
            await SnapMainAsync("07-diagnosis.png");

            // 9. Tire Window & Colored Rules Cheat Sheet
            TabTireRules.IsChecked = true;
            await SnapMainAsync("09-tire-rules.png");

            // 8. Alt+G In-Game Floating Overlay
            var overlay = new GarageOverlayWindow(_config, () => { }, _store.DataDirectory);
            overlay.Width = 440;
            overlay.Height = 560;
            overlay.Show();
            await Task.Delay(260);
            overlay.UpdateLayout();
            if (overlay.Content is FrameworkElement ofe)
            {
                int ow = Math.Max(1, (int)Math.Round(ofe.ActualWidth));
                int oh = Math.Max(1, (int)Math.Round(ofe.ActualHeight));
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(ow, oh, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(ofe);
                ShareCardRenderer.SaveBitmapToPng(rtb, Path.Combine(outDir, "08-overlay.png"));
            }
            overlay.ShutdownOverlay();
        }
        finally
        {
            Application.Current.Shutdown();
        }
    }

    private void RefreshAllData()
    {
        _ = RefreshAllDataAsync();
    }

    private async Task RefreshAllDataAsync()
    {
        if (_isRefreshing)
            return;

        TxtGamePath.Text = _config.LmuGamePath;

        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath))
        {
            StatusDot.Fill = (Brush)FindResource("AccentRedBrush");
            StatusTitleText.Text = "未找到 LMU 目录";
            StatusSubText.Text = "请在「路径与说明」中手动选择";
            return;
        }

        _isRefreshing = true;
        BtnRefreshAll.IsEnabled = false;
        BtnRefreshAll.Content = "⏳ 正在扫描数据...";
        StatusDot.Fill = (Brush)FindResource("AccentGreenBrush");
        StatusTitleText.Text = "已连接 LMU 目录";
        StatusSubText.Text = _config.LmuGamePath;

        try
        {
            var gamePath = _config.LmuGamePath;
            var backupsDir = _store.BackupsDirectory;
            var configRef = _config;

            // Offload heavy XML / SVM / ZIP disk I/O to background thread so UI never freezes
            var (sessions, setups, backups, plugins) = await Task.Run(() =>
            {
                var loadedSessions = ResultsParser.LoadAllResults(gamePath);
                var loadedSetups = SvmParser.ScanSetups(gamePath, configRef);
                var loadedBackups = BackupService.ListBackups(backupsDir);
                var loadedPlugins = BackupService.DetectInstalledPlugins(gamePath);
                return (loadedSessions, loadedSetups, loadedBackups, loadedPlugins);
            });

            LoadResults(sessions);
            LoadSetups(setups);
            LoadStrategyHubData();
            LoadBackupsAndPlugins(backups, plugins);
            UpdateHomeOverview(activeGameCarName: null);
            EnsureResultsWatcher(gamePath);
            _ = AutoSelectActiveGameSetupAsync();
        }
        finally
        {
            _isRefreshing = false;
            BtnRefreshAll.IsEnabled = true;
            BtnRefreshAll.Content = "🔄 刷新全部数据 (F5)";
        }
    }

    private void ApplySavedResultsSplitRatio()
    {
        double ratio = Math.Clamp(_config.ResultsSplitRatio, 0.15, 0.70);
        RowSessionsTop.Height = new GridLength(ratio, GridUnitType.Star);
        RowSessionsBottom.Height = new GridLength(1.0 - ratio, GridUnitType.Star);
    }

    private void ResultsSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        double topH = RowSessionsTop.ActualHeight;
        double botH = RowSessionsBottom.ActualHeight;
        double total = topH + botH;
        if (total <= 10) return;

        double ratio = Math.Clamp(topH / total, 0.15, 0.70);
        _config.ResultsSplitRatio = Math.Round(ratio, 3);
        _store.SaveConfig(_config);
    }

    private void EnsureResultsWatcher(string gamePath)
    {
        var resultsDir = Path.Combine(gamePath, "UserData", "Log", "Results");
        if (string.Equals(_watchedResultsDir, resultsDir, StringComparison.OrdinalIgnoreCase) && _resultsWatcher != null)
            return;

        DisposeResultsWatcher();
        if (!Directory.Exists(resultsDir))
            return;

        try
        {
            var watcher = new FileSystemWatcher(resultsDir, "*.xml")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };
            watcher.Created += ResultsWatcher_Changed;
            watcher.Changed += ResultsWatcher_Changed;
            watcher.Renamed += ResultsWatcher_Changed;
            _resultsWatcher = watcher;
            _watchedResultsDir = resultsDir;
        }
        catch
        {
            // Keep app resilient if directory watcher fails on unusual filesystems
        }
    }

    private void DisposeResultsWatcher()
    {
        _resultsDebounceTimer.Stop();
        if (_resultsWatcher != null)
        {
            _resultsWatcher.EnableRaisingEvents = false;
            _resultsWatcher.Created -= ResultsWatcher_Changed;
            _resultsWatcher.Changed -= ResultsWatcher_Changed;
            _resultsWatcher.Renamed -= ResultsWatcher_Changed;
            _resultsWatcher.Dispose();
            _resultsWatcher = null;
        }
        _watchedResultsDir = string.Empty;
    }

    private void ResultsWatcher_Changed(object sender, FileSystemEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _resultsDebounceTimer.Stop();
            _resultsDebounceTimer.Start();
        });
    }

    private async void ResultsDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _resultsDebounceTimer.Stop();
        if (_isRefreshing || !LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath))
            return;

        _isRefreshing = true;
        try
        {
            var gamePath = _config.LmuGamePath;
            // Silently reload only results XMLs so any in-progress setup edits are never interrupted
            var sessions = await Task.Run(() => ResultsParser.LoadAllResults(gamePath));
            LoadResults(sessions);
            LoadStrategyHubData();
            UpdateHomeOverview(activeGameCarName: null);
            StatusTitleText.Text = $"已自动同步战绩 ({DateTime.Now:HH:mm:ss})";
        }
        catch
        {
            // Ignore transient file lock while game is still flushing XML
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    // ==================== NAVIGATION ====================

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;

        PageHome.Visibility = NavHome.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSetup.Visibility = NavSetup.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageResults.Visibility = NavResults.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PagePaceAndAi.Visibility = NavPaceAndAi.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageHudCenter.Visibility = NavHudCenter.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageStrategy.Visibility = NavStrategy.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageBackup.Visibility = NavBackup.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyUiFontScale(double scale, bool persistConfig)
    {
        double clamped = Math.Round(Math.Clamp(scale, 0.85, 1.25), 2);
        if (RootScaleTransform != null)
        {
            RootScaleTransform.ScaleX = clamped;
            RootScaleTransform.ScaleY = clamped;
        }
        if (BtnFontScaleReset != null)
            BtnFontScaleReset.Content = $"{(int)Math.Round(clamped * 100)}%";

        if (persistConfig)
        {
            _config.UiFontScale = clamped;
            _store.SaveConfig(_config);
        }
    }

    private void FontScaleDown_Click(object sender, RoutedEventArgs e)
        => ApplyUiFontScale((_config.UiFontScale <= 0 ? 1.0 : _config.UiFontScale) - 0.05, persistConfig: true);

    private void FontScaleUp_Click(object sender, RoutedEventArgs e)
        => ApplyUiFontScale((_config.UiFontScale <= 0 ? 1.0 : _config.UiFontScale) + 0.05, persistConfig: true);

    private void FontScaleReset_Click(object sender, RoutedEventArgs e)
        => ApplyUiFontScale(1.0, persistConfig: true);

    private void GoToSetup_Click(object sender, RoutedEventArgs e) => NavSetup.IsChecked = true;
    private void GoToResults_Click(object sender, RoutedEventArgs e) => NavResults.IsChecked = true;
    private void GoToStrategy_Click(object sender, RoutedEventArgs e) => NavStrategy.IsChecked = true;
    private void GoToBackup_Click(object sender, RoutedEventArgs e) => NavBackup.IsChecked = true;
    private void GoToSettings_Click(object sender, RoutedEventArgs e) => NavSettings.IsChecked = true;

    private void UpdateHomeWelcomeUser()
    {
        if (ChkPrivacyMode.IsChecked == true)
        {
            HomeWelcomeUserText.Text = "LMU 车手";
            return;
        }

        string? name = _config.CustomUserName?.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = _allSessions.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.DriverName))?.DriverName?.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = Environment.UserName;
        if (string.IsNullOrWhiteSpace(name))
            name = "LMU 车手";

        HomeWelcomeUserText.Text = name;
    }

    private void SaveCustomUserName_Click(object sender, RoutedEventArgs e)
    {
        _config.CustomUserName = TxtCustomUserName.Text.Trim();
        _store.SaveConfig(_config);
        UpdateHomeWelcomeUser();

        var msg = string.IsNullOrWhiteSpace(_config.CustomUserName)
            ? $"已清空自定义称呼，将自动显示为：{HomeWelcomeUserText.Text}"
            : $"保存成功！起始页将欢迎你为：欢迎回来！{HomeWelcomeUserText.Text}";
        MessageBox.Show(msg, "称呼已更新", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void QuickBackupFromHome_Click(object sender, RoutedEventArgs e)
    {
        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath))
        {
            MessageBox.Show("请先设置正确的 LMU 游戏目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var snap = BackupService.CreateBackup(_config.LmuGamePath, _store.BackupsDirectory, "首页快速备份", includeSetups: true);
            LoadBackupsAndPlugins();
            UpdateHomeOverview(activeGameCarName: null);
            MessageBox.Show($"快速备份完成！已打包 {snap.FileCount} 个文件（{snap.SizeText}）。", "备份成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"备份失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateHomeOverview(string? activeGameCarName)
    {
        UpdateHomeWelcomeUser();
        int realSetups = _allSetups.Count(s => !s.IsTempModFile);
        var backups = BackupService.ListBackups(_store.BackupsDirectory);

        HomeStatSetups.Text = $"{realSetups} 套";
        HomeStatSessions.Text = $"{_validSessions.Count} 场";
        HomeStatPbs.Text = $"{_allPbs.Count} 项";
        HomeStatBackups.Text = $"{backups.Count} 份";

        if (!string.IsNullOrWhiteSpace(activeGameCarName))
        {
            HomeStatusDot.Fill = (Brush)FindResource("AccentGreenBrush");
            HomeStatusText.Text = $"LMU 正在运行 · 当前驾驶：{activeGameCarName}";
        }
        else if (LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath))
        {
            HomeStatusDot.Fill = (Brush)FindResource("AccentGreenBrush");
            HomeStatusText.Text = "已连接本地 LMU 目录 · 未检测到游戏运行（离线模式可用）";
        }
        else
        {
            HomeStatusDot.Fill = (Brush)FindResource("AccentRedBrush");
            HomeStatusText.Text = "未找到 LMU 目录，请在「路径与说明」中选择";
        }

        if (_activeSetupA != null)
        {
            HomeCurrentCarText.Text = $"当前车型：{_activeSetupA.FriendlyCarName}";
            HomeCurrentSetupText.Text = $"已选中调校：{_activeSetupA.FileName}（{_activeSetupA.TrackDisplayName}）";
        }
        else
        {
            HomeCurrentCarText.Text = "暂未扫描到调校文件";
            HomeCurrentSetupText.Text = "可在游戏内保存一套调校，或点「导入外部 .svm」查看。";
        }

        if (_validSessions.Count > 0)
        {
            var latest = _validSessions[0];
            HomeLastRaceTitle.Text = $"{latest.TrackName} · {latest.SessionType}（最快 {latest.BestLapText}）";
            HomeLastRaceDetail.Text = $"{latest.SessionTimeText} · {latest.CarName} · 有效圈 {latest.ValidLaps}/{latest.TotalLaps}";
        }
        else if (_allSessions.Count > 0)
        {
            var latest = _allSessions[0];
            HomeLastRaceTitle.Text = $"{latest.TrackName} · {latest.SessionType}（暂无有效圈）";
            HomeLastRaceDetail.Text = $"{latest.SessionTimeText} · {latest.CarName}";
        }
        else
        {
            HomeLastRaceTitle.Text = "暂无比赛记录";
            HomeLastRaceDetail.Text = "跑完练习、排位或正赛后，成绩会自动出现在这里。";
        }

        if (backups.Count > 0)
        {
            var lastBk = backups[0];
            HomeLastBackupTitle.Text = $"最近备份：{lastBk.CreatedAtText}";
            HomeLastBackupDetail.Text = $"备注：{lastBk.Note} · {lastBk.ScopeText}（{lastBk.FileCount} 个文件，{lastBk.SizeText}）";
        }
        else
        {
            HomeLastBackupTitle.Text = "还没有创建过备份";
            HomeLastBackupDetail.Text = "建议先点下方「一键快速备份」存一份安全快照，防止更新丢设置。";
        }
    }

    private void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmUnsavedSetupChanges("刷新数据"))
            return;

        RefreshAllData();
    }

}
