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

    private void SyncGameAiStrength_Click(object sender, RoutedEventArgs e)
    {
        int? gameAi = LmuPathDetector.TryReadGameAiStrength(_config.LmuGamePath);
        if (!gameAi.HasValue)
        {
            MessageBox.Show(
                "未能在 UserData\\player\\player.JSON 中读取到 AI 强度设置。\n请确认游戏路径正确，或在游戏单机模式里调整过一次 AI 难度。",
                "未读取到 AI 强度",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _config.CurrentAiStrengthPercent = gameAi.Value;
        _store.SaveConfig(_config);
        _isInitializing = true;
        TxtCurrentAiStrength.Text = gameAi.Value.ToString(CultureInfo.InvariantCulture);
        _isInitializing = false;
        RefreshPaceAndAiAnalysis();

        MessageBox.Show($"已从游戏配置同步当前 AI 强度：{gameAi.Value}%", "同步成功", MessageBoxButton.OK, MessageBoxImage.Information);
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

}
