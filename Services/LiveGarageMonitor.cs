using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace LMUGarage.Services;

public sealed record LiveParamValue(
    string RawKey,
    string SvmKey,
    string CornerLabel,
    int Value,
    int MinValue,
    int MaxInclusive,
    string StringValue,
    string OriginalStringValue,
    int OriginalValue);

public sealed record LiveGarageSnapshot(
    bool IsConnected,
    bool IsDrivingOnTrack,
    string RawNavState,
    string CarDisplayName,
    string ActiveSetupName,
    GarageTabId? DetectedNavTab,
    Dictionary<string, LiveParamValue> Parameters,
    LiveParamValue? LastChangedParameter);

/// <summary>
/// Lightweight background poller for LMU's official local REST API (localhost:6397)
/// used only while the floating Garage Overlay is open.
/// </summary>
public sealed class LiveGarageMonitor
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(1500) };
    private const string BaseUrl = "http://localhost:6397";

    private readonly string _cacheDir;
    private readonly string _lmuGamePath;
    private readonly Dictionary<string, int> _previousValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int Value, string Label)> _sessionOriginals = new(StringComparer.OrdinalIgnoreCase);
    private string _lastActiveSetup = string.Empty;
    private bool _hasBaseline = false;
    private bool _savedExtraSample = false;

    // Compact (underscore-stripped) key lookup so VM_TRACTION_CONTROL / VM_TRACTIONCONTROLMAP both match!
    private static readonly Dictionary<string, string> CompactVmKeyMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["VMFRONTWING"] = "FWSetting",
        ["VMREARWING"] = "RWSetting",
        ["VMWATERRADIATOR"] = "WaterRadiatorSetting",
        ["VMOILRADIATOR"] = "OilRadiatorSetting",
        ["VMBRAKEDUCT"] = "BrakeDuctSetting",
        ["VMFRONTBRAKEDUCT"] = "BrakeDuctSetting",
        ["VMREARBRAKEDUCT"] = "BrakeDuctRearSetting",
        ["VMBRAKEDUCTREAR"] = "BrakeDuctRearSetting",
        ["VMENGINEMIXTURE"] = "EngineMixtureSetting",
        ["VMREGENLEVEL"] = "RegenerationMapSetting",
        ["VMREGENERATIONMAP"] = "RegenerationMapSetting",
        ["VMELECTRICMOTORMAP"] = "ElectricMotorMapSetting",
        ["VMENGINEBRAKEMAP"] = "EngineBrakingMapSetting",
        ["VMENGINEBRAKINGMAP"] = "EngineBrakingMapSetting",
        ["VMREVLIMITER"] = "RevLimitSetting",
        ["VMREVLIMIT"] = "RevLimitSetting",
        ["VMFRONTANTISWAY"] = "FrontAntiSwaySetting",
        ["VMREARANTISWAY"] = "RearAntiSwaySetting",
        ["VMFRONTTOEIN"] = "FrontToeInSetting",
        ["VMREARTOEIN"] = "RearToeInSetting",
        ["VMFRONT3RDSPRING"] = "Front3rdSpringSetting",
        ["VMREAR3RDSPRING"] = "Rear3rdSpringSetting",
        ["VMFRONT3RDPACKERS"] = "Front3rdPackerSetting",
        ["VMREAR3RDPACKERS"] = "Rear3rdPackerSetting",
        ["VMSTEERLOCK"] = "SteerLockSetting",
        ["VMSTEERINGLOCK"] = "SteerLockSetting",
        ["VMBRAKEBALANCE"] = "RearBrakeSetting",
        ["VMBRAKEBIAS"] = "RearBrakeSetting",
        ["VMREARBRAKE"] = "RearBrakeSetting",
        ["VMBRAKEMIGRATION"] = "BrakeMigrationSetting",
        ["VMBRAKEPRESSURE"] = "BrakePressureSetting",
        ["VMTRACTIONCONTROL"] = "TractionControlMapSetting",
        ["VMTRACTIONCONTROLMAP"] = "TractionControlMapSetting",
        ["VMTC"] = "TractionControlMapSetting",
        ["VMTCMAP"] = "TractionControlMapSetting",
        ["VMTCPOWERCUT"] = "TCPowerCutMapSetting",
        ["VMTCPOWERCUTMAP"] = "TCPowerCutMapSetting",
        ["VMTCSLIPANGLE"] = "TCSlipAngleMapSetting",
        ["VMTCSLIPANGLEMAP"] = "TCSlipAngleMapSetting",
        ["VMABS"] = "AntilockBrakeSystemMapSetting",
        ["VMABSMAP"] = "AntilockBrakeSystemMapSetting",
        ["VMANTILOCKBRAKESYSTEM"] = "AntilockBrakeSystemMapSetting",
        ["VMANTILOCKBRAKESYSTEMMAP"] = "AntilockBrakeSystemMapSetting",
        ["VMDIFFPRELOAD"] = "DiffPreloadSetting",
        ["VMDIFFPOWER"] = "DiffPowerSetting",
        ["VMDIFFCOAST"] = "DiffCoastSetting",
        ["VMDIFFPUMP"] = "DiffPumpSetting",
        ["VMFUEL"] = "FuelSetting",
        ["VMFUELLEVEL"] = "FuelSetting",
        ["VMVIRTUALENERGY"] = "VirtualEnergySetting",
        ["VMNUMPITSTOPS"] = "NumPitstopsSetting"
    };

    public LiveGarageMonitor(string appDataDir, string lmuGamePath)
    {
        _cacheDir = Path.Combine(appDataDir, "car-ranges");
        _lmuGamePath = lmuGamePath;
        Directory.CreateDirectory(_cacheDir);
    }

    public void ResetBaseline()
    {
        _previousValues.Clear();
        _sessionOriginals.Clear();
        _hasBaseline = false;
    }

    public async Task<LiveGarageSnapshot> PollOnceAsync(CancellationToken ct = default)
    {
        string? navJson = await TryGetAsync($"{BaseUrl}/navigation/state", ct);
        if (navJson == null)
        {
            // LMU is offline; skip the second REST request to save idle CPU/socket churn
            ResetBaseline();
            return new LiveGarageSnapshot(
                false,
                false,
                string.Empty,
                string.Empty,
                string.Empty,
                null,
                new Dictionary<string, LiveParamValue>(StringComparer.OrdinalIgnoreCase),
                null);
        }

        string? summaryJson = await TryGetAsync($"{BaseUrl}/rest/garage/summary", ct);

        string rawNavState = ExtractNavStateString(navJson);
        bool isDriving = IsOnTrackDrivingState(rawNavState);
        GarageTabId? navTab = GarageGuideCatalog.TryInferTabFromNavState(rawNavState);

        var currentParams = new Dictionary<string, LiveParamValue>(StringComparer.OrdinalIgnoreCase);
        LiveParamValue? changedParam = null;
        string? activeSetupRel = null;
        string carDisplayName = string.Empty;

        // 1. Parse /rest/garage/summary
        if (!string.IsNullOrWhiteSpace(summaryJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(summaryJson);
                var root = doc.RootElement;

                if (root.TryGetProperty("activeSetup", out var actEl) && actEl.ValueKind == JsonValueKind.String)
                    activeSetupRel = actEl.GetString();

                // If player loaded a different setup file inside LMU, reset baseline originals!
                var setupKey = activeSetupRel ?? string.Empty;
                if (!string.Equals(setupKey, _lastActiveSetup, StringComparison.OrdinalIgnoreCase))
                {
                    _lastActiveSetup = setupKey;
                    _sessionOriginals.Clear();
                }

                if (root.TryGetProperty("car", out var carEl) && carEl.ValueKind == JsonValueKind.Object)
                {
                    string rawCar = string.Empty;
                    if (carEl.TryGetProperty("fullPathTree", out var fpt) && fpt.ValueKind == JsonValueKind.String)
                        rawCar = fpt.GetString() ?? string.Empty;
                    else if (carEl.TryGetProperty("displayProperties", out var dp) && dp.ValueKind == JsonValueKind.Object
                             && dp.TryGetProperty("fullTreePath", out var ftp) && ftp.ValueKind == JsonValueKind.String)
                        rawCar = ftp.GetString() ?? string.Empty;

                    if (!string.IsNullOrWhiteSpace(rawCar))
                        carDisplayName = Models.SetupFile.FormatFriendlyCarName(rawCar);
                }

                ExtractParamsRecursive(root, currentParams, ref changedParam);
            }
            catch
            {
                // Ignore
            }
        }

        // 2. Also query extra endpoints that hold Basic / Electronics / Brakes / Fuel / VE data
        if (!isDriving)
        {
            foreach (var extraUrl in new[]
                     {
                         $"{BaseUrl}/rest/garage/getPlayerGarageData",
                         $"{BaseUrl}/rest/garage/UIScreen/CarSetupOverview"
                     })
            {
                var extraJson = await TryGetAsync(extraUrl, ct);
                if (string.IsNullOrWhiteSpace(extraJson))
                    continue;

                if (!_savedExtraSample)
                {
                    _savedExtraSample = true;
                    try
                    {
                        File.WriteAllText(Path.Combine(_cacheDir, "_last_garage_extra_sample.json"), extraJson);
                    }
                    catch { }
                }

                try
                {
                    using var doc = JsonDocument.Parse(extraJson);
                    ExtractParamsRecursive(doc.RootElement, currentParams, ref changedParam);
                }
                catch
                {
                    // Ignore
                }
            }
        }

        // 3. Fallback fill for any Page 1 / other params not returned by REST, from active .svm or TempModFile.svm
        FillMissingFromActiveSvm(activeSetupRel, currentParams);

        if (currentParams.Count > 0)
            _hasBaseline = true;

        string activeSetupShort = string.IsNullOrWhiteSpace(activeSetupRel)
            ? string.Empty
            : Path.GetFileName(activeSetupRel);

        return new LiveGarageSnapshot(
            true,
            isDriving,
            rawNavState,
            carDisplayName,
            activeSetupShort,
            navTab,
            currentParams,
            changedParam);
    }

    private void ExtractParamsRecursive(
        JsonElement elem,
        Dictionary<string, LiveParamValue> currentParams,
        ref LiveParamValue? changedParam)
    {
        if (elem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in elem.EnumerateArray())
                ExtractParamsRecursive(item, currentParams, ref changedParam);
            return;
        }

        if (elem.ValueKind != JsonValueKind.Object)
            return;

        // Check if this object looks like a garage setting node: has key + value (or stringValue)
        if (elem.TryGetProperty("key", out var keyEl) && keyEl.ValueKind == JsonValueKind.String
            && elem.TryGetProperty("value", out var valEl) && valEl.ValueKind == JsonValueKind.Number
            && valEl.TryGetInt32(out var intVal))
        {
            var rawKey = keyEl.GetString() ?? string.Empty;
            var (svmKey, cornerLabel) = MapRestKey(rawKey);
            if (!string.IsNullOrWhiteSpace(svmKey))
            {
                int minV = elem.TryGetProperty("minValue", out var minEl) && minEl.TryGetInt32(out var mv) ? mv : 0;
                int maxEx = elem.TryGetProperty("maxValue", out var maxEl) && maxEl.TryGetInt32(out var xv) ? xv : minV + 1;
                int maxInc = Math.Max(minV, maxEx - 1);
                string strVal = elem.TryGetProperty("stringValue", out var svEl) && svEl.ValueKind == JsonValueKind.String
                    ? (svEl.GetString() ?? intVal.ToString())
                    : intVal.ToString();

                string? lastSavedStr = elem.TryGetProperty("lastSavedStringValue", out var lsvEl) && lsvEl.ValueKind == JsonValueKind.String
                    ? lsvEl.GetString()
                    : null;

                // Record baseline original value when first seen (or use LMU's native lastSavedStringValue!)
                if (!_sessionOriginals.TryGetValue(rawKey, out var orig))
                {
                    orig = (intVal, !string.IsNullOrWhiteSpace(lastSavedStr) ? lastSavedStr : strVal);
                    _sessionOriginals[rawKey] = orig;
                }
                else if (!string.IsNullOrWhiteSpace(lastSavedStr) && !string.Equals(lastSavedStr, orig.Label, StringComparison.Ordinal))
                {
                    // Player saved the setup in LMU, update baseline to the new saved value
                    orig = (intVal, lastSavedStr);
                    _sessionOriginals[rawKey] = orig;
                }

                string originalDisplay = !string.IsNullOrWhiteSpace(lastSavedStr) ? lastSavedStr : orig.Label;
                var lp = new LiveParamValue(rawKey, svmKey, cornerLabel, intVal, minV, maxInc, strVal, originalDisplay, orig.Value);
                currentParams[rawKey] = lp;

                if (_hasBaseline && _previousValues.TryGetValue(rawKey, out var prevVal) && prevVal != intVal)
                    changedParam = lp;

                _previousValues[rawKey] = intVal;
            }
        }

        foreach (var prop in elem.EnumerateObject())
        {
            if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                ExtractParamsRecursive(prop.Value, currentParams, ref changedParam);
        }
    }

    private void FillMissingFromActiveSvm(string? activeSetupRel, Dictionary<string, LiveParamValue> currentParams)
    {
        if (string.IsNullOrWhiteSpace(_lmuGamePath))
            return;

        string? svmPath = null;
        if (!string.IsNullOrWhiteSpace(activeSetupRel))
        {
            var candidate = Path.Combine(_lmuGamePath, "UserData", "player", "Settings", activeSetupRel + ".svm");
            if (File.Exists(candidate))
                svmPath = candidate;
        }

        svmPath ??= Path.Combine(_lmuGamePath, "UserData", "player", "TempModFile.svm");
        if (!File.Exists(svmPath))
            return;

        var existingSvmKeys = new HashSet<string>(currentParams.Values.Select(v => v.SvmKey), StringComparer.OrdinalIgnoreCase);
        var parsed = SvmParser.ParseFile(svmPath, null, null);
        if (parsed == null)
            return;

        foreach (var entry in parsed.Entries.Values)
        {
            if (existingSvmKeys.Contains(entry.Key))
                continue;
            if (SvmDictionary.IsNonAdjustableValue(entry.EffectiveValue))
                continue;

            int rawInt = int.TryParse(entry.RawValue, out var iv) ? iv : 0;
            var syntheticKey = $"SVM::{entry.Section}::{entry.Key}";
            currentParams[syntheticKey] = new LiveParamValue(
                syntheticKey,
                entry.Key,
                string.Empty,
                rawInt,
                0,
                0,
                entry.EffectiveValue,
                entry.EffectiveValue,
                rawInt);
            existingSvmKeys.Add(entry.Key);
        }
    }

    private static async Task<string?> TryGetAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
                return null;
            return await resp.Content.ReadAsStringAsync(ct);
        }
        catch
        {
            return null;
        }
    }

    private static string ExtractNavStateString(string? navJson)
    {
        if (string.IsNullOrWhiteSpace(navJson))
            return string.Empty;

        try
        {
            using var doc = JsonDocument.Parse(navJson);
            var tokens = new List<string>();
            CollectNavTokens(doc.RootElement, tokens);
            return string.Join(" | ", tokens.Distinct(StringComparer.OrdinalIgnoreCase));
        }
        catch
        {
            return navJson.Length > 200 ? navJson[..200] : navJson;
        }
    }

    private static void CollectNavTokens(JsonElement elem, List<string> tokens)
    {
        if (elem.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in elem.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String)
                {
                    var nameU = p.Name.ToUpperInvariant();
                    var val = p.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(val)
                        && (nameU.Contains("STATE") || nameU.Contains("SCREEN") || nameU.Contains("TAB") || nameU.Contains("PAGE") || nameU.Contains("NAV") || val.StartsWith("NAV_", StringComparison.OrdinalIgnoreCase)))
                    {
                        tokens.Add($"{p.Name}={val}");
                    }
                }
                else if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    CollectNavTokens(p.Value, tokens);
                }
            }
        }
        else if (elem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in elem.EnumerateArray())
                CollectNavTokens(item, tokens);
        }
    }

    private static bool IsOnTrackDrivingState(string rawNavState)
    {
        if (string.IsNullOrWhiteSpace(rawNavState))
            return false;

        var u = rawNavState.ToUpperInvariant();
        return u.Contains("NAV_REALTIME") || u.Contains("DRIVING") || u.Contains("ON_TRACK");
    }

    private static (string? SvmKey, string CornerLabel) MapRestKey(string rawKey)
    {
        if (rawKey.StartsWith("WM_", StringComparison.OrdinalIgnoreCase))
        {
            var dashIdx = rawKey.IndexOf('-');
            var prefix = dashIdx > 0 ? rawKey[..dashIdx] : rawKey;
            var loc = dashIdx > 0 ? rawKey[(dashIdx + 1)..] : string.Empty;

            string corner = loc.ToUpperInvariant() switch
            {
                "W_FL" => "左前",
                "W_FR" => "右前",
                "W_RL" => "左后",
                "W_RR" => "右后",
                _ => string.Empty
            };

            string? svm = prefix.ToUpperInvariant() switch
            {
                "WM_CAMBER" => "CamberSetting",
                "WM_PRESSURE" => "PressureSetting",
                "WM_COMPOUND" => "CompoundSetting",
                "WM_SPRING" => "SpringSetting",
                "WM_TENDERSPRING" => "TenderSpringSetting",
                "WM_SRUBBER" => "SpringRubberSetting",
                "WM_PACKERS" => "PackerSetting",
                "WM_RIDEHEIGHT" => "RideHeightSetting",
                "WM_SLOWBUMP" => "SlowBumpSetting",
                "WM_FASTBUMP" => "FastBumpSetting",
                "WM_SLOWREBOUND" => "SlowReboundSetting",
                "WM_FASTREBOUND" => "FastReboundSetting",
                "WM_BRAKEDISC" => "BrakeDiscSetting",
                "WM_BRAKEPAD" => "BrakePadSetting",
                _ => null
            };
            return (svm, corner);
        }

        var compact = rawKey.Replace("_", "").Replace("-", "").Replace(" ", "");
        if (CompactVmKeyMap.TryGetValue(compact, out var mapped))
            return (mapped, string.Empty);

        return (null, string.Empty);
    }
}
