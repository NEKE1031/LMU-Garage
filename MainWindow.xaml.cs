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
                UnregisterHotKey(hwnd, HotkeyIdToggleOverlay);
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
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyIdToggleOverlay)
        {
            if (!_isRecordingHotkey)
                ToggleGarageOverlay();
            handled = true;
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

    // ==================== PAGE 1: SETUPS ====================

    private int GetUnsavedEditCount() => _currentComparisonRows.Count(r => r.IsModified);

    private void UpdateUnsavedUiState()
    {
        int count = GetUnsavedEditCount();
        bool hasUnsaved = count > 0;

        BtnSaveSetup.IsEnabled = hasUnsaved && _activeSetupA != null;
        UnsavedBanner.Visibility = hasUnsaved ? Visibility.Visible : Visibility.Collapsed;
        UnsavedBannerText.Text = hasUnsaved
            ? $"⚠️ 调校 A（{_activeSetupA?.FileName}）有 {count} 处未保存的修改！记得点「立即保存」"
            : string.Empty;

        Title = hasUnsaved ? $"* {BaseWindowTitle}（有未保存的调校修改）" : BaseWindowTitle;
    }

    /// <summary>
    /// Returns true if safe to proceed, false if user cancelled.
    /// </summary>
    private bool ConfirmUnsavedSetupChanges(string actionLabel)
    {
        GridSetupCompare.CommitEdit(DataGridEditingUnit.Cell, true);
        GridSetupCompare.CommitEdit(DataGridEditingUnit.Row, true);

        int count = GetUnsavedEditCount();
        if (count == 0)
            return true;

        var result = MessageBox.Show(
            $"当前调校 A（{_activeSetupA?.FileName}）还有 {count} 处修改未保存。\n\n要在「{actionLabel}」前先保存吗？\n\n• 点「是」：先保存修改再继续\n• 点「否」：放弃未保存的修改并继续\n• 点「取消」：留在这里继续编辑",
            "未保存的修改提醒",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);

        if (result == MessageBoxResult.Cancel)
            return false;

        if (result == MessageBoxResult.Yes)
            return TrySaveCurrentSetupEdits(showSuccessDialog: false);

        // User chose No -> discard
        foreach (var row in _currentComparisonRows)
        {
            if (row.IsModified)
                row.RawValueA = row.OriginalRawValueA;
        }
        UpdateUnsavedUiState();
        return true;
    }

    private const string AllCarsFilterOption = "全部车型";

    private void LoadSetups(List<SetupFile>? preloadedSetups = null)
    {
        var prevA = (ComboSetupA.SelectedItem as SetupFile)?.FilePath;
        if (string.IsNullOrWhiteSpace(prevA)) prevA = _config.LastSetupAPath;

        var prevB = (ComboSetupB.SelectedItem as SetupFile)?.FilePath;
        if (string.IsNullOrWhiteSpace(prevB)) prevB = _config.LastSetupBPath;

        _allSetups = preloadedSetups ?? SvmParser.ScanSetups(_config.LmuGamePath, _config);

        // Build Car Filter options
        var cars = new List<string> { AllCarsFilterOption };
        cars.AddRange(_allSetups
            .Where(s => !string.IsNullOrWhiteSpace(s.VehicleClass))
            .Select(s => s.FriendlyCarName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase));

        var prevCar = ComboCarFilter.SelectedItem as string;

        _suppressSetupSelectionChange = true;
        ComboCarFilter.ItemsSource = cars;
        ComboCarFilter.SelectedItem = (!string.IsNullOrWhiteSpace(prevCar) && cars.Contains(prevCar))
            ? prevCar
            : AllCarsFilterOption;
        _suppressSetupSelectionChange = false;

        ApplyCarFilterAndPopulateCombos(prevA, prevB, preferRecentSessionCar: true);
    }

    private void CarFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || _suppressSetupSelectionChange) return;

        if (GetUnsavedEditCount() > 0 && !ConfirmUnsavedSetupChanges("切换车型筛选"))
            return;

        ApplyCarFilterAndPopulateCombos(null, null, preferRecentSessionCar: false);
    }

    private void ApplyCarFilterAndPopulateCombos(string? preferredPathA, string? preferredPathB, bool preferRecentSessionCar)
    {
        var selectedCar = ComboCarFilter.SelectedItem as string;
        List<SetupFile> filtered = string.IsNullOrWhiteSpace(selectedCar) || selectedCar == AllCarsFilterOption
            ? _allSetups.ToList()
            : _allSetups.Where(s => string.Equals(s.FriendlyCarName, selectedCar, StringComparison.OrdinalIgnoreCase)).ToList();

        if (filtered.Count == 0)
            filtered = _allSetups.ToList();

        _suppressSetupSelectionChange = true;
        ComboSetupA.ItemsSource = null;
        ComboSetupB.ItemsSource = null;
        ComboSetupA.ItemsSource = filtered;
        ComboSetupB.ItemsSource = filtered;

        SetupFile? pickA = null;
        if (!string.IsNullOrWhiteSpace(preferredPathA))
            pickA = filtered.FirstOrDefault(s => s.FilePath.Equals(preferredPathA, StringComparison.OrdinalIgnoreCase));

        // If no previous pick, try matching the car from the player's most recent race/practice log!
        if (pickA == null && preferRecentSessionCar && _allSessions.Count > 0)
        {
            var recentCarKey = SetupFile.NormalizeCarTokens(_allSessions[0].CarName);
            if (!string.IsNullOrWhiteSpace(recentCarKey))
            {
                pickA = filtered.FirstOrDefault(s => !s.IsTempModFile && s.NormalizedCarKey.Contains(recentCarKey, StringComparison.OrdinalIgnoreCase))
                        ?? filtered.FirstOrDefault(s => !s.IsTempModFile && recentCarKey.Contains(s.NormalizedCarKey, StringComparison.OrdinalIgnoreCase) && s.NormalizedCarKey.Length > 3);
            }
        }

        pickA ??= filtered.FirstOrDefault(s => !s.IsTempModFile) ?? filtered.FirstOrDefault();
        ComboSetupA.SelectedItem = pickA;

        SetupFile? pickB = null;
        if (!string.IsNullOrWhiteSpace(preferredPathB))
            pickB = filtered.FirstOrDefault(s => s.FilePath.Equals(preferredPathB, StringComparison.OrdinalIgnoreCase));

        // Prefer a second setup of the SAME car for Setup B
        if (pickB == null && pickA != null)
        {
            pickB = filtered.FirstOrDefault(s =>
                !s.FilePath.Equals(pickA.FilePath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(s.NormalizedCarKey, pickA.NormalizedCarKey, StringComparison.OrdinalIgnoreCase))
                ?? filtered.FirstOrDefault(s => !s.FilePath.Equals(pickA.FilePath, StringComparison.OrdinalIgnoreCase));
        }

        ComboSetupB.SelectedItem = pickB;
        _suppressSetupSelectionChange = false;

        _activeSetupA = ComboSetupA.SelectedItem as SetupFile;
        UpdateSetupComparison();
    }

    private async Task AutoSelectActiveGameSetupAsync()
    {
        if (_allSetups.Count == 0)
            return;

        var active = await _rangeSync.TryGetActiveGarageCarAsync();
        if (active == null)
        {
            ActiveGameCarBadge.Text = string.Empty;
            return;
        }

        var friendlyGameCar = SetupFile.FormatFriendlyCarName(active.CarFullTreePath);
        ActiveGameCarBadge.Text = $"🎮 游戏当前车型：{friendlyGameCar}";
        UpdateHomeOverview(friendlyGameCar);

        // Never disturb unsaved edits
        if (GetUnsavedEditCount() > 0)
            return;

        var gameCarKey = SetupFile.NormalizeCarTokens(active.CarFullTreePath);

        // 1. Try exact activeSetup path from LMU (e.g. "Monza\GT3_720SEvo_Balanced_Monza 2")
        SetupFile? matchedSetup = null;
        if (!string.IsNullOrWhiteSpace(active.ActiveSetupRelative) && !active.ActiveSetupRelative.Contains('<'))
        {
            var expectedPath = Path.Combine(_config.LmuGamePath, "UserData", "player", "Settings", active.ActiveSetupRelative + ".svm");
            matchedSetup = _allSetups.FirstOrDefault(s => s.FilePath.Equals(expectedPath, StringComparison.OrdinalIgnoreCase));
        }

        // 2. Fallback: match same car + same track folder, then same car (newest non-temp)
        if (matchedSetup == null && !string.IsNullOrWhiteSpace(gameCarKey))
        {
            var sameCar = _allSetups.Where(s =>
                !string.IsNullOrWhiteSpace(s.NormalizedCarKey)
                && (s.NormalizedCarKey.Equals(gameCarKey, StringComparison.OrdinalIgnoreCase)
                    || s.NormalizedCarKey.Contains(gameCarKey, StringComparison.OrdinalIgnoreCase)
                    || gameCarKey.Contains(s.NormalizedCarKey, StringComparison.OrdinalIgnoreCase))).ToList();

            if (!string.IsNullOrWhiteSpace(active.TrackFolder))
            {
                matchedSetup = sameCar.FirstOrDefault(s =>
                    !s.IsTempModFile && s.TrackFolder.Equals(active.TrackFolder, StringComparison.OrdinalIgnoreCase));
            }

            matchedSetup ??= sameCar.FirstOrDefault(s => !s.IsTempModFile) ?? sameCar.FirstOrDefault();
        }

        if (matchedSetup == null)
            return;

        // Auto-select this car in ComboCarFilter so Setup A & B only show setups for this car!
        var cars = ComboCarFilter.ItemsSource as IEnumerable<string>;
        if (cars != null && cars.Contains(matchedSetup.FriendlyCarName, StringComparer.OrdinalIgnoreCase))
        {
            _suppressSetupSelectionChange = true;
            ComboCarFilter.SelectedItem = cars.First(c => c.Equals(matchedSetup.FriendlyCarName, StringComparison.OrdinalIgnoreCase));
            _suppressSetupSelectionChange = false;
        }

        ApplyCarFilterAndPopulateCombos(matchedSetup.FilePath, null, preferRecentSessionCar: false);
        UpdateHomeOverview(friendlyGameCar);
    }

    private void SetupSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || _suppressSetupSelectionChange) return;

        // If user is switching Setup A while having unsaved edits, prompt first!
        if (sender == ComboSetupA && GetUnsavedEditCount() > 0)
        {
            if (!ConfirmUnsavedSetupChanges("切换调校 A"))
            {
                _suppressSetupSelectionChange = true;
                ComboSetupA.SelectedItem = _activeSetupA;
                _suppressSetupSelectionChange = false;
                return;
            }
        }

        _activeSetupA = ComboSetupA.SelectedItem as SetupFile;

        if (_activeSetupA != null)
            _config.LastSetupAPath = _activeSetupA.FilePath;
        if (ComboSetupB.SelectedItem is SetupFile sb)
            _config.LastSetupBPath = sb.FilePath;
        _store.SaveConfig(_config);

        UpdateSetupComparison();
    }

    private void UpdateSetupComparison()
    {
        var setupA = ComboSetupA.SelectedItem as SetupFile;
        var setupB = ComboSetupB.SelectedItem as SetupFile;
        _activeSetupA = setupA;

        SetupACarText.Text = setupA != null
            ? $"车型：{(string.IsNullOrWhiteSpace(setupA.VehicleClass) ? "未标注" : setupA.VehicleClass)}"
            : "车型：-";
        SetupBCarText.Text = setupB != null
            ? $"车型：{(string.IsNullOrWhiteSpace(setupB.VehicleClass) ? "未标注" : setupB.VehicleClass)}"
            : "车型：-（可选第二套调校进行对比）";

        var cachedProfile = setupA != null ? _rangeSync.LoadCachedProfile(setupA.VehicleClass) : null;
        if (setupA == null)
        {
            SetupASyncStatusText.Text = string.Empty;
        }
        else if (cachedProfile != null && cachedProfile.Parameters.Count > 0)
        {
            int syncedCount = cachedProfile.Parameters.Keys.Count(k => k.Contains("::"));
            if (syncedCount == 0) syncedCount = cachedProfile.Parameters.Count;
            SetupASyncStatusText.Foreground = (Brush)FindResource("AccentGreenBrush");
            SetupASyncStatusText.Text = $"✅ 已缓存本车精确档位范围（{syncedCount} 项，同步于 {cachedProfile.SyncedAt:MM-dd HH:mm}）";
        }
        else
        {
            SetupASyncStatusText.Foreground = (Brush)FindResource("TextMutedBrush");
            SetupASyncStatusText.Text = "未同步本车精确档位表（开 LMU 进车库后点右上角「同步本车档位表」即可永久缓存）";
        }

        TxtSetupTag.Text = setupA?.Tag ?? string.Empty;
        TxtSetupNote.Text = setupA?.Note ?? string.Empty;

        _currentComparisonRows = SvmParser.BuildComparison(setupA, setupB, _allSetups, cachedProfile);
        ApplySetupFilters();
        UpdateUnsavedUiState();
    }

    private async void SyncCarRanges_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmUnsavedSetupChanges("同步本车档位表"))
            return;

        BtnSyncCarRanges.IsEnabled = false;
        var origText = BtnSyncCarRanges.Content;
        BtnSyncCarRanges.Content = "⏳ 正在连接游戏...";

        try
        {
            var result = await _rangeSync.SyncFromRunningGameAsync(_activeSetupA?.VehicleClass);
            if (result.Success)
            {
                UpdateSetupComparison();
                MessageBox.Show(result.Message, "同步成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(result.Message, "同步提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"同步过程出错：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnSyncCarRanges.Content = origText;
            BtnSyncCarRanges.IsEnabled = true;
        }
    }

    private void EditRawTextBox_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb && tb.Visibility == Visibility.Visible)
        {
            tb.Focus();
            tb.SelectAll();
        }
    }

    private void SetupOptionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox cb || !cb.IsLoaded)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            UpdateUnsavedUiState();
            UpdateDiffSummaryText();
        });
    }

    private void GridSetupCompare_BeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        if (e.Row.Item is not SetupComparisonRow row)
        {
            e.Cancel = true;
            return;
        }

        if (!row.HasEntryA || row.IsNonAdjustable)
        {
            e.Cancel = true;
        }
    }

    private void GridSetupCompare_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit)
            return;

        if (e.Row.Item is not SetupComparisonRow row)
            return;

        // If this row uses the synced ComboBox dropdown, value is already validated & bound via SelectedOption
        if (row.HasExactOptions)
        {
            Dispatcher.BeginInvoke(() =>
            {
                UpdateUnsavedUiState();
                UpdateDiffSummaryText();
            });
            return;
        }

        var tb = FindVisualChild<TextBox>(e.EditingElement);
        if (tb == null)
            return;

        var newText = tb.Text.Trim();
        double parsedVal;

        if (row.AllowDecimal)
        {
            if (!double.TryParse(newText, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedVal))
            {
                MessageBox.Show($"「{row.ParamNameCn}」请输入有效数字（参考范围：{row.RangeHint}）。", "格式提醒", MessageBoxButton.OK, MessageBoxImage.Warning);
                tb.Text = row.RawValueA;
                e.Cancel = true;
                return;
            }
        }
        else
        {
            if (!int.TryParse(newText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
            {
                MessageBox.Show($"「{row.ParamNameCn}」需要输入整数档位编号（参考范围：{row.RangeHint}）。", "格式提醒", MessageBoxButton.OK, MessageBoxImage.Warning);
                tb.Text = row.RawValueA;
                e.Cancel = true;
                return;
            }
            parsedVal = intVal;
        }

        if (row.MinAllowed.HasValue && parsedVal < row.MinAllowed.Value)
        {
            MessageBox.Show($"「{row.ParamNameCn}」不能小于 {row.MinAllowed.Value}（参考范围：{row.RangeHint}）。", "超出范围", MessageBoxButton.OK, MessageBoxImage.Warning);
            tb.Text = row.RawValueA;
            e.Cancel = true;
            return;
        }

        if (row.MaxAllowed.HasValue && parsedVal > row.MaxAllowed.Value)
        {
            MessageBox.Show($"「{row.ParamNameCn}」超出允许上限 {row.MaxAllowed.Value}（参考范围：{row.RangeHint}）。", "超出范围", MessageBoxButton.OK, MessageBoxImage.Warning);
            tb.Text = row.RawValueA;
            e.Cancel = true;
            return;
        }

        row.RawValueA = newText;

        // Refresh summary & unsaved banner after commit finishes
        Dispatcher.BeginInvoke(() =>
        {
            UpdateUnsavedUiState();
            UpdateDiffSummaryText();
        });
    }

    private static T? FindVisualChild<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent == null) return null;
        if (parent is T direct) return direct;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            var found = FindVisualChild<T>(child);
            if (found != null) return found;
        }
        return null;
    }

    private void UpdateDiffSummaryText()
    {
        var totalDiffs = _currentComparisonRows.Count(r => r.IsDifferent && (ChkHideNonAdj.IsChecked != true || !r.IsNonAdjustable));
        var shownCount = (GridSetupCompare.ItemsSource as IEnumerable<SetupComparisonRow>)?.Count() ?? 0;
        SetupDiffSummaryText.Text = ComboSetupB.SelectedItem != null
            ? $"共发现 {totalDiffs} 处不同（当前显示 {shownCount} 项）"
            : $"单套调校浏览/编辑模式（当前显示 {shownCount} 项）";
    }

    private static T? FindVisualAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match)
                return match;

            current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private void GridSetupCompare_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var row = FindVisualAncestor<DataGridRow>(e.OriginalSource as DependencyObject);
        if (row != null)
        {
            GridSetupCompare.SelectedItem = row.Item;
            row.IsSelected = true;
        }
    }

    private void GridSetupCompare_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var row = GridSetupCompare.SelectedItem as SetupComparisonRow;
        bool hasSetupB = ComboSetupB.SelectedItem is SetupFile;

        if (row == null)
        {
            MenuCopyBToA.IsEnabled = false;
            MenuCopyBToA.Header = "📥 将调校 B 的值应用到调校 A（请先右键某行参数）";
            MenuRevertRowA.IsEnabled = false;
            MenuCopyRowSummary.IsEnabled = false;
        }
        else
        {
            bool canCopyBToA = hasSetupB
                && row.HasEntryA
                && row.HasEntryB
                && !row.IsNonAdjustable
                && !string.Equals(row.RawValueA, row.RawValueB, StringComparison.OrdinalIgnoreCase);

            MenuCopyBToA.IsEnabled = canCopyBToA;
            if (!hasSetupB || !row.HasEntryB)
                MenuCopyBToA.Header = "📥 将调校 B 的值应用到调校 A（未选择调校 B 或无此项）";
            else if (!row.HasEntryA || row.IsNonAdjustable)
                MenuCopyBToA.Header = "📥 将调校 B 的值应用到调校 A（该参数不可调）";
            else if (string.Equals(row.RawValueA, row.RawValueB, StringComparison.OrdinalIgnoreCase))
                MenuCopyBToA.Header = "📥 将调校 B 的值应用到调校 A（当前已相同）";
            else
                MenuCopyBToA.Header = $"📥 抄作业：应用调校 B 的「{row.ParamNameCn}」（→ {row.ValueB}）";

            MenuRevertRowA.IsEnabled = row.IsModified;
            MenuCopyRowSummary.IsEnabled = true;
        }

        MenuCopyAllDiffs.IsEnabled = hasSetupB && _activeSetupA != null;
    }

    private void MenuCopyBToA_Click(object sender, RoutedEventArgs e)
    {
        GridSetupCompare.CommitEdit(DataGridEditingUnit.Cell, true);
        GridSetupCompare.CommitEdit(DataGridEditingUnit.Row, true);

        if (GridSetupCompare.SelectedItem is not SetupComparisonRow row)
            return;

        if (!row.HasEntryA || !row.HasEntryB || row.IsNonAdjustable)
            return;

        if (string.Equals(row.RawValueA, row.RawValueB, StringComparison.OrdinalIgnoreCase))
            return;

        // Check numeric bounds if available (protects against cross-car mismatches)
        if (double.TryParse(row.RawValueB, NumberStyles.Float, CultureInfo.InvariantCulture, out var numB))
        {
            bool outOfRange = (row.MinAllowed.HasValue && numB < row.MinAllowed.Value)
                || (row.MaxAllowed.HasValue && numB > row.MaxAllowed.Value);
            if (outOfRange)
            {
                var confirm = MessageBox.Show(
                    $"调校 B 的「{row.ParamNameCn}」档位值为 {row.RawValueB}，超出了调校 A 当前车型的参考范围（{row.RangeHint}）。\n\n仍要强制应用到调校 A 吗？",
                    "档位超出参考范围",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes)
                    return;
            }
        }

        row.RawValueA = row.RawValueB;
        UpdateUnsavedUiState();
        UpdateDiffSummaryText();
    }

    private void MenuRevertRowA_Click(object sender, RoutedEventArgs e)
    {
        GridSetupCompare.CommitEdit(DataGridEditingUnit.Cell, true);
        GridSetupCompare.CommitEdit(DataGridEditingUnit.Row, true);

        if (GridSetupCompare.SelectedItem is not SetupComparisonRow row || !row.IsModified)
            return;

        row.RawValueA = row.OriginalRawValueA;
        UpdateUnsavedUiState();
        UpdateDiffSummaryText();
    }

    private void MenuCopyRowSummary_Click(object sender, RoutedEventArgs e)
    {
        if (GridSetupCompare.SelectedItem is not SetupComparisonRow row)
            return;

        var text = ComboSetupB.SelectedItem != null
            ? $"[{row.SectionCn}] {row.ParamNameCn}：调校A = {row.ValueA}（档位 {row.RawValueA}） | 调校B = {row.ValueB}（档位 {row.RawValueB}）"
            : $"[{row.SectionCn}] {row.ParamNameCn}：{row.ValueA}（档位 {row.RawValueA}）";

        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"复制失败：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CopySetupDiffSummary_Click(object sender, RoutedEventArgs e)
    {
        var setupA = ComboSetupA.SelectedItem as SetupFile;
        var setupB = ComboSetupB.SelectedItem as SetupFile;
        if (setupA == null || setupB == null)
        {
            MessageBox.Show("请先在上方同时选择「调校 A」和「调校 B」，再复制差异摘要。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool hideNonAdj = ChkHideNonAdj.IsChecked == true;
        var diffs = _currentComparisonRows
            .Where(r => r.IsDifferent && (!hideNonAdj || !r.IsNonAdjustable))
            .ToList();

        if (diffs.Count == 0)
        {
            MessageBox.Show("当前两套调校没有发现可调参数差异。", "无差异", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("🔧 LMU 调校差异摘要");
        sb.AppendLine($"调校 A：{setupA.DisplayTitle}（{setupA.FriendlyCarName}）");
        sb.AppendLine($"调校 B：{setupB.DisplayTitle}（{setupB.FriendlyCarName}）");
        sb.AppendLine($"共 {diffs.Count} 处差异：");

        foreach (var group in diffs.GroupBy(r => r.SectionCn))
        {
            sb.AppendLine();
            sb.AppendLine($"【{group.Key}】");
            foreach (var r in group)
            {
                var valA = string.IsNullOrWhiteSpace(r.ValueA) ? r.RawValueA : r.ValueA;
                var valB = string.IsNullOrWhiteSpace(r.ValueB) ? r.RawValueB : r.ValueB;
                sb.AppendLine($"• {r.ParamNameCn}：A = {valA}  →  B = {valB}");
            }
        }

        try
        {
            Clipboard.SetText(sb.ToString().TrimEnd());
            MessageBox.Show(
                $"已将 {diffs.Count} 处调校差异摘要复制到剪贴板！\n可直接去 QQ / 微信 / Discord 按 Ctrl+V 粘贴分享。",
                "复制成功",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"复制到剪贴板失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool TrySaveCurrentSetupEdits(bool showSuccessDialog)
    {
        GridSetupCompare.CommitEdit(DataGridEditingUnit.Cell, true);
        GridSetupCompare.CommitEdit(DataGridEditingUnit.Row, true);

        if (_activeSetupA == null)
            return false;

        var edits = _currentComparisonRows
            .Where(r => r.IsModified)
            .ToDictionary(
                r => r.CompositeKey,
                r => (r.RawValueA, r.SelectedOption?.Label),
                StringComparer.OrdinalIgnoreCase);

        if (edits.Count == 0)
            return true;

        try
        {
            int updated = SvmParser.SaveEditsToFile(_activeSetupA.FilePath, _activeSetupA.FilePath, edits);
            ReloadSetupFileInMemory(_activeSetupA);
            UpdateSetupComparison();

            if (showSuccessDialog)
            {
                MessageBox.Show($"保存成功！已将 {updated} 处修改写入：\n{_activeSetupA.FilePath}", "保存成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"保存调校失败：{ex.Message}", "保存错误", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void ReloadSetupFileInMemory(SetupFile setup)
    {
        var baseSettingsDir = Path.Combine(_config.LmuGamePath, "UserData", "player", "Settings");
        var reparsed = SvmParser.ParseFile(setup.FilePath, baseSettingsDir, _config);
        if (reparsed != null)
        {
            setup.Entries = reparsed.Entries;
            setup.LastModified = reparsed.LastModified;
        }
    }

    private void SaveSetupEdits_Click(object sender, RoutedEventArgs e)
    {
        TrySaveCurrentSetupEdits(showSuccessDialog: true);
    }

    private void SaveAsSetupEdits_Click(object sender, RoutedEventArgs e)
    {
        GridSetupCompare.CommitEdit(DataGridEditingUnit.Cell, true);
        GridSetupCompare.CommitEdit(DataGridEditingUnit.Row, true);

        if (_activeSetupA == null)
        {
            MessageBox.Show("请先选择调校 A。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "另存为新的 LMU 调校文件",
            Filter = "LMU 调校文件 (*.svm)|*.svm",
            InitialDirectory = Path.GetDirectoryName(_activeSetupA.FilePath),
            FileName = $"{_activeSetupA.FileName}_修改版.svm"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var edits = _currentComparisonRows
                .Where(r => r.IsModified)
                .ToDictionary(
                    r => r.CompositeKey,
                    r => (r.RawValueA, r.SelectedOption?.Label),
                    StringComparer.OrdinalIgnoreCase);

            SvmParser.SaveEditsToFile(_activeSetupA.FilePath, dialog.FileName, edits);

            // Reset unsaved state on original A and reload setups list so the new file appears
            foreach (var row in _currentComparisonRows)
            {
                if (row.IsModified)
                    row.RawValueA = row.OriginalRawValueA;
            }
            UpdateUnsavedUiState();
            LoadSetups();

            var newItem = _allSetups.FirstOrDefault(s => s.FilePath.Equals(dialog.FileName, StringComparison.OrdinalIgnoreCase));
            if (newItem != null)
                ComboSetupA.SelectedItem = newItem;

            MessageBox.Show($"已另存为新调校：\n{dialog.FileName}", "另存成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"另存失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DiscardSetupEdits_Click(object sender, RoutedEventArgs e)
    {
        GridSetupCompare.CancelEdit(DataGridEditingUnit.Cell);
        GridSetupCompare.CancelEdit(DataGridEditingUnit.Row);

        foreach (var row in _currentComparisonRows)
        {
            if (row.IsModified)
                row.RawValueA = row.OriginalRawValueA;
        }

        UpdateUnsavedUiState();
        UpdateDiffSummaryText();
    }

    private void FilterSetupRows_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplySetupFilters();
    }

    private void TxtSetupSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplySetupFilters();
    }

    private void ApplySetupFilters()
    {
        IEnumerable<SetupComparisonRow> query = _currentComparisonRows;

        if (ChkHideNonAdj.IsChecked == true)
            query = query.Where(r => !r.IsNonAdjustable);

        if (ChkOnlyDiff.IsChecked == true)
            query = query.Where(r => r.IsDifferent);

        var keyword = TxtSetupSearch.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(r =>
                r.ParamNameCn.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || r.ParamKey.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || r.SectionCn.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || r.PlainTip.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }

        var list = query.ToList();
        GridSetupCompare.ItemsSource = list;

        var totalDiffs = _currentComparisonRows.Count(r => r.IsDifferent && (ChkHideNonAdj.IsChecked != true || !r.IsNonAdjustable));
        SetupDiffSummaryText.Text = ComboSetupB.SelectedItem != null
            ? $"共发现 {totalDiffs} 处不同（当前显示 {list.Count} 项）"
            : $"单套调校浏览模式（当前显示 {list.Count} 项）";
    }

    private void SaveSetupAnnotation_Click(object sender, RoutedEventArgs e)
    {
        if (ComboSetupA.SelectedItem is not SetupFile setupA)
        {
            MessageBox.Show("请先选择调校 A。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        setupA.Tag = TxtSetupTag.Text.Trim();
        setupA.Note = TxtSetupNote.Text.Trim();

        _config.SetupAnnotations[setupA.FilePath] = new SetupAnnotation
        {
            Tag = setupA.Tag,
            Note = setupA.Note
        };
        _store.SaveConfig(_config);

        // Refresh dropdown display titles without triggering unsaved prompt
        var currentA = setupA.FilePath;
        var currentB = (ComboSetupB.SelectedItem as SetupFile)?.FilePath;
        _suppressSetupSelectionChange = true;
        ComboSetupA.ItemsSource = null;
        ComboSetupB.ItemsSource = null;
        ComboSetupA.ItemsSource = _allSetups;
        ComboSetupB.ItemsSource = _allSetups;
        ComboSetupA.SelectedItem = _allSetups.FirstOrDefault(s => s.FilePath == currentA);
        ComboSetupB.SelectedItem = _allSetups.FirstOrDefault(s => s.FilePath == currentB);
        _suppressSetupSelectionChange = false;

        MessageBox.Show("小纸条已保存！（仅保存在本软件内，不会改动游戏原文件）", "保存成功", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ImportExternalSvm_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要对比的外部 .svm 调校文件",
            Filter = "LMU 调校文件 (*.svm)|*.svm|所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true)
            return;

        var parsed = SvmParser.ParseFile(dialog.FileName, null, _config);
        if (parsed == null)
        {
            MessageBox.Show("无法解析该 .svm 文件，请确认文件格式正确。", "解析失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!_allSetups.Any(s => s.FilePath.Equals(parsed.FilePath, StringComparison.OrdinalIgnoreCase)))
        {
            _allSetups.Insert(0, parsed);
            var prevA = ComboSetupA.SelectedItem as SetupFile;
            ComboSetupA.ItemsSource = null;
            ComboSetupB.ItemsSource = null;
            ComboSetupA.ItemsSource = _allSetups;
            ComboSetupB.ItemsSource = _allSetups;
            ComboSetupA.SelectedItem = prevA ?? parsed;
            ComboSetupB.SelectedItem = parsed;
        }
        else
        {
            ComboSetupB.SelectedItem = _allSetups.First(s => s.FilePath.Equals(parsed.FilePath, StringComparison.OrdinalIgnoreCase));
        }

        UpdateSetupComparison();
    }

    private void ImportToGarage_Click(object sender, RoutedEventArgs e)
    {
        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath))
        {
            MessageBox.Show("请先在「路径与说明」设置正确的 LMU 游戏目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "选择要导入到 LMU 车库的 .svm 调校文件",
            Filter = "LMU 调校文件 (*.svm)|*.svm|所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true)
            return;

        OpenImportToGarageFlow(dialog.FileName);
    }

    private void PageSetup_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files?.Any(f => f.EndsWith(".svm", StringComparison.OrdinalIgnoreCase)) == true)
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
                return;
            }
        }
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void PageSetup_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        var svm = files?.FirstOrDefault(f => f.EndsWith(".svm", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(svm))
            OpenImportToGarageFlow(svm);
    }

    private void OpenImportToGarageFlow(string sourceSvmPath)
    {
        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath))
        {
            MessageBox.Show("请先在「路径与说明」设置正确的 LMU 游戏目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var parsed = SvmParser.ParseFile(sourceSvmPath, null, _config);
        if (parsed == null)
        {
            MessageBox.Show("无法解析该 .svm 调校文件，请确认文件未损坏。", "解析失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dlg = new ImportSetupDialog(sourceSvmPath, _config.LmuGamePath, parsed.FriendlyCarName) { Owner = this };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.ImportedFilePath))
            return;

        LoadSetups();
        UpdateHomeOverview(activeGameCarName: null);

        var imported = _allSetups.FirstOrDefault(s => s.FilePath.Equals(dlg.ImportedFilePath, StringComparison.OrdinalIgnoreCase));
        if (imported != null)
        {
            _suppressSetupSelectionChange = true;
            ComboCarFilter.SelectedIndex = 0; // All cars
            _suppressSetupSelectionChange = false;
            ApplyCarFilterAndPopulateCombos(imported.FilePath, null, preferRecentSessionCar: false);
        }

        MessageBox.Show($"导入成功！已归档到游戏目录：\n{dlg.ImportedFilePath}\n\n进游戏进入对应赛道车库即可直接加载！", "导入车库成功", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void RevealSetupAInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSetupA == null || !File.Exists(_activeSetupA.FilePath))
        {
            MessageBox.Show("请先选择一套有效的调校 A。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{_activeSetupA.FilePath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打开资源管理器失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenSetupsFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath)) return;
        var dir = Path.Combine(_config.LmuGamePath, "UserData", "player", "Settings");
        OpenFolderInExplorer(dir);
    }

    // ==================== PAGE 2: RESULTS ====================

    private void LoadResults(List<RaceSessionResult>? preloadedSessions = null)
    {
        _allSessions = preloadedSessions ?? ResultsParser.LoadAllResults(_config.LmuGamePath);
        _validSessions = _allSessions.Where(s => s.HasValidResult).ToList();
        _archivedSessions = _allSessions.Where(s => !s.HasValidResult).ToList();
        _allPbs = ResultsParser.BuildPersonalBests(_validSessions);

        StatTotalSessions.Text = _validSessions.Count.ToString();
        StatTrackCount.Text = _validSessions.Select(s => s.TrackName).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString();
        StatValidLaps.Text = _validSessions.Sum(s => s.ValidLaps).ToString();

        TabSessionHistory.Content = $"📋 有效场次与单圈明细 ({_validSessions.Count})";
        TabArchivedSessions.Content = $"📦 无成绩归档 ({_archivedSessions.Count})";

        UpdateDriverNameDisplay();

        GridPbList.ItemsSource = _allPbs;
        GridSessions.ItemsSource = _validSessions;
        GridArchivedSessions.ItemsSource = _archivedSessions;
        GridLapDetails.ItemsSource = null;
        LapMetricsStrip.Visibility = Visibility.Collapsed;
        ClassBenchmarkBorder.Visibility = Visibility.Collapsed;
        LapChartBorder.Visibility = Visibility.Collapsed;
        LapChartCanvas.Children.Clear();
        LapDetailHeader.Text = _validSessions.Count > 0
            ? "点击上方任意一场记录，查看每一圈的分段、同组标杆对比、走势折线图与油量/虚拟能量明细"
            : "暂未读取到包含有效圈速的记录（无有效成绩的场次已自动归档到右侧「无成绩归档」中）";

        LoadProgressFilters();
        RefreshPaceAndAiAnalysis();
    }

    private void UpdateDriverNameDisplay()
    {
        var rawName = _allSessions.FirstOrDefault()?.DriverName;
        if (string.IsNullOrWhiteSpace(rawName))
        {
            StatDriverName.Text = "-";
        }
        else
        {
            StatDriverName.Text = ChkPrivacyMode.IsChecked == true ? "已隐藏（隐私模式）" : rawName;
        }
    }

    private void PrivacyMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _config.PrivacyMode = ChkPrivacyMode.IsChecked == true;
        _store.SaveConfig(_config);
        UpdateDriverNameDisplay();
        UpdateHomeWelcomeUser();
        if (GridSessions.SelectedItem is RaceSessionResult selected)
            UpdateClassBenchmarkCard(selected);
    }

    private void ResultsTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        GridPbList.Visibility = TabPbList.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSessionHistory.Visibility = TabSessionHistory.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelProgressChart.Visibility = TabProgressChart.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelArchivedSessions.Visibility = TabArchivedSessions.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BtnGenerateShareCard.IsEnabled = TabPbList.IsChecked == true || TabSessionHistory.IsChecked == true;

        if (TabProgressChart.IsChecked == true)
            Dispatcher.BeginInvoke(DrawProgressChart);
    }

    private void CurrentAiStrength_Changed(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing || !IsLoaded) return;
        if (int.TryParse(TxtCurrentAiStrength.Text?.Trim(), out int val) && val is >= 70 and <= 120)
        {
            _config.CurrentAiStrengthPercent = val;
            _store.SaveConfig(_config);
            RefreshPaceAndAiAnalysis();
        }
    }

    private void GridAiSessions_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit)
            return;

        if (e.Row.Item is not SessionAiDifficultyRow row)
            return;

        var tb = FindVisualChild<TextBox>(e.EditingElement);
        string raw = (tb?.Text ?? row.UsedAiStrengthInput ?? string.Empty).Trim().TrimEnd('%').Trim();

        _config.SessionAiStrengthOverrides ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrEmpty(raw))
        {
            _config.SessionAiStrengthOverrides.Remove(row.SessionKey);
        }
        else if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) && val is >= 70 and <= 120)
        {
            _config.SessionAiStrengthOverrides[row.SessionKey] = val;
        }
        else
        {
            MessageBox.Show("请输入 70 ~ 120 之间的整数 AI 强度百分比（留空则恢复使用默认 AI 强度）。", "格式提醒", MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Cancel = true;
            return;
        }

        _store.SaveConfig(_config);
        Dispatcher.BeginInvoke(RefreshPaceAndAiAnalysis);
    }

    private void ResetManualAiOverrides_Click(object sender, RoutedEventArgs e)
    {
        if (_config.SessionAiStrengthOverrides == null || _config.SessionAiStrengthOverrides.Count == 0)
            return;

        _config.SessionAiStrengthOverrides.Clear();
        _store.SaveConfig(_config);
        RefreshPaceAndAiAnalysis();
    }

    private void RefreshPaceAndAiAnalysis()
    {
        int currentAi = Math.Clamp(_config.CurrentAiStrengthPercent, 70, 120);
        var summary = PaceAndAiAnalyzer.Analyze(_allPbs, _validSessions, currentAi, _config.SessionAiStrengthOverrides);

        TxtPaceOverallTier.Text = summary.OverallTierLabel;
        TxtPaceOverallTier.Foreground = (SolidColorBrush)new BrushConverter().ConvertFromString(summary.OverallTierColorHex)!;
        TxtPaceAvgPercent.Text = summary.AveragePacePercent.HasValue ? $"{summary.AveragePacePercent.Value:F2}%" : "--%";
        TxtPaceOverallComment.Text = summary.OverallPaceComment;

        TxtAiOverallRec.Text = summary.RecommendedAiOverall.HasValue
            ? $"建议 {summary.RecommendedAiOverall.Value}%"
            : "暂无单机对比";
        TxtAiOverallAdvice.Text = summary.OverallAiAdvice;

        GridTrackPaceRatings.ItemsSource = summary.TrackRatings;
        GridAiSessions.ItemsSource = summary.AiSessions;

        if (BtnResetManualAiOverrides != null)
            BtnResetManualAiOverrides.IsEnabled = _config.SessionAiStrengthOverrides?.Count > 0;
    }

    private void MoveEmptyResultsToArchiveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_archivedSessions.Count == 0)
        {
            MessageBox.Show("目前没有待整理的空成绩日志文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"确定要把这 {_archivedSessions.Count} 个没有有效圈速的 XML 日志，移动到以下归档子文件夹吗？\n\nUserData\\Log\\Results\\Archived\\\n\n（不会删除文件，随时可以手动移回）",
            "归档空成绩日志",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            var archiveDir = Path.Combine(_config.LmuGamePath, "UserData", "Log", "Results", "Archived");
            Directory.CreateDirectory(archiveDir);

            int moved = 0;
            foreach (var session in _archivedSessions)
            {
                if (File.Exists(session.FilePath))
                {
                    var dest = Path.Combine(archiveDir, Path.GetFileName(session.FilePath));
                    File.Move(session.FilePath, dest, overwrite: true);
                    moved++;
                }
            }

            LoadResults();
            UpdateHomeOverview(activeGameCarName: null);
            MessageBox.Show($"整理完成！已将 {moved} 个无成绩日志安全归档到 Results\\Archived 文件夹。", "归档完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"移动归档文件失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void GridPbList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (GridPbList.SelectedItem is not TrackCarPb pb || pb.BestSession == null)
            return;

        TabSessionHistory.IsChecked = true;
        GridSessions.SelectedItem = pb.BestSession;
        GridSessions.ScrollIntoView(pb.BestSession);

        if (pb.BestLap != null)
        {
            Dispatcher.BeginInvoke(() =>
            {
                GridLapDetails.SelectedItem = pb.BestLap;
                GridLapDetails.ScrollIntoView(pb.BestLap);
            });
        }
    }

    private void GridSessions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GridSessions.SelectedItem is not RaceSessionResult session)
            return;

        LapDetailHeader.Text = $"{session.SessionTimeText} · {session.TrackName} · {session.SessionType} · {session.CarName}（共 {session.TotalLaps} 圈，最快 {session.BestLapText}）";
        GridLapDetails.ItemsSource = session.Laps;

        LapMetricsStrip.Visibility = Visibility.Visible;
        MetricTheoBestText.Text = $"⚡ 理论最快圈：{session.TheoreticalBestText}（S1+S2+S3）";
        MetricPotentialText.Text = $"可挖潜力：{session.PotentialGainText}";
        MetricConsistencyText.Text = $"有效圈稳定性：{session.ConsistencyText}";

        UpdateClassBenchmarkCard(session);

        LapChartBorder.Visibility = Visibility.Visible;
        DrawLapTrendChart(session);
    }

    private void UpdateClassBenchmarkCard(RaceSessionResult session)
    {
        if (!session.HasClassBenchmark || !session.BestLapSeconds.HasValue)
        {
            ClassBenchmarkBorder.Visibility = Visibility.Collapsed;
            return;
        }

        ClassBenchmarkBorder.Visibility = Visibility.Visible;

        string classTag = string.IsNullOrWhiteSpace(session.CarClass) ? "同场" : $"{session.CarClass} 组";
        string benchTime = RaceSessionResult.FormatLapTime(session.ClassBenchmarkBestLapSeconds);
        double totalGap = session.BestLapSeconds.Value - session.ClassBenchmarkBestLapSeconds!.Value;

        if (session.IsPlayerClassFastest || totalGap <= 0.002)
        {
            BenchmarkTitleText.Text = $"🏆 你就是本场 {classTag} 最快标杆！（最快 {benchTime}，共 {session.ClassDriverCount} 台同组赛车）";
            BenchmarkTitleText.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
            BenchmarkFocusHintText.Text = "全场同组别圈速第一！可以对比上方「理论最快」继续压榨自己每一段的极限。";
        }
        else
        {
            string rivalLabel = ChkPrivacyMode.IsChecked == true
                ? $"{classTag} P1 标杆"
                : $"{session.ClassBenchmarkDriverName}";
            string rivalCar = string.IsNullOrWhiteSpace(session.ClassBenchmarkCarName) ? "" : $"（{session.ClassBenchmarkCarName}）";
            BenchmarkTitleText.Text = $"⚔️ {classTag} 最快标杆：{rivalLabel}{rivalCar} · {benchTime}（你慢 +{totalGap:F3}s）";
            BenchmarkTitleText.Foreground = new SolidColorBrush(Color.FromRgb(248, 250, 252));
        }

        // Compare best lap sectors (or player's best sectors) against benchmark lap sectors
        var playerBestLap = session.Laps.FirstOrDefault(l => l.IsBestLap);
        double? pS1 = playerBestLap?.Sector1 ?? session.BestS1Seconds;
        double? pS2 = playerBestLap?.Sector2 ?? session.BestS2Seconds;
        double? pS3 = playerBestLap?.Sector3 ?? session.BestS3Seconds;

        double? d1 = (pS1.HasValue && session.ClassBenchmarkS1.HasValue) ? pS1.Value - session.ClassBenchmarkS1.Value : null;
        double? d2 = (pS2.HasValue && session.ClassBenchmarkS2.HasValue) ? pS2.Value - session.ClassBenchmarkS2.Value : null;
        double? d3 = (pS3.HasValue && session.ClassBenchmarkS3.HasValue) ? pS3.Value - session.ClassBenchmarkS3.Value : null;

        SetSectorDeltaText(BenchmarkS1Text, "S1", d1);
        SetSectorDeltaText(BenchmarkS2Text, "S2", d2);
        SetSectorDeltaText(BenchmarkS3Text, "S3", d3);

        if (!session.IsPlayerClassFastest && totalGap > 0.002)
        {
            var losses = new List<(string Name, double Diff)>();
            if (d1.HasValue) losses.Add(("第一段 S1", d1.Value));
            if (d2.HasValue) losses.Add(("第二段 S2", d2.Value));
            if (d3.HasValue) losses.Add(("第三段 S3", d3.Value));

            var worst = losses.OrderByDescending(x => x.Diff).FirstOrDefault();
            if (!string.IsNullOrEmpty(worst.Name) && worst.Diff > 0.05)
            {
                BenchmarkFocusHintText.Text = $"🎯 重点突破建议：{worst.Name} 落后最多（+{worst.Diff:F3}s），优先打磨该分段的刹车点与出弯油门！";
            }
            else
            {
                BenchmarkFocusHintText.Text = "各分段与同组标杆非常接近，继续保持稳定节奏即可追平。";
            }
        }
    }

    private static void SetSectorDeltaText(TextBlock tb, string label, double? diff)
    {
        if (!diff.HasValue)
        {
            tb.Text = $"{label} --";
            tb.Foreground = new SolidColorBrush(Color.FromRgb(156, 163, 175));
            return;
        }

        if (diff.Value <= -0.005)
        {
            tb.Text = $"{label} {diff.Value:F3}s";
            tb.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153)); // Faster = green
        }
        else if (diff.Value < 0.005)
        {
            tb.Text = $"{label} 持平";
            tb.Foreground = new SolidColorBrush(Color.FromRgb(192, 132, 252)); // Equal = purple
        }
        else if (diff.Value < 0.35)
        {
            tb.Text = $"{label} +{diff.Value:F3}s";
            tb.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36)); // Slight loss = amber
        }
        else
        {
            tb.Text = $"{label} +{diff.Value:F3}s";
            tb.Foreground = new SolidColorBrush(Color.FromRgb(251, 113, 133)); // Big loss = crimson/rose
        }
    }

    // ==================== LONG-TERM PB PROGRESS CHART (#5) ====================

    private void LoadProgressFilters()
    {
        _suppressProgressFilterChange = true;
        var tracks = _validSessions
            .Select(s => s.TrackName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToList();

        ComboProgressTrack.ItemsSource = tracks;

        if (tracks.Count > 0)
        {
            // Default to the track+car combo that has the most sessions so the user immediately sees a rich chart
            var richest = _validSessions
                .GroupBy(s => (s.TrackName, s.CarName))
                .OrderByDescending(g => g.Count())
                .FirstOrDefault();

            ComboProgressTrack.SelectedItem = richest?.Key.TrackName ?? tracks[0];
            PopulateProgressCars(richest?.Key.CarName);
        }
        else
        {
            ComboProgressCar.ItemsSource = null;
        }

        _suppressProgressFilterChange = false;
        DrawProgressChart();
    }

    private void PopulateProgressCars(string? preferredCar = null)
    {
        var track = ComboProgressTrack.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(track))
        {
            ComboProgressCar.ItemsSource = null;
            return;
        }

        var cars = _validSessions
            .Where(s => s.TrackName.Equals(track, StringComparison.OrdinalIgnoreCase))
            .GroupBy(s => s.CarName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .ToList();

        ComboProgressCar.ItemsSource = cars;
        if (!string.IsNullOrWhiteSpace(preferredCar) && cars.Contains(preferredCar, StringComparer.OrdinalIgnoreCase))
            ComboProgressCar.SelectedItem = cars.First(c => c.Equals(preferredCar, StringComparison.OrdinalIgnoreCase));
        else if (cars.Count > 0)
            ComboProgressCar.SelectedIndex = 0;
    }

    private void ProgressFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressProgressFilterChange || !IsLoaded)
            return;

        if (sender == ComboProgressTrack)
        {
            _suppressProgressFilterChange = true;
            PopulateProgressCars();
            _suppressProgressFilterChange = false;
        }

        DrawProgressChart();
    }

    private void ProgressChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (PanelProgressChart.Visibility == Visibility.Visible)
            DrawProgressChart();
    }

    private void DrawProgressChart()
    {
        ProgressChartCanvas.Children.Clear();

        var track = ComboProgressTrack.SelectedItem as string;
        var car = ComboProgressCar.SelectedItem as string;

        var history = (string.IsNullOrWhiteSpace(track) || string.IsNullOrWhiteSpace(car))
            ? new List<RaceSessionResult>()
            : _validSessions
                .Where(s => s.BestLapSeconds.HasValue && s.BestLapSeconds.Value > 10
                            && s.TrackName.Equals(track, StringComparison.OrdinalIgnoreCase)
                            && s.CarName.Equals(car, StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => s.SessionTime)
                .ToList();

        if (history.Count == 0)
        {
            StatProgFirstLap.Text = "--:--.---";
            StatProgBestLap.Text = "--:--.---";
            StatProgTotalGain.Text = "-";
            StatProgSessionCount.Text = "0 场 / 0 次";
            TxtProgressSummary.Text = "暂无该组合的有效历史成绩";
            return;
        }

        double firstLap = history[0].BestLapSeconds!.Value;
        double bestLap = history.Min(s => s.BestLapSeconds!.Value);
        double gain = firstLap - bestLap;

        // Track running PB breakthroughs
        var pbFlags = new bool[history.Count];
        var runningPbValues = new double[history.Count];
        double currentPb = double.MaxValue;
        int pbBreaks = 0;
        for (int i = 0; i < history.Count; i++)
        {
            double t = history[i].BestLapSeconds!.Value;
            if (t < currentPb - 0.0005)
            {
                currentPb = t;
                pbFlags[i] = true;
                pbBreaks++;
            }
            runningPbValues[i] = currentPb;
        }

        StatProgFirstLap.Text = RaceSessionResult.FormatLapTime(firstLap);
        StatProgBestLap.Text = RaceSessionResult.FormatLapTime(bestLap);
        StatProgTotalGain.Text = gain > 0.002 ? $"-{gain:F3}s" : "保持纪录";
        StatProgSessionCount.Text = $"{history.Count} 场 / {pbBreaks} 次";
        TxtProgressSummary.Text = $"{track} · {car}（跨度 {history[0].SessionTime:MM/dd} ~ {history[^1].SessionTime:MM/dd}）";

        double w = ProgressChartCanvas.ActualWidth;
        double h = ProgressChartCanvas.ActualHeight;
        if (w < 160 || h < 80)
            return;

        if (history.Count == 1)
        {
            var singleHint = new TextBlock
            {
                Text = $"当前该组合只有 1 场有效成绩（{RaceSessionResult.FormatLapTime(bestLap)}），再多跑 1 场就能看到你的圈速进步折线啦！",
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                FontSize = 13
            };
            Canvas.SetLeft(singleHint, 20);
            Canvas.SetTop(singleHint, h / 2 - 12);
            ProgressChartCanvas.Children.Add(singleHint);
            return;
        }

        double minT = bestLap;
        double maxT = history.Max(s => s.BestLapSeconds!.Value);
        double span = Math.Max(0.4, maxT - minT);
        minT -= span * 0.14;
        maxT += span * 0.14;

        const double leftPad = 76;
        const double rightPad = 24;
        const double topPad = 18;
        const double bottomPad = 32;
        double plotW = Math.Max(20, w - leftPad - rightPad);
        double plotH = Math.Max(20, h - topPad - bottomPad);

        double MapX(int idx) => leftPad + (plotW * idx / (history.Count - 1));
        double MapY(double sec) => topPad + plotH * (1.0 - (sec - minT) / (maxT - minT));

        // 4 horizontal gridlines
        for (int g = 0; g <= 3; g++)
        {
            double frac = g / 3.0;
            double secVal = minT + (maxT - minT) * (1.0 - frac);
            double y = topPad + plotH * frac;

            ProgressChartCanvas.Children.Add(new Line
            {
                X1 = leftPad, X2 = leftPad + plotW, Y1 = y, Y2 = y,
                Stroke = new SolidColorBrush(Color.FromArgb(45, 148, 163, 184)),
                StrokeThickness = 1
            });

            var lbl = new TextBlock
            {
                Text = RaceSessionResult.FormatLapTime(secVal),
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 11
            };
            Canvas.SetLeft(lbl, 6);
            Canvas.SetTop(lbl, y - 8);
            ProgressChartCanvas.Children.Add(lbl);
        }

        // Running PB dashed purple staircase curve
        var pbLinePts = new PointCollection();
        for (int i = 0; i < history.Count; i++)
            pbLinePts.Add(new Point(MapX(i), MapY(runningPbValues[i])));

        ProgressChartCanvas.Children.Add(new Polyline
        {
            Points = pbLinePts,
            Stroke = new SolidColorBrush(Color.FromArgb(170, 192, 132, 252)),
            StrokeThickness = 1.8,
            StrokeDashArray = new DoubleCollection { 5, 3 },
            StrokeLineJoin = PenLineJoin.Round
        });

        // Session best lap polyline + soft gradient fill
        var linePts = new PointCollection();
        var areaPts = new PointCollection { new Point(MapX(0), topPad + plotH) };
        for (int i = 0; i < history.Count; i++)
        {
            var pt = new Point(MapX(i), MapY(history[i].BestLapSeconds!.Value));
            linePts.Add(pt);
            areaPts.Add(pt);
        }
        areaPts.Add(new Point(MapX(history.Count - 1), topPad + plotH));

        ProgressChartCanvas.Children.Add(new Polygon
        {
            Points = areaPts,
            Fill = new LinearGradientBrush(
                Color.FromArgb(52, 56, 189, 248),
                Color.FromArgb(4, 56, 189, 248),
                90)
        });

        ProgressChartCanvas.Children.Add(new Polyline
        {
            Points = linePts,
            Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            StrokeThickness = 2.4,
            StrokeLineJoin = PenLineJoin.Round
        });

        // Session nodes (double-click to jump straight to that session's best lap) + date labels
        int step = history.Count > 16 ? 3 : (history.Count > 9 ? 2 : 1);
        for (int i = 0; i < history.Count; i++)
        {
            var s = history[i];
            double x = MapX(i);
            double y = MapY(s.BestLapSeconds!.Value);
            bool isPb = pbFlags[i];
            double baseSize = isPb ? 11 : 8;
            double hoverSize = baseSize + 4;

            var dot = new Ellipse
            {
                Width = baseSize,
                Height = baseSize,
                Fill = new SolidColorBrush(isPb ? Color.FromRgb(192, 132, 252) : Color.FromRgb(56, 189, 248)),
                Stroke = Brushes.White,
                StrokeThickness = isPb ? 2 : 1.2,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, x - baseSize / 2);
            Canvas.SetTop(dot, y - baseSize / 2);
            ProgressChartCanvas.Children.Add(dot);

            // Generous invisible hit target so double-clicking any dot feels effortless
            const double hitSize = 24;
            var hitTarget = new Ellipse
            {
                Width = hitSize,
                Height = hitSize,
                Fill = Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"{s.SessionTimeText} · {s.SessionType}\n本场最快：{s.BestLapText}{(isPb ? " 🏆 刷新 PB!" : "")}\n有效圈：{s.ValidLaps}/{s.TotalLaps}\n💡 双击查看该场最佳圈详细数据"
            };
            Canvas.SetLeft(hitTarget, x - hitSize / 2);
            Canvas.SetTop(hitTarget, y - hitSize / 2);

            hitTarget.MouseEnter += (_, _) =>
            {
                dot.Width = hoverSize;
                dot.Height = hoverSize;
                Canvas.SetLeft(dot, x - hoverSize / 2);
                Canvas.SetTop(dot, y - hoverSize / 2);
            };
            hitTarget.MouseLeave += (_, _) =>
            {
                dot.Width = baseSize;
                dot.Height = baseSize;
                Canvas.SetLeft(dot, x - baseSize / 2);
                Canvas.SetTop(dot, y - baseSize / 2);
            };
            var capturedSession = s;
            hitTarget.MouseLeftButtonDown += (_, args) =>
            {
                if (args.ClickCount == 2)
                {
                    JumpToSessionBestLap(capturedSession);
                    args.Handled = true;
                }
            };
            ProgressChartCanvas.Children.Add(hitTarget);

            if (i % step == 0 || i == history.Count - 1)
            {
                var dateLbl = new TextBlock
                {
                    Text = s.SessionTime.ToString("MM-dd"),
                    Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                    FontSize = 10.5
                };
                Canvas.SetLeft(dateLbl, x - 16);
                Canvas.SetTop(dateLbl, topPad + plotH + 8);
                ProgressChartCanvas.Children.Add(dateLbl);
            }
        }
    }

    private void JumpToSessionBestLap(RaceSessionResult session)
    {
        TabSessionHistory.IsChecked = true;
        GridSessions.SelectedItem = session;
        GridSessions.ScrollIntoView(session);

        var bestLap = session.Laps.FirstOrDefault(l => l.IsBestLap)
                      ?? session.Laps
                          .Where(l => l.LapTimeSeconds.HasValue && l.LapTimeSeconds.Value > 10 && !l.IsPitLap)
                          .OrderBy(l => l.LapTimeSeconds!.Value)
                          .FirstOrDefault();

        if (bestLap != null)
        {
            Dispatcher.BeginInvoke(() =>
            {
                GridLapDetails.SelectedItem = bestLap;
                GridLapDetails.ScrollIntoView(bestLap);
            });
        }
    }

    private void LapChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (GridSessions.SelectedItem is RaceSessionResult session && LapChartBorder.Visibility == Visibility.Visible)
        {
            DrawLapTrendChart(session);
        }
    }

    private void DrawLapTrendChart(RaceSessionResult session)
    {
        LapChartCanvas.Children.Clear();

        double w = LapChartCanvas.ActualWidth;
        double h = LapChartCanvas.ActualHeight;
        if (w < 120 || h < 40)
            return;

        var validLaps = session.Laps
            .Where(l => l.LapTimeSeconds.HasValue && l.LapTimeSeconds.Value > 10 && !l.IsPitLap)
            .ToList();

        if (validLaps.Count < 2)
        {
            var emptyText = new TextBlock
            {
                Text = "本场有效圈不足 2 圈，暂不绘制圈速走势折线图",
                Foreground = (Brush)FindResource("TextMutedBrush"),
                FontSize = 12
            };
            Canvas.SetLeft(emptyText, 12);
            Canvas.SetTop(emptyText, (h - 18) / 2);
            LapChartCanvas.Children.Add(emptyText);
            return;
        }

        double minT = validLaps.Min(l => l.LapTimeSeconds!.Value);
        double maxT = validLaps.Max(l => l.LapTimeSeconds!.Value);

        // Include theoretical best in lower bound if close
        if (session.TheoreticalBestSeconds.HasValue && session.TheoreticalBestSeconds.Value < minT)
            minT = Math.Min(minT, session.TheoreticalBestSeconds.Value);

        double span = Math.Max(0.5, maxT - minT);
        minT -= span * 0.12;
        maxT += span * 0.12;

        const double leftPad = 68;
        const double rightPad = 18;
        const double topPad = 10;
        const double bottomPad = 18;
        double plotW = Math.Max(10, w - leftPad - rightPad);
        double plotH = Math.Max(10, h - topPad - bottomPad);

        // Remember: faster lap = smaller time -> placed closer to BOTTOM (lower Y value in racing pace charts, or higher = slower)
        double MapY(double sec) => topPad + ((maxT - sec) / (maxT - minT)) * plotH;
        double MapX(int i) => leftPad + (validLaps.Count == 1 ? plotW / 2 : (i / (double)(validLaps.Count - 1)) * plotW);

        // Horizontal grid lines + Y-axis labels (Top = slower, Bottom = faster)
        for (int g = 0; g <= 2; g++)
        {
            double frac = g / 2.0;
            double sec = maxT - frac * (maxT - minT);
            double y = topPad + frac * plotH;

            var gridLine = new Line
            {
                X1 = leftPad, X2 = w - rightPad,
                Y1 = y, Y2 = y,
                Stroke = new SolidColorBrush(Color.FromArgb(45, 148, 163, 184)),
                StrokeThickness = 1
            };
            LapChartCanvas.Children.Add(gridLine);

            var lbl = new TextBlock
            {
                Text = RaceSessionResult.FormatLapTime(sec),
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 10.5
            };
            Canvas.SetLeft(lbl, 4);
            Canvas.SetTop(lbl, y - 7);
            LapChartCanvas.Children.Add(lbl);
        }

        // Theoretical Best purple dashed reference line
        if (session.TheoreticalBestSeconds.HasValue)
        {
            double theoY = MapY(session.TheoreticalBestSeconds.Value);
            var theoLine = new Line
            {
                X1 = leftPad, X2 = w - rightPad,
                Y1 = theoY, Y2 = theoY,
                Stroke = new SolidColorBrush(Color.FromArgb(140, 192, 132, 252)),
                StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                ToolTip = $"理论最快圈：{session.TheoreticalBestText}"
            };
            LapChartCanvas.Children.Add(theoLine);
        }

        // Polyline & soft area fill
        var linePoints = new PointCollection();
        var areaPoints = new PointCollection { new Point(MapX(0), topPad + plotH) };

        for (int i = 0; i < validLaps.Count; i++)
        {
            var pt = new Point(MapX(i), MapY(validLaps[i].LapTimeSeconds!.Value));
            linePoints.Add(pt);
            areaPoints.Add(pt);
        }
        areaPoints.Add(new Point(MapX(validLaps.Count - 1), topPad + plotH));

        var area = new Polygon
        {
            Points = areaPoints,
            Fill = new LinearGradientBrush(
                Color.FromArgb(55, 56, 189, 248),
                Color.FromArgb(5, 56, 189, 248),
                90)
        };
        LapChartCanvas.Children.Add(area);

        var polyline = new Polyline
        {
            Points = linePoints,
            Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round
        };
        LapChartCanvas.Children.Add(polyline);

        // Data points (click/double-click to jump to that lap in table) + lap numbers
        for (int i = 0; i < validLaps.Count; i++)
        {
            var lap = validLaps[i];
            double x = MapX(i);
            double y = MapY(lap.LapTimeSeconds!.Value);
            double dotSize = lap.IsBestLap ? 9 : 6.5;

            var dot = new Ellipse
            {
                Width = dotSize,
                Height = dotSize,
                Fill = new SolidColorBrush(lap.IsBestLap ? Color.FromRgb(192, 132, 252) : Color.FromRgb(96, 165, 250)),
                Stroke = Brushes.White,
                StrokeThickness = lap.IsBestLap ? 1.5 : 0.8,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, x - dotSize / 2);
            Canvas.SetTop(dot, y - dotSize / 2);
            LapChartCanvas.Children.Add(dot);

            const double lapHitSize = 18;
            var lapHit = new Ellipse
            {
                Width = lapHitSize,
                Height = lapHitSize,
                Fill = Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"第 {lap.LapNumber} 圈 · {lap.LapTimeText}（S1 {lap.S1Text} / S2 {lap.S2Text} / S3 {lap.S3Text}）\n💡 点击定位到下方该圈明细"
            };
            Canvas.SetLeft(lapHit, x - lapHitSize / 2);
            Canvas.SetTop(lapHit, y - lapHitSize / 2);
            var capturedLap = lap;
            lapHit.MouseLeftButtonDown += (_, args) =>
            {
                GridLapDetails.SelectedItem = capturedLap;
                GridLapDetails.ScrollIntoView(capturedLap);
                args.Handled = true;
            };
            LapChartCanvas.Children.Add(lapHit);

            // Show lap number labels cleanly (thin out if many laps)
            int step = validLaps.Count > 24 ? 3 : (validLaps.Count > 14 ? 2 : 1);
            if (i % step == 0 || i == validLaps.Count - 1)
            {
                var lapLbl = new TextBlock
                {
                    Text = $"L{lap.LapNumber}",
                    Foreground = new SolidColorBrush(Color.FromRgb(107, 114, 128)),
                    FontSize = 10
                };
                Canvas.SetLeft(lapLbl, x - 8);
                Canvas.SetTop(lapLbl, topPad + plotH + 2);
                LapChartCanvas.Children.Add(lapLbl);
            }
        }
    }

    private void GenerateShareCard_Click(object sender, RoutedEventArgs e)
    {
        bool privacy = ChkPrivacyMode.IsChecked == true;

        if (TabPbList.IsChecked == true)
        {
            var pb = GridPbList.SelectedItem as TrackCarPb ?? _allPbs.FirstOrDefault();
            if (pb == null)
            {
                MessageBox.Show("当前还没有 PB 记录，跑完几圈后再来生成战绩卡片吧！", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var bmp = ShareCardRenderer.RenderPbCard(pb, privacy);
            var safeName = SanitizeExportName($"LMU_PB_{pb.TrackName}_{pb.CarName}.png");
            var preview = new ShareCardPreviewWindow(bmp, safeName) { Owner = this };
            preview.ShowDialog();
        }
        else
        {
            var session = GridSessions.SelectedItem as RaceSessionResult ?? _validSessions.FirstOrDefault();
            if (session == null)
            {
                MessageBox.Show("请先在上方选中一场包含有效圈速的比赛或练习记录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var bmp = ShareCardRenderer.RenderSessionCard(session, privacy, isPbMode: false);
            var safeName = SanitizeExportName($"LMU_{session.SessionType}_{session.TrackName}_{session.SessionTime:yyyyMMdd}.png");
            var preview = new ShareCardPreviewWindow(bmp, safeName) { Owner = this };
            preview.ShowDialog();
        }
    }

    private static string SanitizeExportName(string raw)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        return new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private void OpenResultsFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath)) return;
        var dir = Path.Combine(_config.LmuGamePath, "UserData", "Log", "Results");
        OpenFolderInExplorer(dir);
    }

    // ==================== PAGE 5: PRE-RACE STRATEGY & DIAGNOSIS (#1, #3, #7) ====================

    private void LoadStrategyHubData()
    {
        // #1: Populate real Fuel & VE profiles from parsed XML sessions
        _fuelProfiles = RaceStrategyCatalog.BuildProfilesFromSessions(_validSessions);
        _suppressFuelInputChange = true;
        ComboFuelProfile.ItemsSource = _fuelProfiles;
        if (_fuelProfiles.Count > 0)
        {
            ComboFuelProfile.SelectedIndex = 0;
            ApplyFuelProfile(_fuelProfiles[0]);
            TxtFuelProfileHint.Text = $"已自动从你的历史战绩汇总出 {_fuelProfiles.Count} 组实测油耗与 VE 数据，随时可微调数值。";
        }
        else
        {
            TxtFuelProfileHint.Text = "暂未读到含油耗数据的历史记录，当前使用默认估算值，你也可以直接手动输入。";
        }
        _suppressFuelInputChange = false;
        RecalculateFuelAndVe();

        // #3: Populate Handling Diagnosis Doctor
        if (_diagnosisSymptoms.Count == 0)
        {
            _diagnosisSymptoms = RaceStrategyCatalog.GetDiagnosisSymptoms();
            ListDiagnosisSymptoms.ItemsSource = _diagnosisSymptoms;
            if (_diagnosisSymptoms.Count > 0)
                ListDiagnosisSymptoms.SelectedIndex = 0;
        }

        // #7: Populate Tire Window & Rules Cheat Sheet
        if (GridTireWindows.ItemsSource == null)
        {
            GridTireWindows.ItemsSource = RaceStrategyCatalog.GetTireWindowSpecs();
            ItemsLmuRules.ItemsSource = RaceStrategyCatalog.GetLmuRuleCards();
        }
    }

    private void StrategyTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        PanelFuelCalc.Visibility = TabFuelCalc.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelDiagnosis.Visibility = TabDiagnosis.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelTireRules.Visibility = TabTireRules.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FuelProfile_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFuelInputChange || !IsLoaded) return;
        if (ComboFuelProfile.SelectedItem is FuelVeComboProfile profile)
        {
            _suppressFuelInputChange = true;
            ApplyFuelProfile(profile);
            _suppressFuelInputChange = false;
            RecalculateFuelAndVe();
        }
    }

    private void ApplyFuelProfile(FuelVeComboProfile profile)
    {
        TxtFuelLapTime.Text = RaceSessionResult.FormatLapTime(profile.AvgLapSeconds);
        TxtFuelPerLap.Text = profile.FuelPctPerLap.ToString("F2", CultureInfo.InvariantCulture);
        TxtVePerLap.Text = profile.VePctPerLap.ToString("F2", CultureInfo.InvariantCulture);
        TxtTireLifeAt1x.Text = profile.DefaultTireLifeAt1x.ToString("F0", CultureInfo.InvariantCulture);
        TxtFuelProfileHint.Text = $"已载入 {profile.TrackName} · {profile.CarName} 实测数据（样本 {profile.SampleLaps} 圈）{profile.SourceMultiplierNote}";
    }

    private void FuelPresetMinutes_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mins)
        {
            _suppressFuelInputChange = true;
            RadioFuelByTime.IsChecked = true;
            TxtFuelDurationMin.Text = mins;
            _suppressFuelInputChange = false;
            RecalculateFuelAndVe();
        }
    }

    private void FuelMultPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mult)
        {
            TxtFuelMultiplier.Text = mult;
        }
    }

    private void TireMultPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mult)
        {
            TxtTireMultiplier.Text = mult;
        }
    }

    private void FuelInput_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressFuelInputChange || !IsLoaded) return;
        RecalculateFuelAndVe();
    }

    private void RecalculateFuelAndVe()
    {
        double lapSec = ParseLapTimeOrSeconds(TxtFuelLapTime.Text, fallbackSeconds: 114.0);
        double fuelPerLap = TryParseFlexibleDouble(TxtFuelPerLap.Text, 2.8);
        double vePerLap = TryParseFlexibleDouble(TxtVePerLap.Text, 3.2);
        bool byTime = RadioFuelByTime.IsChecked == true;
        TxtFuelDurationMin.IsEnabled = byTime;
        TxtFuelDurationMin.Opacity = byTime ? 1.0 : 0.45;
        TxtFuelFixedLaps.IsEnabled = !byTime;
        TxtFuelFixedLaps.Opacity = !byTime ? 1.0 : 0.45;

        double durationMin = Math.Max(1, TryParseFlexibleDouble(TxtFuelDurationMin.Text, 40));
        int fixedLaps = Math.Max(1, (int)Math.Round(TryParseFlexibleDouble(TxtFuelFixedLaps.Text, 20)));
        int safetyLaps = Math.Max(0, (int)Math.Round(TryParseFlexibleDouble(TxtFuelSafetyLaps.Text, 1)));
        bool formation = ChkFuelFormationLap.IsChecked == true;

        double fuelMult = Math.Clamp(TryParseFlexibleDouble(TxtFuelMultiplier.Text, 1.0), 0.5, 10.0);
        double tireMult = Math.Clamp(TryParseFlexibleDouble(TxtTireMultiplier.Text, 1.0), 0.5, 10.0);
        double startFuelCap = Math.Clamp(TryParseFlexibleDouble(TxtStartFuelCap.Text, 100.0), 20.0, 100.0);
        double tireLife1x = Math.Clamp(TryParseFlexibleDouble(TxtTireLifeAt1x.Text, 34.0), 5.0, 120.0);
        bool enableTireLimit = ChkEnableTireLimit.IsChecked == true;

        var res = RaceStrategyCatalog.CalculateFuelAndVe(
            lapSec, fuelPerLap, vePerLap, byTime, durationMin, fixedLaps, safetyLaps, formation,
            fuelMult, tireMult, startFuelCap, tireLife1x, enableTireLimit);

        _lastStrategyPlan = res;
        _pitBar?.UpdateStrategyPlan(res);

        FuelBottleneckTitle.Text = res.BottleneckTitle;
        FuelBottleneckDetail.Text = res.BottleneckDetail;

        if (res.BottleneckLevel == "tire")
        {
            FuelBottleneckBorder.Background = new SolidColorBrush(Color.FromRgb(54, 20, 32));
            FuelBottleneckBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(225, 29, 72));
            FuelBottleneckTitle.Foreground = new SolidColorBrush(Color.FromRgb(253, 164, 175));
        }
        else if (res.BottleneckLevel == "ve")
        {
            FuelBottleneckBorder.Background = new SolidColorBrush(Color.FromRgb(42, 23, 52));
            FuelBottleneckBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(168, 85, 247));
            FuelBottleneckTitle.Foreground = new SolidColorBrush(Color.FromRgb(216, 180, 254));
        }
        else if (res.BottleneckLevel == "fuel")
        {
            FuelBottleneckBorder.Background = new SolidColorBrush(Color.FromRgb(46, 30, 18));
            FuelBottleneckBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(217, 119, 6));
            FuelBottleneckTitle.Foreground = new SolidColorBrush(Color.FromRgb(252, 211, 77));
        }
        else
        {
            FuelBottleneckBorder.Background = new SolidColorBrush(Color.FromRgb(20, 41, 35));
            FuelBottleneckBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(5, 150, 105));
            FuelBottleneckTitle.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
        }

        FuelResStartFuel.Text = $"{res.RecommendedStartFuelPct}%";
        FuelResTotalFuelSub.Text = $"全程总需燃油：{res.TotalFuelRequiredPct:F1}%（油 {res.FuelMultiplier:0.#}x）";

        FuelResStartVe.Text = res.UsesVe ? $"{res.RecommendedStartVePct}%" : "无 VE";
        FuelResTotalVeSub.Text = res.UsesVe ? $"全程总需 VE：{res.TotalVeRequiredPct:F1}%" : "当前车型不受 VE 限制";

        FuelResTotalLaps.Text = $"{res.TotalLapsWithSafety} 圈";
        FuelResMaxStintSub.Text = $"单段极限约 {res.MaxLapsPerStint} 圈（正赛基准 {res.BaseRaceLaps} 圈）";

        FuelResPitStops.Text = $"{res.PitStopsNeeded} 次";
        FuelResRefillSub.Text = res.PitStopsNeeded > 0
            ? (res.UsesVe
                ? $"均次进站补：油 +{res.RefuelPerStopPct}% · VE +{res.VeRefillPerStopPct}%"
                : $"均次进站补：油 +{res.RefuelPerStopPct}%")
            : "全程免进站";

        FuelResPitDetailText.Text = res.PitWindowHint;
        GridStintPlans.ItemsSource = res.Stints;
        FuelResCompareHintText.Text = res.StrategyCompareHint;
    }

    private void TogglePitStrategyBar_Click(object sender, RoutedEventArgs e)
    {
        if (_pitBar == null)
        {
            _pitBar = new PitStrategyBarWindow(_config, () => _store.SaveConfig(_config));
            _pitBar.IsVisibleChanged += (_, _) =>
            {
                bool visible = _pitBar.IsVisible;
                if (BtnTogglePitBar != null)
                    BtnTogglePitBar.Content = visible ? "📡 隐藏赛中进站提醒浮条" : "📡 开启赛中进站提醒浮条";
                if (BtnSidebarTogglePitBar != null)
                    BtnSidebarTogglePitBar.Content = visible ? "📡 关闭进站浮条" : "📡 进站提醒浮条";
            };
        }

        if (_pitBar.IsVisible)
        {
            _pitBar.HideBar();
        }
        else
        {
            _pitBar.UpdateStrategyPlan(_lastStrategyPlan);
            _pitBar.ShowBar();
        }
    }

    private void CopyFuelSummary_Click(object sender, RoutedEventArgs e)
    {
        var comboLabel = (ComboFuelProfile.SelectedItem as FuelVeComboProfile) is { } p
            ? $"{p.TrackName} · {p.CarName}"
            : $"自定义（均速 {TxtFuelLapTime.Text.Trim()}）";
        var raceLabel = RadioFuelByTime.IsChecked == true
            ? $"{TxtFuelDurationMin.Text.Trim()} 分钟正赛"
            : $"{TxtFuelFixedLaps.Text.Trim()} 圈正赛";

        var multLabel = $"油 {TxtFuelMultiplier.Text.Trim()}x / 胎 {TxtTireMultiplier.Text.Trim()}x";
        var stintLines = _lastStrategyPlan != null && _lastStrategyPlan.Stints.Count > 0
            ? "\n" + string.Join("\n", _lastStrategyPlan.Stints.Select(s => $"  • {s.StintTitle} ({s.LapRangeText} · {s.PitLapText}): {s.ActionSummary}"))
            : string.Empty;

        var summary = $"[LMU 耐力赛策略] {comboLabel} · {raceLabel}（{multLabel}）｜起步油量 {FuelResStartFuel.Text} / VE {FuelResStartVe.Text}｜预计 {FuelResTotalLaps.Text}｜{FuelResPitDetailText.Text}{stintLines}";
        try
        {
            Clipboard.SetText(summary);
            BtnCopyFuelSummary.Content = "✅ 已复制到剪贴板";
            Dispatcher.BeginInvoke(async () =>
            {
                await Task.Delay(1800);
                BtnCopyFuelSummary.Content = "📋 复制策略摘要";
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"复制失败：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static double ParseLapTimeOrSeconds(string? text, double fallbackSeconds)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallbackSeconds;
        var t = text.Trim();
        var parts = t.Split(':');
        if (parts.Length == 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var mins)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var secs))
        {
            double total = mins * 60.0 + secs;
            return total > 10 ? total : fallbackSeconds;
        }
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var raw) && raw > 10)
            return raw;
        return fallbackSeconds;
    }

    private static double TryParseFlexibleDouble(string? text, double fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        return double.TryParse(text.Trim().Replace("%", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var val)
            ? val
            : fallback;
    }

    private void DiagnosisSymptom_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListDiagnosisSymptoms.SelectedItem is not DiagnosisSymptom symptom)
            return;

        TxtDiagPhaseBadge.Text = symptom.Phase;
        TxtDiagTitle.Text = symptom.Title;
        TxtDiagSummary.Text = symptom.Summary;
        ItemsDiagnosisSteps.ItemsSource = symptom.Steps;
    }

    // ==================== PAGE 3: BACKUP VAULT ====================

    private void LoadBackupsAndPlugins(List<BackupSnapshot>? preloadedBackups = null, List<DetectedPluginInfo>? preloadedPlugins = null)
    {
        GridBackups.ItemsSource = preloadedBackups ?? BackupService.ListBackups(_store.BackupsDirectory);
        GridPlugins.ItemsSource = preloadedPlugins ?? BackupService.DetectInstalledPlugins(_config.LmuGamePath);
    }

    private void DeleteBackup_Click(object sender, RoutedEventArgs e)
    {
        if (GridBackups.SelectedItem is not BackupSnapshot selected)
        {
            MessageBox.Show("请先在列表中选中一份要删除的历史备份。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"确定要永久删除这份备份快照吗？\n\n时间：{selected.CreatedAtText}\n备注：{selected.Note}\n大小：{selected.SizeText}",
            "确认删除备份",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            BackupService.DeleteBackup(selected);
            LoadBackupsAndPlugins();
            UpdateHomeOverview(activeGameCarName: null);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"删除备份失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath))
        {
            MessageBox.Show("请先设置正确的 LMU 游戏目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var note = TxtBackupNote.Text.Trim();
            var includeSetups = ChkBackupSetups.IsChecked == true;
            var snap = BackupService.CreateBackup(_config.LmuGamePath, _store.BackupsDirectory, note, includeSetups);
            LoadBackupsAndPlugins();
            MessageBox.Show($"备份成功！已打包 {snap.FileCount} 个文件（{snap.SizeText}）。", "备份完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"备份失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (GridBackups.SelectedItem is not BackupSnapshot selected)
        {
            MessageBox.Show("请先在列表中选中一份要恢复的历史备份。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"确定要恢复这份备份吗？\n\n时间：{selected.CreatedAtText}\n备注：{selected.Note}\n范围：{selected.ScopeText}\n\n（请先关闭 LMU 游戏。恢复前本软件会自动为你再存一份“恢复前保护备份”，不用担心覆盖出错！）",
            "确认恢复备份",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            var (restored, _) = BackupService.RestoreBackup(_config.LmuGamePath, _store.BackupsDirectory, selected);
            RefreshAllData();
            MessageBox.Show($"恢复完成！共还原了 {restored} 个文件，并已自动生成一份保护备份。", "恢复成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"恢复失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenBackupsFolder_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderInExplorer(_store.BackupsDirectory);
    }

    // ==================== PAGE 4: PATH SETTINGS ====================

    private void AutoDetectPath_Click(object sender, RoutedEventArgs e)
    {
        var detected = LmuPathDetector.DetectLmuGamePath();
        if (string.IsNullOrWhiteSpace(detected))
        {
            MessageBox.Show("未能自动找到 LMU 目录，请点击「手动选择」指定游戏根目录。", "未找到", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _config.LmuGamePath = detected;
        _store.SaveConfig(_config);
        RefreshAllData();
        MessageBox.Show($"已自动识别到 LMU 目录：\n{detected}", "识别成功", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BrowseGamePath_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择 Le Mans Ultimate 游戏根目录（包含 UserData 文件夹）"
        };

        if (dialog.ShowDialog() != true)
            return;

        if (!LmuPathDetector.IsValidLmuRoot(dialog.FolderName))
        {
            MessageBox.Show("该文件夹下没有找到 UserData 目录，请确认选的是 Le Mans Ultimate 根目录。", "目录无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _config.LmuGamePath = dialog.FolderName;
        _store.SaveConfig(_config);
        RefreshAllData();
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        BtnCheckUpdate.IsEnabled = false;
        BtnCheckUpdate.Content = "⏳ 正在检查...";
        TxtUpdateStatus.Visibility = Visibility.Visible;
        TxtUpdateStatus.Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253));
        TxtUpdateStatus.Text = "正在查询 GitHub 最新 Release 版本...";

        try
        {
            var result = await UpdateCheckService.CheckLatestReleaseAsync();
            if (!result.Success)
            {
                TxtUpdateStatus.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                TxtUpdateStatus.Text = $"⚠️ {result.ErrorMessage}";
                return;
            }

            if (!result.HasUpdate)
            {
                TxtUpdateStatus.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
                TxtUpdateStatus.Text = $"✅ 当前已是最新版本 ({result.CurrentVersion})，无需更新。";
                return;
            }

            TxtUpdateStatus.Foreground = new SolidColorBrush(Color.FromRgb(253, 164, 175));
            TxtUpdateStatus.Text = $"🎉 发现新版本 {result.LatestVersion}（当前 {result.CurrentVersion}），可前往 GitHub Releases 下载更新！";

            string previewNotes = string.IsNullOrWhiteSpace(result.ReleaseNotes)
                ? "（请前往 GitHub Release 页面查看完整更新日志）"
                : (result.ReleaseNotes.Length > 480 ? result.ReleaseNotes[..480] + "\n..." : result.ReleaseNotes);

            var choice = MessageBox.Show(
                $"发现新版本：{result.LatestVersion}（当前版本：{result.CurrentVersion}）\n\n更新内容：\n{previewNotes}\n\n是否现在在浏览器打开 GitHub 下载页面？",
                "发现新版本",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (choice == MessageBoxResult.Yes)
                OpenUrlInBrowser(result.ReleaseUrl);
        }
        finally
        {
            BtnCheckUpdate.IsEnabled = true;
            BtnCheckUpdate.Content = "🔄 检查新版本";
        }
    }

    private void OpenGitHubRepo_Click(object sender, RoutedEventArgs e)
    {
        OpenUrlInBrowser(UpdateCheckService.RepoUrl);
    }

    private static void OpenUrlInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开浏览器：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static void OpenFolderInExplorer(string dir)
    {
        if (!Directory.Exists(dir))
        {
            MessageBox.Show($"目录不存在：\n{dir}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = dir,
            UseShellExecute = true
        });
    }
}
