namespace LMUGarage.Models;

public sealed class RaceSessionResult
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public DateTime SessionTime { get; set; }
    public string TrackName { get; set; } = string.Empty;
    public string TrackEvent { get; set; } = string.Empty;
    public string SessionType { get; set; } = string.Empty;
    public string DriverName { get; set; } = string.Empty;
    public string CarName { get; set; } = string.Empty;
    public string CarClass { get; set; } = string.Empty;
    public int? FinishPosition { get; set; }
    public int TotalDrivers { get; set; }
    public int TotalLaps { get; set; }
    public int ValidLaps { get; set; }
    public double? BestLapSeconds { get; set; }
    public double? AverageValidLapSeconds { get; set; }
    public int IncidentCount { get; set; }
    public List<LapRecord> Laps { get; set; } = new();

    public string SessionTimeText => SessionTime.ToString("yyyy-MM-dd HH:mm");
    public string BestLapText => FormatLapTime(BestLapSeconds);
    public string AvgLapText => FormatLapTime(AverageValidLapSeconds);
    public string PositionText => FinishPosition.HasValue && TotalDrivers > 0
        ? $"P{FinishPosition.Value} / {TotalDrivers}"
        : "-";

    public static string FormatLapTime(double? seconds)
    {
        if (!seconds.HasValue || seconds.Value <= 0 || double.IsNaN(seconds.Value) || double.IsInfinity(seconds.Value))
            return "--:--.---";
        var ts = TimeSpan.FromSeconds(seconds.Value);
        return $"{(int)ts.TotalMinutes}:{ts.Seconds:D2}.{ts.Milliseconds:D3}";
    }
}

public sealed class LapRecord
{
    public int LapNumber { get; set; }
    public double? LapTimeSeconds { get; set; }
    public double? Sector1 { get; set; }
    public double? Sector2 { get; set; }
    public double? Sector3 { get; set; }
    public string Compound { get; set; } = string.Empty;
    public string FuelPercent { get; set; } = string.Empty;
    public string FuelUsedPercent { get; set; } = string.Empty;
    public string VePercent { get; set; } = string.Empty;
    public string VeUsedPercent { get; set; } = string.Empty;
    public bool IsPitLap { get; set; }
    public bool IsBestLap { get; set; }
    public bool IsBestS1 { get; set; }
    public bool IsBestS2 { get; set; }
    public bool IsBestS3 { get; set; }

    public string LapTimeText => RaceSessionResult.FormatLapTime(LapTimeSeconds);
    public string S1Text => Sector1.HasValue ? $"{Sector1.Value:F3}s" : "-";
    public string S2Text => Sector2.HasValue ? $"{Sector2.Value:F3}s" : "-";
    public string S3Text => Sector3.HasValue ? $"{Sector3.Value:F3}s" : "-";
    public string StatusText => IsPitLap ? "进站圈" : (LapTimeSeconds.HasValue ? "有效圈" : "无效/未完");
}

public sealed class TrackCarPb
{
    public string TrackName { get; set; } = string.Empty;
    public string CarName { get; set; } = string.Empty;
    public string CarClass { get; set; } = string.Empty;
    public double BestLapSeconds { get; set; }
    public int SessionCount { get; set; }
    public int TotalValidLaps { get; set; }
    public DateTime AchievedAt { get; set; }
    public RaceSessionResult? BestSession { get; set; }
    public LapRecord? BestLap { get; set; }

    public string BestLapText => RaceSessionResult.FormatLapTime(BestLapSeconds);
    public string AchievedAtText => AchievedAt.ToString("yyyy-MM-dd HH:mm");
}
