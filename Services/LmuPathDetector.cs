using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LMUGarage.Services;

public static class LmuPathDetector
{
    public static bool IsValidLmuRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return false;

        return Directory.Exists(Path.Combine(path, "UserData"));
    }

    public static string? DetectLmuGamePath()
    {
        var candidates = new List<string>();

        // 1. Check Steam registry + libraryfolders.vdf
        var steamPath = GetSteamInstallPath();
        if (!string.IsNullOrWhiteSpace(steamPath))
        {
            candidates.Add(Path.Combine(steamPath, "steamapps", "common", "Le Mans Ultimate"));

            var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                try
                {
                    var vdfText = File.ReadAllText(vdfPath);
                    foreach (Match match in Regex.Matches(vdfText, "\"path\"\\s+\"([^\"]+)\""))
                    {
                        var libPath = match.Groups[1].Value.Replace("\\\\", "\\");
                        candidates.Add(Path.Combine(libPath, "steamapps", "common", "Le Mans Ultimate"));
                    }
                }
                catch
                {
                    // Ignore malformed vdf
                }
            }
        }

        // 2. Check common drive letters
        foreach (var drive in new[] { "C", "D", "E", "F", "G", "H" })
        {
            candidates.Add($@"{drive}:\Steam\steamapps\common\Le Mans Ultimate");
            candidates.Add($@"{drive}:\SteamLibrary\steamapps\common\Le Mans Ultimate");
            candidates.Add($@"{drive}:\Program Files (x86)\Steam\steamapps\common\Le Mans Ultimate");
        }

        // 3. Check ApexLink setup.json if present (read-only convenience)
        foreach (var apexPath in new[] { @"E:\ApexLink\data\desktop\setup.json", @"C:\ApexLink\data\desktop\setup.json", @"D:\ApexLink\data\desktop\setup.json" })
        {
            if (File.Exists(apexPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(apexPath));
                    if (doc.RootElement.TryGetProperty("game_root", out var prop) && prop.ValueKind == JsonValueKind.String)
                    {
                        var root = prop.GetString();
                        if (!string.IsNullOrWhiteSpace(root))
                            candidates.Insert(0, root);
                    }
                }
                catch
                {
                    // Ignore
                }
            }
        }

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (IsValidLmuRoot(candidate))
                return candidate;
        }

        return null;
    }

    private static string? GetSteamInstallPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var val = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(val))
                return val.Replace('/', '\\');
        }
        catch
        {
            // Ignore registry errors
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            var val = key?.GetValue("InstallPath") as string;
            if (!string.IsNullOrWhiteSpace(val))
                return val.Replace('/', '\\');
        }
        catch
        {
            // Ignore
        }

        return null;
    }
}
