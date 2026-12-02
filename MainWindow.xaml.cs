using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using LMUGarage.Models;
using LMUGarage.Services;
using Microsoft.Win32;

namespace LMUGarage;

public partial class MainWindow : Window
{
    private const string BaseWindowTitle = "LMU 车库管家 - Le Mans Ultimate 轻量中文助手";
    private const int HotkeyIdToggleOverlay = 0x5101;
    private const uint ModAlt = 0x0001;
    private const uint VkG = 0x47;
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
    private HwndSource? _hwndSource;

    private List<SetupFile> _allSetups = new();
    private List<SetupComparisonRow> _currentComparisonRows = new();
    private List<RaceSessionResult> _allSessions = new();
    private List<TrackCarPb> _allPbs = new();

    private SetupFile? _activeSetupA;
    private bool _isInitializing = true;
    private bool _suppressSetupSelectionChange = false;

    public MainWindow()
    {
        _rangeSync = new CarRangeSyncService(_store.DataDirectory);
        InitializeComponent();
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
                RegisterHotKey(hwnd, HotkeyIdToggleOverlay, ModAlt, VkG);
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
            ToggleGarageOverlay();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void ToggleGarageOverlay()
    {
        _overlay ??= new GarageOverlayWindow(_config, () => _store.SaveConfig(_config), _store.DataDirectory);
        _overlay.ToggleOverlay();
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
        Topmost = _config.MainWindowTopmost;

        // Apply saved (or spacious P2-style default) window size, clamped to current screen work area
        var workArea = SystemParameters.WorkArea;
        double targetW = _config.WindowWidth >= 1120 ? _config.WindowWidth : 1480;
        double targetH = _config.WindowHeight >= 680 ? _config.WindowHeight : 840;

        Width = Math.Min(targetW, workArea.Width * 0.96);
        Height = Math.Min(targetH, workArea.Height * 0.94);
        Left = workArea.Left + (workArea.Width - Width) / 2;
        Top = workArea.Top + (workArea.Height - Height) / 2;

        if (_config.IsMaximized)
            WindowState = WindowState.Maximized;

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
        RefreshAllData();
    }

    private void RefreshAllData()
    {
        TxtGamePath.Text = _config.LmuGamePath;

        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath))
        {
            StatusDot.Fill = (Brush)FindResource("AccentRedBrush");
            StatusTitleText.Text = "未找到 LMU 目录";
            StatusSubText.Text = "请在「路径与说明」中手动选择";
            return;
        }

        StatusDot.Fill = (Brush)FindResource("AccentGreenBrush");
        StatusTitleText.Text = "已连接 LMU 目录";
        StatusSubText.Text = _config.LmuGamePath;

        LoadResults();
        LoadSetups();
        LoadBackupsAndPlugins();
        UpdateHomeOverview(activeGameCarName: null);
        _ = AutoSelectActiveGameSetupAsync();
    }

    // ==================== NAVIGATION ====================

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;

        PageHome.Visibility = NavHome.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSetup.Visibility = NavSetup.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageResults.Visibility = NavResults.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageBackup.Visibility = NavBackup.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void GoToSetup_Click(object sender, RoutedEventArgs e) => NavSetup.IsChecked = true;
    private void GoToResults_Click(object sender, RoutedEventArgs e) => NavResults.IsChecked = true;
    private void GoToBackup_Click(object sender, RoutedEventArgs e) => NavBackup.IsChecked = true;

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
        int realSetups = _allSetups.Count(s => !s.IsTempModFile);
        var backups = BackupService.ListBackups(_store.BackupsDirectory);

        HomeStatSetups.Text = $"{realSetups} 套";
        HomeStatSessions.Text = $"{_allSessions.Count} 场";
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

        if (_allSessions.Count > 0)
        {
            var latest = _allSessions[0];
            HomeLastRaceTitle.Text = $"{latest.TrackName} · {latest.SessionType}（最快 {latest.BestLapText}）";
            HomeLastRaceDetail.Text = $"{latest.SessionTimeText} · {latest.CarName} · 有效圈 {latest.ValidLaps}/{latest.TotalLaps}";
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

    private void LoadSetups()
    {
        var prevA = (ComboSetupA.SelectedItem as SetupFile)?.FilePath;
        if (string.IsNullOrWhiteSpace(prevA)) prevA = _config.LastSetupAPath;

        var prevB = (ComboSetupB.SelectedItem as SetupFile)?.FilePath;
        if (string.IsNullOrWhiteSpace(prevB)) prevB = _config.LastSetupBPath;

        _allSetups = SvmParser.ScanSetups(_config.LmuGamePath, _config);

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

    private void OpenSetupsFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath)) return;
        var dir = Path.Combine(_config.LmuGamePath, "UserData", "player", "Settings");
        OpenFolderInExplorer(dir);
    }

    // ==================== PAGE 2: RESULTS ====================

    private void LoadResults()
    {
        _allSessions = ResultsParser.LoadAllResults(_config.LmuGamePath);
        _allPbs = ResultsParser.BuildPersonalBests(_allSessions);

        StatTotalSessions.Text = _allSessions.Count.ToString();
        StatTrackCount.Text = _allSessions.Select(s => s.TrackName).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString();
        StatValidLaps.Text = _allSessions.Sum(s => s.ValidLaps).ToString();

        UpdateDriverNameDisplay();

        GridPbList.ItemsSource = _allPbs;
        GridSessions.ItemsSource = _allSessions;
        GridLapDetails.ItemsSource = null;
        LapDetailHeader.Text = _allSessions.Count > 0
            ? "点击上方任意一场记录，查看每一圈的分段与油量/虚拟能量明细"
            : "暂未读取到比赛/练习记录（去跑几圈就会自动出现在这里）";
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
    }

    private void ResultsTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        GridPbList.Visibility = TabPbList.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSessionHistory.Visibility = TabSessionHistory.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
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
    }

    private void OpenResultsFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath)) return;
        var dir = Path.Combine(_config.LmuGamePath, "UserData", "Log", "Results");
        OpenFolderInExplorer(dir);
    }

    // ==================== PAGE 3: BACKUP VAULT ====================

    private void LoadBackupsAndPlugins()
    {
        GridBackups.ItemsSource = BackupService.ListBackups(_store.BackupsDirectory);
        GridPlugins.ItemsSource = BackupService.DetectInstalledPlugins(_config.LmuGamePath);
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
