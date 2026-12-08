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
        UpdateHudStrategyLinkSummary();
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

}
