using System.Windows.Media;
using LMUGarage.Models;

namespace LMUGarage.Services;

public sealed class TrackPaceRatingRow
{
    public string TrackName { get; init; } = string.Empty;
    public string CarName { get; init; } = string.Empty;
    public string CarClassLabel { get; init; } = string.Empty;
    public double PlayerPbSeconds { get; init; }
    public double? PlayerAvgSeconds { get; init; }
    public double ReferenceSeconds { get; init; }
    public double PacePercent { get; init; }
    public double? AvgPacePercent { get; init; }
    public string TierLabel { get; init; } = string.Empty;
    public string TierColorHex { get; init; } = "#94A3B8";
    public int SessionCount { get; init; }

    public string PlayerPbText => RaceSessionResult.FormatLapTime(PlayerPbSeconds);
    public string ReferenceText => RaceSessionResult.FormatLapTime(ReferenceSeconds);
    public string DeltaText => $"+{(PlayerPbSeconds - ReferenceSeconds):F3}s";
    public string PacePercentText => $"{PacePercent:F2}%";
    public string AvgPacePercentText => AvgPacePercent.HasValue ? $"{AvgPacePercent.Value:F2}%" : "-";
    public ImageSource ManufacturerIcon => ManufacturerBadgeCatalog.GetIcon(CarName);
}

public sealed class SessionAiDifficultyRow
{
    public string SessionKey { get; init; } = string.Empty;
    public string SessionTimeText { get; init; } = string.Empty;
    public string TrackName { get; init; } = string.Empty;
    public string SessionType { get; init; } = string.Empty;
    public string CarClassLabel { get; init; } = string.Empty;
    public int AiCount { get; init; }
    public int UsedAiStrength { get; init; }
    public bool IsManualAiStrength { get; init; }
    public double PlayerBestSeconds { get; init; }
    public double AiTop3Seconds { get; init; }
    public double AiMedianSeconds { get; init; }
    public double GapToMedianSeconds { get; init; } // negative = player faster than median AI
    public int RecommendedAiStrength { get; init; }
    public int SuggestedDelta { get; init; }
    public string AdviceText { get; init; } = string.Empty;
    public string AdviceColorHex { get; init; } = "#34D399";

    public string UsedAiStrengthInput { get; set; } = string.Empty;
    public string UsedAiStrengthDisplay => $"{UsedAiStrength}%";
    public string UsedAiStrengthColorHex => "#93C5FD";
    public string SessionShortBadge => SessionType switch
    {
        var s when s.Contains("正赛") => "正",
        var s when s.Contains("排位") => "排",
        var s when s.Contains("热身") => "热",
        _ => "练"
    };
    public string SessionBadgeBgHex => SessionShortBadge switch
    {
        "正" => "#3A1523",
        "排" => "#2A1A3D",
        "热" => "#332412",
        _ => "#162C3D"
    };
    public string SessionBadgeFgHex => SessionShortBadge switch
    {
        "正" => "#FB7185",
        "排" => "#C084FC",
        "热" => "#FBBF24",
        _ => "#38BDF8"
    };
    public string PlayerBestText => RaceSessionResult.FormatLapTime(PlayerBestSeconds);
    public string AiTop3Text => RaceSessionResult.FormatLapTime(AiTop3Seconds);
    public string AiMedianText => RaceSessionResult.FormatLapTime(AiMedianSeconds);
    public string GapText => GapToMedianSeconds <= 0
        ? $"快 {Math.Abs(GapToMedianSeconds):F2}s"
        : $"慢 {GapToMedianSeconds:F2}s";
    public string RecommendedText => SuggestedDelta == 0
        ? $"{RecommendedAiStrength}% (正好)"
        : $"{RecommendedAiStrength}% ({(SuggestedDelta > 0 ? "+" : "")}{SuggestedDelta}%)";
}

public sealed class PaceAndAiSummary
{
    public List<TrackPaceRatingRow> TrackRatings { get; init; } = new();
    public List<SessionAiDifficultyRow> AiSessions { get; init; } = new();
    public double? AveragePacePercent { get; init; }
    public string OverallTierLabel { get; init; } = "暂无数据";
    public string OverallTierColorHex { get; init; } = "#94A3B8";
    public string OverallPaceComment { get; init; } = "跑出有效圈速后将自动评估你的综合实力段位。";
    public int? RecommendedAiOverall { get; init; }
    public string OverallAiAdvice { get; init; } = "暂无单机 AI 赛记录（需在单机模式下与同组别 AI 同场跑出有效圈）。";
}

public static class PaceAndAiAnalyzer
{
    // Reference 100% alien pace (in seconds) per track layout keyword & normalized class.
    // Specific track variants MUST come before their parent standard GP layouts!
    private static readonly (string[] TrackKeywords, double HypercarSec, double Lmp2Sec, double Gt3Sec)[] ReferenceTable =
    [
        // Specific alternate layouts first
        (["curva grande"], 89.0, 93.5, 102.0),
        (["bahrain outer", "outer circuit"], 58.0, 61.5, 67.5),
        (["bahrain endurance", "endurance circuit"], 115.5, 121.5, 130.0),
        (["bahrain paddock", "paddock circuit"], 79.0, 83.5, 90.0),
        (["fuji classic"], 85.0, 89.5, 97.0),
        (["mulsanne"], 192.5, 201.5, 221.5),
        (["sebring school", "school circuit"], 60.0, 63.5, 69.5),
        (["cota national", "national circuit"], 74.0, 78.5, 85.0),

        // Standard WEC / GP layouts
        (["monza", "蒙扎"], 94.5, 99.0, 107.5),
        (["spa", "斯帕"], 120.5, 126.5, 136.5),
        (["le mans", "lemans", "sarthe", "勒芒"], 204.5, 213.5, 233.5),
        (["imola", "伊莫拉"], 90.0, 95.0, 102.0),
        (["fuji", "富士"], 88.5, 93.0, 100.5),
        (["bahrain", "巴林"], 107.0, 113.0, 121.0),
        (["interlagos", "sao paulo", "英特拉格斯", "圣保罗"], 83.0, 87.5, 94.5),
        (["portimao", "algarve", "波尔蒂芒"], 90.0, 94.5, 102.0),
        (["qatar", "lusail", "losail", "卡塔尔", "卢赛尔"], 100.0, 105.5, 114.0),
        (["sebring", "赛百灵"], 105.5, 110.5, 119.5),
        (["silverstone", "银石"], 98.5, 104.0, 113.0),
        (["cota", "americas", "奥斯汀", "美洲赛道"], 111.0, 117.0, 126.0),
        (["barcelona", "catalunya", "巴塞罗那"], 93.0, 98.0, 106.0),
        (["paul ricard", "保罗里卡德"], 103.5, 108.5, 117.5)
    ];

    public static string GetSessionKey(RaceSessionResult s)
        => !string.IsNullOrWhiteSpace(s.FileName)
            ? s.FileName
            : $"{s.SessionTimeText}|{s.TrackName}";

    public static PaceAndAiSummary Analyze(
        IEnumerable<TrackCarPb> pbs,
        IEnumerable<RaceSessionResult> validSessions,
        int currentAiStrengthPercent,
        IReadOnlyDictionary<string, int>? sessionAiOverrides = null)
    {
        currentAiStrengthPercent = Math.Clamp(currentAiStrengthPercent, 70, 120);
        var sessionList = validSessions.ToList();

        // 1. Track x Class Pace Ratings (PB % + Consistent Average Pace %)
        var ratings = new List<TrackPaceRatingRow>();
        foreach (var pb in pbs)
        {
            var normClass = NormalizeClass(pb.CarClass, pb.CarName);
            string layoutHint = $"{pb.TrackName} {pb.BestSession?.TrackEvent}";
            double? refSec = LookupReferenceSeconds(layoutHint, normClass);
            if (!refSec.HasValue || refSec.Value <= 10)
                continue;

            double pct = (pb.BestLapSeconds / refSec.Value) * 100.0;
            var (tier, color) = ClassifyTier(pct);

            // Compute consistent race/stint average lap (filter out outliers > PB * 1.08 or pit laps)
            double maxCleanLap = pb.BestLapSeconds * 1.08;
            var cleanLaps = sessionList
                .Where(s => s.TrackName.Equals(pb.TrackName, StringComparison.OrdinalIgnoreCase)
                            && s.CarName.Equals(pb.CarName, StringComparison.OrdinalIgnoreCase))
                .SelectMany(s => s.Laps)
                .Where(l => !l.IsPitLap && l.LapTimeSeconds is > 10 && l.LapTimeSeconds.Value <= maxCleanLap)
                .Select(l => l.LapTimeSeconds!.Value)
                .ToList();

            double? avgSec = cleanLaps.Count >= 3 ? cleanLaps.Average() : null;
            double? rowAvgPct = avgSec.HasValue ? (avgSec.Value / refSec.Value) * 100.0 : null;

            ratings.Add(new TrackPaceRatingRow
            {
                TrackName = pb.TrackName,
                CarName = pb.CarName,
                CarClassLabel = normClass,
                PlayerPbSeconds = pb.BestLapSeconds,
                PlayerAvgSeconds = avgSec,
                ReferenceSeconds = refSec.Value,
                PacePercent = pct,
                AvgPacePercent = rowAvgPct,
                TierLabel = tier,
                TierColorHex = color,
                SessionCount = pb.SessionCount
            });
        }

        ratings = ratings.OrderBy(r => r.PacePercent).ToList();

        double? avgPct = ratings.Count > 0 ? ratings.Average(r => r.PacePercent) : null;
        string overallTier = "暂无数据";
        string overallColor = "#94A3B8";
        string overallComment = "跑出有效圈速后，系统将对照各赛道 100% 标杆自动评估你的综合实力段位。";
        if (avgPct.HasValue)
        {
            (overallTier, overallColor) = ClassifyTier(avgPct.Value);
            var bestTrack = ratings.First();
            var worstTrack = ratings.Last();
            overallComment = ratings.Count == 1
                ? $"当前在「{bestTrack.TrackName}」达到 {bestTrack.PacePercentText}（{overallTier}），距 100% 标杆 {bestTrack.DeltaText}。"
                : $"已评估 {ratings.Count} 项赛道/车型组合：最强项「{bestTrack.TrackName}」({bestTrack.PacePercentText})，提速空间最大「{worstTrack.TrackName}」({worstTrack.PacePercentText})。";
        }

        // 2. Offline AI Difficulty Recommendation
        // In LMU, ~1% AI Strength roughly corresponds to ~0.22% lap time difference
        const double PctLapPerAiPoint = 0.22;
        var aiRows = new List<SessionAiDifficultyRow>();

        foreach (var s in sessionList
            .Where(x => !x.IsDedicatedServer
                        && x.BestLapSeconds is > 10
                        && x.SameClassAiCount >= 2
                        && x.SameClassAiMedianLapSeconds is > 10
                        && x.SameClassAiTop3AvgSeconds is > 10)
            .Take(25))
        {
            double playerRef = s.BestLapSeconds!.Value;
            double aiMedian = s.SameClassAiMedianLapSeconds!.Value;
            double aiTop3 = s.SameClassAiTop3AvgSeconds!.Value;

            string sessionKey = GetSessionKey(s);
            int manualVal = 0;
            bool hasManual = sessionAiOverrides != null
                && sessionAiOverrides.TryGetValue(sessionKey, out manualVal)
                && manualVal is >= 70 and <= 120;
            int baseAiStrength = hasManual ? manualVal : currentAiStrengthPercent;

            // Target: make player pace sit cleanly around Top-3 / upper-midfield AI for close racing
            double targetAiPace = (aiTop3 * 0.65) + (aiMedian * 0.35);
            double gapToTargetSec = playerRef - targetAiPace; // negative = player is faster than target AI
            double gapPct = (gapToTargetSec / targetAiPace) * 100.0;

            // If player is faster (gapPct < 0), AI should be raised (+delta)
            int rawDelta = (int)Math.Round(-gapPct / PctLapPerAiPoint);
            rawDelta = Math.Clamp(rawDelta, -15, 15);
            int recStrength = Math.Clamp(baseAiStrength + rawDelta, 75, 120);
            int actualDelta = recStrength - baseAiStrength;

            string advice;
            string adviceColor;
            if (Math.Abs(actualDelta) <= 1)
            {
                advice = "势均力敌，本场难度很合适";
                adviceColor = "#34D399";
            }
            else if (actualDelta > 1)
            {
                advice = $"你比同组 AI 明显更快，建议调高至 {recStrength}%";
                adviceColor = "#FBBF24";
            }
            else
            {
                advice = $"同组 AI 偏快，可小幅下调至 {recStrength}% 练缠斗";
                adviceColor = "#7DD3FC";
            }

            aiRows.Add(new SessionAiDifficultyRow
            {
                SessionKey = sessionKey,
                SessionTimeText = s.SessionTimeText,
                TrackName = s.TrackName,
                SessionType = s.SessionType,
                CarClassLabel = NormalizeClass(s.CarClass, s.CarName),
                AiCount = s.SameClassAiCount,
                UsedAiStrength = baseAiStrength,
                IsManualAiStrength = hasManual,
                UsedAiStrengthInput = baseAiStrength.ToString(),
                PlayerBestSeconds = playerRef,
                AiTop3Seconds = aiTop3,
                AiMedianSeconds = aiMedian,
                GapToMedianSeconds = playerRef - aiMedian,
                RecommendedAiStrength = recStrength,
                SuggestedDelta = actualDelta,
                AdviceText = advice,
                AdviceColorHex = adviceColor
            });
        }

        int? recOverall = null;
        string overallAiAdvice = "暂无单机 AI 同场有效记录（在 Race Weekend 与同组别 AI 跑完有效圈即可自动分析）。";
        if (aiRows.Count > 0)
        {
            var recent = aiRows.Take(5).ToList();
            recOverall = (int)Math.Round(recent.Average(r => r.RecommendedAiStrength));
            int delta = recOverall.Value - currentAiStrengthPercent;
            overallAiAdvice = Math.Abs(delta) <= 1
                ? $"基于最近 {recent.Count} 场单机同组别 AI 对比，当前 {currentAiStrengthPercent}% 难度与你的实力非常匹配！"
                : delta > 0
                    ? $"基于最近 {recent.Count} 场单机同组别对比，你的圈速已领先当前 AI，建议将 AI 难度从 {currentAiStrengthPercent}% 调高到 {recOverall.Value}%（+{delta}%）。"
                    : $"基于最近 {recent.Count} 场单机同组别对比，当前 AI 略快，建议先调至 {recOverall.Value}%（{delta}%）以便更稳定地练习攻防。";
        }

        return new PaceAndAiSummary
        {
            TrackRatings = ratings,
            AiSessions = aiRows,
            AveragePacePercent = avgPct,
            OverallTierLabel = overallTier,
            OverallTierColorHex = overallColor,
            OverallPaceComment = overallComment,
            RecommendedAiOverall = recOverall,
            OverallAiAdvice = overallAiAdvice
        };
    }

    public static string NormalizeClass(string carClass, string carName)
    {
        string combined = $"{carClass} {carName}".ToLowerInvariant();
        if (combined.Contains("hyper") || combined.Contains("lmh") || combined.Contains("lmdh")
            || combined.Contains("499p") || combined.Contains("963") || combined.Contains("gr010")
            || combined.Contains("v-series") || combined.Contains("9x8") || combined.Contains("valkyrie"))
            return "Hypercar";
        if (combined.Contains("lmp2") || combined.Contains("oreca"))
            return "LMP2";
        if (combined.Contains("gte"))
            return "GTE";
        return "LMGT3";
    }

    private static double? LookupReferenceSeconds(string trackName, string normalizedClass)
    {
        if (string.IsNullOrWhiteSpace(trackName))
            return null;

        string lower = trackName.ToLowerInvariant();
        foreach (var entry in ReferenceTable)
        {
            if (entry.TrackKeywords.Any(k => lower.Contains(k, StringComparison.OrdinalIgnoreCase)))
            {
                return normalizedClass switch
                {
                    "Hypercar" => entry.HypercarSec,
                    "LMP2" => entry.Lmp2Sec,
                    "GTE" => entry.Gt3Sec - 1.5,
                    _ => entry.Gt3Sec
                };
            }
        }
        return null;
    }

    private static (string Label, string ColorHex) ClassifyTier(double pacePercent)
    {
        return pacePercent switch
        {
            <= 101.2 => ("👑 外星人 (D1)", "#C084FC"),
            <= 102.8 => ("💎 铂金高手 (D2)", "#38BDF8"),
            <= 104.8 => ("🥇 黄金车手 (D3)", "#FBBF24"),
            <= 107.0 => ("🥈 白银进阶 (D4)", "#34D399"),
            <= 110.0 => ("🥉 青铜稳健 (D5)", "#FB923C"),
            _ => ("🌱 赛道新秀 (D6)", "#94A3B8")
        };
    }
}
