using System.Net.Http;
using System.Text.Json;
using LMUGarage.Models;

namespace LMUGarage.Services;

/// <summary>
/// Focused read-only live HUD telemetry aggregator for:
/// - 1.6 Pit Exit Prediction &amp; Pit Speed Limiter Assist (linked with pre-race strategy)
/// - 1.9 Live Weather, Track Wetness &amp; Track Grip Evolution
/// Priority 1: 240Hz Shared Memory (LMU native "LMU_Data" or rF2 SMMP fallback) + 150ms in-game UI menu detector.
/// Priority 2: Complementary 1Hz REST enrichment (localhost:6397) or REST-only live fallback.
/// Priority 3: Offline demo mode when enabled and LMU is not running.
/// </summary>
public sealed class LmuLiveHudService : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(750) };
    private const string BaseUrl = "http://localhost:6397";

    private readonly LmuSharedMemoryReader _sharedMemory = new();
    private double _demoPhase;
    private double _lastRainValue = -1;

    // Background 1Hz REST enrichment cache + fast 150ms navigation-menu detector
    private DateTime _lastRestPollUtc = DateTime.MinValue;
    private DateTime _lastNavPollUtc = DateTime.MinValue;
    private int _restPollInFlight;
    private int _navPollInFlight;
    private volatile RestEnrichmentCache? _restCache;
    private volatile bool _isInGameUiMenu;

    public bool IsUsingSharedMemory => _sharedMemory.IsConnected;

    /// <summary>
    /// Zero-async fast path for dedicated 240Hz background telemetry thread.
    /// Returns null if shared memory is not currently connected.
    /// </summary>
    public HudTelemetryFrame? TryPollSharedMemoryFast(
        HudConfig hudConfig,
        FuelVeCalculationResult? strategyPlan,
        bool privacyMode)
    {
        var sm = _sharedMemory.TryReadSnapshot();
        if (sm == null)
            return null;

        TriggerBackgroundRestEnrichmentIfDue();
        return BuildFrameFromSharedMemory(sm, _restCache, strategyPlan);
    }

    public async Task<(HudTelemetryFrame? Frame, bool IsLiveGame)> PollFrameAsync(
        HudConfig hudConfig,
        FuelVeCalculationResult? strategyPlan,
        bool privacyMode,
        CancellationToken ct = default)
    {
        var sm = _sharedMemory.TryReadSnapshot();
        if (sm != null)
        {
            TriggerBackgroundRestEnrichmentIfDue();
            return (BuildFrameFromSharedMemory(sm, _restCache, strategyPlan), true);
        }

        if ((DateTime.UtcNow - _lastRestPollUtc).TotalMilliseconds >= 180)
        {
            _lastRestPollUtc = DateTime.UtcNow;
            var restCache = await FetchRestCacheAsync(ct);
            _restCache = restCache;
            if (restCache != null)
                _isInGameUiMenu = restCache.IsInUiMenu;
        }

        if (_restCache != null && (_restCache.Standings.Count > 0 || _restCache.IsConnected))
        {
            var restFrame = BuildFrameFromRestOnly(_restCache, strategyPlan);
            if (restFrame != null)
                return (restFrame, true);
        }

        if (hudConfig.DemoMode)
        {
            _demoPhase += 0.045;
            var demo = HudSampleDataFactory.CreateDemoFrame(_demoPhase);
            var merged = new HudTelemetryFrame
            {
                TrackName = demo.TrackName,
                SessionLabel = demo.SessionLabel,
                IsLiveSharedMemory = false,
                IsDrivingOnTrack = false,
                SessionPresetKind = "Race",
                TelemetrySourceLabel = "离线演示",
                CurrentLap = demo.CurrentLap,
                TotalLaps = demo.TotalLaps,
                PitPrediction = MergeStrategyIntoPitPrediction(demo.PitPrediction, strategyPlan),
                Weather = demo.Weather
            };
            return (merged, false);
        }

        return (null, false);
    }

    private void TriggerBackgroundRestEnrichmentIfDue()
    {
        var now = DateTime.UtcNow;

        if ((now - _lastNavPollUtc).TotalMilliseconds >= 150 && Interlocked.Exchange(ref _navPollInFlight, 1) == 0)
        {
            _lastNavPollUtc = now;
            _ = Task.Run(async () =>
            {
                try
                {
                    string? navJson = await TryGetAsync($"{BaseUrl}/navigation/state", CancellationToken.None);
                    if (!string.IsNullOrWhiteSpace(navJson))
                        _isInGameUiMenu = IsNavStateInUiMenu(navJson);
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _navPollInFlight, 0);
                }
            });
        }

        if ((now - _lastRestPollUtc).TotalMilliseconds < 1000)
            return;
        if (Interlocked.Exchange(ref _restPollInFlight, 1) != 0)
            return;

        _lastRestPollUtc = now;
        _ = Task.Run(async () =>
        {
            try
            {
                var cache = await FetchRestCacheAsync(CancellationToken.None);
                _restCache = cache;
                if (cache != null)
                    _isInGameUiMenu = cache.IsInUiMenu;
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _restPollInFlight, 0);
            }
        });
    }

    private static bool IsNavStateInUiMenu(string navJson)
    {
        try
        {
            string stateText = string.Empty;
            bool isLoading = false;
            using (var doc = JsonDocument.Parse(navJson))
            {
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("loadingStatus", out var ls) && ls.ValueKind == JsonValueKind.Object)
                        isLoading = JsonElementHelpers.TryGetBool(ls, "loading");

                    if (root.TryGetProperty("state", out var stObj) && stObj.ValueKind == JsonValueKind.Object)
                    {
                        stateText = JsonElementHelpers.TryGetString(stObj, "navigationState")
                            ?? JsonElementHelpers.TryGetString(stObj, "currentState")
                            ?? string.Empty;
                    }
                    if (string.IsNullOrEmpty(stateText))
                    {
                        stateText = JsonElementHelpers.TryGetString(root, "navigationState")
                            ?? JsonElementHelpers.TryGetString(root, "state")
                            ?? string.Empty;
                    }
                }
            }

            if (isLoading)
                return true;

            if (!string.IsNullOrWhiteSpace(stateText))
            {
                string u = stateText.Trim().ToUpperInvariant();
                bool isPureDriving = u is "NAV_REALTIME" or "REALTIME" or "NAV_DRIVING" or "DRIVING" or "NAV_ON_TRACK" or "ON_TRACK"
                    || ((u.Contains("REALTIME") || u.Contains("DRIVING"))
                        && !u.Contains("MENU") && !u.Contains("SETTING") && !u.Contains("OPTION")
                        && !u.Contains("PAUSE") && !u.Contains("GARAGE") && !u.Contains("SETUP")
                        && !u.Contains("CONTROL") && !u.Contains("GRAPHIC") && !u.Contains("AUDIO")
                        && !u.Contains("GAMEPLAY") && !u.Contains("CALIBRAT") && !u.Contains("REPLAY"));
                return !isPureDriving;
            }

            string rawU = navJson.ToUpperInvariant();
            if (rawU.Contains("NAV_REALTIME") && !rawU.Contains("SETTING") && !rawU.Contains("OPTION") && !rawU.Contains("PAUSE") && !rawU.Contains("MENU"))
                return false;

            return rawU.Contains("SETTING") || rawU.Contains("OPTION") || rawU.Contains("PAUSE")
                || rawU.Contains("MENU") || rawU.Contains("GARAGE") || rawU.Contains("SETUP")
                || rawU.Contains("CALIBRAT") || rawU.Contains("REPLAY") || rawU.Contains("CONTROL")
                || rawU.Contains("GRAPHIC") || rawU.Contains("AUDIO") || rawU.Contains("GAMEPLAY");
        }
        catch
        {
            return false;
        }
    }

    private HudTelemetryFrame BuildFrameFromSharedMemory(
        LmuSharedMemorySnapshot sm,
        RestEnrichmentCache? rest,
        FuelVeCalculationResult? strategyPlan)
    {
        var scoring = sm.Scoring;
        var playerSc = sm.PlayerScoring ?? scoring.Vehicles.FirstOrDefault();
        var playerTel = sm.PlayerTelemetry;

        double trackLen = scoring.LapDist > 200 ? scoring.LapDist : (rest?.TrackLength ?? 5000.0);
        string rawTrack = !string.IsNullOrWhiteSpace(scoring.TrackName)
            ? scoring.TrackName
            : (!string.IsNullOrWhiteSpace(playerTel?.TrackName) ? playerTel.TrackName : rest?.TrackName ?? "LMU 赛道");

        bool isDrivingOnTrack = (sm.IsDrivingOnTrack || (rest?.IsOnTrackByNav == true && scoring.InRealtime))
            && !_isInGameUiMenu;
        string sessionPresetKind = GetSessionPresetKind(scoring.Session);
        string sessionPrefix = GetSessionTypeLabel(scoring.Session);
        int currentLap = Math.Max(1, (playerSc?.TotalLaps ?? playerTel?.LapNumber ?? 0) + 1);
        int totalLaps = scoring.MaxLaps is > 0 and < 5000 ? scoring.MaxLaps : 0;
        double remainingSec = scoring.SessionTimeRemaining > 0.5f
            ? scoring.SessionTimeRemaining
            : (scoring.EndET > scoring.CurrentET ? (scoring.EndET - scoring.CurrentET) : 0);
        string sessionLabel = BuildSessionLabel(sessionPrefix, currentLap, totalLaps, remainingSec);

        var orderedVehicles = scoring.Vehicles.OrderBy(v => v.Place > 0 ? v.Place : 999).ToList();
        double playerProgress = playerSc != null ? NormalizeProgress(playerSc.LapDist, trackLen) : 0.0;
        string playerClass = playerSc != null
            ? PaceAndAiAnalyzer.NormalizeClass(playerSc.VehicleClass, playerSc.VehicleName)
            : "LMGT3";
        double playerRefLap = GetReasonableLapSeconds(playerSc?.EstimatedLapTime ?? 0, playerSc?.BestLapTime ?? 0, playerSc?.LastLapTime ?? 0);

        int defaultPitLoss = strategyPlan?.Stints.FirstOrDefault(s => s.PitLap.HasValue)?.EstimatedPitSec ?? 44;
        var pitPrediction = BuildRealPitPrediction(
            orderedVehicles,
            playerSc,
            playerTel,
            playerClass,
            playerProgress,
            playerRefLap,
            defaultPitLoss,
            rest?.PitSpeedLimitKmh ?? 60,
            rest,
            strategyPlan);

        var weatherState = BuildWeatherState(scoring);

        return new HudTelemetryFrame
        {
            TrackName = rawTrack,
            SessionLabel = sessionLabel,
            IsLiveSharedMemory = true,
            IsDrivingOnTrack = isDrivingOnTrack,
            SessionPresetKind = sessionPresetKind,
            TelemetrySourceLabel = _sharedMemory.ActiveSourceName,
            CurrentLap = currentLap,
            TotalLaps = totalLaps,
            PitPrediction = pitPrediction,
            Weather = weatherState
        };
    }

    private HudTelemetryFrame? BuildFrameFromRestOnly(RestEnrichmentCache rest, FuelVeCalculationResult? strategyPlan)
    {
        if (rest.Standings.Count == 0)
        {
            return new HudTelemetryFrame
            {
                TrackName = string.IsNullOrWhiteSpace(rest.TrackName) ? "LMU 菜单" : rest.TrackName,
                SessionLabel = "菜单 / 车库待命",
                IsLiveSharedMemory = false,
                IsDrivingOnTrack = false,
                TelemetrySourceLabel = "REST 实时"
            };
        }

        double trackLen = rest.TrackLength > 200 ? rest.TrackLength : 5000.0;
        var player = rest.Standings.FirstOrDefault(s => s.IsPlayer);
        int currentLap = Math.Max(1, (player?.LapsCompleted ?? 0) + 1);
        double playerProgress = player != null ? NormalizeProgress(player.LapDistance, trackLen) : 0.0;
        double playerRefLap = GetReasonableLapSeconds(0, player?.BestLapTime ?? 0, player?.LastLapTime ?? 0);
        string playerClass = player != null
            ? PaceAndAiAnalyzer.NormalizeClass(player.CarClass, player.VehicleName)
            : "LMGT3";

        int pitLossSec = strategyPlan?.Stints.FirstOrDefault(s => s.PitLap.HasValue)?.EstimatedPitSec ?? 44;
        var pitPred = BuildRestPitPrediction(rest.Standings, player, playerClass, playerProgress, playerRefLap, pitLossSec, rest.PitSpeedLimitKmh, strategyPlan);

        string rainCond = rest.Raining >= 0.45 ? "中到大雨" : rest.Raining >= 0.12 ? "小雨" : rest.Raining > 0.01 ? "微雨" : "晴朗/多云";
        bool isQual = rest.SessionName.Contains("QUAL", StringComparison.OrdinalIgnoreCase);
        string restPresetKind = isQual ? "Qualify"
            : (rest.SessionName.Contains("PRACT", StringComparison.OrdinalIgnoreCase)
               || rest.SessionName.Contains("TEST", StringComparison.OrdinalIgnoreCase)
               || rest.SessionName.Contains("WARM", StringComparison.OrdinalIgnoreCase))
                ? "Practice"
                : "Race";

        return new HudTelemetryFrame
        {
            TrackName = string.IsNullOrWhiteSpace(rest.TrackName) ? "LMU 赛中" : rest.TrackName,
            SessionLabel = BuildSessionLabel(string.IsNullOrWhiteSpace(rest.SessionName) ? "赛中" : rest.SessionName, currentLap, rest.MaxLaps, rest.RemainingSeconds),
            IsLiveSharedMemory = false,
            IsDrivingOnTrack = rest.IsOnTrackByNav && !rest.IsInUiMenu,
            SessionPresetKind = restPresetKind,
            TelemetrySourceLabel = "REST 实时",
            CurrentLap = currentLap,
            TotalLaps = rest.MaxLaps,
            PitPrediction = pitPred,
            Weather = new HudWeatherState
            {
                ConditionText = rainCond,
                RainPct = (int)Math.Round(Math.Clamp(rest.Raining * 100.0, 0, 100)),
                TrackWetnessPct = (int)Math.Round(Math.Clamp(rest.Raining * 85.0, 0, 100)),
                RainTrendText = rest.Raining > 0.05 ? "注意路面湿滑度变化" : "当前天气稳定",
                AirTempC = rest.AmbientTempC > 0 ? rest.AmbientTempC : 22.0,
                TrackTempC = rest.TrackTempC > 0 ? rest.TrackTempC : 30.0,
                TrackGripLabel = rest.Raining > 0.15 ? "湿滑 (Wet)" : "正常 (Rubbered)",
                TrackGripPct = rest.Raining > 0.15 ? 65 : 92
            }
        };
    }

    private static HudPitPredictionState BuildRealPitPrediction(
        List<SmVehicleScoring> allVehicles,
        SmVehicleScoring? player,
        SmVehicleTelemetry? playerTel,
        string playerClass,
        double playerProgress,
        double refLapSec,
        int pitLossSec,
        int pitSpeedLimitKmh,
        RestEnrichmentCache? rest,
        FuelVeCalculationResult? strategyPlan)
    {
        double pitLossFrac = Math.Clamp(pitLossSec / Math.Max(45.0, refLapSec), 0.05, 0.95);
        double exitProgress = (playerProgress - pitLossFrac + 1.0) % 1.0;

        int exitPos = 1;
        string aheadText = "前方无同组车";
        string behindText = "后方无同组车";
        double nearestAheadGap = double.MaxValue;
        double nearestBehindGap = double.MaxValue;

        if (player != null)
        {
            double playerTotalGap = player.TimeBehindLeader + player.LapsBehindLeader * refLapSec;
            double projectedPlayerGap = playerTotalGap + pitLossSec;

            var sameClass = allVehicles
                .Where(v => !v.IsPlayer && PaceAndAiAnalyzer.NormalizeClass(v.VehicleClass, v.VehicleName)
                    .Equals(playerClass, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var v in sameClass)
            {
                double vGap = v.TimeBehindLeader + v.LapsBehindLeader * refLapSec;
                if (vGap < projectedPlayerGap)
                {
                    exitPos++;
                    double diff = projectedPlayerGap - vGap;
                    if (diff < nearestAheadGap)
                    {
                        nearestAheadGap = diff;
                        string num = rest?.FindVehicle(v.DriverName, false)?.CarNumber ?? $"#{v.Place}";
                        aheadText = $"{num} {ShortCarLabel(v.VehicleName)} (+{diff:F1}s)";
                    }
                }
                else
                {
                    double diff = vGap - projectedPlayerGap;
                    if (diff < nearestBehindGap)
                    {
                        nearestBehindGap = diff;
                        string num = rest?.FindVehicle(v.DriverName, false)?.CarNumber ?? $"#{v.Place}";
                        behindText = $"{num} {ShortCarLabel(v.VehicleName)} (-{diff:F1}s)";
                    }
                }
            }
        }

        double minGap = Math.Min(nearestAheadGap, nearestBehindGap);
        string trafficHint = minGap >= 2.2 ? "出站干净空气 (Clean Air)" : minGap >= 1.1 ? "紧凑出站窗口 (注意防守)" : "高风险掉入车流 (Traffic)";
        string trafficColor = minGap >= 2.2 ? "#34D399" : minGap >= 1.1 ? "#FBBF24" : "#FB7185";

        var basePit = new HudPitPredictionState
        {
            EstimatedPitLossSeconds = pitLossSec,
            PredictedExitPos = exitPos,
            AheadCarText = aheadText,
            BehindCarText = behindText,
            TrafficHint = trafficHint,
            TrafficColorHex = trafficColor,
            PlayerTrackProgress = playerProgress,
            PredictedExitProgress = exitProgress,
            InPitLane = player?.InPits == true,
            PitLimiterOn = playerTel?.NativeSpeedLimiterActive == true || playerTel?.SpeedLimiterOn == true,
            PitSpeedLimitKmh = pitSpeedLimitKmh,
            CurrentSpeedKmh = playerTel != null ? (int)Math.Round(playerTel.SpeedKmh) : 0,
            NextPitActionText = "等待策略联动 · 实时推演"
        };

        return MergeStrategyIntoPitPrediction(basePit, strategyPlan);
    }

    private static HudPitPredictionState BuildRestPitPrediction(
        List<RestStandingEntry> standings,
        RestStandingEntry? player,
        string playerClass,
        double playerProgress,
        double refLapSec,
        int pitLossSec,
        int pitSpeedLimitKmh,
        FuelVeCalculationResult? strategyPlan)
    {
        double pitLossFrac = Math.Clamp(pitLossSec / Math.Max(45.0, refLapSec), 0.05, 0.95);
        double exitProgress = (playerProgress - pitLossFrac + 1.0) % 1.0;
        int exitPos = 1;
        string aheadText = "前方无同组车";
        string behindText = "后方无同组车";
        double nearestAhead = double.MaxValue;
        double nearestBehind = double.MaxValue;

        if (player != null)
        {
            double projectedGap = player.TimeBehindLeader + pitLossSec;
            foreach (var v in standings.Where(s => !s.IsPlayer && PaceAndAiAnalyzer.NormalizeClass(s.CarClass, s.VehicleName).Equals(playerClass, StringComparison.OrdinalIgnoreCase)))
            {
                if (v.TimeBehindLeader < projectedGap)
                {
                    exitPos++;
                    double diff = projectedGap - v.TimeBehindLeader;
                    if (diff < nearestAhead) { nearestAhead = diff; aheadText = $"{v.CarNumber} {ShortCarLabel(v.VehicleName)} (+{diff:F1}s)"; }
                }
                else
                {
                    double diff = v.TimeBehindLeader - projectedGap;
                    if (diff < nearestBehind) { nearestBehind = diff; behindText = $"{v.CarNumber} {ShortCarLabel(v.VehicleName)} (-{diff:F1}s)"; }
                }
            }
        }

        double minGap = Math.Min(nearestAhead, nearestBehind);
        var basePit = new HudPitPredictionState
        {
            EstimatedPitLossSeconds = pitLossSec,
            PredictedExitPos = exitPos,
            AheadCarText = aheadText,
            BehindCarText = behindText,
            TrafficHint = minGap >= 2.2 ? "出站干净空气 (Clean Air)" : minGap >= 1.1 ? "紧凑出站窗口" : "高风险掉入车流 (Traffic)",
            TrafficColorHex = minGap >= 2.2 ? "#34D399" : minGap >= 1.1 ? "#FBBF24" : "#FB7185",
            PlayerTrackProgress = playerProgress,
            PredictedExitProgress = exitProgress,
            InPitLane = player?.InPitLane ?? false,
            PitLimiterOn = false,
            PitSpeedLimitKmh = pitSpeedLimitKmh,
            CurrentSpeedKmh = 0,
            NextPitActionText = "等待策略联动 · 实时推演"
        };

        return MergeStrategyIntoPitPrediction(basePit, strategyPlan);
    }

    private HudWeatherState BuildWeatherState(SmScoringSnapshot scoring)
    {
        int rainPct = (int)Math.Round(Math.Clamp(scoring.Raining * 100.0, 0, 100));
        int wetPct = (int)Math.Round(Math.Clamp(Math.Max(scoring.AvgPathWetness, scoring.MaxPathWetness * 0.75) * 100.0, 0, 100));

        string cond = rainPct switch
        {
            >= 60 => "大雨",
            >= 25 => "中雨",
            >= 5 => "小雨",
            _ => scoring.DarkCloud > 0.6 ? "阴天多云" : scoring.DarkCloud > 0.25 ? "少云" : "晴朗"
        };

        string trend;
        if (_lastRainValue < 0)
            trend = rainPct > 0 ? "降雨持续中，留意积水" : (scoring.DarkCloud > 0.65 ? "云层较厚，关注降雨风险" : "天气稳定干燥");
        else if (scoring.Raining - _lastRainValue > 0.015)
            trend = "雨势正在增强，准备雨胎窗口";
        else if (_lastRainValue - scoring.Raining > 0.015)
            trend = "雨势减弱，留意干胎切换时机";
        else
            trend = rainPct > 0 ? "雨势平稳" : "干燥稳定";
        _lastRainValue = scoring.Raining;

        int gripPct;
        string gripLabel;
        if (wetPct >= 45) { gripPct = Math.Clamp(68 - wetPct / 3, 35, 65); gripLabel = "积水湿滑 (Soaked)"; }
        else if (wetPct >= 12) { gripPct = Math.Clamp(82 - wetPct / 2, 58, 78); gripLabel = "潮湿 (Damp)"; }
        else
        {
            (gripLabel, gripPct) = scoring.TrackGripLevel switch
            {
                0 => ("绿地 (Green)", 74),
                1 => ("低胶面 (Low)", 80),
                2 => ("中胶面 (Medium)", 86),
                3 => ("高胶面 (High)", 92),
                4 => ("饱和 (Saturated)", 97),
                _ => ("高抓地 (Rubbered)", 92)
            };
        }

        return new HudWeatherState
        {
            ConditionText = cond,
            RainPct = rainPct,
            TrackWetnessPct = wetPct,
            RainTrendText = trend,
            AirTempC = scoring.AmbientTempC,
            TrackTempC = scoring.TrackTempC,
            TrackGripLabel = gripLabel,
            TrackGripPct = gripPct
        };
    }

    private static HudPitPredictionState MergeStrategyIntoPitPrediction(HudPitPredictionState basePit, FuelVeCalculationResult? strategyPlan)
    {
        if (strategyPlan == null) return basePit;
        var nextStop = strategyPlan.Stints.FirstOrDefault(s => s.PitLap.HasValue);
        string action = nextStop != null
            ? $"L{nextStop.PitLap} 进站 · {nextStop.ActionSummary}"
            : "当前策略 0 停直跑 · 无需进站";
        int pitSec = nextStop != null && nextStop.EstimatedPitSec > 0 ? nextStop.EstimatedPitSec : basePit.EstimatedPitLossSeconds;

        return new HudPitPredictionState
        {
            EstimatedPitLossSeconds = pitSec,
            PredictedExitPos = basePit.PredictedExitPos,
            AheadCarText = basePit.AheadCarText,
            BehindCarText = basePit.BehindCarText,
            TrafficHint = basePit.TrafficHint,
            TrafficColorHex = basePit.TrafficColorHex,
            PlayerTrackProgress = basePit.PlayerTrackProgress,
            PredictedExitProgress = basePit.PredictedExitProgress,
            InPitLane = basePit.InPitLane,
            PitLimiterOn = basePit.PitLimiterOn,
            PitSpeedLimitKmh = basePit.PitSpeedLimitKmh,
            CurrentSpeedKmh = basePit.CurrentSpeedKmh,
            NextPitActionText = action
        };
    }

    private async Task<RestEnrichmentCache?> FetchRestCacheAsync(CancellationToken ct)
    {
        var standingsTask = TryGetAsync($"{BaseUrl}/rest/watch/standings", ct);
        var sessionTask = TryGetAsync($"{BaseUrl}/rest/watch/sessionInfo", ct);
        var navTask = TryGetAsync($"{BaseUrl}/navigation/state", ct);
        await Task.WhenAll(standingsTask, sessionTask, navTask);

        string? standingsJson = standingsTask.Result;
        string? sessionJson = sessionTask.Result;
        string? navJson = navTask.Result;
        if (string.IsNullOrWhiteSpace(standingsJson) && string.IsNullOrWhiteSpace(sessionJson) && string.IsNullOrWhiteSpace(navJson))
            return null;

        var cache = new RestEnrichmentCache { IsConnected = true };
        if (!string.IsNullOrWhiteSpace(navJson))
        {
            cache.IsInUiMenu = IsNavStateInUiMenu(navJson);
            string u = navJson.ToUpperInvariant();
            cache.IsOnTrackByNav = !cache.IsInUiMenu && (u.Contains("NAV_REALTIME") || u.Contains("DRIVING") || u.Contains("ON_TRACK"));
        }

        if (!string.IsNullOrWhiteSpace(sessionJson))
        {
            try
            {
                using var sDoc = JsonDocument.Parse(sessionJson);
                var root = sDoc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    cache.TrackName = JsonElementHelpers.TryGetString(root, "trackName") ?? string.Empty;
                    cache.SessionName = JsonElementHelpers.TryGetString(root, "session") ?? string.Empty;
                    cache.TrackLength = JsonElementHelpers.TryGetDouble(root, "lapDistance") ?? JsonElementHelpers.TryGetDouble(root, "trackLength") ?? 5000.0;
                    cache.Raining = JsonElementHelpers.TryGetDouble(root, "raining") ?? 0.0;
                    cache.AmbientTempC = JsonElementHelpers.TryGetDouble(root, "ambientTemp") ?? 0.0;
                    cache.TrackTempC = JsonElementHelpers.TryGetDouble(root, "trackTemp") ?? 0.0;
                    cache.MaxLaps = JsonElementHelpers.TryGetInt(root, "maximumLaps") ?? 0;
                    double curEt = JsonElementHelpers.TryGetDouble(root, "currentEventTime") ?? 0;
                    double endEt = JsonElementHelpers.TryGetDouble(root, "endEventTime") ?? 0;
                    cache.RemainingSeconds = endEt > curEt ? (endEt - curEt) : 0;

                    double? pitLimit = JsonElementHelpers.TryGetDouble(root, "pitSpeedLimit");
                    if (pitLimit.HasValue && pitLimit.Value > 1)
                    {
                        cache.PitSpeedLimitKmh = pitLimit.Value < 45.0
                            ? (int)Math.Round(pitLimit.Value * 3.6)
                            : (int)Math.Round(pitLimit.Value);
                    }
                }
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(standingsJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(standingsJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    int idx = 0;
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        bool isPlayer = JsonElementHelpers.TryGetBool(item, "player") || JsonElementHelpers.TryGetBool(item, "isPlayer");
                        int pos = JsonElementHelpers.TryGetInt(item, "position") ?? (idx + 1);
                        string driver = JsonElementHelpers.TryGetString(item, "driverName") ?? "车手";
                        string carName = JsonElementHelpers.TryGetString(item, "vehicleName") ?? JsonElementHelpers.TryGetString(item, "carName") ?? "LMGT3";
                        string carClass = JsonElementHelpers.TryGetString(item, "carClass") ?? string.Empty;
                        string carNum = "#" + (JsonElementHelpers.TryGetString(item, "carNumber") ?? pos.ToString());

                        cache.Standings.Add(new RestStandingEntry
                        {
                            IsPlayer = isPlayer,
                            DriverName = driver,
                            VehicleName = carName,
                            CarClass = carClass,
                            CarNumber = carNum,
                            InPitLane = JsonElementHelpers.TryGetBool(item, "pitting") || JsonElementHelpers.TryGetBool(item, "inPitLane"),
                            LapsCompleted = JsonElementHelpers.TryGetInt(item, "lapsCompleted") ?? 0,
                            LastLapTime = JsonElementHelpers.TryGetDouble(item, "lastLapTime") ?? 0,
                            BestLapTime = JsonElementHelpers.TryGetDouble(item, "bestLapTime") ?? 0,
                            TimeBehindLeader = JsonElementHelpers.TryGetDouble(item, "timeBehindLeader") ?? 0,
                            LapDistance = JsonElementHelpers.TryGetDouble(item, "lapDistance") ?? 0
                        });
                        idx++;
                    }
                }
            }
            catch { }
        }

        return cache;
    }

    private static double NormalizeProgress(double lapDist, double trackLen)
    {
        if (trackLen <= 10) return 0.0;
        double frac = (lapDist % trackLen) / trackLen;
        if (frac < 0) frac += 1.0;
        return Math.Clamp(frac, 0.0, 1.0);
    }

    private static double GetReasonableLapSeconds(double est, double best, double last)
    {
        if (est is > 35 and < 500) return est;
        if (best is > 35 and < 500) return best;
        if (last is > 35 and < 500) return last;
        return 105.0;
    }

    private static string ShortCarLabel(string vehicleName)
    {
        if (string.IsNullOrWhiteSpace(vehicleName)) return "对手";
        var parts = vehicleName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[0] : vehicleName;
    }

    private static string GetSessionPresetKind(int session) => session switch
    {
        >= 5 and <= 8 => "Qualify",
        >= 10 => "Race",
        _ => "Practice"
    };

    private static string GetSessionTypeLabel(int session) => session switch
    {
        0 => "测试",
        >= 1 and <= 4 => "练习",
        >= 5 and <= 8 => "排位",
        9 => "热身",
        >= 10 => "正赛",
        _ => "赛中"
    };

    private static string BuildSessionLabel(string prefix, int curLap, int maxLaps, double remSec)
    {
        string lapPart = maxLaps > 0 ? $"L{curLap} / L{maxLaps}" : $"L{curLap}";
        if (remSec > 1)
        {
            var ts = TimeSpan.FromSeconds(remSec);
            string timeStr = ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
            return $"{prefix} · {lapPart} · 剩余 {timeStr}";
        }
        return $"{prefix} · {lapPart}";
    }

    private static async Task<string?> TryGetAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(url, ct);
            return resp.IsSuccessStatusCode ? await resp.Content.ReadAsStringAsync(ct) : null;
        }
        catch { return null; }
    }

    public void Dispose() => _sharedMemory.Dispose();

    private sealed class RestStandingEntry
    {
        public bool IsPlayer { get; init; }
        public string DriverName { get; init; } = string.Empty;
        public string VehicleName { get; init; } = string.Empty;
        public string CarClass { get; init; } = string.Empty;
        public string CarNumber { get; init; } = string.Empty;
        public bool InPitLane { get; init; }
        public int LapsCompleted { get; init; }
        public double LastLapTime { get; init; }
        public double BestLapTime { get; init; }
        public double TimeBehindLeader { get; init; }
        public double LapDistance { get; init; }
    }

    private sealed class RestEnrichmentCache
    {
        public bool IsConnected { get; set; }
        public bool IsOnTrackByNav { get; set; }
        public bool IsInUiMenu { get; set; }
        public string TrackName { get; set; } = string.Empty;
        public string SessionName { get; set; } = string.Empty;
        public double TrackLength { get; set; } = 5000.0;
        public double Raining { get; set; }
        public double AmbientTempC { get; set; }
        public double TrackTempC { get; set; }
        public int MaxLaps { get; set; }
        public double RemainingSeconds { get; set; }
        public int PitSpeedLimitKmh { get; set; } = 60;
        public List<RestStandingEntry> Standings { get; } = new();

        public RestStandingEntry? FindVehicle(string driverName, bool isPlayer)
        {
            if (isPlayer) return Standings.FirstOrDefault(s => s.IsPlayer);
            return Standings.FirstOrDefault(s => s.DriverName.Equals(driverName, StringComparison.OrdinalIgnoreCase));
        }
    }
}
