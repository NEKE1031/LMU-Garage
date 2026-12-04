using System.Windows.Media;
using LMUGarage.Services;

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
    public double? BestS1Seconds { get; set; }
    public double? BestS2Seconds { get; set; }
    public double? BestS3Seconds { get; set; }
    public double? TheoreticalBestSeconds { get; set; }
    public double? ConsistencyStdDevSeconds { get; set; }
    public double? AvgFuelUsedPercentPerLap { get; set; }
    public double? AvgVeUsedPercentPerLap { get; set; }
    public int IncidentCount { get; set; }
    public bool IsDedicatedServer { get; set; }
    public double FuelMultiplier { get; set; } = 1.0;
    public double TireMultiplier { get; set; } = 1.0;
    public List<LapRecord> Laps { get; set; } = new();

    // Same-class AI / opponent pace distribution (used for AI difficulty recommendation)
    public int SameClassAiCount { get; set; }
    public double? SameClassAiBestLapSeconds { get; set; }
    public double? SameClassAiTop3AvgSeconds { get; set; }
    public double? SameClassAiMedianLapSeconds { get; set; }

    // Same-class fastest benchmark driver in this session (from XML)
    public int ClassDriverCount { get; set; }
    public bool IsPlayerClassFastest { get; set; }
    public string ClassBenchmarkDriverName { get; set; } = string.Empty;
    public string ClassBenchmarkCarName { get; set; } = string.Empty;
    public double? ClassBenchmarkBestLapSeconds { get; set; }
    public double? ClassBenchmarkS1 { get; set; }
    public double? ClassBenchmarkS2 { get; set; }
    public double? ClassBenchmarkS3 { get; set; }
    public bool HasClassBenchmark => ClassBenchmarkBestLapSeconds.HasValue && ClassBenchmarkBestLapSeconds.Value > 10;

    public string SessionTimeText => SessionTime.ToString("yyyy-MM-dd HH:mm");
    public bool HasValidResult => ValidLaps > 0 || (BestLapSeconds.HasValue && BestLapSeconds.Value > 10);
    public string BestLapText => FormatLapTime(BestLapSeconds);
    public string AvgLapText => FormatLapTime(AverageValidLapSeconds);
    public string TheoreticalBestText => FormatLapTime(TheoreticalBestSeconds);
    public string PotentialGainText
    {
        get
        {
            if (!BestLapSeconds.HasValue || !TheoreticalBestSeconds.HasValue)
                return "-";
            double diff = BestLapSeconds.Value - TheoreticalBestSeconds.Value;
            if (diff <= 0.002)
                return "完美拼接圈";
            return $"可挖 -{diff:F3}s";
        }
    }
    public string ConsistencyText => ConsistencyStdDevSeconds.HasValue
        ? $"±{ConsistencyStdDevSeconds.Value:F2}s"
        : "-";
    public string PositionText => FinishPosition.HasValue && TotalDrivers > 0
        ? $"P{FinishPosition.Value} / {TotalDrivers}"
        : "-";
    public ImageSource ManufacturerIcon => ManufacturerBadgeCatalog.GetIcon(CarName);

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
    public double? FuelUsedFraction { get; set; }
    public double? VeUsedFraction { get; set; }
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
    public ImageSource ManufacturerIcon => ManufacturerBadgeCatalog.GetIcon(CarName);

    public string BestLapText => RaceSessionResult.FormatLapTime(BestLapSeconds);
    public string AchievedAtText => AchievedAt.ToString("yyyy-MM-dd HH:mm");
}
