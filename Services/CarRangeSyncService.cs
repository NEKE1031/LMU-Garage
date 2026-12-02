using System.IO;
using System.Net.Http;
using System.Text.Json;
using LMUGarage.Models;

namespace LMUGarage.Services;

public sealed record SyncCarRangeResult(bool Success, string Message, CarSetupRangeProfile? Profile);

public sealed record ActiveGarageCarInfo(string ActiveSetupRelative, string CarFullTreePath, string TrackFolder);

/// <summary>
/// Reads exact per-car setup range tables from running LMU's official local REST API (localhost:6397)
/// and permanently caches them under %LocalAppData%\LMUGarage\car-ranges\ for offline editing.
/// </summary>
public sealed class CarRangeSyncService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    private const string BaseUrl = "http://localhost:6397";

    // Maps exact LMU REST VM_* keys (and human-readable names) to (Section, SvmKey)
    private static readonly Dictionary<string, (string? Section, string SvmKey)> VmKeyToSvm = new(StringComparer.OrdinalIgnoreCase)
    {
        // Aero & Cooling
        ["VM_FRONT_WING"] = ("FRONTWING", "FWSetting"),
        ["VM_REAR_WING"] = ("REARWING", "RWSetting"),
        ["VM_WATER_RADIATOR"] = ("BODYAERO", "WaterRadiatorSetting"),
        ["VM_OIL_RADIATOR"] = ("BODYAERO", "OilRadiatorSetting"),
        ["VM_BRAKE_DUCT"] = ("BODYAERO", "BrakeDuctSetting"),
        ["VM_FRONT_BRAKE_DUCT"] = ("BODYAERO", "BrakeDuctSetting"),
        ["VM_REAR_BRAKE_DUCT"] = ("BODYAERO", "BrakeDuctRearSetting"),
        ["VM_BRAKE_DUCT_REAR"] = ("BODYAERO", "BrakeDuctRearSetting"),
        ["VM_LEFT_FENDER"] = ("LEFTFENDER", "FenderFlareSetting"),
        ["VM_RIGHT_FENDER"] = ("RIGHTFENDER", "FenderFlareSetting"),

        // Engine & Hybrid
        ["VM_ENGINE_MIXTURE"] = ("ENGINE", "EngineMixtureSetting"),
        ["VM_REGEN_LEVEL"] = ("ENGINE", "RegenerationMapSetting"),
        ["VM_ELECTRIC_MOTOR_MAP"] = ("ENGINE", "ElectricMotorMapSetting"),
        ["VM_ENGINE_BRAKEMAP"] = ("ENGINE", "EngineBrakingMapSetting"),
        ["VM_ENGINE_BOOST"] = ("ENGINE", "EngineBoostSetting"),
        ["VM_REV_LIMITER"] = ("ENGINE", "RevLimitSetting"),

        // Suspension & Geometry
        ["VM_FRONT_ANTISWAY"] = ("SUSPENSION", "FrontAntiSwaySetting"),
        ["VM_REAR_ANTISWAY"] = ("SUSPENSION", "RearAntiSwaySetting"),
        ["VM_FRONT_TOEIN"] = ("SUSPENSION", "FrontToeInSetting"),
        ["VM_REAR_TOEIN"] = ("SUSPENSION", "RearToeInSetting"),
        ["VM_FRONT_TOEOFFSET"] = ("SUSPENSION", "FrontToeOffsetSetting"),
        ["VM_REAR_TOEOFFSET"] = ("SUSPENSION", "RearToeOffsetSetting"),
        ["VM_LEFT_CASTER"] = ("SUSPENSION", "LeftCasterSetting"),
        ["VM_RIGHT_CASTER"] = ("SUSPENSION", "RightCasterSetting"),
        ["VM_FRONT_3RD_SPRING"] = ("SUSPENSION", "Front3rdSpringSetting"),
        ["VM_REAR_3RD_SPRING"] = ("SUSPENSION", "Rear3rdSpringSetting"),
        ["VM_FRONT_3RD_TENDERSPRING"] = ("SUSPENSION", "Front3rdTenderSpringSetting"),
        ["VM_REAR_3RD_TENDERSPRING"] = ("SUSPENSION", "Rear3rdTenderSpringSetting"),
        ["VM_FRONT_3RD_PACKERS"] = ("SUSPENSION", "Front3rdPackerSetting"),
        ["VM_REAR_3RD_PACKERS"] = ("SUSPENSION", "Rear3rdPackerSetting"),
        ["VM_FRONT_3RD_SLOWBUMP"] = ("SUSPENSION", "Front3rdSlowBumpSetting"),
        ["VM_FRONT_3RD_FASTBUMP"] = ("SUSPENSION", "Front3rdFastBumpSetting"),
        ["VM_FRONT_3RD_SLOWREBOUND"] = ("SUSPENSION", "Front3rdSlowReboundSetting"),
        ["VM_FRONT_3RD_FASTREBOUND"] = ("SUSPENSION", "Front3rdFastReboundSetting"),
        ["VM_REAR_3RD_SLOWBUMP"] = ("SUSPENSION", "Rear3rdSlowBumpSetting"),
        ["VM_REAR_3RD_FASTBUMP"] = ("SUSPENSION", "Rear3rdFastBumpSetting"),
        ["VM_REAR_3RD_SLOWREBOUND"] = ("SUSPENSION", "Rear3rdSlowReboundSetting"),
        ["VM_REAR_3RD_FASTREBOUND"] = ("SUSPENSION", "Rear3rdFastReboundSetting"),

        // Controls / Brakes / Electronics
        ["VM_STEER_LOCK"] = ("CONTROLS", "SteerLockSetting"),
        ["VM_STEERING_LOCK"] = ("CONTROLS", "SteerLockSetting"),
        ["VM_BRAKE_BALANCE"] = ("CONTROLS", "RearBrakeSetting"),
        ["VM_BRAKE_BIAS"] = ("CONTROLS", "RearBrakeSetting"),
        ["VM_REAR_BRAKE"] = ("CONTROLS", "RearBrakeSetting"),
        ["VM_BRAKE_MIGRATION"] = ("CONTROLS", "BrakeMigrationSetting"),
        ["VM_BRAKE_PRESSURE"] = ("CONTROLS", "BrakePressureSetting"),
        ["VM_TRACTION_CONTROL"] = ("CONTROLS", "TractionControlMapSetting"),
        ["VM_TC"] = ("CONTROLS", "TractionControlMapSetting"),
        ["VM_TC_MAP"] = ("CONTROLS", "TractionControlMapSetting"),
        ["VM_TC_POWER_CUT"] = ("CONTROLS", "TCPowerCutMapSetting"),
        ["VM_TC_SLIP_ANGLE"] = ("CONTROLS", "TCSlipAngleMapSetting"),
        ["VM_ABS"] = ("CONTROLS", "AntilockBrakeSystemMapSetting"),
        ["VM_ABS_MAP"] = ("CONTROLS", "AntilockBrakeSystemMapSetting"),
        ["VM_ANTILOCK_BRAKE_SYSTEM"] = ("CONTROLS", "AntilockBrakeSystemMapSetting"),

        // Driveline & Differential
        ["VM_DIFF_PRELOAD"] = ("DRIVELINE", "DiffPreloadSetting"),
        ["VM_DIFF_POWER"] = ("DRIVELINE", "DiffPowerSetting"),
        ["VM_DIFF_COAST"] = ("DRIVELINE", "DiffCoastSetting"),
        ["VM_DIFF_PUMP"] = ("DRIVELINE", "DiffPumpSetting"),
        ["VM_FRONT_DIFF_PRELOAD"] = ("DRIVELINE", "FrontDiffPreloadSetting"),
        ["VM_FRONT_DIFF_POWER"] = ("DRIVELINE", "FrontDiffPowerSetting"),
        ["VM_FRONT_DIFF_COAST"] = ("DRIVELINE", "FrontDiffCoastSetting"),
        ["VM_FRONT_DIFF_PUMP"] = ("DRIVELINE", "FrontDiffPumpSetting"),
        ["VM_GEAR_AUTOUPSHIFT"] = ("DRIVELINE", "GearAutoUpShiftSetting"),
        ["VM_GEAR_AUTODOWNSHIFT"] = ("DRIVELINE", "GearAutoDownShiftSetting"),
        ["VM_RATIO_SET"] = ("DRIVELINE", "RatioSetSetting"),

        // General / Fuel / VE
        ["VM_FUEL"] = ("GENERAL", "FuelSetting"),
        ["VM_VIRTUAL_ENERGY"] = ("GENERAL", "VirtualEnergySetting"),
        ["VM_NUM_PITSTOPS"] = ("GENERAL", "NumPitstopsSetting"),

        // Human-readable fallbacks
        ["Front Wing"] = ("FRONTWING", "FWSetting"),
        ["Rear Wing"] = ("REARWING", "RWSetting"),
        ["Steer Lock"] = ("CONTROLS", "SteerLockSetting"),
        ["Brake Bias"] = ("CONTROLS", "RearBrakeSetting"),
        ["Brake Balance"] = ("CONTROLS", "RearBrakeSetting"),
        ["Brake Migration"] = ("CONTROLS", "BrakeMigrationSetting"),
        ["Brake Pressure"] = ("CONTROLS", "BrakePressureSetting"),
        ["Diff Preload"] = ("DRIVELINE", "DiffPreloadSetting")
    };

    // Maps exact LMU REST WM_* wheel prefixes to .svm parameter keys
    private static readonly Dictionary<string, string> WmPrefixToSvmKey = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WM_CAMBER"] = "CamberSetting",
        ["WM_PRESSURE"] = "PressureSetting",
        ["WM_COMPOUND"] = "CompoundSetting",
        ["WM_SPRING"] = "SpringSetting",
        ["WM_TENDERSPRING"] = "TenderSpringSetting",
        ["WM_SRUBBER"] = "SpringRubberSetting",
        ["WM_PACKERS"] = "PackerSetting",
        ["WM_RIDEHEIGHT"] = "RideHeightSetting",
        ["WM_SLOWBUMP"] = "SlowBumpSetting",
        ["WM_FASTBUMP"] = "FastBumpSetting",
        ["WM_SLOWREBOUND"] = "SlowReboundSetting",
        ["WM_FASTREBOUND"] = "FastReboundSetting",
        ["WM_BRAKEDISC"] = "BrakeDiscSetting",
        ["WM_BRAKEPAD"] = "BrakePadSetting"
    };

    private static readonly Dictionary<string, string> WheelLocToSection = new(StringComparer.OrdinalIgnoreCase)
    {
        ["W_FL"] = "FRONTLEFT",
        ["W_FR"] = "FRONTRIGHT",
        ["W_RL"] = "REARLEFT",
        ["W_RR"] = "REARRIGHT"
    };

    public string CacheDirectory { get; }

    public CarRangeSyncService(string appDataDir)
    {
        CacheDirectory = Path.Combine(appDataDir, "car-ranges");
        Directory.CreateDirectory(CacheDirectory);
    }

    public CarSetupRangeProfile? LoadCachedProfile(string? vehicleClass)
    {
        if (string.IsNullOrWhiteSpace(vehicleClass))
            return null;

        var path = GetProfilePath(vehicleClass);
        if (!File.Exists(path))
            return null;

        try
        {
            var json = File.ReadAllText(path);
            var profile = JsonSerializer.Deserialize<CarSetupRangeProfile>(json, JsonOptions);
            if (profile != null)
            {
                profile.Parameters ??= new Dictionary<string, ParamRangeSpec>(StringComparer.OrdinalIgnoreCase);
                return profile;
            }
        }
        catch
        {
            // Ignore corrupted cache
        }

        return null;
    }

    public void SaveProfile(CarSetupRangeProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.VehicleClass))
            return;

        Directory.CreateDirectory(CacheDirectory);
        var path = GetProfilePath(profile.VehicleClass);
        File.WriteAllText(path, JsonSerializer.Serialize(profile, JsonOptions));
    }

    public async Task<ActiveGarageCarInfo?> TryGetActiveGarageCarAsync()
    {
        var body = await TryGetStringAsync($"{BaseUrl}/rest/garage/summary");
        if (string.IsNullOrWhiteSpace(body))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            string activeSetup = GetStringProp(root, "activeSetup") ?? string.Empty;
            string trackFolder = GetStringProp(root, "currentTrackFolder") ?? string.Empty;
            string carTree = string.Empty;

            if (root.TryGetProperty("car", out var carEl) && carEl.ValueKind == JsonValueKind.Object)
            {
                carTree = GetStringProp(carEl, "fullPathTree") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(carTree)
                    && carEl.TryGetProperty("displayProperties", out var dpEl)
                    && dpEl.ValueKind == JsonValueKind.Object)
                {
                    carTree = GetStringProp(dpEl, "fullTreePath")
                              ?? GetStringProp(dpEl, "displayName")
                              ?? string.Empty;
                }
            }

            if (string.IsNullOrWhiteSpace(activeSetup) && string.IsNullOrWhiteSpace(carTree))
                return null;

            return new ActiveGarageCarInfo(activeSetup, carTree, trackFolder);
        }
        catch
        {
            return null;
        }
    }

    public async Task<SyncCarRangeResult> SyncFromRunningGameAsync(string? targetVehicleClass)
    {
        // 1. Check if LMU local web server is alive
        string? alivePayload = await TryGetStringAsync($"{BaseUrl}/rest/sessions")
                               ?? await TryGetStringAsync($"{BaseUrl}/rest/watch/sessionInfo");

        if (alivePayload == null)
        {
            return new SyncCarRangeResult(
                false,
                "没有检测到正在运行的 LMU 游戏。\n\n请先启动 Le Mans Ultimate，并进入任意赛道的【车库/车辆调校界面】，然后再点此按钮同步！",
                null);
        }

        // 2. Query LMU garage endpoints (summary + UI screen endpoints for full coverage)
        var endpoints = new[]
        {
            "/rest/garage/summary",
            "/rest/garage/getPlayerGarageData",
            "/rest/garage/UIScreen/CarSetupOverview",
            "/rest/garage/UIScreen/Basic",
            "/rest/garage/UIScreen/Powertrain",
            "/rest/garage/UIScreen/Brakes",
            "/rest/garage/UIScreen/TiresAndBrakes",
            "/rest/garage/UIScreen/Suspension",
            "/rest/garage/UIScreen/Dampers",
            "/rest/garage/UIScreen/ChassisAndAero",
            "/rest/garage/UIScreen/Electronics",
            "/rest/garage/UIScreen/Drivetrain",
            "/rest/garage/UIScreen/Controls"
        };

        var extracted = new Dictionary<string, ParamRangeSpec>(StringComparer.OrdinalIgnoreCase);
        string? detectedCarName = null;
        var respondedEndpoints = new List<string>();

        foreach (var ep in endpoints)
        {
            var body = await TryGetStringAsync($"{BaseUrl}{ep}");
            if (string.IsNullOrWhiteSpace(body))
                continue;

            respondedEndpoints.Add(ep);

            try
            {
                using var doc = JsonDocument.Parse(body);
                ExtractGarageParameters(doc.RootElement, null, extracted, ref detectedCarName);
            }
            catch
            {
                // Ignore non-JSON response
            }
        }

        if (extracted.Count == 0)
        {
            return new SyncCarRangeResult(
                false,
                "已连接到 LMU，但当前没有读取到车库调校参数表。\n\n请确认你已经加载进入某条赛道并停在【车库/车辆调校界面】，然后再点一次同步。",
                null);
        }

        var vehicleKey = !string.IsNullOrWhiteSpace(targetVehicleClass)
            ? targetVehicleClass
            : (detectedCarName ?? "CurrentCar");

        var profile = new CarSetupRangeProfile
        {
            VehicleClass = vehicleKey,
            CarDisplayName = detectedCarName ?? vehicleKey,
            SyncedAt = DateTime.Now,
            Parameters = extracted
        };

        SaveProfile(profile);

        int distinctKeys = extracted.Keys.Count(k => k.Contains("::"));
        if (distinctKeys == 0) distinctKeys = extracted.Count;

        return new SyncCarRangeResult(
            true,
            $"同步成功！已抓取并永久缓存【{profile.CarDisplayName}】的 {distinctKeys} 项精确可调范围。\n\n（已连接接口：{string.Join("、", respondedEndpoints)}）\n以后就算不开游戏，修改这辆车的调校也会自动按本车精确上下限校验！",
            profile);
    }

    private static async Task<string?> TryGetStringAsync(string url)
    {
        try
        {
            using var resp = await Http.GetAsync(url);
            if (!resp.IsSuccessStatusCode)
                return null;
            return await resp.Content.ReadAsStringAsync();
        }
        catch
        {
            return null;
        }
    }

    private static void ExtractGarageParameters(
        JsonElement elem,
        string? sectionHint,
        Dictionary<string, ParamRangeSpec> output,
        ref string? detectedCarName)
    {
        if (elem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in elem.EnumerateArray())
                ExtractGarageParameters(item, sectionHint, output, ref detectedCarName);
            return;
        }

        if (elem.ValueKind != JsonValueKind.Object)
            return;

        // Detect vehicle friendly name from LMU's car.displayProperties.fullTreePath / displayName
        if (detectedCarName == null)
        {
            if (elem.TryGetProperty("fullTreePath", out var ftp) && ftp.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(ftp.GetString()))
                detectedCarName = ftp.GetString();
            else if (elem.TryGetProperty("fullPathTree", out var fpt) && fpt.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(fpt.GetString()))
                detectedCarName = fpt.GetString();
            else if (elem.TryGetProperty("vehicleName", out var vn) && vn.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(vn.GetString()))
                detectedCarName = vn.GetString();
        }

        // Check if this object represents an LMU garage setting node
        string? keyName = GetStringProp(elem, "key")
                          ?? GetStringProp(elem, "svmKey")
                          ?? GetStringProp(elem, "settingName")
                          ?? GetStringProp(elem, "name");

        if (!string.IsNullOrWhiteSpace(keyName))
        {
            var spec = TryExtractSpecFromSettingObject(elem);
            if (spec != null)
            {
                string? wheelLoc = GetStringProp(elem, "wheelLoc");
                var (mappedSection, mappedKey) = MapKeyToSvm(keyName, wheelLoc, sectionHint);

                if (!string.IsNullOrWhiteSpace(mappedKey))
                {
                    if (!string.IsNullOrWhiteSpace(mappedSection))
                        MergeSpec(output, $"{mappedSection}::{mappedKey}", spec);

                    MergeSpec(output, mappedKey, spec);
                }
            }
        }

        foreach (var prop in elem.EnumerateObject())
        {
            if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                ExtractGarageParameters(prop.Value, sectionHint, output, ref detectedCarName);
            }
        }
    }

    private static void MergeSpec(Dictionary<string, ParamRangeSpec> output, string key, ParamRangeSpec incoming)
    {
        // Prefer specs that carry full Options lists over min/max-only specs
        if (!output.TryGetValue(key, out var existing) || (incoming.Options.Count > existing.Options.Count))
        {
            output[key] = incoming;
        }
    }

    private static ParamRangeSpec? TryExtractSpecFromSettingObject(JsonElement obj)
    {
        // Pattern 1: Full options array (settings / options / values)
        foreach (var arrName in new[] { "settings", "options", "values", "entries" })
        {
            if (obj.TryGetProperty(arrName, out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                var options = new List<SetupOptionItem>();
                int idx = 0;
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                    {
                        var label = GetStringProp(item, "stringValue")
                                    ?? GetStringProp(item, "text")
                                    ?? GetStringProp(item, "label")
                                    ?? GetStringProp(item, "name")
                                    ?? GetNumericAsString(item, "value")
                                    ?? string.Empty;

                        int itemIdx = idx;
                        if (item.TryGetProperty("index", out var idxEl) && idxEl.ValueKind == JsonValueKind.Number && idxEl.TryGetInt32(out var parsedIdx))
                            itemIdx = parsedIdx;

                        options.Add(new SetupOptionItem { Index = itemIdx, Label = label });
                    }
                    else if (item.ValueKind == JsonValueKind.String)
                    {
                        options.Add(new SetupOptionItem { Index = idx, Label = item.GetString() ?? string.Empty });
                    }
                    idx++;
                }

                if (options.Count > 1)
                {
                    return new ParamRangeSpec
                    {
                        MinIndex = options.Min(o => o.Index),
                        MaxIndex = options.Max(o => o.Index),
                        Options = options
                    };
                }
            }
        }

        // Pattern 2: LMU's exact settingSummaries schema: { "minValue": 0, "maxValue": 16, "value": 12, "stringValue": "-2.20 度" }
        // Note: in LMU's API, maxValue is EXCLUSIVE (count of options = maxValue - minValue; non-adjustable has minValue=0, maxValue=1).
        if (obj.TryGetProperty("minValue", out var minValEl) && obj.TryGetProperty("maxValue", out var maxValEl)
            && minValEl.ValueKind == JsonValueKind.Number && maxValEl.ValueKind == JsonValueKind.Number
            && minValEl.TryGetInt32(out var minV) && maxValEl.TryGetInt32(out var maxExclusive))
        {
            int maxInclusive = maxExclusive - 1;
            if (maxInclusive > minV)
            {
                return new ParamRangeSpec
                {
                    MinIndex = minV,
                    MaxIndex = maxInclusive
                };
            }
        }

        // Pattern 3: Generic min / max bounds
        if (obj.TryGetProperty("min", out var minEl) && obj.TryGetProperty("max", out var maxEl)
            && minEl.ValueKind == JsonValueKind.Number && maxEl.ValueKind == JsonValueKind.Number
            && minEl.TryGetInt32(out var gMin) && maxEl.TryGetInt32(out var gMax) && gMax > gMin)
        {
            return new ParamRangeSpec
            {
                MinIndex = gMin,
                MaxIndex = gMax
            };
        }

        return null;
    }

    private static (string? Section, string? SvmKey) MapKeyToSvm(string rawKey, string? wheelLoc, string? sectionHint)
    {
        var key = rawKey.Trim();

        // 1. Handle LMU wheel keys like "WM_CAMBER-W_FL"
        if (key.StartsWith("WM_", StringComparison.OrdinalIgnoreCase))
        {
            var dashIdx = key.IndexOf('-');
            var prefix = dashIdx > 0 ? key[..dashIdx] : key;
            var loc = !string.IsNullOrWhiteSpace(wheelLoc)
                ? wheelLoc
                : (dashIdx > 0 ? key[(dashIdx + 1)..] : null);

            if (WmPrefixToSvmKey.TryGetValue(prefix, out var svmKey))
            {
                string? section = null;
                if (!string.IsNullOrWhiteSpace(loc) && WheelLocToSection.TryGetValue(loc, out var mappedSec))
                    section = mappedSec;
                return (section ?? sectionHint, svmKey);
            }
        }

        // 2. Direct VM_* or human-readable match
        if (VmKeyToSvm.TryGetValue(key, out var direct))
            return (direct.Section ?? sectionHint, direct.SvmKey);

        // 3. Already an SVM setting key
        if (key.EndsWith("Setting", StringComparison.OrdinalIgnoreCase))
            return (sectionHint, key);

        return (null, null);
    }

    private static string? GetStringProp(JsonElement obj, string propName)
    {
        if (obj.TryGetProperty(propName, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString();
        return null;
    }

    private static string? GetNumericAsString(JsonElement obj, string propName)
    {
        if (obj.TryGetProperty(propName, out var el) && el.ValueKind == JsonValueKind.Number)
            return el.GetRawText();
        return null;
    }

    private string GetProfilePath(string vehicleClass)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(vehicleClass.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        if (safe.Length > 80) safe = safe[..80];
        return Path.Combine(CacheDirectory, $"{safe}.json");
    }
}
