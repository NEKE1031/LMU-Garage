using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LMUGarage.Models;

namespace LMUGarage.Services;

/// <summary>
/// Renders high-resolution motorsport-styled PNG share cards for PB or Session results.
/// </summary>
public static class ShareCardRenderer
{
    private const int CardWidth = 960;
    private const int CardHeight = 520;

    public static BitmapSource RenderSessionCard(RaceSessionResult session, bool privacyMode, bool isPbMode = false)
    {
        var bestLap = session.Laps.FirstOrDefault(l => l.IsBestLap)
                      ?? session.Laps.Where(l => l.LapTimeSeconds.HasValue).OrderBy(l => l.LapTimeSeconds!.Value).FirstOrDefault();

        string s1Text = bestLap?.Sector1.HasValue == true ? $"{bestLap.Sector1.Value:F3}s"
            : (session.BestS1Seconds.HasValue ? $"{session.BestS1Seconds.Value:F3}s" : "-");
        string s2Text = bestLap?.Sector2.HasValue == true ? $"{bestLap.Sector2.Value:F3}s"
            : (session.BestS2Seconds.HasValue ? $"{session.BestS2Seconds.Value:F3}s" : "-");
        string s3Text = bestLap?.Sector3.HasValue == true ? $"{bestLap.Sector3.Value:F3}s"
            : (session.BestS3Seconds.HasValue ? $"{session.BestS3Seconds.Value:F3}s" : "-");

        bool s1Purple = bestLap?.IsBestS1 == true || (!bestLap?.Sector1.HasValue ?? true);
        bool s2Purple = bestLap?.IsBestS2 == true || (!bestLap?.Sector2.HasValue ?? true);
        bool s3Purple = bestLap?.IsBestS3 == true || (!bestLap?.Sector3.HasValue ?? true);

        string badgeText = isPbMode ? "PERSONAL BEST · 个人最快圈" : $"SESSION RESULT · {session.SessionType}";
        string driverLine = privacyMode
            ? $"{session.SessionTimeText}"
            : $"车手：{session.DriverName}  ·  {session.SessionTimeText}";

        var root = BuildCardVisual(
            badgeText: badgeText,
            trackName: session.TrackName,
            carName: session.CarName,
            carClass: string.IsNullOrWhiteSpace(session.CarClass) ? "LMU" : session.CarClass,
            subLine: driverLine,
            bestLapText: session.BestLapText,
            theoBestText: session.TheoreticalBestText,
            potentialText: session.PotentialGainText,
            s1Text: s1Text, s1Purple: s1Purple,
            s2Text: s2Text, s2Purple: s2Purple,
            s3Text: s3Text, s3Purple: s3Purple,
            stat1Label: "完赛名次", stat1Val: session.PositionText,
            stat2Label: "有效 / 总圈", stat2Val: $"{session.ValidLaps} / {session.TotalLaps}",
            stat3Label: "平均有效圈", stat3Val: session.AvgLapText,
            stat4Label: "圈速稳定性", stat4Val: session.ConsistencyText);

        return RenderElementToBitmap(root, CardWidth, CardHeight);
    }

    public static BitmapSource RenderPbCard(TrackCarPb pb, bool privacyMode)
    {
        if (pb.BestSession != null)
            return RenderSessionCard(pb.BestSession, privacyMode, isPbMode: true);

        var root = BuildCardVisual(
            badgeText: "PERSONAL BEST · 个人最快圈",
            trackName: pb.TrackName,
            carName: pb.CarName,
            carClass: string.IsNullOrWhiteSpace(pb.CarClass) ? "LMU" : pb.CarClass,
            subLine: $"创造时间：{pb.AchievedAtText}",
            bestLapText: pb.BestLapText,
            theoBestText: "--:--.---",
            potentialText: "-",
            s1Text: "-", s1Purple: false,
            s2Text: "-", s2Purple: false,
            s3Text: "-", s3Purple: false,
            stat1Label: "累计场次", stat1Val: $"{pb.SessionCount} 场",
            stat2Label: "累计有效圈", stat2Val: $"{pb.TotalValidLaps} 圈",
            stat3Label: "组别", stat3Val: string.IsNullOrWhiteSpace(pb.CarClass) ? "-" : pb.CarClass,
            stat4Label: "创造日期", stat4Val: pb.AchievedAt.ToString("yyyy-MM-dd"));

        return RenderElementToBitmap(root, CardWidth, CardHeight);
    }

    public static void SaveBitmapToPng(BitmapSource bitmap, string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var fs = File.Create(filePath);
        encoder.Save(fs);
    }

    private static FrameworkElement BuildCardVisual(
        string badgeText,
        string trackName,
        string carName,
        string carClass,
        string subLine,
        string bestLapText,
        string theoBestText,
        string potentialText,
        string s1Text, bool s1Purple,
        string s2Text, bool s2Purple,
        string s3Text, bool s3Purple,
        string stat1Label, string stat1Val,
        string stat2Label, string stat2Val,
        string stat3Label, string stat3Val,
        string stat4Label, string stat4Val)
    {
        var font = new FontFamily("Microsoft YaHei UI, Segoe UI");

        var bgBrush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new GradientStop(Color.FromRgb(13, 17, 27), 0.0),
                new GradientStop(Color.FromRgb(22, 30, 48), 0.55),
                new GradientStop(Color.FromRgb(30, 17, 28), 1.0)
            },
            new Point(0, 0), new Point(1, 1));

        var outer = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            Background = bgBrush,
            BorderBrush = new SolidColorBrush(Color.FromRgb(48, 59, 84)),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(18),
            SnapsToDevicePixels = true
        };

        var mainDock = new DockPanel();
        outer.Child = mainDock;

        // Top crimson racing stripe
        var topStripe = new Border
        {
            Height = 6,
            Background = new SolidColorBrush(Color.FromRgb(225, 29, 72)),
            CornerRadius = new CornerRadius(16, 16, 0, 0)
        };
        DockPanel.SetDock(topStripe, Dock.Top);
        mainDock.Children.Add(topStripe);

        var body = new Grid { Margin = new Thickness(34, 24, 34, 26) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Brand & Badge
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Track & Car
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Timing Hero
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Bottom Stats
        mainDock.Children.Add(body);

        // Row 0: Brand Header + Badge
        var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
        var badgeBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(46, 225, 29, 72)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(225, 29, 72)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 5, 12, 5),
            VerticalAlignment = VerticalAlignment.Center
        };
        badgeBorder.Child = new TextBlock
        {
            Text = badgeText,
            FontFamily = font,
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(253, 164, 175))
        };
        DockPanel.SetDock(badgeBorder, Dock.Right);
        headerDock.Children.Add(badgeBorder);

        var brandStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        try
        {
            var logo = new Image
            {
                Source = new BitmapImage(new Uri("pack://application:,,,/Assets/logo.png")),
                Width = 38,
                Height = 38,
                Margin = new Thickness(0, 0, 12, 0)
            };
            RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
            brandStack.Children.Add(logo);
        }
        catch { }

        brandStack.Children.Add(new TextBlock
        {
            Text = "LMU 车库管家",
            FontFamily = font,
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center
        });
        brandStack.Children.Add(new TextBlock
        {
            Text = "  ·  LE MANS ULTIMATE",
            FontFamily = font,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            VerticalAlignment = VerticalAlignment.Center
        });
        headerDock.Children.Add(brandStack);
        Grid.SetRow(headerDock, 0);
        body.Children.Add(headerDock);

        // Row 1: Track + Car + Driver/Time (Left) + Glowing Vector Track Map (Right)
        var heroGrid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = trackName,
            FontFamily = font,
            FontSize = 32,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White
        });

        var carRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var classPill = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(225, 29, 72)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        classPill.Child = new TextBlock
        {
            Text = carClass,
            FontFamily = font,
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White
        };
        carRow.Children.Add(classPill);
        carRow.Children.Add(new TextBlock
        {
            Text = carName,
            FontFamily = font,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
            VerticalAlignment = VerticalAlignment.Center
        });
        titleStack.Children.Add(carRow);

        titleStack.Children.Add(new TextBlock
        {
            Text = subLine,
            FontFamily = font,
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            Margin = new Thickness(0, 6, 0, 0)
        });
        Grid.SetColumn(titleStack, 0);
        heroGrid.Children.Add(titleStack);

        // Right: Glowing Track Map Silhouette inside a subtle dark-tinted frame
        var trackMap = TrackOutlineLibrary.BuildTrackMapGraphic(trackName, 240, 126);
        var mapContainer = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(110, 15, 20, 32)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(120, 56, 70, 98)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = trackMap
        };
        Grid.SetColumn(mapContainer, 1);
        heroGrid.Children.Add(mapContainer);

        Grid.SetRow(heroGrid, 1);
        body.Children.Add(heroGrid);

        // Row 2: Big Timing Card (Best Lap + S1/S2/S3 + Theoretical Best)
        var timingPanel = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(200, 15, 20, 32)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(42, 52, 74)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(24, 18, 24, 18),
            Margin = new Thickness(0, 0, 0, 18),
            VerticalAlignment = VerticalAlignment.Center
        };
        var timingGrid = new Grid();
        timingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
        timingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        timingPanel.Child = timingGrid;

        // Left: Best Lap + Theoretical
        var leftTiming = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftTiming.Children.Add(new TextBlock
        {
            Text = "BEST LAP · 最佳圈速",
            FontFamily = font,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184))
        });
        leftTiming.Children.Add(new TextBlock
        {
            Text = bestLapText,
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
            FontSize = 48,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(192, 132, 252)), // Racing Purple!
            Margin = new Thickness(0, 2, 0, 4)
        });
        leftTiming.Children.Add(new TextBlock
        {
            Text = $"理论最快：{theoBestText}   ({potentialText})",
            FontFamily = font,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252))
        });
        Grid.SetColumn(leftTiming, 0);
        timingGrid.Children.Add(leftTiming);

        // Right: S1 / S2 / S3 boxes
        var sectorGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, VerticalAlignment = VerticalAlignment.Center };
        sectorGrid.Children.Add(BuildSectorBox("第一段 S1", s1Text, s1Purple, font));
        sectorGrid.Children.Add(BuildSectorBox("第二段 S2", s2Text, s2Purple, font));
        sectorGrid.Children.Add(BuildSectorBox("第三段 S3", s3Text, s3Purple, font));
        Grid.SetColumn(sectorGrid, 1);
        timingGrid.Children.Add(sectorGrid);

        Grid.SetRow(timingPanel, 2);
        body.Children.Add(timingPanel);

        // Row 3: Bottom 4 Stat Pills
        var statsGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
        statsGrid.Children.Add(BuildBottomStat(stat1Label, stat1Val, font));
        statsGrid.Children.Add(BuildBottomStat(stat2Label, stat2Val, font));
        statsGrid.Children.Add(BuildBottomStat(stat3Label, stat3Val, font));
        statsGrid.Children.Add(BuildBottomStat(stat4Label, stat4Val, font));
        Grid.SetRow(statsGrid, 3);
        body.Children.Add(statsGrid);

        return outer;
    }

    private static Border BuildSectorBox(string label, string val, bool isPurple, FontFamily font)
    {
        var box = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(24, 31, 47)),
            BorderBrush = new SolidColorBrush(isPurple ? Color.FromRgb(168, 85, 247) : Color.FromRgb(42, 52, 74)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 12, 10, 12),
            Margin = new Thickness(6, 0, 0, 0)
        };
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = font,
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(156, 163, 175)),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        sp.Children.Add(new TextBlock
        {
            Text = val,
            FontFamily = font,
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(isPurple ? Color.FromRgb(192, 132, 252) : Color.FromRgb(243, 244, 246)),
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        box.Child = sp;
        return box;
    }

    private static Border BuildBottomStat(string label, string val, FontFamily font)
    {
        var box = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(170, 20, 26, 40)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(38, 47, 68)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = font,
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(156, 163, 175))
        });
        sp.Children.Add(new TextBlock
        {
            Text = val,
            FontFamily = font,
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 4, 0, 0)
        });
        box.Child = sp;
        return box;
    }

    private static BitmapSource RenderElementToBitmap(FrameworkElement element, int width, int height)
    {
        var size = new Size(width, height);
        element.Measure(size);
        element.Arrange(new Rect(size));
        element.UpdateLayout();

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(element);
        rtb.Freeze();
        return rtb;
    }
}
