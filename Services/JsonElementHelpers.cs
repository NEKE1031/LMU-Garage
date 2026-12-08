using System.Text.Json;

namespace LMUGarage.Services;

/// <summary>
/// Shared safe property readers for LMU REST API JSON payloads.
/// </summary>
public static class JsonElementHelpers
{
    public static bool TryGetBool(JsonElement obj, string prop)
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

    public static int? TryGetInt(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v)) return v;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out int sv)) return sv;
        return null;
    }

    public static double? TryGetDouble(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double v)) return v;
        if (el.ValueKind == JsonValueKind.String && double.TryParse(el.GetString(), out double sv)) return sv;
        return null;
    }

    public static string? TryGetString(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        return el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString();
    }
}
