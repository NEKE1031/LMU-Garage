using LMUGarage.Models;

namespace LMUGarage.Services;

public sealed class FuelVeComboProfile
{
    public string TrackName { get; set; } = string.Empty;
    public string CarName { get; set; } = string.Empty;
    public string CarClass { get; set; } = string.Empty;
    public double AvgLapSeconds { get; set; }
    public double FuelPctPerLap { get; set; } // Normalized to 1x fuel multiplier
    public double VePctPerLap { get; set; }
    public bool UsesVirtualEnergy => VePctPerLap > 0.05;
    public int SampleLaps { get; set; }
    public double DefaultTireLifeAt1x { get; set; } = 32.0;
    public string SourceMultiplierNote { get; set; } = string.Empty;

    public string DisplayTitle => $"{TrackName} · {CarName}（约 {RaceSessionResult.FormatLapTime(AvgLapSeconds)}，样本 {SampleLaps} 圈）";
}

public sealed class StintPlanItem
{
    public int StintIndex { get; init; }
    public int StartLap { get; init; }
    public int EndLap { get; init; }
    public int StintLaps { get; init; }
    public int? PitLap { get; init; }
    public int RefuelToAddPct { get; init; }
    public int VeToAddPct { get; init; }
    public bool ChangeTires { get; init; }
    public int TireRemainPctAtEnd { get; init; }
    public int EstimatedPitSec { get; init; }
    public string ActionSummary { get; init; } = string.Empty;

    public string StintTitle => $"Stint {StintIndex}";
    public string LapRangeText => $"L{StartLap} ~ L{EndLap}（{StintLaps} 圈）";
    public string PitLapText => PitLap.HasValue ? $"第 {PitLap.Value} 圈进站" : "冲线完赛 🏁";
    public string TireStatusText => ChangeTires ? $"换 4 胎（剩约 {TireRemainPctAtEnd}%）" : $"不换胎（剩约 {TireRemainPctAtEnd}%）";
    public string PitDurationText => PitLap.HasValue ? $"约 {EstimatedPitSec}s" : "-";
}

public sealed class FuelVeCalculationResult
{
    public int BaseRaceLaps { get; set; }
    public int TotalLapsWithSafety { get; set; }
    public double TotalFuelRequiredPct { get; set; }
    public double TotalVeRequiredPct { get; set; }
    public bool UsesVe { get; set; }
    public int PitStopsNeeded { get; set; }
    public int MaxLapsPerStint { get; set; }
    public int MaxLapsByFuel { get; set; }
    public int MaxLapsByVe { get; set; }
    public int MaxLapsByTire { get; set; }
    public double FuelMultiplier { get; set; } = 1.0;
    public double TireMultiplier { get; set; } = 1.0;
    public int StartFuelCapPct { get; set; } = 100;
    public int RecommendedStartFuelPct { get; set; }
    public int RecommendedStartVePct { get; set; }
    public int RefuelPerStopPct { get; set; }
    public int VeRefillPerStopPct { get; set; }
    public string PitWindowHint { get; set; } = string.Empty;
    public string BottleneckTitle { get; set; } = string.Empty;
    public string BottleneckDetail { get; set; } = string.Empty;
    public string BottleneckLevel { get; set; } = "ok"; // ok, fuel, ve, tire
    public string StrategyCompareHint { get; set; } = string.Empty;
    public List<StintPlanItem> Stints { get; set; } = new();
}

public sealed class DiagnosisStep
{
    public int Priority { get; set; }
    public string GarageTab { get; set; } = string.Empty;
    public string ParamName { get; set; } = string.Empty;
    public string ActionBadge { get; set; } = string.Empty;
    public string Explanation { get; set; } = string.Empty;
    public string SideEffect { get; set; } = string.Empty;

    public string PriorityText => $"第 {Priority} 优先";
}

public sealed class DiagnosisSymptom
{
    public string Id { get; set; } = string.Empty;
    public string Phase { get; set; } = string.Empty;
    public string PhaseColorHex { get; set; } = "#F43F5E";
    public string Title { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public List<DiagnosisStep> Steps { get; set; } = new();

    public string ListLabel => $"[{Phase}] {Title}";
}

public sealed class TireWindowSpec
{
    public string CarClass { get; set; } = string.Empty;
    public string ClassColorHex { get; set; } = "#F43F5E";
    public string Compound { get; set; } = string.Empty;
    public string OptimalTempRange { get; set; } = string.Empty;
    public string ColdStartTip { get; set; } = string.Empty;
    public string WearAndPaceNote { get; set; } = string.Empty;
}

public sealed class LmuRuleCard
{
    public string Icon { get; set; } = string.Empty;
    public string CategoryTag { get; set; } = string.Empty;
    public string AccentColorHex { get; set; } = "#38BDF8";
    public string CardBgHex { get; set; } = "#151D2C";
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
}

public static class RaceStrategyCatalog
{
    public static List<FuelVeComboProfile> BuildProfilesFromSessions(IEnumerable<RaceSessionResult> sessions)
    {
        var result = new List<FuelVeComboProfile>();
        var groups = sessions
            .Where(s => s.HasValidResult)
            .GroupBy(s => (s.TrackName, s.CarName));

        foreach (var g in groups)
        {
            var lapWithMult = g.SelectMany(s => s.Laps.Select(l => (Lap: l, FuelMult: Math.Max(1.0, s.FuelMultiplier))))
                .Where(x => !x.Lap.IsPitLap && x.Lap.LapTimeSeconds is > 10)
                .ToList();

            if (lapWithMult.Count == 0)
                continue;

            double bestLap = lapWithMult.Min(x => x.Lap.LapTimeSeconds!.Value);
            var paceLaps = lapWithMult.Where(x => x.Lap.LapTimeSeconds!.Value <= bestLap * 1.07).ToList();
            if (paceLaps.Count == 0) paceLaps = lapWithMult;

            double avgLap = paceLaps.Average(x => x.Lap.LapTimeSeconds!.Value);

            // Normalize fuel usage back to 1x multiplier so user can freely simulate 1x / 2x / 3x races
            var fuelSamples1x = paceLaps
                .Where(x => x.Lap.FuelUsedFraction is > 0.001 and < 0.8)
                .Select(x => (x.Lap.FuelUsedFraction!.Value * 100.0) / x.FuelMult)
                .ToList();
            var veSamples = paceLaps
                .Where(x => x.Lap.VeUsedFraction is > 0.001 and < 0.8)
                .Select(x => x.Lap.VeUsedFraction!.Value * 100.0)
                .ToList();

            string carClass = g.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.CarClass))?.CarClass ?? string.Empty;
            bool hadHighMult = g.Any(s => s.FuelMultiplier > 1.05);

            double fuelPct = fuelSamples1x.Count > 0 ? fuelSamples1x.Average() : 2.8;
            double vePct = veSamples.Count > 0 ? veSamples.Average() : (carClass.Contains("LMP2", StringComparison.OrdinalIgnoreCase) ? 0.0 : 3.2);
            double defaultTireLife = carClass.Contains("Hyper", StringComparison.OrdinalIgnoreCase) ? 30.0
                : carClass.Contains("LMP2", StringComparison.OrdinalIgnoreCase) ? 32.0
                : 35.0;

            result.Add(new FuelVeComboProfile
            {
                TrackName = g.Key.TrackName,
                CarName = g.Key.CarName,
                CarClass = carClass,
                AvgLapSeconds = avgLap,
                FuelPctPerLap = Math.Round(fuelPct, 2),
                VePctPerLap = Math.Round(vePct, 2),
                SampleLaps = paceLaps.Count,
                DefaultTireLifeAt1x = defaultTireLife,
                SourceMultiplierNote = hadHighMult ? "（已自动按原日志燃油倍率换算回 1x 基准）" : string.Empty
            });
        }

        return result
            .OrderByDescending(p => p.SampleLaps)
            .ThenBy(p => p.TrackName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static FuelVeCalculationResult CalculateFuelAndVe(
        double lapSeconds,
        double fuelPctPerLapAt1x,
        double vePctPerLap,
        bool isDurationMode,
        double durationMinutes,
        int fixedLaps,
        int safetyLaps,
        bool includeFormationLap,
        double fuelMultiplier = 1.0,
        double tireMultiplier = 1.0,
        double startFuelCapPct = 100.0,
        double tireLifeLapsAt1x = 34.0,
        bool enableTireWearLimit = true)
    {
        lapSeconds = Math.Max(20, lapSeconds);
        fuelMultiplier = Math.Clamp(fuelMultiplier, 0.5, 10.0);
        tireMultiplier = Math.Clamp(tireMultiplier, 0.5, 10.0);
        startFuelCapPct = Math.Clamp(startFuelCapPct, 20.0, 100.0);
        tireLifeLapsAt1x = Math.Clamp(tireLifeLapsAt1x, 5.0, 120.0);

        double effectiveFuelPerLap = Math.Max(0.1, fuelPctPerLapAt1x * fuelMultiplier);
        vePctPerLap = Math.Max(0.0, vePctPerLap);

        int baseLaps = isDurationMode
            ? Math.Max(1, (int)Math.Ceiling((durationMinutes * 60.0) / lapSeconds))
            : Math.Max(1, fixedLaps);

        // Formation lap burns roughly 0.55 lap of fuel and small VE
        double formationFuel = includeFormationLap ? effectiveFuelPerLap * 0.55 : 0.0;
        double formationVe = (includeFormationLap && vePctPerLap > 0.05) ? vePctPerLap * 0.35 : 0.0;

        int totalLaps = baseLaps + Math.Max(0, safetyLaps);
        double totalFuelPct = totalLaps * effectiveFuelPerLap + formationFuel;
        bool usesVe = vePctPerLap > 0.05;
        double totalVePct = usesVe ? (totalLaps * vePctPerLap + formationVe) : 0.0;

        // Usable tank / VE / Tire capacity per stint
        const double usableFullTank = 98.5;
        double firstStintUsableFuel = Math.Min(usableFullTank, startFuelCapPct - 1.0);
        int maxLapsByFuel = Math.Max(1, (int)Math.Floor(usableFullTank / effectiveFuelPerLap));
        int maxLapsByFirstTank = Math.Max(1, (int)Math.Floor((firstStintUsableFuel - formationFuel) / effectiveFuelPerLap));
        int maxLapsByVe = usesVe ? Math.Max(1, (int)Math.Floor(usableFullTank / vePctPerLap)) : int.MaxValue;
        int maxLapsByTire = enableTireWearLimit
            ? Math.Max(1, (int)Math.Floor(tireLifeLapsAt1x / tireMultiplier))
            : int.MaxValue;

        int maxLapsPerStint = Math.Min(Math.Min(maxLapsByFuel, maxLapsByVe), maxLapsByTire);
        int firstStintCapLaps = Math.Min(maxLapsPerStint, maxLapsByFirstTank);

        // Determine minimum stint count needed for totalLaps
        int stints;
        if (totalLaps <= firstStintCapLaps)
        {
            stints = 1;
        }
        else
        {
            int remainingAfterFirst = Math.Max(0, totalLaps - firstStintCapLaps);
            stints = 1 + (int)Math.Ceiling((double)remainingAfterFirst / maxLapsPerStint);
        }

        int pitStops = Math.Max(0, stints - 1);

        // Build per-stint schedule
        var stintList = new List<StintPlanItem>();
        int startFuelPct;
        int startVePct;
        int refuelPerStop = 0;
        int veRefillPerStop = 0;
        string pitWindow;

        if (pitStops == 0)
        {
            startFuelPct = Math.Min((int)Math.Round(startFuelCapPct), Math.Min(100, (int)Math.Ceiling(totalFuelPct)));
            startVePct = usesVe ? Math.Min(100, (int)Math.Ceiling(totalVePct)) : 0;
            pitWindow = "无需进站，一箱油 / VE / 单套胎可直接跑完！";

            int tireRemainEnd = enableTireWearLimit
                ? Math.Clamp((int)Math.Round((1.0 - (totalLaps * tireMultiplier / tireLifeLapsAt1x)) * 100.0), 0, 100)
                : 100;

            stintList.Add(new StintPlanItem
            {
                StintIndex = 1,
                StartLap = 1,
                EndLap = baseLaps,
                StintLaps = baseLaps,
                PitLap = null,
                RefuelToAddPct = 0,
                VeToAddPct = 0,
                ChangeTires = false,
                TireRemainPctAtEnd = tireRemainEnd,
                EstimatedPitSec = 0,
                ActionSummary = $"起步油 {startFuelPct}%{(usesVe ? $" · VE {startVePct}%" : "")}，全程一停不进直接冲线 🏁"
            });
        }
        else
        {
            // Distribute laps across stints cleanly, respecting firstStintCapLaps and maxLapsPerStint
            var lapsPerStint = new int[stints];
            int lapsLeft = totalLaps;
            for (int i = 0; i < stints; i++)
            {
                int stintsLeft = stints - i;
                int ideal = (int)Math.Ceiling((double)lapsLeft / stintsLeft);
                int cap = i == 0 ? firstStintCapLaps : maxLapsPerStint;
                int assigned = Math.Clamp(ideal, 1, Math.Min(cap, lapsLeft - (stintsLeft - 1)));
                lapsPerStint[i] = assigned;
                lapsLeft -= assigned;
            }

            startFuelPct = Math.Min((int)Math.Round(startFuelCapPct),
                Math.Min(100, (int)Math.Ceiling(lapsPerStint[0] * effectiveFuelPerLap + formationFuel + effectiveFuelPerLap * 0.35)));
            startVePct = usesVe
                ? Math.Min(100, (int)Math.Ceiling(lapsPerStint[0] * vePctPerLap + formationVe + vePctPerLap * 0.35))
                : 0;

            var pitLapHints = new List<string>();
            int cumulativeLap = 0;
            int lapsOnCurrentTires = 0;
            int totalRefuelSum = 0;
            int totalVeSum = 0;
            int totalTireChanges = 0;

            for (int i = 0; i < stints; i++)
            {
                int stintLaps = lapsPerStint[i];
                int startLap = cumulativeLap + 1;
                int endLap = Math.Min(baseLaps, cumulativeLap + stintLaps);
                if (endLap < startLap) endLap = startLap;
                cumulativeLap += stintLaps;
                lapsOnCurrentTires += stintLaps;

                bool isLast = (i == stints - 1);
                int nextLaps = isLast ? 0 : lapsPerStint[i + 1];

                int nextFuelNeed = isLast ? 0 : Math.Min(100, (int)Math.Ceiling(nextLaps * effectiveFuelPerLap + effectiveFuelPerLap * 0.35));
                int nextVeNeed = (isLast || !usesVe) ? 0 : Math.Min(100, (int)Math.Ceiling(nextLaps * vePctPerLap + vePctPerLap * 0.35));

                // Decide if tire change is needed before next stint
                bool needTireChange = !isLast && enableTireWearLimit
                    && (lapsOnCurrentTires + nextLaps > maxLapsByTire);

                int tireRemainEnd = enableTireWearLimit
                    ? Math.Clamp((int)Math.Round((1.0 - (lapsOnCurrentTires * tireMultiplier / tireLifeLapsAt1x)) * 100.0), 0, 100)
                    : 100;

                int pitSec = 0;
                if (!isLast)
                {
                    // Rough LMU pit timing: ~0.24s per % fuel/VE + 14s pit lane transit + ~18s if changing 4 tires
                    double energyPct = Math.Max(nextFuelNeed, nextVeNeed);
                    pitSec = (int)Math.Round(14 + energyPct * 0.24 + (needTireChange ? 18 : 0));
                    totalRefuelSum += nextFuelNeed;
                    totalVeSum += nextVeNeed;
                    if (needTireChange) totalTireChanges++;
                    pitLapHints.Add($"第 {endLap} 圈");
                }

                string action = isLast
                    ? "最后一段冲刺直至冲线 🏁"
                    : $"补油 {nextFuelNeed}%{(usesVe ? $" · 补 VE {nextVeNeed}%" : "")} · {(needTireChange ? "换 4 条新胎" : "不换胎省 ~18s")}";

                stintList.Add(new StintPlanItem
                {
                    StintIndex = i + 1,
                    StartLap = startLap,
                    EndLap = endLap,
                    StintLaps = stintLaps,
                    PitLap = isLast ? null : endLap,
                    RefuelToAddPct = nextFuelNeed,
                    VeToAddPct = nextVeNeed,
                    ChangeTires = needTireChange,
                    TireRemainPctAtEnd = tireRemainEnd,
                    EstimatedPitSec = pitSec,
                    ActionSummary = action
                });

                if (needTireChange)
                    lapsOnCurrentTires = 0;
            }

            refuelPerStop = (int)Math.Round((double)totalRefuelSum / pitStops);
            veRefillPerStop = usesVe ? (int)Math.Round((double)totalVeSum / pitStops) : 0;
            pitWindow = $"需进站 {pitStops} 次（建议窗口：{string.Join(" / ", pitLapHints)}，其中换胎 {totalTireChanges} 次）";
        }

        string bottleneckTitle;
        string bottleneckDetail;
        string level;

        if (pitStops == 0)
        {
            level = "ok";
            bottleneckTitle = "✅ 单箱直跑 · 无需进站";
            bottleneckDetail = usesVe
                ? $"当前倍率（油 {fuelMultiplier:0.#}x / 胎 {tireMultiplier:0.#}x）下，油量（需 {totalFuelPct:F1}%）、VE（需 {totalVePct:F1}%）与轮胎寿命（可跑 {maxLapsByTire} 圈）均足够一跑到底。"
                : $"当前倍率（油 {fuelMultiplier:0.#}x / 胎 {tireMultiplier:0.#}x）下，预计耗油 {totalFuelPct:F1}%，起步加 {startFuelPct}% 即可直跑完赛。";
        }
        else if (enableTireWearLimit && maxLapsByTire < maxLapsByFuel && maxLapsByTire < maxLapsByVe)
        {
            level = "tire";
            bottleneckTitle = "🛞 瓶颈提示：轮胎磨损将最先到达极限！";
            bottleneckDetail = $"在 {tireMultiplier:0.#}x 胎耗倍率下，一套胎最多安全跑 {maxLapsByTire} 圈（满油可跑 {maxLapsByFuel} 圈{(usesVe ? $"，满 VE 可跑 {maxLapsByVe} 圈" : "")}）。建议按轮胎寿命切分 Stint，进站同步换 4 条新胎！";
        }
        else if (usesVe && maxLapsByVe < maxLapsByFuel)
        {
            level = "ve";
            bottleneckTitle = "⚡ 瓶颈提示：虚拟能量 (VE) 会先耗尽！";
            bottleneckDetail = $"满 VE 最多撑 {maxLapsByVe} 圈（满油在 {fuelMultiplier:0.#}x 下可撑 {maxLapsByFuel} 圈{(enableTireWearLimit ? $"，单套胎可撑 {maxLapsByTire} 圈" : "")}）。进站以补足 VE 为准，燃油按需加注减轻车重。";
        }
        else
        {
            level = "fuel";
            bottleneckTitle = $"⛽ 瓶颈提示：燃油（{fuelMultiplier:0.#}x 倍率）会最先耗尽！";
            bottleneckDetail = $"在 {fuelMultiplier:0.#}x 油耗倍率下，满油最多跑 {maxLapsByFuel} 圈{(usesVe ? $"（VE 可撑 {maxLapsByVe} 圈）" : "")}{(enableTireWearLimit ? $"，单套胎可撑 {maxLapsByTire} 圈" : "")}。请按下方 Stint 表格准时进站补油。";
        }

        string compareHint = pitStops == 0
            ? "当前为 0 停直跑方案，起步只需按推荐油量轻车出战。"
            : enableTireWearLimit
                ? $"进站策略参考：每换 4 条新胎约多耗 ~18 秒；若当前胎耗允许「两段共用一套胎」系统已自动标为不换胎帮你省时间。"
                : "当前已关闭轮胎寿命限制，策略仅按燃油与 VE 计算。";

        return new FuelVeCalculationResult
        {
            BaseRaceLaps = baseLaps,
            TotalLapsWithSafety = totalLaps,
            TotalFuelRequiredPct = totalFuelPct,
            TotalVeRequiredPct = totalVePct,
            UsesVe = usesVe,
            PitStopsNeeded = pitStops,
            MaxLapsPerStint = maxLapsPerStint,
            MaxLapsByFuel = maxLapsByFuel,
            MaxLapsByVe = maxLapsByVe,
            MaxLapsByTire = maxLapsByTire,
            FuelMultiplier = fuelMultiplier,
            TireMultiplier = tireMultiplier,
            StartFuelCapPct = (int)Math.Round(startFuelCapPct),
            RecommendedStartFuelPct = startFuelPct,
            RecommendedStartVePct = startVePct,
            RefuelPerStopPct = refuelPerStop,
            VeRefillPerStopPct = veRefillPerStop,
            PitWindowHint = pitWindow,
            BottleneckTitle = bottleneckTitle,
            BottleneckDetail = bottleneckDetail,
            BottleneckLevel = level,
            StrategyCompareHint = compareHint,
            Stints = stintList
        };
    }

    public static List<DiagnosisSymptom> GetDiagnosisSymptoms()
    {
        var list = new List<DiagnosisSymptom>
        {
            new()
            {
                Id = "entry_understeer",
                Phase = "入弯",
                Title = "入弯推头（车头不肯往弯心指）",
                Summary = "松刹车或带刹入弯时，方向盘打了但车头往外滑、进不了弯心。",
                Steps =
                [
                    new() { Priority = 1, GarageTab = "轮胎和刹车", ParamName = "刹车平衡 (Brake Bias)", ActionBadge = "向后调 -0.5% ~ -1.5%", Explanation = "把制动力稍微分一点给后轮，能减轻前轮刹车负担，帮车头更利落地扎进弯心。", SideEffect = "调太靠后会导致重刹尾部抖动甚至甩尾。" },
                    new() { Priority = 2, GarageTab = "悬架", ParamName = "前防倾杆 (Front ARB)", ActionBadge = "调软 -1 ~ -2 档", Explanation = "前防倾杆变软后前轮机械抓地力增加，低中速弯入弯指向立刻变好。", SideEffect = "方向盘初段响应会略微软一点。" },
                    new() { Priority = 3, GarageTab = "车架和空气动力", ParamName = "前底盘高度 / 尾翼角度", ActionBadge = "前车身降 1~2mm 或减尾翼", Explanation = "略微增加前倾角（Rake）能把空气下压力前移，改善中高速弯入弯推头。", SideEffect = "前底盘太低可能在高速路肩或直道末段托底。" }
                ]
            },
            new()
            {
                Id = "entry_oversteer",
                Phase = "入弯",
                Title = "松油 / 循迹刹车时车尾发飘甩尾",
                Summary = "刚松开油门或带一点刹车切弯时，感觉车尾突然失去抓地力往外甩。",
                Steps =
                [
                    new() { Priority = 1, GarageTab = "轮胎和刹车", ParamName = "刹车平衡 (Brake Bias)", ActionBadge = "向前调 +0.5% ~ +1.5%", Explanation = "把刹车重心往前移，立刻让后轮在刹车入弯阶段稳住。", SideEffect = "前移太多会增加前轮抱死和轻微推头风险。" },
                    new() { Priority = 2, GarageTab = "动力总成", ParamName = "差速器滑行锁止 / 预载", ActionBadge = "调高 +1 ~ +2 档", Explanation = "增加松油时的差速锁止（Coast / Preload）能明显抑制松油瞬间车尾乱晃。", SideEffect = "过高会让慢弯松油时略显僵硬（轻微推头）。" },
                    new() { Priority = 3, GarageTab = "避震器", ParamName = "后慢速回弹 (Rear Slow Rebound)", ActionBadge = "调硬 +1 ~ +2 档", Explanation = "减缓刹车时车尾向上抬起的速度，防止后轮瞬间减载打滑。", SideEffect = "过硬会在连续颠簸弯道损失后轮贴地性。" }
                ]
            },
            new()
            {
                Id = "mid_understeer",
                Phase = "弯中",
                Title = "长弯弯中持续推头（稳油推往外侧）",
                Summary = "在蒙扎帕拉博利卡、富士 100R、斯帕 Pouhon 这类长弯里，车一直往外缘滑。",
                Steps =
                [
                    new() { Priority = 1, GarageTab = "悬架", ParamName = "后防倾杆 (Rear ARB)", ActionBadge = "调硬 +1 ~ +2 档", Explanation = "加硬后防倾杆能把弯中平衡往前轮拉，让车头更愿意咬住弯心。", SideEffect = "出弯大脚油门时后轮抓地力会略微下降。" },
                    new() { Priority = 2, GarageTab = "悬架", ParamName = "前外倾角 (Front Camber)", ActionBadge = "加大负倾角 -0.2° ~ -0.4°", Explanation = "弯中车身侧倾时，更大的前轮负倾角能让外侧前胎胎面更贴地。", SideEffect = "负倾角过大可能稍微拉长重刹距离、加剧轮胎内侧磨损。" },
                    new() { Priority = 3, GarageTab = "车架和空气动力", ParamName = "后车身高度 (Rear Ride Height)", ActionBadge = "略升 +1 ~ +2mm", Explanation = "微增车尾高度增强扩散器前倾角，中高速长弯车头吸地感更强。", SideEffect = "会略微增加风阻或让高速弯变敏感。" }
                ]
            },
            new()
            {
                Id = "exit_oversteer",
                Phase = "出弯",
                Title = "出弯给油就甩尾 / 后轮空转打滑",
                Summary = "过弯心准备全油门出弯时，车尾猛地往外甩，或者 TC 疯狂介入拖慢加速。",
                Steps =
                [
                    new() { Priority = 1, GarageTab = "动力总成", ParamName = "TC / TC Cut / Slip", ActionBadge = "调高 +1 ~ +2 档", Explanation = "LMU 里 TC 与 Slip（允许滑移角）调校效果非常直接：提高 TC 或降低 Slip 允许度能立刻止住出弯甩尾。", SideEffect = "调得太保守会稍微损失极限出弯加速。" },
                    new() { Priority = 2, GarageTab = "悬架", ParamName = "后防倾杆 / 后弹簧", ActionBadge = "后防倾杆调软 -1 ~ -2 档", Explanation = "让后悬架更柔软贴地，加速时两个后轮能一起吃满机械抓地力。", SideEffect = "弯中转向灵敏度会略降一点点。" },
                    new() { Priority = 3, GarageTab = "悬架", ParamName = "后轮前束 (Rear Toe)", ActionBadge = "略微增加正前束 (Toe-In)", Explanation = "后轮轻微内八能显著提升出弯加速时的直线稳定性。", SideEffect = "正前束过大将略微损失长直道极速并增加后胎温。" }
                ]
            },
            new()
            {
                Id = "exit_understeer",
                Phase = "出弯",
                Title = "出弯给油推头（被迫松油才能不出界）",
                Summary = "弯心一切正常，但一踩油门车头就抬起来往外跑，必须收油才能留在赛道内。",
                Steps =
                [
                    new() { Priority = 1, GarageTab = "避震器", ParamName = "前慢速回弹 / 后慢速压缩", ActionBadge = "各调硬 +1 ~ +2 档", Explanation = "抑制加速时车头抬起、车尾下蹲的姿态变化，把重量留在前轮上。", SideEffect = "调太硬在颠簸路面出弯可能容易打滑。" },
                    new() { Priority = 2, GarageTab = "悬架", ParamName = "后弹簧 / 后防倾杆", ActionBadge = "略调硬 +1 档", Explanation = "减少加速时车尾下沉量，避免空气动力重心过度后移导致前轮发飘。", SideEffect = "冷胎或低抓地力路面出弯会更考验油门控制。" },
                    new() { Priority = 3, GarageTab = "动力总成", ParamName = "差速器动力锁止 (Power)", ActionBadge = "微调尝试 -1 档或 +1 档", Explanation = "过高的动力锁止有时会让车在出弯时偏向直线推进（推头），适当调低 1 档有助于车头继续向内收。", SideEffect = "过低时内侧后轮容易空转。" }
                ]
            },
            new()
            {
                Id = "brake_lock_front",
                Phase = "刹车",
                Title = "重刹前轮频繁抱死冒烟 / 刹不住",
                Summary = "大直道末段全力踩刹车时，前轮动不动就抱死锁死、方向失灵。",
                Steps =
                [
                    new() { Priority = 1, GarageTab = "轮胎和刹车", ParamName = "最大制动力 (Brake Pressure)", ActionBadge = "下调 -2% ~ -5%", Explanation = "在无 ABS 车型（Hypercar / LMP2）上，把最大刹车压力降到 85%~92% 往往比 100% 更稳、刹车距离更短。", SideEffect = "极少数高下压力高速重刹初段需踩得更坚决。" },
                    new() { Priority = 2, GarageTab = "轮胎和刹车", ParamName = "刹车平衡 / 动态迁移 (Migration)", ActionBadge = "平衡后移 -0.5% ~ -1%", Explanation = "让后轮多分担一点制动，同时 Hypercar 可略微减小动态迁移，防止低速末段前轮压力过大抱死。", SideEffect = "后移过度会在重刹初段引起后轮抱死甩尾。" },
                    new() { Priority = 3, GarageTab = "轮胎和刹车", ParamName = "ABS 档位（仅 LMGT3）", ActionBadge = "提高 +1 ~ +2 档", Explanation = "GT3 组别提高 ABS 介入等级可避免前胎拉平斑并保持带刹转向能力。", SideEffect = "ABS 过高会在极低速发卡弯略微拉长刹停距离。" }
                ]
            },
            new()
            {
                Id = "brake_instability",
                Phase = "刹车",
                Title = "重刹车身左右摇摆 / 后轮先抱死",
                Summary = "高速直线一脚重刹，车尾立刻扭动不听使唤，不敢全力踩死刹车。",
                Steps =
                [
                    new() { Priority = 1, GarageTab = "轮胎和刹车", ParamName = "刹车平衡 (Brake Bias)", ActionBadge = "向前调 +1.0% ~ +2.0%", Explanation = "最直接有效：把制动力往前移，防止后轮在重心前移时先锁死。", SideEffect = "调过头会变成前轮先抱死。" },
                    new() { Priority = 2, GarageTab = "动力总成", ParamName = "动能回收 / 发动机制动 (Regen/EB)", ActionBadge = "调弱 -1 ~ -2 档", Explanation = "Hypercar 过强的电机回收或发动机制动等于给后轮额外加了隐形刹车，减弱它能立刻稳住车尾。", SideEffect = "能量回收效率略微降低，需留意 VE/油量平衡。" },
                    new() { Priority = 3, GarageTab = "避震器", ParamName = "前慢速压缩 (Front Slow Bump)", ActionBadge = "调硬 +1 ~ +2 档", Explanation = "减缓刹车时车头猛点头下扎的速度，让前后轮负载转移更线性。", SideEffect = "在颠簸刹车区会感觉前轮略硬。" }
                ]
            },
            new()
            {
                Id = "brake_light_spin",
                Phase = "刹车",
                Title = "轻刹 / 带刹入弯时突然 Spin（甩尾失控）",
                Summary = "并不是全力重刹，而是只轻踩 15%~40% 刹车或开始带刹转向的瞬间，车尾突然失控打转 Spin。",
                Steps =
                [
                    new() { Priority = 1, GarageTab = "轮胎和刹车", ParamName = "刹车动态迁移 (Brake Migration) / 刹车平衡", ActionBadge = "降低迁移量 + 平衡前移 +0.5% ~ +1.5%", Explanation = "LMU 里轻刹阶段一旦 Brake Migration（低压回移）过大，低压刹车时制动力会明显偏向后轮，叠加转向侧向力瞬间引发后轮锁死 Spin！先降 Migration 并略微前移 Brake Bias 效果最立竿见影。", SideEffect = "入弯极限转向灵敏度会略降，换来极高的车尾安全感。" },
                    new() { Priority = 2, GarageTab = "动力总成", ParamName = "差速器滑行锁止 / 预载 (Diff Coast / Preload)", ActionBadge = "调高 +1 ~ +2 档", Explanation = "轻刹松油时后轮承受反向扭矩，差速器 Coast 锁止过低会让内外后轮转速瞬间失衡导致打转；调高 Coast / Preload 可像轨道一样稳住车尾。", SideEffect = "调太高会在极慢发卡弯带刹时轻微推头。" },
                    new() { Priority = 3, GarageTab = "动力总成", ParamName = "动能回收 / 降档节奏 (Regen / 发动机制动)", ActionBadge = "调弱 Regen -1 ~ -2 档 / 延后降档", Explanation = "Hypercar 的低刹车压力区间仍可能叠加较强的电机回收，且转向角较大时过早连降两档会用发动机制动直接把后轮拽死！调弱回收并在直线末端完成主要降档。", SideEffect = "略微减少回收能量，需注意长距离 VE 分配。" },
                    new() { Priority = 4, GarageTab = "悬架", ParamName = "后防倾杆 / 后车身高度", ActionBadge = "后防倾杆调软 -1 ~ -2 档或降后车高 1mm", Explanation = "减轻轻刹重心前移时后轴的瞬间卸荷，让后轮在带刹转向阶段保住机械与空力抓地力。", SideEffect = "长弯弯中可能会略微偏向温和推头。" }
                ]
            },
            new()
            {
                Id = "kerb_bounce",
                Phase = "路肩",
                Title = "压路肩弹跳失控 / 颠簸赛道抓不住地",
                Summary = "在蒙扎组合弯、伊莫拉、赛百灵压路肩或过颠簸路面时，车身猛跳、轮胎离地打滑。",
                Steps =
                [
                    new() { Priority = 1, GarageTab = "避震器", ParamName = "高速压缩 (Fast Bump)", ActionBadge = "调软 -2 ~ -4 档", Explanation = "高速避震专门负责吸收路肩和坑洼的瞬间冲击！调软高速压缩能让轮胎乖乖吃掉路肩而不弹飞。", SideEffect = "极高路肩上可能更容易触碰缓冲块。" },
                    new() { Priority = 2, GarageTab = "避震器", ParamName = "高速回弹 (Fast Rebound)", ActionBadge = "调软 -1 ~ -3 档", Explanation = "压过路肩后让轮胎更快回弹贴回地面，恢复抓地力。", SideEffect = "过软会在连续波浪路面产生多余余震。" },
                    new() { Priority = 3, GarageTab = "悬架", ParamName = "缓冲块间距 / 弹簧硬度", ActionBadge = "略软弹簧或增高车身 1~2mm", Explanation = "赛百灵/伊莫拉等颠簸赛道适当提高底盘高度 1~2mm，避免底盘直接拍地弹跳。", SideEffect = "高速弯绝对下压力会损失极小一部分。" }
                ]
            },
            new()
            {
                Id = "slow_top_speed",
                Phase = "直道",
                Title = "大直道尾速明显比别人慢",
                Summary = "勒芒慕尚直道、蒙扎、斯帕凯梅尔直道上老是被同组对手轻松抽头超车。",
                Steps =
                [
                    new() { Priority = 1, GarageTab = "车架和空气动力", ParamName = "尾翼角度 (Rear Wing)", ActionBadge = "减小 -1 ~ -3 档", Explanation = "尾翼是风阻最大来源，勒芒/蒙扎这类高速赛道果断降尾翼可立刻多出 5~12 km/h 尾速。", SideEffect = "高速弯（如保时捷弯、阿斯卡里）车尾稳定性会下降，需同步微调平衡。" },
                    new() { Priority = 2, GarageTab = "轮胎和刹车", ParamName = "刹车散热口 (Brake Ducts)", ActionBadge = "关小 1 档（若刹车偏冷）", Explanation = "开太大的散热口会产生额外空气阻力；只要重刹温度没过热报警，关小散热口能免费白嫖尾速。", SideEffect = "注意观察刹车盘温度，过热会导致刹车衰退。" },
                    new() { Priority = 3, GarageTab = "悬架", ParamName = "前后轮前束 (Toe)", ActionBadge = "尽量靠近 0°", Explanation = "过大的前束角度在高速直道上等于轮胎一直在轻微“搓地”拖慢极速。", SideEffect = "前束归零后直线稳定性或入弯初段犀利度会略降。" }
                ]
            },
            new()
            {
                Id = "tire_overheat",
                Phase = "轮胎",
                Title = "跑几圈后轮胎过热掉抓地 / 磨损太快",
                Summary = "正赛刚跑 4~5 圈，轮胎温度冲破 100°C 变红发软，圈速断崖式下滑。",
                Steps =
                [
                    new() { Priority = 1, GarageTab = "轮胎和刹车", ParamName = "轮胎配方 / 胎压", ActionBadge = "换硬一档配方或微降胎压", Explanation = "软胎在高温赛道长距离极易过热，正赛优先选 Medium 中性胎；微降 2~4 kPa 胎压也有助降温。", SideEffect = "中性胎/硬胎暖胎需要多跑 1~2 圈。" },
                    new() { Priority = 2, GarageTab = "轮胎和刹车", ParamName = "刹车散热口 (Brake Ducts)", ActionBadge = "开大 +1 ~ +2 档", Explanation = "刹车盘的高温会直接传导进轮毂烤热轮胎！开大散热口能有效给胎核降温。", SideEffect = "极速略降约 1~2 km/h。" },
                    new() { Priority = 3, GarageTab = "悬架", ParamName = "倾角与前束 + 驾驶节奏", ActionBadge = "减小极端倾角 / 避免过度推头滑移", Explanation = "入弯推头猛打方向搓前胎、或出弯空转搓后胎是升温元凶；温和顺滑转向配合适当加高 TC 可大幅延长轮胎寿命。", SideEffect = "无明显负面影响，耐力赛综合节奏反而更快。" }
                ]
            },
            new()
            {
                Id = "tire_cold_warmup",
                Phase = "轮胎",
                Title = "冷胎难暖 / 胎温始终起不来抓地差",
                Summary = "跑了 2~3 圈轮胎依然发蓝（< 65°C），刹车和出弯像在冰面上开一样没信心。",
                Steps =
                [
                    new() { Priority = 1, GarageTab = "驾驶操作", ParamName = "刹车导热暖胎法（直道轻带刹）", ActionBadge = "直道边给油边轻踩 20% 刹车", Explanation = "LMU 中刹车盘热量向轮毂传导是核心暖胎来源！出站圈在安全直道轻拖 2~3 秒刹车把刹车盘拉热（400°C+），配合干脆的直线重刹与线性出弯，比盲目猛蛇行快得多且不伤胎。", SideEffect = "注意看后视镜避开后车，避免刹车过热。" },
                    new() { Priority = 2, GarageTab = "轮胎和刹车", ParamName = "刹车散热口 (Brake Ducts)", ActionBadge = "关小 -1 ~ -2 档", Explanation = "低温赛道或夜间赛关小散热口，减少冷风直吹刹车盘，让轮毂持续把热量传递给胎核，同时还能白嫖 1~2 km/h 直道尾速。", SideEffect = "长直道末段重刹需留意刹车盘是否报警过热。" },
                    new() { Priority = 3, GarageTab = "悬架", ParamName = "胎压与前后前束 (Toe)", ActionBadge = "检查胎压不过高 / 略增前束角", Explanation = "冷胎胎压过高会缩小接地面积导致胎面吃不到热量；适当降低冷胎胎压 2~4 kPa 或略微增加前束角度可加快胎面生热。", SideEffect = "前束增大会略微增加长直道阻力与磨损。" }
                ]
            }
        };

        foreach (var item in list)
        {
            item.PhaseColorHex = item.Phase switch
            {
                "入弯" => "#38BDF8",
                "弯中" => "#C084FC",
                "出弯" => "#34D399",
                "刹车" => "#FB7185",
                "路肩" => "#FBBF24",
                "直道" => "#60A5FA",
                "轮胎" => "#FB923C",
                _ => "#F43F5E"
            };
        }
        return list;
    }

    public static List<TireWindowSpec> GetTireWindowSpecs()
    {
        return new List<TireWindowSpec>
        {
            new()
            {
                CarClass = "Hypercar",
                ClassColorHex = "#FB7185",
                Compound = "软胎 (Soft)",
                OptimalTempRange = "75°C ~ 98°C",
                ColdStartTip = "LMU 禁用暖胎毯！出站第 1 圈极滑（约 25~35°C），前 3 个弯温和刹车与给油，避免原地画龙。",
                WearAndPaceNote = "排位赛、低温/夜间正赛或 20~30 分钟短冲刺首选；白天气温 > 28°C 易过热衰减。"
            },
            new()
            {
                CarClass = "Hypercar",
                ClassColorHex = "#FB7185",
                Compound = "中性胎 (Medium)",
                OptimalTempRange = "80°C ~ 105°C",
                ColdStartTip = "需要 1.5 ~ 2 圈完整进入工作窗口，冷胎阶段可稍微前移刹车平衡 +1% 保平安。",
                WearAndPaceNote = "WEC 正赛最全能主力胎，兼顾速度与双 Stint（两箱油一换胎）耐磨表现。"
            },
            new()
            {
                CarClass = "Hypercar",
                ClassColorHex = "#FB7185",
                Compound = "硬胎 (Hard)",
                OptimalTempRange = "85°C ~ 112°C",
                ColdStartTip = "冷胎极硬且升温慢（约 2~3 圈），切忌出站第一圈就跟人硬拼晚刹车。",
                WearAndPaceNote = "巴林/卡塔尔/美洲赛道等高温高磨损赛道长耐力赛专用，抗衰减最强。"
            },
            new()
            {
                CarClass = "LMP2",
                ClassColorHex = "#60A5FA",
                Compound = "统一干胎 (Goodyear)",
                OptimalTempRange = "75°C ~ 100°C",
                ColdStartTip = "LMP2 无 ABS 且下压力高，出站前 1 圈重刹极易锁死前轮，建议前两圈温柔踩刹。",
                WearAndPaceNote = "热胎后机械+空力抓地极强，但一旦锁死拉出平斑会明显抖动，尽量把最大制动力设在 88%~93%。"
            },
            new()
            {
                CarClass = "LMGT3",
                ClassColorHex = "#FBBF24",
                Compound = "中性胎 (Medium · 唯一干胎)",
                OptimalTempRange = "75°C ~ 100°C",
                ColdStartTip = "GT3 有 ABS 与 TC 兜底，但冷胎第 1 圈同样容易入弯推头、压路肩侧滑，第 2 圈中段开始发力最稳。",
                WearAndPaceNote = "轮胎最佳热态胎压通常在 175 ~ 195 kPa 左右（具体看车型），尽量保持胎温在绿色区间 80~95°C。"
            },
            new()
            {
                CarClass = "全组别",
                ClassColorHex = "#2DD4BF",
                Compound = "雨胎 (Wet)",
                OptimalTempRange = "50°C ~ 80°C",
                ColdStartTip = "赛道表面完全变干或出现明显干线后，雨胎几圈内就会冲上 100°C+ 迅速报废，记得及时进站换干胎。",
                WearAndPaceNote = "跑干线发烫时可在直道稍微轧一下湿润边缘帮雨胎降温；切勿用光头干胎硬扛中大雨积水。"
            }
        };
    }

    public static List<LmuRuleCard> GetLmuRuleCards()
    {
        return new List<LmuRuleCard>
        {
            new()
            {
                Icon = "🔥",
                CategoryTag = "高效暖胎",
                AccentColorHex = "#38BDF8",
                CardBgHex = "#121D2B",
                Title = "无暖胎毯（Cold Tires）高效暖胎实操指南",
                Body = "遵循真实 WEC 规则，LMU 取消了暖胎毯，出站时轮胎只有环境温度（20~35°C）。最有效的暖胎方式是「轮毂导热 + 纵向载荷」：① 编队圈/出站圈在直道安全处边轻给油边轻踩 15%~25% 刹车拖热刹车盘，把热量从轮毂传进胎核；② 弯前用线性渐进的直线重刹压前胎、平稳加速压后胎；③ 低温夜赛可把刹车散热口（Brake Ducts）关小 1~2 档。切忌盲目大幅左右蛇行，不仅升温慢，还会搓坏胎面或原地 Spin。"
            },
            new()
            {
                Icon = "🧊",
                CategoryTag = "降温保胎",
                AccentColorHex = "#34D399",
                CardBgHex = "#10241E",
                Title = "轮胎过热降温 & 耐力赛长距离保胎技巧",
                Body = "当胎面冲破 100°C 发红或需要一套胎跑双 Stint（两箱油不换胎）时：① 早收油滑行（Lift & Coast）：直道末段提前 30~50 米松油，既省油/VE 又大幅降低重刹热量传导；② 严控转向角：推头时千万别越推越猛打方向（猛搓前胎瞬间飙升 15°C+），略松一点方向盘让胎面恢复滚动；③ 出弯善用高 1 档 TC 或提前升档，避免后轮空转烤后胎；④ 调校端可开大刹车散热口 +1~2 档、调低 2~4 kPa 胎压，并避开高路肩反复弹跳。"
            },
            new()
            {
                Icon = "⚡",
                CategoryTag = "能量策略",
                AccentColorHex = "#C084FC",
                CardBgHex = "#1D162B",
                Title = "虚拟能量（VE）与燃油双重管理",
                Body = "Hypercar 和 LMGT3 同时受「燃油」与「虚拟能量 VE」限制（LMP2 仅受燃油限制）。哪怕油箱还有 20% 的油，只要 VE 归零就会触发罚时！耐力赛进站时间与 VE 补充量直接挂钩，所以进站时只需加够跑完下一段 VE 的油量，多加油只会白白加重车身。"
            },
            new()
            {
                Icon = "🌧",
                CategoryTag = "雨战天气",
                AccentColorHex = "#2DD4BF",
                CardBgHex = "#112426",
                Title = "干湿胎切换临界参考",
                Body = "小雨刚落、路面仅微潮（Damp）时，干胎通常仍比雨胎快，此时适当调高 TC / 提前刹车即可；当路面开始反光、出现明显水花或干胎单圈比平时慢 4~5 秒以上时，果断进站换雨胎。雨停后若走线开始变浅发白，就要准备切回干胎。"
            },
            new()
            {
                Icon = "🔧",
                CategoryTag = "进站战术",
                AccentColorHex = "#FBBF24",
                CardBgHex = "#241D14",
                Title = "进站策略与换胎时间",
                Body = "LMU 遵循真实 WEC 进站顺序：先加注燃油/VE，完成后才开始换胎（两者不是同时进行的！）。因此 30~45 分钟短耐力赛如果轮胎寿命仍 > 55% 且节奏稳定，只补油/VE 不换胎（或只换磨损最重的一侧两轮）往往能省下 10~18 秒进站时间！"
            },
            new()
            {
                Icon = "🚩",
                CategoryTag = "赛会规则",
                AccentColorHex = "#FB7185",
                CardBgHex = "#26151C",
                Title = "赛道限制（Track Limits）与罚时",
                Body = "LMU 联机采用「切弯扣分制」：轻微四轮出白线会累计警告分（若主动松油退还时间可免记分），达到阈值直接判罚通过维修区（Drive-Through）。排位赛单圈任何一次切弯都会直接取消该圈成绩，飞驰圈过路肩宁可留 10cm 余量。"
            }
        };
    }
}
