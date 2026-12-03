using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LMUGarage.Services;

public enum GarageTabId
{
    Basic = 0,
    Powertrain = 1,
    TiresAndBrakes = 2,
    Suspension = 3,
    Dampers = 4,
    ChassisAndAero = 5
}

public sealed class GuideParamItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public GarageTabId Tab { get; init; }
    public string SvmKey { get; init; } = string.Empty;
    public string NameCn { get; init; } = string.Empty;
    public string PlainTip { get; init; } = string.Empty;

    public string TabLabel => Tab switch
    {
        GarageTabId.Basic => "基础",
        GarageTabId.Powertrain => "动力总成",
        GarageTabId.TiresAndBrakes => "轮胎和刹车",
        GarageTabId.Suspension => "悬架",
        GarageTabId.Dampers => "避震器",
        GarageTabId.ChassisAndAero => "车架和空气动力",
        _ => "其他"
    };

    private string _liveValueText = string.Empty;
    public string LiveValueText
    {
        get => _liveValueText;
        set
        {
            if (_liveValueText == value) return;
            _liveValueText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasLiveValue));
        }
    }

    private string _originalValueText = string.Empty;
    public string OriginalValueText
    {
        get => _originalValueText;
        set
        {
            if (_originalValueText == value) return;
            _originalValueText = value;
            OnPropertyChanged();
        }
    }

    private string _liveRangeText = string.Empty;
    public string LiveRangeText
    {
        get => _liveRangeText;
        set
        {
            if (_liveRangeText == value) return;
            _liveRangeText = value;
            OnPropertyChanged();
        }
    }

    private bool _isHighlighted;
    public bool IsHighlighted
    {
        get => _isHighlighted;
        set
        {
            if (_isHighlighted == value) return;
            _isHighlighted = value;
            OnPropertyChanged();
        }
    }

    public bool HasLiveValue => !string.IsNullOrWhiteSpace(_liveValueText);

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Organizes LMU setup parameters into the exact 6 in-game Pit Garage tabs.
/// </summary>
public static class GarageGuideCatalog
{
    private static readonly (GarageTabId Tab, string SvmKey)[] CatalogLayout =
    [
        // 1. 基础
        (GarageTabId.Basic, "FuelSetting"),
        (GarageTabId.Basic, "VirtualEnergySetting"),
        (GarageTabId.Basic, "RearBrakeSetting"),
        (GarageTabId.Basic, "BrakeMigrationSetting"),
        (GarageTabId.Basic, "BrakePressureSetting"),
        (GarageTabId.Basic, "SteerLockSetting"),
        (GarageTabId.Basic, "TractionControlMapSetting"),
        (GarageTabId.Basic, "TCPowerCutMapSetting"),
        (GarageTabId.Basic, "TCSlipAngleMapSetting"),
        (GarageTabId.Basic, "AntilockBrakeSystemMapSetting"),
        (GarageTabId.Basic, "RWSetting"),

        // 2. 动力总成
        (GarageTabId.Powertrain, "EngineMixtureSetting"),
        (GarageTabId.Powertrain, "RegenerationMapSetting"),
        (GarageTabId.Powertrain, "ElectricMotorMapSetting"),
        (GarageTabId.Powertrain, "EngineBrakingMapSetting"),
        (GarageTabId.Powertrain, "RevLimitSetting"),
        (GarageTabId.Powertrain, "DiffPreloadSetting"),
        (GarageTabId.Powertrain, "DiffPowerSetting"),
        (GarageTabId.Powertrain, "DiffCoastSetting"),

        // 3. 轮胎和刹车
        (GarageTabId.TiresAndBrakes, "CompoundSetting"),
        (GarageTabId.TiresAndBrakes, "PressureSetting"),
        (GarageTabId.TiresAndBrakes, "CamberSetting"),
        (GarageTabId.TiresAndBrakes, "BrakeDiscSetting"),
        (GarageTabId.TiresAndBrakes, "BrakePadSetting"),
        (GarageTabId.TiresAndBrakes, "BrakeDuctSetting"),
        (GarageTabId.TiresAndBrakes, "BrakeDuctRearSetting"),

        // 4. 悬架
        (GarageTabId.Suspension, "FrontAntiSwaySetting"),
        (GarageTabId.Suspension, "RearAntiSwaySetting"),
        (GarageTabId.Suspension, "SpringSetting"),
        (GarageTabId.Suspension, "TenderSpringSetting"),
        (GarageTabId.Suspension, "RideHeightSetting"),
        (GarageTabId.Suspension, "PackerSetting"),
        (GarageTabId.Suspension, "FrontToeInSetting"),
        (GarageTabId.Suspension, "RearToeInSetting"),
        (GarageTabId.Suspension, "LeftCasterSetting"),
        (GarageTabId.Suspension, "Front3rdSpringSetting"),
        (GarageTabId.Suspension, "Rear3rdSpringSetting"),

        // 5. 避震器
        (GarageTabId.Dampers, "SlowBumpSetting"),
        (GarageTabId.Dampers, "FastBumpSetting"),
        (GarageTabId.Dampers, "SlowReboundSetting"),
        (GarageTabId.Dampers, "FastReboundSetting"),
        (GarageTabId.Dampers, "Front3rdPackerSetting"),
        (GarageTabId.Dampers, "Rear3rdPackerSetting"),

        // 6. 车架和空气动力
        (GarageTabId.ChassisAndAero, "FWSetting"),
        (GarageTabId.ChassisAndAero, "RWSetting"),
        (GarageTabId.ChassisAndAero, "FenderFlareSetting"),
        (GarageTabId.ChassisAndAero, "WaterRadiatorSetting"),
        (GarageTabId.ChassisAndAero, "OilRadiatorSetting"),
        (GarageTabId.ChassisAndAero, "Symmetric")
    ];

    public static List<GuideParamItem> CreateAllItems()
    {
        var list = new List<GuideParamItem>();
        foreach (var (tab, key) in CatalogLayout)
        {
            var meta = SvmDictionary.GetParamMeta(key);
            list.Add(new GuideParamItem
            {
                Tab = tab,
                SvmKey = key,
                NameCn = meta.NameCn,
                PlainTip = meta.PlainTip
            });
        }
        return list;
    }

    public static string GetTabLabel(GarageTabId tab) => tab switch
    {
        GarageTabId.Basic => "基础",
        GarageTabId.Powertrain => "动力总成",
        GarageTabId.TiresAndBrakes => "轮胎和刹车",
        GarageTabId.Suspension => "悬架",
        GarageTabId.Dampers => "避震器",
        GarageTabId.ChassisAndAero => "车架和空气动力",
        _ => "基础"
    };

    public static GarageTabId? MapSvmKeyToPrimaryTab(string svmKey)
    {
        // Specific overrides where a key appears in multiple tabs (e.g. RWSetting -> Aero)
        if (svmKey.Equals("RWSetting", StringComparison.OrdinalIgnoreCase))
            return GarageTabId.ChassisAndAero;

        foreach (var (tab, key) in CatalogLayout)
        {
            if (key.Equals(svmKey, StringComparison.OrdinalIgnoreCase))
                return tab;
        }
        return null;
    }

    public static GarageTabId? TryInferTabFromNavState(string navText)
    {
        if (string.IsNullOrWhiteSpace(navText))
            return null;

        var u = navText.ToUpperInvariant();

        // Check specific setup sub-tab tokens
        if (u.Contains("DAMPER") || u.Contains("SHOCK"))
            return GarageTabId.Dampers;
        if (u.Contains("SUSPENSION") || u.Contains("CHASSIS_SUSP"))
            return GarageTabId.Suspension;
        if (u.Contains("CHASSIS") || u.Contains("AERO") || u.Contains("WING"))
            return GarageTabId.ChassisAndAero;
        if (u.Contains("TIRE") || u.Contains("TYRE") || u.Contains("BRAKE") || u.Contains("WHEEL"))
            return GarageTabId.TiresAndBrakes;
        if (u.Contains("POWERTRAIN") || u.Contains("ENGINE") || u.Contains("DRIVETRAIN") || u.Contains("GEAR") || u.Contains("DIFF"))
            return GarageTabId.Powertrain;
        if (u.Contains("BASIC") || u.Contains("OVERVIEW") || u.Contains("GENERAL"))
            return GarageTabId.Basic;

        return null;
    }
}
