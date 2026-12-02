namespace LMUGarage.Services;

public sealed record SvmParamMeta(string NameCn, string PlainTip);

/// <summary>
/// LMU .svm 调校参数中文词典 + 新手大白话说明
/// </summary>
public static class SvmDictionary
{
    private static readonly Dictionary<string, string> SectionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GENERAL"] = "基础与油量 / 虚拟能量",
        ["LEFTFENDER"] = "左翼子板",
        ["RIGHTFENDER"] = "右翼子板",
        ["FRONTWING"] = "前翼（下压力）",
        ["REARWING"] = "尾翼（下压力）",
        ["BODYAERO"] = "车身空力与散热",
        ["SUSPENSION"] = "悬挂与几何",
        ["CONTROLS"] = "转向、刹车与电控",
        ["ENGINE"] = "引擎与混动模式",
        ["DRIVELINE"] = "传动与差速器",
        ["FRONTLEFT"] = "左前轮（胎压/倾角/避震）",
        ["FRONTRIGHT"] = "右前轮（胎压/倾角/避震）",
        ["REARLEFT"] = "左后轮（胎压/倾角/避震）",
        ["REARRIGHT"] = "右后轮（胎压/倾角/避震）",
        ["BASIC"] = "基础概览"
    };

    private static readonly Dictionary<string, SvmParamMeta> ParamMetaMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // GENERAL
        ["FuelSetting"] = new("燃油携带量", "带油越多车越重、圈速略慢，但能跑更久；排位赛尽量少带。"),
        ["FuelCapacitySetting"] = new("油箱容量 / 预估续航", "当前油量预计可跑圈数，正赛记得留 1 圈安全余量。"),
        ["VirtualEnergySetting"] = new("虚拟能量 (VE)", "LMU 专属能量限制！哪怕油箱有油，VE 耗光也会受罚，需和油量一起算。"),
        ["Symmetric"] = new("左右对称调校", "开启后左右两侧参数同步变化，除椭圆赛道外一般保持开启。"),
        ["WedgeSetting"] = new("楔形配重", "调整对角线配重，WEC 常规赛道一般不可调。"),
        ["NumPitstopsSetting"] = new("预设进站次数", "赛前策略预设的进站次数。"),

        // AERO
        ["FWSetting"] = new("前翼角度", "调大：前轮抓地更强、入弯更灵，但直线极速略降且尾部可能更滑。"),
        ["RWSetting"] = new("尾翼角度", "调大：高速弯更稳、不易甩尾，但大直道极速变慢（如蒙扎通常调低）。"),
        ["WaterRadiatorSetting"] = new("水箱散热口", "开大：降温快但风阻大；关小：直线更快，注意别让引擎过热。"),
        ["OilRadiatorSetting"] = new("机油散热口", "控制机油温度，天气热或长距离耐力赛建议开大些。"),
        ["BrakeDuctSetting"] = new("前刹车散热口", "调大降温快、适合重刹赛道；调小可让刹车更快升温且降低风阻。"),
        ["BrakeDuctRearSetting"] = new("后刹车散热口", "控制后刹车温度，防止后刹车过热锁死或过冷没制动力。"),
        ["FenderFlareSetting"] = new("翼子板套件", "影响车头气流与下压力平衡。"),

        // SUSPENSION
        ["FrontAntiSwaySetting"] = new("前防倾杆 (ARB)", "调硬：车头响应快，但容易推头（转向不足）；调软：车头更听话。"),
        ["RearAntiSwaySetting"] = new("后防倾杆 (ARB)", "调硬：车尾更活泼、容易甩尾；调软：出弯更稳、抓地更好。"),
        ["FrontToeInSetting"] = new("前轮前束 (Toe)", "负值（外八）入弯更灵敏但直道略飘、费胎；接近 0 直线更快更稳。"),
        ["RearToeInSetting"] = new("后轮前束 (Toe)", "正值（内八）越大出弯车尾越稳，但会增加直线阻力并加剧轮胎发热。"),
        ["LeftCasterSetting"] = new("左主销后倾角", "越大直线回正感越强、打方向时倾角增益更大，方向盘也更重。"),
        ["RightCasterSetting"] = new("右主销后倾角", "同左主销后倾角，一般保持左右一致。"),
        ["Front3rdSpringSetting"] = new("前第三弹簧", "主要控制高速下压力压低车头时的支撑力，不影响左右侧倾。"),
        ["Rear3rdSpringSetting"] = new("后第三弹簧", "控制高速直道车尾下沉量，稳定底盘空力高度。"),
        ["Front3rdPackerSetting"] = new("前第三避震垫片", "限制前悬挂最大压缩行程，防止高速触底失控。"),
        ["Rear3rdPackerSetting"] = new("后第三避震垫片", "限制后悬挂最大压缩行程，保护车尾空力稳定。"),

        // CONTROLS
        ["SteerLockSetting"] = new("最大转向角", "决定方向盘打满时前轮转多少度；调大更灵敏，发卡弯更好拐。"),
        ["RearBrakeSetting"] = new("刹车平衡 (前:后)", "前比越大：重刹越稳但易锁前轮、易推头；后比越大：入弯灵活但易甩尾。"),
        ["BrakeMigrationSetting"] = new("刹车动态迁移", "重刹时自动把更多制动力往前移，松刹车时回移，减少入弯甩尾。"),
        ["BrakePressureSetting"] = new("最大刹车压力", "刹车踩满时的最大力度；如果经常抱死，可以适当调低到 85%~95%。"),
        ["TractionControlMapSetting"] = new("TC 牵引力控制", "防出弯打滑！数字越大介入越强越稳，但过大会拖慢出弯加速。"),
        ["TCPowerCutMapSetting"] = new("TC 动力切断", "打滑时削减引擎动力的力度，越大越保守安全。"),
        ["TCSlipAngleMapSetting"] = new("TC 允许滑移角", "允许车尾轻微横滑的幅度，调大更自由、调小更防甩尾。"),
        ["AntilockBrakeSystemMapSetting"] = new("ABS 防抱死等级", "数字越大越不容易抱死，部分等级带转向不足/过度倾向标注。"),

        // ENGINE
        ["EngineMixtureSetting"] = new("引擎混合气模式", "比赛模式动力最强，省油模式可延长续航用于耐力赛省油。"),
        ["RegenerationMapSetting"] = new("动能回收等级", "混动车刹车时回收电量的强度，调高也会增加后轮拖拽感。"),
        ["ElectricMotorMapSetting"] = new("电机输出模式", "控制混动电机的动力释放策略。"),
        ["EngineBrakingMapSetting"] = new("引擎制动", "松油门时发动机的拖拽减速感；太强容易让车尾在降档时不安分。"),
        ["RevLimitSetting"] = new("转速上限", "发动机最高允许转速。"),

        // DRIVELINE
        ["DiffPreloadSetting"] = new("差速器预载 (Preload)", "调高：高速/收油过弯更稳，但低速弯可能有点推头；调低：入弯更灵活。"),
        ["DiffPowerSetting"] = new("加速差速锁止", "踩油门出弯时的锁止率；越高出弯越冲但也越容易甩尾。"),
        ["DiffCoastSetting"] = new("减速差速锁止", "松油门入弯时的锁止率；越高入弯越稳，越低车头越容易扎进弯心。"),
        ["RearSplitSetting"] = new("驱动形式", "后驱 (RWD) 或四驱扭矩分配。"),

        // WHEEL CORNERS
        ["CamberSetting"] = new("车轮倾角 (Camber)", "负值越大过弯贴地面积越好，但太大会让轮胎内侧过热、直线刹车变弱。"),
        ["PressureSetting"] = new("冷胎胎压", "LMU 中通常偏低胎压抓地更好；跑热后注意看胎压和胎温是否均匀。"),
        ["PackerSetting"] = new("避震限位垫片", "防止悬挂压到底，调太厚会让压路肩时弹跳剧烈。"),
        ["SpringSetting"] = new("弹簧硬度", "调硬：车身响应更干脆，但过颠簸和路肩容易跳；调软：更吃路肩、抓地柔和。"),
        ["TenderSpringSetting"] = new("辅助小弹簧", "悬挂伸展时保持主弹簧贴合，改善低速贴地性。"),
        ["RideHeightSetting"] = new("离地高度 (车高)", "越低重心越低、下压力通常越好，但太低会蹭底盘拖慢极速甚至失控。"),
        ["SlowBumpSetting"] = new("慢速压缩阻尼", "控制刹车点头和过弯侧倾的快慢，影响车身重心转移手感。"),
        ["FastBumpSetting"] = new("快速压缩阻尼", "控制压路肩、过颠簸时的吸收能力；压路肩弹跳时可适当调软。"),
        ["SlowReboundSetting"] = new("慢速回弹阻尼", "控制松刹车、出弯时车身回弹的速度，影响出弯牵引力。"),
        ["FastReboundSetting"] = new("快速回弹阻尼", "压完路肩后轮胎迅速贴回地面的速度，太硬会感觉抓地断续。"),
        ["BrakeDiscSetting"] = new("刹车盘厚度", "更厚的刹车盘耐高温、适合长耐力赛；更薄的更轻、升温更快。"),
        ["BrakePadSetting"] = new("刹车片配方", "不同配方决定制动脚感、最佳工作温度区间和磨损速度。"),
        ["CompoundSetting"] = new("轮胎配方", "软胎抓地最强但磨损快，中性/硬胎更耐用，雨天务必换雨胎。"),

        // BASIC
        ["Downforce"] = new("整体下压力倾向", "数值越大越偏向高下压力（弯道快、直道慢）。")
    };

    private static readonly Dictionary<string, string> TrackNamesCn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Monza"] = "蒙扎 (Monza)",
        ["Spa"] = "斯帕 (Spa)",
        ["Lemans"] = "勒芒 (Le Mans)",
        ["Bahrain"] = "巴林 (Bahrain)",
        ["Fuji"] = "富士 (Fuji)",
        ["Imola"] = "伊莫拉 (Imola)",
        ["Interlagos"] = "英特拉格斯 (Interlagos)",
        ["Portimao"] = "波尔蒂芒 (Portimao)",
        ["Qatar"] = "卡塔尔 (Qatar)",
        ["Sebring"] = "赛百灵 (Sebring)",
        ["Silverstone"] = "银石 (Silverstone)",
        ["Circuit Of The Americas"] = "美洲赛道 (COTA)",
        ["Circuit De Barcelona"] = "巴塞罗那 (Barcelona)",
        ["Paulricard"] = "保罗·里卡德 (Paul Ricard)",
        ["Daytonarc"] = "代托纳 (Daytona)",
        ["Lagunaseca"] = "拉古纳塞卡 (Laguna Seca)",
        ["Longbeach"] = "长滩 (Long Beach)",
        ["Road Atlanta"] = "亚特兰大公路 (Road Atlanta)"
    };

    public static string GetSectionNameCn(string section)
    {
        return SectionNames.TryGetValue(section, out var cn) ? cn : section;
    }

    public static SvmParamMeta GetParamMeta(string paramKey)
    {
        if (ParamMetaMap.TryGetValue(paramKey, out var meta))
            return meta;

        // Clean fallback name
        var clean = paramKey.EndsWith("Setting", StringComparison.OrdinalIgnoreCase)
            ? paramKey[..^7]
            : paramKey;
        return new SvmParamMeta(clean, "该参数为车辆细分项，建议对照两套调校的数值变化理解。");
    }

    public static string GetTrackNameCn(string folderOrName)
    {
        if (string.IsNullOrWhiteSpace(folderOrName))
            return "未知赛道";

        if (TrackNamesCn.TryGetValue(folderOrName.Trim(), out var cn))
            return cn;

        foreach (var kv in TrackNamesCn)
        {
            if (folderOrName.Contains(kv.Key, StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }

        return folderOrName;
    }

    public static bool IsNonAdjustableValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return true;

        var v = value.Trim();
        return v.Equals("N/A", StringComparison.OrdinalIgnoreCase)
            || v.Equals("Non-adjustable", StringComparison.OrdinalIgnoreCase)
            || v.Equals("Fixed", StringComparison.OrdinalIgnoreCase)
            || v.Equals("无", StringComparison.OrdinalIgnoreCase)
            || v.Equals("已拆卸", StringComparison.OrdinalIgnoreCase);
    }
}
