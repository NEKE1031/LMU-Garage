using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using LMUGarage.Models;

namespace LMUGarage.Services;

public static class SvmParser
{
    public static List<SetupFile> ScanSetups(string lmuGamePath, AppConfig config)
    {
        var results = new List<SetupFile>();
        var settingsDir = Path.Combine(lmuGamePath, "UserData", "player", "Settings");
        if (!Directory.Exists(settingsDir))
            return results;

        var svmFiles = Directory.EnumerateFiles(settingsDir, "*.svm", SearchOption.AllDirectories);
        foreach (var file in svmFiles)
        {
            var parsed = ParseFile(file, settingsDir, config);
            if (parsed != null)
                results.Add(parsed);
        }

        // Also include TempModFile.svm at the end as a reference (not stealing the first slot)
        var tempMod = Path.Combine(lmuGamePath, "UserData", "player", "TempModFile.svm");
        if (File.Exists(tempMod))
        {
            var parsed = ParseFile(tempMod, Path.Combine(lmuGamePath, "UserData", "player"), config);
            if (parsed != null)
            {
                parsed.IsTempModFile = true;
                parsed.TrackFolder = "临时缓存";
                parsed.TrackDisplayName = "临时缓存 (TempModFile)";
                results.Add(parsed);
            }
        }

        return results
            .OrderBy(s => s.IsTempModFile ? 1 : 0)
            .ThenByDescending(s => s.LastModified)
            .ThenBy(s => s.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static SetupFile? ParseFile(string filePath, string? baseSettingsDir, AppConfig? config)
    {
        try
        {
            var lines = File.ReadAllLines(filePath);
            var trackFolder = "外部导入";
            if (!string.IsNullOrWhiteSpace(baseSettingsDir))
            {
                var rel = Path.GetRelativePath(baseSettingsDir, filePath);
                var parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Length >= 2)
                    trackFolder = parts[0];
            }

            var setup = new SetupFile
            {
                FilePath = filePath,
                FileName = Path.GetFileNameWithoutExtension(filePath),
                TrackFolder = trackFolder,
                TrackDisplayName = SvmDictionary.GetTrackNameCn(trackFolder),
                LastModified = File.GetLastWriteTime(filePath)
            };

            if (config != null && config.SetupAnnotations.TryGetValue(filePath, out var ann))
            {
                setup.Tag = ann.Tag;
                setup.Note = ann.Note;
            }

            string currentSection = "GENERAL";

            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (string.IsNullOrEmpty(line))
                    continue;

                if (line.StartsWith("//"))
                    continue;

                if (line.StartsWith('[') && line.EndsWith(']') && line.Length > 2)
                {
                    currentSection = line[1..^1].Trim();
                    continue;
                }

                var eqIdx = line.IndexOf('=');
                if (eqIdx <= 0)
                    continue;

                var key = line[..eqIdx].Trim();
                var rhs = line[(eqIdx + 1)..];

                if (key.Equals("VehicleClassSetting", StringComparison.OrdinalIgnoreCase))
                {
                    setup.VehicleClass = rhs.Trim().Trim('"');
                    continue;
                }

                if (key.Equals("UpgradeSetting", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("Notes", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string rawValue;
                string displayValue = string.Empty;
                var commentIdx = rhs.IndexOf("//", StringComparison.Ordinal);
                if (commentIdx >= 0)
                {
                    rawValue = rhs[..commentIdx].Trim();
                    displayValue = rhs[(commentIdx + 2)..].Trim();
                }
                else
                {
                    rawValue = rhs.Trim();
                }

                var compositeKey = $"{currentSection}::{key}";
                setup.Entries[compositeKey] = new SetupEntry
                {
                    Section = currentSection,
                    Key = key,
                    RawValue = rawValue,
                    DisplayValue = displayValue
                };
            }

            return setup;
        }
        catch
        {
            return null;
        }
    }

    public static List<SetupComparisonRow> BuildComparison(
        SetupFile? setupA,
        SetupFile? setupB,
        IEnumerable<SetupFile>? allKnownSetups = null,
        CarSetupRangeProfile? cachedProfile = null)
    {
        var rows = new List<SetupComparisonRow>();
        if (setupA == null && setupB == null)
            return rows;

        // Try to infer exact max fuel index from FuelCapacitySetting comment (e.g. "89.0l (26.0 圈)" -> max index 88)
        int? maxFuelIndexA = TryInferMaxFuelIndex(setupA);

        // Collect observed min/max raw values for same-vehicle setups in local folder
        var sameCarSetups = (allKnownSetups ?? Enumerable.Empty<SetupFile>())
            .Where(s => setupA != null
                        && !string.IsNullOrWhiteSpace(setupA.VehicleClass)
                        && string.Equals(s.VehicleClass, setupA.VehicleClass, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var orderedKeys = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (setupA != null)
        {
            foreach (var k in setupA.Entries.Keys)
            {
                if (seen.Add(k)) orderedKeys.Add(k);
            }
        }

        if (setupB != null)
        {
            foreach (var k in setupB.Entries.Keys)
            {
                if (seen.Add(k)) orderedKeys.Add(k);
            }
        }

        foreach (var compositeKey in orderedKeys)
        {
            SetupEntry? entryA = null;
            SetupEntry? entryB = null;
            setupA?.Entries.TryGetValue(compositeKey, out entryA);
            setupB?.Entries.TryGetValue(compositeKey, out entryB);

            var section = entryA?.Section ?? entryB?.Section ?? "GENERAL";
            var paramKey = entryA?.Key ?? entryB?.Key ?? compositeKey;

            var valA = entryA?.EffectiveValue ?? "-";
            string valB;
            if (entryB == null)
            {
                valB = "-";
            }
            else if (!string.IsNullOrWhiteSpace(entryB.DisplayValue)
                     && !string.Equals(entryB.DisplayValue, entryB.RawValue, StringComparison.OrdinalIgnoreCase))
            {
                valB = $"{entryB.DisplayValue} (档位 {entryB.RawValue})";
            }
            else
            {
                valB = entryB.EffectiveValue;
            }

            bool nonAdjustable = (entryA == null || SvmDictionary.IsNonAdjustableValue(entryA.EffectiveValue))
                                 && (entryB == null || SvmDictionary.IsNonAdjustableValue(entryB.EffectiveValue));

            var meta = SvmDictionary.GetParamMeta(paramKey);
            var (minVal, maxVal, allowDecimal, rangeHint) = ResolveRange(paramKey, compositeKey, nonAdjustable, maxFuelIndexA, sameCarSetups);
            var options = new List<SetupOptionItem>();
            string rangeTooltip = rangeHint;

            // Override with exact synced profile if available for this car!
            if (!nonAdjustable && cachedProfile != null)
            {
                ParamRangeSpec? spec = null;
                if (!cachedProfile.Parameters.TryGetValue(compositeKey, out spec))
                    cachedProfile.Parameters.TryGetValue(paramKey, out spec);

                if (spec != null)
                {
                    minVal = spec.MinIndex;
                    maxVal = spec.MaxIndex;
                    allowDecimal = false;
                    options = spec.Options ?? new List<SetupOptionItem>();
                    rangeHint = $"{spec.MinIndex} ~ {spec.MaxIndex} (已同步)";
                    if (options.Count >= 2)
                    {
                        var first = options.First();
                        var last = options.Last();
                        rangeTooltip = $"已同步本车精确范围：{first.Index} ({first.Label}) ~ {last.Index} ({last.Label})，双击可直接下拉选择";
                    }
                    else
                    {
                        rangeTooltip = $"已同步本车精确范围：{spec.MinIndex} ~ {spec.MaxIndex}";
                    }
                }
            }

            rows.Add(new SetupComparisonRow
            {
                SectionKey = section,
                SectionCn = SvmDictionary.GetSectionNameCn(section),
                ParamKey = paramKey,
                ParamNameCn = meta.NameCn,
                HasEntryA = entryA != null,
                HasEntryB = entryB != null,
                OriginalRawValueA = entryA?.RawValue ?? string.Empty,
                OriginalDisplayValueA = valA,
                AvailableOptions = options,
                RawValueA = entryA?.RawValue ?? string.Empty,
                RawValueB = entryB?.RawValue ?? string.Empty,
                ValueB = valB,
                IsNonAdjustable = nonAdjustable,
                PlainTip = meta.PlainTip,
                MinAllowed = minVal,
                MaxAllowed = maxVal,
                AllowDecimal = allowDecimal,
                RangeHint = rangeHint,
                RangeTooltip = rangeTooltip
            });
        }

        return rows;
    }

    private static int? TryInferMaxFuelIndex(SetupFile? setup)
    {
        if (setup == null) return null;
        if (!setup.Entries.TryGetValue("GENERAL::FuelCapacitySetting", out var capEntry))
            return null;

        var m = Regex.Match(capEntry.DisplayValue, @"(\d+(?:\.\d+)?)\s*[lL]");
        if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var liters))
        {
            int maxIdx = Math.Max(0, (int)Math.Round(liters) - 1);
            return maxIdx;
        }

        return null;
    }

    private static (double? min, double? max, bool allowDecimal, string hint) ResolveRange(
        string paramKey,
        string compositeKey,
        bool nonAdjustable,
        int? maxFuelIndexA,
        List<SetupFile> sameCarSetups)
    {
        if (nonAdjustable)
            return (null, null, false, "不可调");

        if (paramKey.Equals("Symmetric", StringComparison.OrdinalIgnoreCase)
            || paramKey.Equals("GearAutoUpShiftSetting", StringComparison.OrdinalIgnoreCase)
            || paramKey.Equals("GearAutoDownShiftSetting", StringComparison.OrdinalIgnoreCase))
        {
            return (0, 1, false, "0 ~ 1 (关/开)");
        }

        if (paramKey.Equals("VirtualEnergySetting", StringComparison.OrdinalIgnoreCase))
            return (0, 100, false, "0 ~ 100 (%)");

        if (paramKey.Equals("FuelSetting", StringComparison.OrdinalIgnoreCase))
        {
            return maxFuelIndexA.HasValue
                ? (0, maxFuelIndexA.Value, false, $"0 ~ {maxFuelIndexA.Value} (本车油箱)")
                : (0, 120, false, "≥ 0 (受油箱限制)");
        }

        if (paramKey.Equals("Downforce", StringComparison.OrdinalIgnoreCase))
            return (0.0, 1.0, true, "0.0 ~ 1.0");

        if (paramKey.Equals("NumPitstopsSetting", StringComparison.OrdinalIgnoreCase))
            return (0, 3, false, "0 ~ 3 次");

        if (paramKey.Equals("TractionControlMapSetting", StringComparison.OrdinalIgnoreCase)
            || paramKey.Equals("TCPowerCutMapSetting", StringComparison.OrdinalIgnoreCase)
            || paramKey.Equals("TCSlipAngleMapSetting", StringComparison.OrdinalIgnoreCase)
            || paramKey.Equals("AntilockBrakeSystemMapSetting", StringComparison.OrdinalIgnoreCase))
        {
            return (0, 12, false, "0 ~ 12 (常见电控)");
        }

        // Check observed values across same-car setups on disk
        if (sameCarSetups.Count > 1)
        {
            var observed = new List<int>();
            foreach (var s in sameCarSetups)
            {
                if (s.Entries.TryGetValue(compositeKey, out var e)
                    && int.TryParse(e.RawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv))
                {
                    observed.Add(iv);
                }
            }

            if (observed.Count > 0)
            {
                int obsMin = observed.Min();
                int obsMax = observed.Max();
                if (obsMin != obsMax)
                    return (0, null, false, $"≥ 0 (同车已见 {obsMin}~{obsMax})");
            }
        }

        return (0, null, false, "≥ 0 (随车型上限)");
    }

    /// <summary>
    /// Safely writes edited raw values back to a .svm file while preserving all original lines, headers, and comments.
    /// </summary>
    public static int SaveEditsToFile(
        string sourcePath,
        string targetPath,
        Dictionary<string, (string RawValue, string? NewLabel)> editsByCompositeKey)
    {
        var lines = File.ReadAllLines(sourcePath);
        string currentSection = "GENERAL";
        int updatedCount = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("//"))
                continue;

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length > 2)
            {
                currentSection = trimmed[1..^1].Trim();
                continue;
            }

            var eqIdx = trimmed.IndexOf('=');
            if (eqIdx <= 0)
                continue;

            var key = trimmed[..eqIdx].Trim();
            var compositeKey = $"{currentSection}::{key}";

            if (editsByCompositeKey.TryGetValue(compositeKey, out var edit))
            {
                var rhs = trimmed[(eqIdx + 1)..];
                var commentIdx = rhs.IndexOf("//", StringComparison.Ordinal);

                if (!string.IsNullOrWhiteSpace(edit.NewLabel))
                {
                    lines[i] = $"{key}={edit.RawValue}//{edit.NewLabel}";
                }
                else if (commentIdx >= 0)
                {
                    var oldComment = rhs[(commentIdx + 2)..].Trim();
                    var tagIdx = oldComment.IndexOf(" [已改]", StringComparison.Ordinal);
                    if (tagIdx >= 0)
                        oldComment = oldComment[..tagIdx].Trim();

                    lines[i] = $"{key}={edit.RawValue}//{oldComment} [已改]";
                }
                else
                {
                    lines[i] = $"{key}={edit.RawValue}";
                }
                updatedCount++;
            }
        }

        File.WriteAllLines(targetPath, lines);
        return updatedCount;
    }
}
