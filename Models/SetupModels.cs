using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LMUGarage.Models;

public sealed class SetupFile
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string TrackFolder { get; set; } = string.Empty;
    public string TrackDisplayName { get; set; } = string.Empty;
    public string VehicleClass { get; set; } = string.Empty;
    public DateTime LastModified { get; set; }
    public string Tag { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public bool IsTempModFile { get; set; }

    public string FriendlyCarName => FormatFriendlyCarName(VehicleClass);
    public string NormalizedCarKey => NormalizeCarTokens(VehicleClass);

    /// <summary>
    /// Key = "SECTION::ParamKey"
    /// </summary>
    public Dictionary<string, SetupEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string DisplayTitle => string.IsNullOrWhiteSpace(Tag)
        ? $"{FileName} ({TrackDisplayName})"
        : $"[{Tag}] {FileName} ({TrackDisplayName})";

    public static string FormatFriendlyCarName(string rawVehicleClass)
    {
        if (string.IsNullOrWhiteSpace(rawVehicleClass))
            return "未知车型";

        var tokens = rawVehicleClass.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        var modelParts = tokens
            .Where(t => !t.StartsWith("WEC", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("2023", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("2024", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("2025", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("2026", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("GT3", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("GTE", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("LMP2", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("Hyper", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("Hypercar", StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Replace('_', ' '))
            .ToList();

        var carClass = tokens.FirstOrDefault(t =>
            t.Equals("GT3", StringComparison.OrdinalIgnoreCase)
            || t.Equals("GTE", StringComparison.OrdinalIgnoreCase)
            || t.Equals("LMP2", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Hyper", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Hypercar", StringComparison.OrdinalIgnoreCase));

        var modelName = modelParts.Count > 0 ? string.Join(" ", modelParts) : rawVehicleClass.Replace('_', ' ');
        return string.IsNullOrWhiteSpace(carClass) ? modelName : $"{modelName} ({carClass})";
    }

    public static string NormalizeCarTokens(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return string.Empty;

        var tokens = rawText.Split([' ', ',', '_'], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !t.StartsWith("WEC", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("2023", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("2024", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("2025", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("2026", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("GT3", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("GTE", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("LMP2", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("Hyper", StringComparison.OrdinalIgnoreCase)
                        && !t.Equals("Hypercar", StringComparison.OrdinalIgnoreCase));

        return new string(string.Concat(tokens).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    }
}

public sealed class SetupEntry
{
    public string Section { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string RawValue { get; set; } = string.Empty;
    public string DisplayValue { get; set; } = string.Empty;

    public string EffectiveValue => string.IsNullOrWhiteSpace(DisplayValue) ? RawValue : DisplayValue;
}

public sealed class SetupOptionItem
{
    public int Index { get; set; }
    public string Label { get; set; } = string.Empty;
    public string DisplayText => string.IsNullOrWhiteSpace(Label)
        ? $"档位 {Index}"
        : $"{Index} — {Label}";
}

public sealed class ParamRangeSpec
{
    public int MinIndex { get; set; }
    public int MaxIndex { get; set; }
    public List<SetupOptionItem> Options { get; set; } = new();
}

public sealed class CarSetupRangeProfile
{
    public string VehicleClass { get; set; } = string.Empty;
    public string CarDisplayName { get; set; } = string.Empty;
    public DateTime SyncedAt { get; set; }
    /// <summary>
    /// Key = "SECTION::ParamKey" or "ParamKey"
    /// </summary>
    public Dictionary<string, ParamRangeSpec> Parameters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class SetupComparisonRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string CompositeKey => $"{SectionKey}::{ParamKey}";
    public string SectionKey { get; set; } = string.Empty;
    public string SectionCn { get; set; } = string.Empty;
    public string ParamKey { get; set; } = string.Empty;
    public string ParamNameCn { get; set; } = string.Empty;

    public string OriginalRawValueA { get; set; } = string.Empty;
    public string OriginalDisplayValueA { get; set; } = string.Empty;
    public string RawValueB { get; set; } = string.Empty;
    public bool HasEntryA { get; set; }
    public bool HasEntryB { get; set; }

    public List<SetupOptionItem> AvailableOptions { get; set; } = new();
    public bool HasExactOptions => AvailableOptions.Count > 0;

    private string _rawValueA = string.Empty;
    public string RawValueA
    {
        get => _rawValueA;
        set
        {
            var trimmed = value?.Trim() ?? string.Empty;
            if (_rawValueA == trimmed) return;
            _rawValueA = trimmed;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedOption));
            OnPropertyChanged(nameof(IsModified));
            OnPropertyChanged(nameof(ValueA));
            OnPropertyChanged(nameof(IsDifferent));
            OnPropertyChanged(nameof(DiffBadge));
        }
    }

    public SetupOptionItem? SelectedOption
    {
        get
        {
            if (AvailableOptions.Count == 0) return null;
            if (int.TryParse(_rawValueA, out var idx))
                return AvailableOptions.FirstOrDefault(o => o.Index == idx);
            return null;
        }
        set
        {
            if (value == null) return;
            RawValueA = value.Index.ToString();
        }
    }

    public string ValueA
    {
        get
        {
            if (!IsModified)
                return OriginalDisplayValueA;

            var matched = SelectedOption;
            if (matched != null && !string.IsNullOrWhiteSpace(matched.Label))
                return $"已改→ {matched.Label}（原: {OriginalDisplayValueA}）";

            return $"已改→ 档位 {RawValueA}（原: {OriginalDisplayValueA}）";
        }
    }

    public string ValueB { get; set; } = string.Empty;

    public bool IsModified => HasEntryA && !string.Equals(_rawValueA, OriginalRawValueA, StringComparison.OrdinalIgnoreCase);

    public bool IsDifferent
    {
        get
        {
            if (!HasEntryA && !HasEntryB) return false;
            if (!HasEntryB) return false;
            if (!HasEntryA) return true;
            return !string.Equals(_rawValueA, RawValueB, StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool IsNonAdjustable { get; set; }
    public string PlainTip { get; set; } = string.Empty;

    public double? MinAllowed { get; set; }
    public double? MaxAllowed { get; set; }
    public bool AllowDecimal { get; set; }
    public string RangeHint { get; set; } = "≥ 0 (随车型上限)";
    public string RangeTooltip { get; set; } = string.Empty;

    public string DiffBadge => IsModified ? "已改*" : (IsDifferent ? "不同" : "相同");

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
