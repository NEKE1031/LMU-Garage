using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;
using LMUGarage.Models;

namespace LMUGarage.Services;

public static class ResultsParser
{
    private static readonly (string ElementName, string LabelCn)[] SessionTypes =
    [
        ("Race", "正赛"),
        ("Qualify", "排位赛"),
        ("Practice1", "练习赛 1"),
        ("Practice2", "练习赛 2"),
        ("Practice3", "练习赛 3"),
        ("Warmup", "热身赛"),
        ("TestDay", "测试日")
    ];

    public static List<RaceSessionResult> LoadAllResults(string lmuGamePath, int maxFiles = 200)
    {
        var resultsDir = Path.Combine(lmuGamePath, "UserData", "Log", "Results");
        var list = new List<RaceSessionResult>();
        if (!Directory.Exists(resultsDir))
            return list;

        var xmlFiles = Directory.EnumerateFiles(resultsDir, "*.xml", SearchOption.TopDirectoryOnly)
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTime)
            .Take(maxFiles);

        foreach (var fi in xmlFiles)
        {
            var parsed = ParseResultXml(fi.FullName, fi.LastWriteTime);
            if (parsed != null)
                list.Add(parsed);
        }

        return list.OrderByDescending(r => r.SessionTime).ToList();
    }

    public static List<TrackCarPb> BuildPersonalBests(IEnumerable<RaceSessionResult> sessions)
    {
        return sessions
            .Where(s => s.BestLapSeconds.HasValue && s.BestLapSeconds.Value > 10)
            .GroupBy(s => (s.TrackName, s.CarName))
            .Select(g =>
            {
                var bestSession = g.OrderBy(x => x.BestLapSeconds!.Value).First();
                var bestLapRecord = bestSession.Laps.FirstOrDefault(l => l.IsBestLap)
                                    ?? bestSession.Laps
                                        .Where(l => l.LapTimeSeconds.HasValue && l.LapTimeSeconds.Value > 10)
                                        .OrderBy(l => l.LapTimeSeconds!.Value)
                                        .FirstOrDefault();

                return new TrackCarPb
                {
                    TrackName = g.Key.TrackName,
                    CarName = g.Key.CarName,
                    CarClass = bestSession.CarClass,
                    BestLapSeconds = bestSession.BestLapSeconds!.Value,
                    SessionCount = g.Count(),
                    TotalValidLaps = g.Sum(x => x.ValidLaps),
                    AchievedAt = bestSession.SessionTime,
                    BestSession = bestSession,
                    BestLap = bestLapRecord
                };
            })
            .OrderBy(p => p.TrackName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.BestLapSeconds)
            .ToList();
    }

    private static RaceSessionResult? ParseResultXml(string filePath, DateTime fallbackTime)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                IgnoreComments = true
            };

            using var stream = File.OpenRead(filePath);
            using var reader = XmlReader.Create(stream, settings);
            var doc = XDocument.Load(reader);

            var raceResults = doc.Root?.Element("RaceResults");
            if (raceResults == null)
                return null;

            XElement? sessionElem = null;
            string sessionLabel = "未知场次";
            foreach (var (elemName, labelCn) in SessionTypes)
            {
                var found = raceResults.Element(elemName);
                if (found != null)
                {
                    sessionElem = found;
                    sessionLabel = labelCn;
                    break;
                }
            }

            if (sessionElem == null)
                return null;

            var drivers = sessionElem.Elements("Driver").ToList();
            if (drivers.Count == 0)
                return null;

            var playerDriver = drivers.FirstOrDefault(d =>
                string.Equals(d.Element("isPlayer")?.Value.Trim(), "1", StringComparison.Ordinal));

            if (playerDriver == null)
                return null;

            var trackVenue = raceResults.Element("TrackVenue")?.Value.Trim()
                             ?? raceResults.Element("TrackCourse")?.Value.Trim()
                             ?? "未知赛道";
            var trackEvent = raceResults.Element("TrackEvent")?.Value.Trim() ?? string.Empty;
            bool isDedicated = string.Equals(raceResults.Element("Dedicated")?.Value.Trim(), "1", StringComparison.Ordinal);
            double fuelMult = Math.Max(1.0, TryParseDouble(raceResults.Element("FuelMult")?.Value) ?? 1.0);
            double tireMult = Math.Max(1.0, TryParseDouble(raceResults.Element("TireMult")?.Value) ?? 1.0);

            var timeString = sessionElem.Element("TimeString")?.Value.Trim()
                             ?? raceResults.Element("TimeString")?.Value.Trim();
            var sessionTime = TryParseDateTime(timeString, fallbackTime);

            var driverName = playerDriver.Element("Name")?.Value.Trim() ?? "玩家";
            var carName = playerDriver.Element("CarType")?.Value.Trim()
                          ?? playerDriver.Element("VehName")?.Value.Trim()
                          ?? "未知车辆";
            var carClass = playerDriver.Element("CarClass")?.Value.Trim() ?? string.Empty;

            int? finishPos = TryParseInt(playerDriver.Element("Position")?.Value);
            double? bestLap = TryParseDouble(playerDriver.Element("BestLapTime")?.Value);

            var laps = new List<LapRecord>();
            foreach (var lapElem in playerDriver.Elements("Lap"))
            {
                var lapNum = TryParseInt(lapElem.Attribute("num")?.Value) ?? (laps.Count + 1);
                var lapTime = TryParseDouble(lapElem.Value);
                var s1 = TryParseDouble(lapElem.Attribute("s1")?.Value);
                var s2 = TryParseDouble(lapElem.Attribute("s2")?.Value);
                var s3 = TryParseDouble(lapElem.Attribute("s3")?.Value);
                var isPit = string.Equals(lapElem.Attribute("pit")?.Value, "1", StringComparison.Ordinal);

                var compoundRaw = lapElem.Attribute("fcompound")?.Value ?? string.Empty;
                var compound = TranslateCompound(compoundRaw);

                var fuelRaw = TryParseDouble(lapElem.Attribute("fuel")?.Value);
                var fuelUsedRaw = TryParseDouble(lapElem.Attribute("fuelUsed")?.Value);
                var veRaw = TryParseDouble(lapElem.Attribute("ve")?.Value);
                var veUsedRaw = TryParseDouble(lapElem.Attribute("veUsed")?.Value);

                laps.Add(new LapRecord
                {
                    LapNumber = lapNum,
                    LapTimeSeconds = lapTime,
                    Sector1 = s1,
                    Sector2 = s2,
                    Sector3 = s3,
                    IsPitLap = isPit,
                    Compound = compound,
                    FuelPercent = fuelRaw.HasValue ? $"{fuelRaw.Value * 100:F1}%" : "-",
                    FuelUsedPercent = fuelUsedRaw.HasValue ? $"{fuelUsedRaw.Value * 100:F1}%" : "-",
                    VePercent = veRaw.HasValue ? $"{veRaw.Value * 100:F1}%" : "-",
                    VeUsedPercent = veUsedRaw.HasValue ? $"{veUsedRaw.Value * 100:F1}%" : "-",
                    FuelUsedFraction = fuelUsedRaw,
                    VeUsedFraction = veUsedRaw
                });
            }

            var validLapTimes = laps
                .Where(l => l.LapTimeSeconds.HasValue && l.LapTimeSeconds.Value > 10 && !l.IsPitLap)
                .Select(l => l.LapTimeSeconds!.Value)
                .ToList();

            if (!bestLap.HasValue && validLapTimes.Count > 0)
                bestLap = validLapTimes.Min();

            // Mark purple (fastest) lap and S1 / S2 / S3 sectors within this session
            var minS1 = laps.Where(l => l.Sector1 is > 0).Select(l => l.Sector1!.Value).DefaultIfEmpty().Min();
            var minS2 = laps.Where(l => l.Sector2 is > 0).Select(l => l.Sector2!.Value).DefaultIfEmpty().Min();
            var minS3 = laps.Where(l => l.Sector3 is > 0).Select(l => l.Sector3!.Value).DefaultIfEmpty().Min();
            var minLap = validLapTimes.Count > 0 ? validLapTimes.Min() : 0;

            foreach (var lap in laps)
            {
                if (minS1 > 0 && lap.Sector1.HasValue && Math.Abs(lap.Sector1.Value - minS1) < 0.0005)
                    lap.IsBestS1 = true;
                if (minS2 > 0 && lap.Sector2.HasValue && Math.Abs(lap.Sector2.Value - minS2) < 0.0005)
                    lap.IsBestS2 = true;
                if (minS3 > 0 && lap.Sector3.HasValue && Math.Abs(lap.Sector3.Value - minS3) < 0.0005)
                    lap.IsBestS3 = true;
                if (minLap > 0 && !lap.IsPitLap && lap.LapTimeSeconds.HasValue && Math.Abs(lap.LapTimeSeconds.Value - minLap) < 0.0005)
                    lap.IsBestLap = true;
            }

            double? avgLap = validLapTimes.Count > 0 ? validLapTimes.Average() : null;
            double? theoBest = (minS1 > 0 && minS2 > 0 && minS3 > 0) ? (minS1 + minS2 + minS3) : null;

            double? stdDev = null;
            if (validLapTimes.Count >= 2 && avgLap.HasValue)
            {
                double mean = avgLap.Value;
                // Exclude extreme outlier laps (> 107% of best lap, e.g. spin/crash) for realistic pace consistency
                double cutoff = (bestLap ?? mean) * 1.07;
                var cleanLaps = validLapTimes.Where(t => t <= cutoff).ToList();
                if (cleanLaps.Count >= 2)
                {
                    double cleanMean = cleanLaps.Average();
                    double variance = cleanLaps.Average(t => (t - cleanMean) * (t - cleanMean));
                    stdDev = Math.Sqrt(variance);
                }
            }

            // Count incidents mentioning player name
            int incidentCount = 0;
            var streamElem = sessionElem.Element("Stream");
            if (streamElem != null && !string.IsNullOrWhiteSpace(driverName))
            {
                incidentCount = streamElem.Elements("Incident")
                    .Count(i => i.Value.Contains(driverName, StringComparison.OrdinalIgnoreCase));
            }

            // Compute average clean fuel & VE consumption per lap (%) for the Fuel/VE Strategy Calculator
            var cleanFuelRates = laps
                .Where(l => !l.IsPitLap && l.LapTimeSeconds is > 10 && l.FuelUsedFraction is > 0.001 and < 0.8)
                .Select(l => l.FuelUsedFraction!.Value * 100.0)
                .ToList();
            var cleanVeRates = laps
                .Where(l => !l.IsPitLap && l.LapTimeSeconds is > 10 && l.VeUsedFraction is > 0.001 and < 0.8)
                .Select(l => l.VeUsedFraction!.Value * 100.0)
                .ToList();
            double? avgFuelPct = cleanFuelRates.Count > 0 ? cleanFuelRates.Average() : null;
            double? avgVePct = cleanVeRates.Count > 0 ? cleanVeRates.Average() : null;

            // Find same-class fastest benchmark lap across all drivers in this session
            var sameClassDrivers = drivers
                .Where(d => string.IsNullOrWhiteSpace(carClass)
                            || string.Equals(d.Element("CarClass")?.Value.Trim(), carClass, StringComparison.OrdinalIgnoreCase))
                .ToList();

            string benchDriver = string.Empty;
            string benchCar = string.Empty;
            double? benchLapTime = null;
            double? benchS1 = null;
            double? benchS2 = null;
            double? benchS3 = null;
            bool benchIsPlayer = false;
            var sameClassOpponentBests = new List<double>();

            foreach (var drv in sameClassDrivers)
            {
                bool isDrvPlayer = string.Equals(drv.Element("isPlayer")?.Value.Trim(), "1", StringComparison.Ordinal);
                double? drvBest = null;
                double? drvS1 = null;
                double? drvS2 = null;
                double? drvS3 = null;

                foreach (var le in drv.Elements("Lap"))
                {
                    if (string.Equals(le.Attribute("pit")?.Value, "1", StringComparison.Ordinal))
                        continue;
                    var lt = TryParseDouble(le.Value);
                    if (lt is null or <= 10)
                        continue;

                    if (!drvBest.HasValue || lt.Value < drvBest.Value)
                    {
                        drvBest = lt.Value;
                        drvS1 = TryParseDouble(le.Attribute("s1")?.Value);
                        drvS2 = TryParseDouble(le.Attribute("s2")?.Value);
                        drvS3 = TryParseDouble(le.Attribute("s3")?.Value);
                    }
                }

                if (!drvBest.HasValue)
                {
                    var fallbackBest = TryParseDouble(drv.Element("BestLapTime")?.Value);
                    if (fallbackBest is > 10)
                        drvBest = fallbackBest;
                }

                if (drvBest.HasValue && !isDrvPlayer)
                    sameClassOpponentBests.Add(drvBest.Value);

                if (drvBest.HasValue && (!benchLapTime.HasValue || drvBest.Value < benchLapTime.Value))
                {
                    benchLapTime = drvBest.Value;
                    benchS1 = drvS1;
                    benchS2 = drvS2;
                    benchS3 = drvS3;
                    benchDriver = drv.Element("Name")?.Value.Trim() ?? "未知车手";
                    benchCar = drv.Element("CarType")?.Value.Trim()
                               ?? drv.Element("VehName")?.Value.Trim()
                               ?? string.Empty;
                    benchIsPlayer = isDrvPlayer;
                }
            }

            sameClassOpponentBests.Sort();
            double? aiBest = sameClassOpponentBests.Count > 0 ? sameClassOpponentBests[0] : null;
            double? aiTop3Avg = sameClassOpponentBests.Count > 0
                ? sameClassOpponentBests.Take(Math.Min(3, sameClassOpponentBests.Count)).Average()
                : null;
            double? aiMedian = null;
            if (sameClassOpponentBests.Count > 0)
            {
                int mid = sameClassOpponentBests.Count / 2;
                aiMedian = sameClassOpponentBests.Count % 2 == 1
                    ? sameClassOpponentBests[mid]
                    : (sameClassOpponentBests[mid - 1] + sameClassOpponentBests[mid]) / 2.0;
            }

            return new RaceSessionResult
            {
                FilePath = filePath,
                FileName = Path.GetFileName(filePath),
                SessionTime = sessionTime,
                TrackName = SvmDictionary.GetTrackNameCn(trackVenue),
                TrackEvent = trackEvent,
                SessionType = sessionLabel,
                DriverName = driverName,
                CarName = carName,
                CarClass = carClass,
                FinishPosition = finishPos,
                TotalDrivers = drivers.Count,
                TotalLaps = laps.Count,
                ValidLaps = validLapTimes.Count,
                BestLapSeconds = bestLap,
                AverageValidLapSeconds = avgLap,
                BestS1Seconds = minS1 > 0 ? minS1 : null,
                BestS2Seconds = minS2 > 0 ? minS2 : null,
                BestS3Seconds = minS3 > 0 ? minS3 : null,
                TheoreticalBestSeconds = theoBest,
                ConsistencyStdDevSeconds = stdDev,
                AvgFuelUsedPercentPerLap = avgFuelPct,
                AvgVeUsedPercentPerLap = avgVePct,
                IncidentCount = incidentCount,
                IsDedicatedServer = isDedicated,
                FuelMultiplier = fuelMult,
                TireMultiplier = tireMult,
                Laps = laps,
                SameClassAiCount = sameClassOpponentBests.Count,
                SameClassAiBestLapSeconds = aiBest,
                SameClassAiTop3AvgSeconds = aiTop3Avg,
                SameClassAiMedianLapSeconds = aiMedian,
                ClassDriverCount = sameClassDrivers.Count,
                IsPlayerClassFastest = benchIsPlayer,
                ClassBenchmarkDriverName = benchDriver,
                ClassBenchmarkCarName = benchCar,
                ClassBenchmarkBestLapSeconds = benchLapTime,
                ClassBenchmarkS1 = benchS1,
                ClassBenchmarkS2 = benchS2,
                ClassBenchmarkS3 = benchS3
            };
        }
        catch
        {
            return null;
        }
    }

    private static string TranslateCompound(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "-";
        var commaIdx = raw.IndexOf(',');
        var name = commaIdx >= 0 ? raw[(commaIdx + 1)..].Trim() : raw.Trim();
        return name.ToLowerInvariant() switch
        {
            "soft" => "软胎",
            "medium" => "中性胎",
            "hard" => "硬胎",
            "wet" => "雨胎",
            "intermediate" => "半雨胎",
            _ => name
        };
    }

    private static DateTime TryParseDateTime(string? text, DateTime fallback)
    {
        if (!string.IsNullOrWhiteSpace(text) &&
            DateTime.TryParseExact(text, "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            return dt;
        }
        return fallback;
    }

    private static int? TryParseInt(string? text)
    {
        return int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var val) ? val : null;
    }

    private static double? TryParseDouble(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var t = text.Trim();
        if (t.StartsWith("--", StringComparison.Ordinal))
            return null;
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) ? val : null;
    }
}
