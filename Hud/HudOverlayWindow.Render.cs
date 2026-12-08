using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using LMUGarage.Models;

namespace LMUGarage.Hud;

public partial class HudOverlayWindow
{
    // ==================== 1.9 WEATHER & TRACK GRIP ====================
    private void RenderWeather(HudWeatherState w, string sessionPresetKind)
    {
        (string modeText, string bgHex, string bdHex, string fgHex) = sessionPresetKind switch
        {
            "Practice" => ("练习", "#102338", "#38BDF8", "#7DD3FC"),
            "Qualify"  => ("排位", "#28153E", "#A855F7", "#D8B4FE"),
            _          => ("正赛", "#3B1222", "#E11D48", "#FDA4AF")
        };
        TxtSessionMode.Text = modeText;
        TxtSessionMode.Foreground = BrushOf(fgHex);
        BadgeSessionMode.Background = BrushOf(bgHex);
        BadgeSessionMode.BorderBrush = BrushOf(bdHex);

        TxtWeatherCondition.Text = w.ConditionText;
        TxtTrackGrip.Text = $"{w.TrackGripPct}%";
        TxtTrackGripLabel.Text = w.TrackGripLabel.Split(' ')[0];
        TxtTrackWetness.Text = $"{w.TrackWetnessPct}%";
        TxtRainPct.Text = $"降雨 {w.RainPct}%";
        TxtTrackTemp.Text = $"{w.TrackTempC:F0}°C";
        TxtAirTemp.Text = $"气温 {w.AirTempC:F1}°C";
        TxtWeatherTrend.Text = $"趋势：{w.RainTrendText}";
    }

    // ==================== 1.6 PIT EXIT PREDICTION ====================
    private void RenderPitPrediction(HudPitPredictionState pit)
    {
        if (pit.InPitLane)
        {
            PitLimiterBanner.Visibility = Visibility.Visible;
            bool speeding = pit.CurrentSpeedKmh > pit.PitSpeedLimitKmh + 1;
            TxtPitLimiterSpeed.Text = $"维修区：{pit.CurrentSpeedKmh} / {pit.PitSpeedLimitKmh} km/h";
            TxtPitLimiterState.Text = pit.PitLimiterOn ? "限速器 ON" : "限速器 OFF";

            if (speeding)
            {
                PitLimiterBanner.Background = BrushOf("#450A0A");
                PitLimiterBanner.BorderBrush = BrushOf("#EF4444");
                TxtPitLimiterSpeed.Foreground = BrushOf("#FCA5A5");
                BadgePitLimiter.Background = BrushOf("#991B1B");
                TxtPitLimiterState.Foreground = Brushes.White;
            }
            else if (!pit.PitLimiterOn)
            {
                PitLimiterBanner.Background = BrushOf("#2B1F11");
                PitLimiterBanner.BorderBrush = BrushOf("#F59E0B");
                TxtPitLimiterSpeed.Foreground = BrushOf("#FCD34D");
                BadgePitLimiter.Background = BrushOf("#78350F");
                TxtPitLimiterState.Foreground = BrushOf("#FDE68A");
            }
            else
            {
                PitLimiterBanner.Background = BrushOf("#13261E");
                PitLimiterBanner.BorderBrush = BrushOf("#10B981");
                TxtPitLimiterSpeed.Foreground = BrushOf("#34D399");
                BadgePitLimiter.Background = BrushOf("#065F46");
                TxtPitLimiterState.Foreground = BrushOf("#A7F3D0");
            }
        }
        else
        {
            PitLimiterBanner.Visibility = Visibility.Collapsed;
        }

        TxtPitExitPos.Text = $"P{pit.PredictedExitPos}";
        TxtPitLoss.Text = $"停站 ~{pit.EstimatedPitLossSeconds}s";
        TxtPitAhead.Text = $"出站前车：{pit.AheadCarText}";
        TxtPitBehind.Text = $"出站后车：{pit.BehindCarText}";
        TxtPitTraffic.Text = pit.TrafficHint;
        TxtPitTraffic.Foreground = BrushOf(pit.TrafficColorHex);
        TxtPitPlanAction.Text = pit.NextPitActionText;

        PitTrackBarCanvas.Children.Clear();
        const double w = 366;
        var trackLine = new Rectangle { Width = w, Height = 5, RadiusX = 2.5, RadiusY = 2.5, Fill = BrushOf("#232E45") };
        Canvas.SetTop(trackLine, 9);
        PitTrackBarCanvas.Children.Add(trackLine);

        double px = Math.Clamp(pit.PlayerTrackProgress, 0, 1) * (w - 10) + 5;
        var pDot = new Ellipse { Width = 10, Height = 10, Fill = BrushOf("#E11D48"), Stroke = Brushes.White, StrokeThickness = 1.5 };
        Canvas.SetLeft(pDot, px - 5);
        Canvas.SetTop(pDot, 6.5);
        PitTrackBarCanvas.Children.Add(pDot);

        double ex = Math.Clamp(pit.PredictedExitProgress, 0, 1) * (w - 10) + 5;
        var eDot = new Ellipse { Width = 11, Height = 11, Fill = BrushOf("#10B981"), Stroke = Brushes.White, StrokeThickness = 1.5 };
        Canvas.SetLeft(eDot, ex - 5.5);
        Canvas.SetTop(eDot, 6);
        PitTrackBarCanvas.Children.Add(eDot);

        var eLbl = new TextBlock { Text = $"出站落点 P{pit.PredictedExitPos}", FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = BrushOf("#34D399") };
        Canvas.SetLeft(eLbl, Math.Clamp(ex - 26, 0, w - 70));
        Canvas.SetTop(eLbl, -4);
        PitTrackBarCanvas.Children.Add(eLbl);
    }
}
