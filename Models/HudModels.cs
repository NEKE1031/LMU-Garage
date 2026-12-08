namespace LMUGarage.Models;

public sealed class HudPitPredictionState
{
    public int EstimatedPitLossSeconds { get; init; } = 46;
    public int PredictedExitPos { get; init; } = 7;
    public string AheadCarText { get; init; } = "#95 McLaren (+2.4s)";
    public string BehindCarText { get; init; } = "#46 BMW (-3.1s)";
    public string TrafficHint { get; init; } = "出站干净空气 (Clean Air)";
    public string TrafficColorHex { get; init; } = "#34D399";
    public double PlayerTrackProgress { get; init; } = 0.64; // 0..1
    public double PredictedExitProgress { get; init; } = 0.22; // 0..1
    public bool InPitLane { get; init; }
    public bool PitLimiterOn { get; init; }
    public int PitSpeedLimitKmh { get; init; } = 60;
    public int CurrentSpeedKmh { get; init; } = 214;
    public string NextPitActionText { get; init; } = "L11 进站 · 补油 67% · 补 VE 46% · 换4胎";
}

public sealed class HudWeatherState
{
    public string ConditionText { get; init; } = "多云转微雨";
    public int RainPct { get; init; } = 12;
    public int TrackWetnessPct { get; init; } = 8;
    public string RainTrendText { get; init; } = "10分钟内小雨概率上升";
    public double AirTempC { get; init; } = 22.5;
    public double TrackTempC { get; init; } = 31.0;
    public string TrackGripLabel { get; init; } = "饱和 (Saturated)";
    public int TrackGripPct { get; init; } = 94;
}

public sealed class HudTelemetryFrame
{
    public string TrackName { get; init; } = "蒙扎 (Monza)";
    public string SessionLabel { get; init; } = "正赛 · L8 / L21";
    public bool IsLiveSharedMemory { get; init; }
    public bool IsDrivingOnTrack { get; init; } = true;
    public string SessionPresetKind { get; init; } = "Race"; // Race | Qualify | Practice
    public string TelemetrySourceLabel { get; init; } = "离线演示";
    public int CurrentLap { get; init; } = 1;
    public int TotalLaps { get; init; }

    public HudPitPredictionState PitPrediction { get; init; } = new();
    public HudWeatherState Weather { get; init; } = new();
}

public static class HudSampleDataFactory
{
    public static HudTelemetryFrame CreateDemoFrame(double phase = 0.0)
    {
        double playerProg = (0.64 + phase * 0.012) % 1.0;
        double exitProg = (playerProg - 0.42 + 1.0) % 1.0;

        return new HudTelemetryFrame
        {
            TrackName = "蒙扎 (Monza)",
            SessionLabel = "正赛 · L8 / L21 · 剩余 24:18",
            TelemetrySourceLabel = "离线演示",
            CurrentLap = 8,
            TotalLaps = 21,
            PitPrediction = new HudPitPredictionState
            {
                EstimatedPitLossSeconds = 46,
                PredictedExitPos = 7,
                AheadCarText = "#95 McLaren (+2.4s)",
                BehindCarText = "#46 BMW (-3.1s)",
                TrafficHint = "出站干净空气 (Clean Air)",
                TrafficColorHex = "#34D399",
                PlayerTrackProgress = playerProg,
                PredictedExitProgress = exitProg,
                InPitLane = false,
                PitLimiterOn = false,
                PitSpeedLimitKmh = 60,
                CurrentSpeedKmh = 214,
                NextPitActionText = "L11 进站 · 补油 67% · 补 VE 46% · 换4胎"
            },
            Weather = new HudWeatherState
            {
                ConditionText = "多云转微雨",
                RainPct = 12,
                TrackWetnessPct = 8,
                RainTrendText = "10分钟内小雨概率上升",
                AirTempC = 22.5,
                TrackTempC = 31.0,
                TrackGripLabel = "饱和 (Saturated)",
                TrackGripPct = 94
            }
        };
    }
}
