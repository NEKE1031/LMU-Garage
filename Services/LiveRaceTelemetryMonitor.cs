using System.Net.Http;
using System.Text.Json;

namespace LMUGarage.Services;

public sealed record LiveRaceTelemetrySnapshot(
    bool IsConnected,
    bool IsInSession,
    int CurrentLap,
    double? FuelPercent,
    bool InPitLane,
    string CarName);

/// <summary>
/// Lightweight read-only poller for LMU's official local REST API (localhost:6397)
/// used exclusively by the optional compact Pit Strategy Reminder bar.
/// </summary>
public sealed class LiveRaceTelemetryMonitor
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(1200) };
    private const string BaseUrl = "http://localhost:6397";

    public async Task<LiveRaceTelemetrySnapshot> PollOnceAsync(CancellationToken ct = default)
    {
        string? standingsJson = await TryGetAsync($"{BaseUrl}/rest/watch/standings", ct);
        if (standingsJson == null)
            return new LiveRaceTelemetrySnapshot(false, false, 0, null, false, string.Empty);

        try
        {
            using var doc = JsonDocument.Parse(standingsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return new LiveRaceTelemetrySnapshot(true, false, 0, null, false, string.Empty);

            JsonElement? playerElem = null;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (TryGetBool(item, "player") || TryGetBool(item, "isPlayer"))
                {
                    playerElem = item;
                    break;
                }
            }

            if (playerElem == null)
                return new LiveRaceTelemetrySnapshot(true, false, 0, null, false, string.Empty);

            var p = playerElem.Value;
            int lapsCompleted = TryGetInt(p, "lapsCompleted") ?? 0;
            int currentLap = Math.Max(1, lapsCompleted + 1);
            double? fuelFrac = TryGetDouble(p, "fuelFraction") ?? TryGetDouble(p, "fuel");
            double? fuelPct = fuelFrac.HasValue
                ? (fuelFrac.Value <= 1.05 ? fuelFrac.Value * 100.0 : fuelFrac.Value)
                : null;
            bool inPit = TryGetBool(p, "pitting") || TryGetBool(p, "inPitLane") || TryGetBool(p, "pitState");
            string carName = TryGetString(p, "carClass") ?? TryGetString(p, "vehicleName") ?? string.Empty;

            return new LiveRaceTelemetrySnapshot(true, true, currentLap, fuelPct, inPit, carName);
        }
        catch
        {
            return new LiveRaceTelemetrySnapshot(true, false, 0, null, false, string.Empty);
        }
    }

    private static async Task<string?> TryGetAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsStringAsync(ct);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryGetBool(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return false;
        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => el.TryGetInt32(out int v) && v != 0,
            JsonValueKind.String => string.Equals(el.GetString(), "true", StringComparison.OrdinalIgnoreCase) || el.GetString() == "1",
            _ => false
        };
    }

    private static int? TryGetInt(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v)) return v;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out int sv)) return sv;
        return null;
    }

    private static double? TryGetDouble(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double v)) return v;
        if (el.ValueKind == JsonValueKind.String && double.TryParse(el.GetString(), out double sv)) return sv;
        return null;
    }

    private static string? TryGetString(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        return el.ValueKind == JsonValueKind.String ? el.GetString() : null;
    }
}
