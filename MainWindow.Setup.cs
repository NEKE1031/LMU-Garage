using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using LMUGarage.Models;
using LMUGarage.Services;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace LMUGarage;

public partial class MainWindow
{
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

}
