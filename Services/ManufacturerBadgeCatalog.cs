using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LMUGarage.Services;

/// <summary>
/// Generates crisp, cached vector brand badges (DrawingImage) for LMU manufacturers.
/// Also supports optional user overrides in %LocalAppData%\LMUGarage\BrandIcons\<brand>.png.
/// </summary>
public static class ManufacturerBadgeCatalog
{
    private static readonly ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static string CustomIconsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LMUGarage", "BrandIcons");

    public static ImageSource GetIcon(string? carName)
    {
        string brandKey = DetectBrandKey(carName);
        return Cache.GetOrAdd(brandKey, LoadOrBuildBadgeImage);
    }

    private static ImageSource LoadOrBuildBadgeImage(string brandKey)
    {
        string lowerKey = brandKey.ToLowerInvariant();

        // 1. Allow user-supplied custom PNG/JPG override in %LocalAppData%\LMUGarage\BrandIcons\<brand>.png
        try
        {
            if (Directory.Exists(CustomIconsDirectory))
            {
                foreach (var ext in new[] { ".png", ".jpg", ".jpeg" })
                {
                    var path = Path.Combine(CustomIconsDirectory, lowerKey + ext);
                    if (File.Exists(path))
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.UriSource = new Uri(path, UriKind.Absolute);
                        bmp.DecodePixelWidth = 48;
                        bmp.EndInit();
                        bmp.Freeze();
                        return bmp;
                    }
                }
            }
        }
        catch
        {
            // Fall through to embedded HD asset
        }

        // 2. Load built-in HD transparent PNG resource from Assets/Brands/<brand>.png
        try
        {
            var packUri = new Uri($"pack://application:,,,/Assets/Brands/{lowerKey}.png", UriKind.Absolute);
            if (Application.GetResourceStream(packUri) != null)
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = packUri;
                bmp.DecodePixelWidth = 48;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
        }
        catch
        {
            // Fall back to built-in vector badge
        }

        // 3. Fallback crisp vector badge (e.g., Oreca, Vanwall, Default)
        return BuildBadgeImage(brandKey);
    }

    public static string DetectBrandKey(string? carName)
    {
        if (string.IsNullOrWhiteSpace(carName))
            return "DEFAULT";

        string lower = carName.ToLowerInvariant();
        // 1. Direct manufacturer & model keywords (highest priority, covers REST carType/vehicleFilename too)
        if (lower.Contains("mercedes") || lower.Contains("amg")) return "MERCEDES";
        if (lower.Contains("ferrari") || lower.Contains("499p") || lower.Contains("296") || lower.Contains("488")) return "FERRARI";
        if (lower.Contains("mclaren") || lower.Contains("720s")) return "MCLAREN";
        if (lower.Contains("porsche") || lower.Contains("963") || lower.Contains("911") || lower.Contains("gt3 r") || lower.Contains("rsr")) return "PORSCHE";
        if (lower.Contains("bmw") || lower.Contains("m4") || lower.Contains("m hybrid")) return "BMW";
        if (lower.Contains("aston") || lower.Contains("vantage") || lower.Contains("valkyrie") || lower.Contains("amr")) return "ASTON";
        if (lower.Contains("corvette") || lower.Contains("z06") || lower.Contains("c8.r")) return "CORVETTE";
        if (lower.Contains("ford") || lower.Contains("mustang")) return "FORD";
        if (lower.Contains("lamborghini") || lower.Contains("huracan") || lower.Contains("sc63")) return "LAMBORGHINI";
        if (lower.Contains("lexus") || lower.Contains("rc f") || lower.Contains("rcf")) return "LEXUS";
        if (lower.Contains("toyota") || lower.Contains("gr010")) return "TOYOTA";
        if (lower.Contains("cadillac") || lower.Contains("v-series")) return "CADILLAC";
        if (lower.Contains("peugeot") || lower.Contains("9x8")) return "PEUGEOT";
        if (lower.Contains("alpine") || lower.Contains("a424")) return "ALPINE";
        if (lower.Contains("isotta") || lower.Contains("tipo6")) return "ISOTTA";
        if (lower.Contains("glickenhaus") || lower.Contains("scg")) return "GLICKENHAUS";
        if (lower.Contains("vanwall")) return "VANWALL";
        if (lower.Contains("oreca") || lower.Contains("07")) return "ORECA";
        if (lower.Contains("ligier")) return "LIGIER";

        // 2. WEC / LMU team-name fallback (shared memory mVehicleName often contains team name instead of make)
        if (lower.Contains("united autosports") || lower.Contains("inception")) return "MCLAREN";
        if (lower.Contains("manthey") || lower.Contains("purerxcing") || lower.Contains("proton") || lower.Contains("penske") || lower.Contains("jota") || lower.Contains("project 1") || lower.Contains("dempsey") || lower.Contains("gr racing")) return "PORSCHE";
        if (lower.Contains("af corse") || lower.Contains("vista") || lower.Contains("kessel") || lower.Contains("richard mille") || lower.Contains("spirit of race")) return "FERRARI";
        if (lower.Contains("wrt")) return "BMW";
        if (lower.Contains("tf sport")) return "CORVETTE";
        if (lower.Contains("heart of racing") || lower.Contains("d'station") || lower.Contains("dstation") || lower.Contains("racing spirit") || lower.Contains("ort by tf") || lower.Contains("northwest")) return "ASTON";
        if (lower.Contains("akkodis") || lower.Contains("asp team")) return "LEXUS";
        if (lower.Contains("iron lynx")) return "MERCEDES";
        if (lower.Contains("iron dames")) return "PORSCHE";
        if (lower.Contains("prema") || lower.Contains("inter europol") || lower.Contains("vector sport") || lower.Contains("cool racing") || lower.Contains("ao by tf") || lower.Contains("algarve") || lower.Contains("duqueine") || lower.Contains("idac") || lower.Contains("idec") || lower.Contains("panis") || lower.Contains("dkr") || lower.Contains("nielsen")) return "ORECA";
        if (lower.Contains("action express") || lower.Contains("whelen") || lower.Contains("ganassi")) return "CADILLAC";
        if (lower.Contains("gazoo")) return "TOYOTA";
        if (lower.Contains("totalenergies")) return "PEUGEOT";
        if (lower.Contains("signatech")) return "ALPINE";
        return "DEFAULT";
    }

    private static ImageSource BuildBadgeImage(string brandKey)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            switch (brandKey)
            {
                case "MERCEDES":
                    DrawCircleBadge(dc, "#111827", "#CBD5E1");
                    DrawStar3(dc, "#F8FAFC");
                    break;
                case "BMW":
                    DrawCircleBadge(dc, "#0F172A", "#94A3B8");
                    DrawBmwQuarters(dc);
                    break;
                case "FERRARI":
                    DrawShieldBadge(dc, "#FACC15", "#CA8A04", topStripeHex: "#16A34A", topStripeHex2: "#DC2626");
                    DrawLetter(dc, "F", "#111827", 10.5, yOffset: 1.0);
                    break;
                case "MCLAREN":
                    DrawRoundRectBadge(dc, "#F97316", "#EA580C");
                    DrawMcLarenSwoosh(dc, "#FFFFFF");
                    break;
                case "PORSCHE":
                    DrawShieldBadge(dc, "#EAB308", "#92400E", topStripeHex: "#DC2626", topStripeHex2: "#111827");
                    DrawLetter(dc, "P", "#111827", 10.5, yOffset: 1.0);
                    break;
                case "ASTON":
                    DrawRoundRectBadge(dc, "#065F46", "#34D399");
                    DrawWingBar(dc, "#ECFDF5");
                    DrawLetter(dc, "AM", "#FFFFFF", 7.8, yOffset: 0.5);
                    break;
                case "CORVETTE":
                    DrawRoundRectBadge(dc, "#18181B", "#EF4444");
                    DrawLetter(dc, "C", "#F87171", 11.0);
                    break;
                case "FORD":
                    DrawOvalBadge(dc, "#1D4ED8", "#93C5FD");
                    DrawLetter(dc, "F", "#FFFFFF", 10.5);
                    break;
                case "LAMBORGHINI":
                    DrawShieldBadge(dc, "#18181B", "#F59E0B");
                    DrawLetter(dc, "L", "#FBBF24", 10.5);
                    break;
                case "LEXUS":
                    DrawCircleBadge(dc, "#1F2937", "#E2E8F0");
                    DrawLetter(dc, "L", "#F8FAFC", 10.5);
                    break;
                case "TOYOTA":
                    DrawOvalBadge(dc, "#DC2626", "#FCA5A5");
                    DrawLetter(dc, "T", "#FFFFFF", 10.5);
                    break;
                case "CADILLAC":
                    DrawCadillacCrest(dc);
                    break;
                case "PEUGEOT":
                    DrawShieldBadge(dc, "#1E3A8A", "#93C5FD");
                    DrawLetter(dc, "P", "#F8FAFC", 10.5);
                    break;
                case "ALPINE":
                    DrawRoundRectBadge(dc, "#0284C7", "#38BDF8");
                    DrawLetter(dc, "A", "#FFFFFF", 10.8);
                    break;
                case "ISOTTA":
                    DrawShieldBadge(dc, "#991B1B", "#FDE68A");
                    DrawLetter(dc, "IF", "#FFFFFF", 8.2);
                    break;
                case "GLICKENHAUS":
                    DrawRoundRectBadge(dc, "#B91C1C", "#FCA5A5");
                    DrawLetter(dc, "G", "#FFFFFF", 10.5);
                    break;
                case "VANWALL":
                    DrawRoundRectBadge(dc, "#14532D", "#86EFAC");
                    DrawLetter(dc, "V", "#FDE047", 10.5);
                    break;
                case "ORECA":
                    DrawRoundRectBadge(dc, "#1D4ED8", "#F87171");
                    DrawLetter(dc, "O", "#FFFFFF", 10.5);
                    break;
                case "LIGIER":
                    DrawRoundRectBadge(dc, "#0369A1", "#7DD3FC");
                    DrawLetter(dc, "LG", "#FFFFFF", 8.0);
                    break;
                default:
                    DrawRoundRectBadge(dc, "#334155", "#64748B");
                    DrawLetter(dc, "LM", "#E2E8F0", 7.8);
                    break;
            }
        }

        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }

    private static SolidColorBrush BrushOf(string hex)
        => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private static void DrawCircleBadge(DrawingContext dc, string fillHex, string borderHex)
    {
        dc.DrawEllipse(BrushOf(fillHex), new Pen(BrushOf(borderHex), 1.3), new Point(9, 9), 8, 8);
    }

    private static void DrawOvalBadge(DrawingContext dc, string fillHex, string borderHex)
    {
        dc.DrawEllipse(BrushOf(fillHex), new Pen(BrushOf(borderHex), 1.2), new Point(9, 9), 8.2, 6.4);
    }

    private static void DrawRoundRectBadge(DrawingContext dc, string fillHex, string borderHex)
    {
        dc.DrawRoundedRectangle(BrushOf(fillHex), new Pen(BrushOf(borderHex), 1.2), new Rect(1, 1, 16, 16), 4, 4);
    }

    private static void DrawShieldBadge(DrawingContext dc, string fillHex, string borderHex, string? topStripeHex = null, string? topStripeHex2 = null)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(2, 2), true, true);
            ctx.LineTo(new Point(16, 2), true, false);
            ctx.LineTo(new Point(16, 10.5), true, false);
            ctx.QuadraticBezierTo(new Point(16, 15.2), new Point(9, 17.2), true, false);
            ctx.QuadraticBezierTo(new Point(2, 15.2), new Point(2, 10.5), true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(BrushOf(fillHex), new Pen(BrushOf(borderHex), 1.2), geo);

        if (!string.IsNullOrEmpty(topStripeHex))
            dc.DrawRectangle(BrushOf(topStripeHex), null, new Rect(3, 3, 6, 2.2));
        if (!string.IsNullOrEmpty(topStripeHex2))
            dc.DrawRectangle(BrushOf(topStripeHex2), null, new Rect(9, 3, 6, 2.2));
    }

    private static void DrawStar3(DrawingContext dc, string colorHex)
    {
        var pen = new Pen(BrushOf(colorHex), 1.55) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var center = new Point(9, 9);
        dc.DrawLine(pen, center, new Point(9, 2.6));
        dc.DrawLine(pen, center, new Point(3.5, 12.6));
        dc.DrawLine(pen, center, new Point(14.5, 12.6));
    }

    private static void DrawBmwQuarters(DrawingContext dc)
    {
        dc.DrawEllipse(BrushOf("#FFFFFF"), null, new Point(9, 9), 5.6, 5.6);
        // Top-left & bottom-right blue quadrants
        var q1 = new StreamGeometry();
        using (var ctx = q1.Open())
        {
            ctx.BeginFigure(new Point(9, 9), true, true);
            ctx.LineTo(new Point(9, 3.4), true, false);
            ctx.ArcTo(new Point(3.4, 9), new Size(5.6, 5.6), 0, false, SweepDirection.Counterclockwise, true, false);
        }
        q1.Freeze();

        var q2 = new StreamGeometry();
        using (var ctx = q2.Open())
        {
            ctx.BeginFigure(new Point(9, 9), true, true);
            ctx.LineTo(new Point(14.6, 9), true, false);
            ctx.ArcTo(new Point(9, 14.6), new Size(5.6, 5.6), 0, false, SweepDirection.Clockwise, true, false);
        }
        q2.Freeze();

        var blue = BrushOf("#0284C7");
        dc.DrawGeometry(blue, null, q1);
        dc.DrawGeometry(blue, null, q2);
    }

    private static void DrawMcLarenSwoosh(DrawingContext dc, string colorHex)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(3.2, 11.2), true, true);
            ctx.QuadraticBezierTo(new Point(9.5, 4.5), new Point(15.2, 6.2), true, false);
            ctx.QuadraticBezierTo(new Point(12.2, 9.2), new Point(11.6, 12.6), true, false);
            ctx.QuadraticBezierTo(new Point(9.8, 9.5), new Point(3.2, 11.2), true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(BrushOf(colorHex), null, geo);
    }

    private static void DrawWingBar(DrawingContext dc, string colorHex)
    {
        var pen = new Pen(BrushOf(colorHex), 1.0);
        dc.DrawLine(pen, new Point(2.8, 4.2), new Point(15.2, 4.2));
    }

    private static void DrawCadillacCrest(DrawingContext dc)
    {
        // Wide winged Cadillac crest silhouette matching modern monochrome emblem
        var outer = new StreamGeometry();
        using (var ctx = outer.Open())
        {
            ctx.BeginFigure(new Point(0.8, 4.4), true, true);
            ctx.LineTo(new Point(17.2, 4.4), true, false);
            ctx.LineTo(new Point(15.2, 11.4), true, false);
            ctx.QuadraticBezierTo(new Point(12.6, 13.0), new Point(9.0, 14.0), true, false);
            ctx.QuadraticBezierTo(new Point(5.4, 13.0), new Point(2.8, 11.4), true, false);
        }
        outer.Freeze();

        var inner = new StreamGeometry();
        using (var ctx = inner.Open())
        {
            ctx.BeginFigure(new Point(2.2, 5.4), true, true);
            ctx.LineTo(new Point(15.8, 5.4), true, false);
            ctx.LineTo(new Point(14.1, 10.7), true, false);
            ctx.QuadraticBezierTo(new Point(11.8, 12.0), new Point(9.0, 12.9), true, false);
            ctx.QuadraticBezierTo(new Point(6.2, 12.0), new Point(3.9, 10.7), true, false);
        }
        inner.Freeze();

        // Outer metallic chrome border + dark interior
        dc.DrawGeometry(BrushOf("#0B0F19"), new Pen(BrushOf("#E2E8F0"), 1.25), outer);

        // Clip internal Mondrian-style staggered crest blocks to the inner crest shape
        dc.PushClip(inner);
        dc.DrawRectangle(BrushOf("#F8FAFC"), null, new Rect(2.0, 5.2, 14.0, 8.0));

        // Signature Cadillac staggered dark/silver horizontal blocks
        var dark = BrushOf("#0F172A");
        var mid = BrushOf("#64748B");
        var gridPen = new Pen(BrushOf("#1E293B"), 0.65);

        // Row 1 (top)
        dc.DrawRectangle(dark, null, new Rect(2.2, 5.4, 4.4, 2.3));
        dc.DrawRectangle(mid, null, new Rect(6.6, 5.4, 2.4, 2.3));
        dc.DrawRectangle(dark, null, new Rect(11.4, 5.4, 4.4, 2.3));

        // Row 2 (middle)
        dc.DrawRectangle(mid, null, new Rect(2.8, 7.7, 3.8, 2.3));
        dc.DrawRectangle(dark, null, new Rect(6.6, 7.7, 4.8, 2.3));
        dc.DrawRectangle(mid, null, new Rect(11.4, 7.7, 3.8, 2.3));

        // Row 3 (bottom)
        dc.DrawRectangle(dark, null, new Rect(3.5, 10.0, 3.1, 2.9));
        dc.DrawRectangle(dark, null, new Rect(9.0, 10.0, 5.4, 2.9));

        // Crisp internal grid divider lines
        dc.DrawLine(gridPen, new Point(2.0, 7.7), new Point(16.0, 7.7));
        dc.DrawLine(gridPen, new Point(2.0, 10.0), new Point(16.0, 10.0));
        dc.DrawLine(gridPen, new Point(6.6, 5.2), new Point(6.6, 13.0));
        dc.DrawLine(gridPen, new Point(9.0, 5.2), new Point(9.0, 13.0));
        dc.DrawLine(gridPen, new Point(11.4, 5.2), new Point(11.4, 13.0));
        dc.Pop();

        // Subtle inner rim highlight
        dc.DrawGeometry(null, new Pen(BrushOf("#94A3B8"), 0.55), inner);
    }

    private static void DrawLetter(DrawingContext dc, string text, string colorHex, double fontSize, double yOffset = 0)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.ExtraBold, FontStretches.Normal),
            fontSize,
            BrushOf(colorHex),
            1.0);

        double x = (18.0 - ft.Width) / 2.0;
        double y = (18.0 - ft.Height) / 2.0 + yOffset;
        dc.DrawText(ft, new Point(x, y));
    }

    public static void RenderPreviewSheet(string outputPath)
    {
        var brands = new (string Key, string Label)[]
        {
            ("Mercedes-AMG", "Mercedes-AMG"),
            ("Ferrari", "Ferrari"),
            ("McLaren", "McLaren"),
            ("Porsche", "Porsche"),
            ("BMW", "BMW"),
            ("Aston Martin", "Aston Martin"),
            ("Corvette", "Corvette"),
            ("Ford Mustang", "Ford Mustang"),
            ("Lamborghini", "Lamborghini"),
            ("Lexus", "Lexus"),
            ("Toyota", "Toyota"),
            ("Cadillac", "Cadillac"),
            ("Peugeot", "Peugeot"),
            ("Alpine", "Alpine"),
            ("Isotta Fraschini", "Isotta Fraschini"),
            ("Glickenhaus", "Glickenhaus"),
            ("Vanwall", "Vanwall"),
            ("Oreca", "Oreca (LMP2)"),
            ("Ligier", "Ligier"),
            ("Other", "Default / Other")
        };

        int cols = 4;
        int rows = (int)Math.Ceiling(brands.Length / (double)cols);
        int cellW = 240;
        int cellH = 74;
        int pad = 20;
        int headerH = 44;
        int width = pad * 2 + cols * cellW;
        int height = pad * 2 + headerH + rows * cellH;

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(BrushOf("#0D1017"), null, new Rect(0, 0, width, height));

            var title = new FormattedText(
                "LMU 车库管家 — 全厂商矢量徽章图鉴（左侧 36px 放大 / 中间 18px 实际尺寸）",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                16,
                BrushOf("#F8FAFC"),
                1.0);
            dc.DrawText(title, new Point(pad, pad + 6));

            for (int i = 0; i < brands.Length; i++)
            {
                int r = i / cols;
                int c = i % cols;
                double x = pad + c * cellW;
                double y = pad + headerH + r * cellH;

                dc.DrawRoundedRectangle(BrushOf("#181D2A"), new Pen(BrushOf("#272E40"), 1), new Rect(x + 4, y + 4, cellW - 8, cellH - 8), 8, 8);

                var icon = GetIcon(brands[i].Key);
                dc.DrawImage(icon, new Rect(x + 16, y + 19, 36, 36));
                dc.DrawImage(icon, new Rect(x + 64, y + 28, 18, 18));

                var nameFt = new FormattedText(
                    brands[i].Label,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                    13,
                    BrushOf("#E2E8F0"),
                    1.0);
                dc.DrawText(nameFt, new Point(x + 92, y + 21));

                var keyFt = new FormattedText(
                    DetectBrandKey(brands[i].Key).ToLowerInvariant() + ".png",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                    10.5,
                    BrushOf("#64748B"),
                    1.0);
                dc.DrawText(keyFt, new Point(x + 92, y + 40));
            }
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        ShareCardRenderer.SaveBitmapToPng(rtb, outputPath);
    }
}
