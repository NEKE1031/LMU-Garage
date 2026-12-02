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
                    VeUsedPercent = veUsedRaw.HasValue ? $"{veUsedRaw.Value * 100:F1}%" : "-"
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

            // Count incidents mentioning player name
            int incidentCount = 0;
            var streamElem = sessionElem.Element("Stream");
            if (streamElem != null && !string.IsNullOrWhiteSpace(driverName))
            {
                incidentCount = streamElem.Elements("Incident")
                    .Count(i => i.Value.Contains(driverName, StringComparison.OrdinalIgnoreCase));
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
                IncidentCount = incidentCount,
                Laps = laps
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
