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
            // Existing historical sessions keep their own locked AI difficulty;
            // only refresh overall comment / future sessions will inherit the new value.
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
            _config.SessionAiStrengthOverrides[row.SessionKey] = Math.Clamp(_config.CurrentAiStrengthPercent, 70, 120);
        }
        else if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) && val is >= 70 and <= 120)
        {
            _config.SessionAiStrengthOverrides[row.SessionKey] = val;
        }
        else
        {
            MessageBox.Show("请输入 70 ~ 120 之间的整数 AI 难度百分比。", "格式提醒", MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Cancel = true;
            return;
        }

        _store.SaveConfig(_config);
        Dispatcher.BeginInvoke(RefreshPaceAndAiAnalysis);
    }

    private void ResetManualAiOverrides_Click(object sender, RoutedEventArgs e)
    {
        int currentAi = Math.Clamp(_config.CurrentAiStrengthPercent, 70, 120);
        var confirm = MessageBox.Show(
            $"确定要把下方所有历史单机场次的「本场 AI %」全部重置为 {currentAi}% 吗？",
            "批量重置确认",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        _config.SessionAiStrengthOverrides ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        _config.SessionAiStrengthOverrides.Clear();
        _store.SaveConfig(_config);
        RefreshPaceAndAiAnalysis();
    }

    private void RefreshPaceAndAiAnalysis()
    {
        int currentAi = Math.Clamp(_config.CurrentAiStrengthPercent, 70, 120);
        _config.SessionAiStrengthOverrides ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // Lock AI difficulty snapshot for any newly discovered offline AI session so later
        // edits to "AI 难度(手动填写)" never mutate historical sessions!
        bool lockedNewSession = false;
        foreach (var s in _validSessions.Where(x => !x.IsDedicatedServer
                                                    && x.BestLapSeconds is > 10
                                                    && x.SameClassAiCount >= 2
                                                    && x.SameClassAiMedianLapSeconds is > 10
                                                    && x.SameClassAiTop3AvgSeconds is > 10))
        {
            string key = PaceAndAiAnalyzer.GetSessionKey(s);
            if (!_config.SessionAiStrengthOverrides.ContainsKey(key))
            {
                _config.SessionAiStrengthOverrides[key] = currentAi;
                lockedNewSession = true;
            }
        }

        if (lockedNewSession)
            _store.SaveConfig(_config);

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
            BtnResetManualAiOverrides.IsEnabled = summary.AiSessions.Count > 0;
    }

}
