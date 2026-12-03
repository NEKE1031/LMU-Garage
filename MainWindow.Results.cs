using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using LMUGarage.Models;
using LMUGarage.Services;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace LMUGarage;

public partial class MainWindow
{
    // ==================== PAGE 2: RESULTS ====================

    private void LoadResults(List<RaceSessionResult>? preloadedSessions = null)
    {
        _allSessions = preloadedSessions ?? ResultsParser.LoadAllResults(_config.LmuGamePath);
        _validSessions = _allSessions.Where(s => s.HasValidResult).ToList();
        _archivedSessions = _allSessions.Where(s => !s.HasValidResult).ToList();
        _allPbs = ResultsParser.BuildPersonalBests(_validSessions);

        StatTotalSessions.Text = _validSessions.Count.ToString();
        StatTrackCount.Text = _validSessions.Select(s => s.TrackName).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString();
        StatValidLaps.Text = _validSessions.Sum(s => s.ValidLaps).ToString();

        TabSessionHistory.Content = $"📋 有效场次与单圈明细 ({_validSessions.Count})";
        TabArchivedSessions.Content = $"📦 无成绩归档 ({_archivedSessions.Count})";

        UpdateDriverNameDisplay();

        GridPbList.ItemsSource = _allPbs;
        GridSessions.ItemsSource = _validSessions;
        GridArchivedSessions.ItemsSource = _archivedSessions;
        GridLapDetails.ItemsSource = null;
        LapMetricsStrip.Visibility = Visibility.Collapsed;
        ClassBenchmarkBorder.Visibility = Visibility.Collapsed;
        LapChartBorder.Visibility = Visibility.Collapsed;
        LapChartCanvas.Children.Clear();
        LapDetailHeader.Text = _validSessions.Count > 0
            ? "点击上方任意一场记录，查看每一圈的分段、同组标杆对比、走势折线图与油量/虚拟能量明细"
            : "暂未读取到包含有效圈速的记录（无有效成绩的场次已自动归档到右侧「无成绩归档」中）";

        LoadProgressFilters();
        RefreshPaceAndAiAnalysis();
    }

    private void UpdateDriverNameDisplay()
    {
        var rawName = _allSessions.FirstOrDefault()?.DriverName;
        if (string.IsNullOrWhiteSpace(rawName))
        {
            StatDriverName.Text = "-";
        }
        else
        {
            StatDriverName.Text = ChkPrivacyMode.IsChecked == true ? "已隐藏（隐私模式）" : rawName;
        }
    }

    private void PrivacyMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _config.PrivacyMode = ChkPrivacyMode.IsChecked == true;
        _store.SaveConfig(_config);
        UpdateDriverNameDisplay();
        UpdateHomeWelcomeUser();
        if (GridSessions.SelectedItem is RaceSessionResult selected)
            UpdateClassBenchmarkCard(selected);
    }

    private void ResultsTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        GridPbList.Visibility = TabPbList.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSessionHistory.Visibility = TabSessionHistory.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelProgressChart.Visibility = TabProgressChart.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelArchivedSessions.Visibility = TabArchivedSessions.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BtnGenerateShareCard.IsEnabled = TabPbList.IsChecked == true || TabSessionHistory.IsChecked == true;

        if (TabProgressChart.IsChecked == true)
            Dispatcher.BeginInvoke(DrawProgressChart);
    }

    private void MoveEmptyResultsToArchiveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_archivedSessions.Count == 0)
        {
            MessageBox.Show("目前没有待整理的空成绩日志文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"确定要把这 {_archivedSessions.Count} 个没有有效圈速的 XML 日志，移动到以下归档子文件夹吗？\n\nUserData\\Log\\Results\\Archived\\\n\n（不会删除文件，随时可以手动移回）",
            "归档空成绩日志",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            var archiveDir = Path.Combine(_config.LmuGamePath, "UserData", "Log", "Results", "Archived");
            Directory.CreateDirectory(archiveDir);

            int moved = 0;
            foreach (var session in _archivedSessions)
            {
                if (File.Exists(session.FilePath))
                {
                    var dest = Path.Combine(archiveDir, Path.GetFileName(session.FilePath));
                    File.Move(session.FilePath, dest, overwrite: true);
                    moved++;
                }
            }

            LoadResults();
            UpdateHomeOverview(activeGameCarName: null);
            MessageBox.Show($"整理完成！已将 {moved} 个无成绩日志安全归档到 Results\\Archived 文件夹。", "归档完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"移动归档文件失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void GridPbList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (GridPbList.SelectedItem is not TrackCarPb pb || pb.BestSession == null)
            return;

        TabSessionHistory.IsChecked = true;
        GridSessions.SelectedItem = pb.BestSession;
        GridSessions.ScrollIntoView(pb.BestSession);

        if (pb.BestLap != null)
        {
            Dispatcher.BeginInvoke(() =>
            {
                GridLapDetails.SelectedItem = pb.BestLap;
                GridLapDetails.ScrollIntoView(pb.BestLap);
            });
        }
    }

    private void GridSessions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GridSessions.SelectedItem is not RaceSessionResult session)
            return;

        LapDetailHeader.Text = $"{session.SessionTimeText} · {session.TrackName} · {session.SessionType} · {session.CarName}（共 {session.TotalLaps} 圈，最快 {session.BestLapText}）";
        GridLapDetails.ItemsSource = session.Laps;

        LapMetricsStrip.Visibility = Visibility.Visible;
        MetricTheoBestText.Text = $"⚡ 理论最快圈：{session.TheoreticalBestText}（S1+S2+S3）";
        MetricPotentialText.Text = $"可挖潜力：{session.PotentialGainText}";
        MetricConsistencyText.Text = $"有效圈稳定性：{session.ConsistencyText}";

        UpdateClassBenchmarkCard(session);

        LapChartBorder.Visibility = Visibility.Visible;
        DrawLapTrendChart(session);
    }

    private void UpdateClassBenchmarkCard(RaceSessionResult session)
    {
        if (!session.HasClassBenchmark || !session.BestLapSeconds.HasValue)
        {
            ClassBenchmarkBorder.Visibility = Visibility.Collapsed;
            return;
        }

        ClassBenchmarkBorder.Visibility = Visibility.Visible;

        string classTag = string.IsNullOrWhiteSpace(session.CarClass) ? "同场" : $"{session.CarClass} 组";
        string benchTime = RaceSessionResult.FormatLapTime(session.ClassBenchmarkBestLapSeconds);
        double totalGap = session.BestLapSeconds.Value - session.ClassBenchmarkBestLapSeconds!.Value;

        if (session.IsPlayerClassFastest || totalGap <= 0.002)
        {
            BenchmarkTitleText.Text = $"🏆 你就是本场 {classTag} 最快标杆！（最快 {benchTime}，共 {session.ClassDriverCount} 台同组赛车）";
            BenchmarkTitleText.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
            BenchmarkFocusHintText.Text = "全场同组别圈速第一！可以对比上方「理论最快」继续压榨自己每一段的极限。";
        }
        else
        {
            string rivalLabel = ChkPrivacyMode.IsChecked == true
                ? $"{classTag} P1 标杆"
                : $"{session.ClassBenchmarkDriverName}";
            string rivalCar = string.IsNullOrWhiteSpace(session.ClassBenchmarkCarName) ? "" : $"（{session.ClassBenchmarkCarName}）";
            BenchmarkTitleText.Text = $"⚔️ {classTag} 最快标杆：{rivalLabel}{rivalCar} · {benchTime}（你慢 +{totalGap:F3}s）";
            BenchmarkTitleText.Foreground = new SolidColorBrush(Color.FromRgb(248, 250, 252));
        }

        // Compare best lap sectors (or player's best sectors) against benchmark lap sectors
        var playerBestLap = session.Laps.FirstOrDefault(l => l.IsBestLap);
        double? pS1 = playerBestLap?.Sector1 ?? session.BestS1Seconds;
        double? pS2 = playerBestLap?.Sector2 ?? session.BestS2Seconds;
        double? pS3 = playerBestLap?.Sector3 ?? session.BestS3Seconds;

        double? d1 = (pS1.HasValue && session.ClassBenchmarkS1.HasValue) ? pS1.Value - session.ClassBenchmarkS1.Value : null;
        double? d2 = (pS2.HasValue && session.ClassBenchmarkS2.HasValue) ? pS2.Value - session.ClassBenchmarkS2.Value : null;
        double? d3 = (pS3.HasValue && session.ClassBenchmarkS3.HasValue) ? pS3.Value - session.ClassBenchmarkS3.Value : null;

        SetSectorDeltaText(BenchmarkS1Text, "S1", d1);
        SetSectorDeltaText(BenchmarkS2Text, "S2", d2);
        SetSectorDeltaText(BenchmarkS3Text, "S3", d3);

        if (!session.IsPlayerClassFastest && totalGap > 0.002)
        {
            var losses = new List<(string Name, double Diff)>();
            if (d1.HasValue) losses.Add(("第一段 S1", d1.Value));
            if (d2.HasValue) losses.Add(("第二段 S2", d2.Value));
            if (d3.HasValue) losses.Add(("第三段 S3", d3.Value));

            var worst = losses.OrderByDescending(x => x.Diff).FirstOrDefault();
            if (!string.IsNullOrEmpty(worst.Name) && worst.Diff > 0.05)
            {
                BenchmarkFocusHintText.Text = $"🎯 重点突破建议：{worst.Name} 落后最多（+{worst.Diff:F3}s），优先打磨该分段的刹车点与出弯油门！";
            }
            else
            {
                BenchmarkFocusHintText.Text = "各分段与同组标杆非常接近，继续保持稳定节奏即可追平。";
            }
        }
    }

    private static void SetSectorDeltaText(TextBlock tb, string label, double? diff)
    {
        if (!diff.HasValue)
        {
            tb.Text = $"{label} --";
            tb.Foreground = new SolidColorBrush(Color.FromRgb(156, 163, 175));
            return;
        }

        if (diff.Value <= -0.005)
        {
            tb.Text = $"{label} {diff.Value:F3}s";
            tb.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153)); // Faster = green
        }
        else if (diff.Value < 0.005)
        {
            tb.Text = $"{label} 持平";
            tb.Foreground = new SolidColorBrush(Color.FromRgb(192, 132, 252)); // Equal = purple
        }
        else if (diff.Value < 0.35)
        {
            tb.Text = $"{label} +{diff.Value:F3}s";
            tb.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36)); // Slight loss = amber
        }
        else
        {
            tb.Text = $"{label} +{diff.Value:F3}s";
            tb.Foreground = new SolidColorBrush(Color.FromRgb(251, 113, 133)); // Big loss = crimson/rose
        }
    }

    // ==================== LONG-TERM PB PROGRESS CHART (#5) ====================

    private void LoadProgressFilters()
    {
        _suppressProgressFilterChange = true;
        var tracks = _validSessions
            .Select(s => s.TrackName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToList();

        ComboProgressTrack.ItemsSource = tracks;

        if (tracks.Count > 0)
        {
            // Default to the track+car combo that has the most sessions so the user immediately sees a rich chart
            var richest = _validSessions
                .GroupBy(s => (s.TrackName, s.CarName))
                .OrderByDescending(g => g.Count())
                .FirstOrDefault();

            ComboProgressTrack.SelectedItem = richest?.Key.TrackName ?? tracks[0];
            PopulateProgressCars(richest?.Key.CarName);
        }
        else
        {
            ComboProgressCar.ItemsSource = null;
        }

        _suppressProgressFilterChange = false;
        DrawProgressChart();
    }

    private void PopulateProgressCars(string? preferredCar = null)
    {
        var track = ComboProgressTrack.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(track))
        {
            ComboProgressCar.ItemsSource = null;
            return;
        }

        var cars = _validSessions
            .Where(s => s.TrackName.Equals(track, StringComparison.OrdinalIgnoreCase))
            .GroupBy(s => s.CarName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .ToList();

        ComboProgressCar.ItemsSource = cars;
        if (!string.IsNullOrWhiteSpace(preferredCar) && cars.Contains(preferredCar, StringComparer.OrdinalIgnoreCase))
            ComboProgressCar.SelectedItem = cars.First(c => c.Equals(preferredCar, StringComparison.OrdinalIgnoreCase));
        else if (cars.Count > 0)
            ComboProgressCar.SelectedIndex = 0;
    }

    private void ProgressFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressProgressFilterChange || !IsLoaded)
            return;

        if (sender == ComboProgressTrack)
        {
            _suppressProgressFilterChange = true;
            PopulateProgressCars();
            _suppressProgressFilterChange = false;
        }

        DrawProgressChart();
    }

    private void ProgressChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (PanelProgressChart.Visibility == Visibility.Visible)
            DrawProgressChart();
    }

    private void DrawProgressChart()
    {
        ProgressChartCanvas.Children.Clear();

        var track = ComboProgressTrack.SelectedItem as string;
        var car = ComboProgressCar.SelectedItem as string;

        var history = (string.IsNullOrWhiteSpace(track) || string.IsNullOrWhiteSpace(car))
            ? new List<RaceSessionResult>()
            : _validSessions
                .Where(s => s.BestLapSeconds.HasValue && s.BestLapSeconds.Value > 10
                            && s.TrackName.Equals(track, StringComparison.OrdinalIgnoreCase)
                            && s.CarName.Equals(car, StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => s.SessionTime)
                .ToList();

        if (history.Count == 0)
        {
            StatProgFirstLap.Text = "--:--.---";
            StatProgBestLap.Text = "--:--.---";
            StatProgTotalGain.Text = "-";
            StatProgSessionCount.Text = "0 场 / 0 次";
            TxtProgressSummary.Text = "暂无该组合的有效历史成绩";
            return;
        }

        double firstLap = history[0].BestLapSeconds!.Value;
        double bestLap = history.Min(s => s.BestLapSeconds!.Value);
        double gain = firstLap - bestLap;

        // Track running PB breakthroughs
        var pbFlags = new bool[history.Count];
        var runningPbValues = new double[history.Count];
        double currentPb = double.MaxValue;
        int pbBreaks = 0;
        for (int i = 0; i < history.Count; i++)
        {
            double t = history[i].BestLapSeconds!.Value;
            if (t < currentPb - 0.0005)
            {
                currentPb = t;
                pbFlags[i] = true;
                pbBreaks++;
            }
            runningPbValues[i] = currentPb;
        }

        StatProgFirstLap.Text = RaceSessionResult.FormatLapTime(firstLap);
        StatProgBestLap.Text = RaceSessionResult.FormatLapTime(bestLap);
        StatProgTotalGain.Text = gain > 0.002 ? $"-{gain:F3}s" : "保持纪录";
        StatProgSessionCount.Text = $"{history.Count} 场 / {pbBreaks} 次";
        TxtProgressSummary.Text = $"{track} · {car}（跨度 {history[0].SessionTime:MM/dd} ~ {history[^1].SessionTime:MM/dd}）";

        double w = ProgressChartCanvas.ActualWidth;
        double h = ProgressChartCanvas.ActualHeight;
        if (w < 160 || h < 80)
            return;

        if (history.Count == 1)
        {
            var singleHint = new TextBlock
            {
                Text = $"当前该组合只有 1 场有效成绩（{RaceSessionResult.FormatLapTime(bestLap)}），再多跑 1 场就能看到你的圈速进步折线啦！",
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                FontSize = 13
            };
            Canvas.SetLeft(singleHint, 20);
            Canvas.SetTop(singleHint, h / 2 - 12);
            ProgressChartCanvas.Children.Add(singleHint);
            return;
        }

        double minT = bestLap;
        double maxT = history.Max(s => s.BestLapSeconds!.Value);
        double span = Math.Max(0.4, maxT - minT);
        minT -= span * 0.14;
        maxT += span * 0.14;

        const double leftPad = 76;
        const double rightPad = 24;
        const double topPad = 18;
        const double bottomPad = 32;
        double plotW = Math.Max(20, w - leftPad - rightPad);
        double plotH = Math.Max(20, h - topPad - bottomPad);

        double MapX(int idx) => leftPad + (plotW * idx / (history.Count - 1));
        double MapY(double sec) => topPad + plotH * (1.0 - (sec - minT) / (maxT - minT));

        // 4 horizontal gridlines
        for (int g = 0; g <= 3; g++)
        {
            double frac = g / 3.0;
            double secVal = minT + (maxT - minT) * (1.0 - frac);
            double y = topPad + plotH * frac;

            ProgressChartCanvas.Children.Add(new Line
            {
                X1 = leftPad, X2 = leftPad + plotW, Y1 = y, Y2 = y,
                Stroke = new SolidColorBrush(Color.FromArgb(45, 148, 163, 184)),
                StrokeThickness = 1
            });

            var lbl = new TextBlock
            {
                Text = RaceSessionResult.FormatLapTime(secVal),
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 11
            };
            Canvas.SetLeft(lbl, 6);
            Canvas.SetTop(lbl, y - 8);
            ProgressChartCanvas.Children.Add(lbl);
        }

        // Running PB dashed purple staircase curve
        var pbLinePts = new PointCollection();
        for (int i = 0; i < history.Count; i++)
            pbLinePts.Add(new Point(MapX(i), MapY(runningPbValues[i])));

        ProgressChartCanvas.Children.Add(new Polyline
        {
            Points = pbLinePts,
            Stroke = new SolidColorBrush(Color.FromArgb(170, 192, 132, 252)),
            StrokeThickness = 1.8,
            StrokeDashArray = new DoubleCollection { 5, 3 },
            StrokeLineJoin = PenLineJoin.Round
        });

        // Session best lap polyline + soft gradient fill
        var linePts = new PointCollection();
        var areaPts = new PointCollection { new Point(MapX(0), topPad + plotH) };
        for (int i = 0; i < history.Count; i++)
        {
            var pt = new Point(MapX(i), MapY(history[i].BestLapSeconds!.Value));
            linePts.Add(pt);
            areaPts.Add(pt);
        }
        areaPts.Add(new Point(MapX(history.Count - 1), topPad + plotH));

        ProgressChartCanvas.Children.Add(new Polygon
        {
            Points = areaPts,
            Fill = new LinearGradientBrush(
                Color.FromArgb(52, 56, 189, 248),
                Color.FromArgb(4, 56, 189, 248),
                90)
        });

        ProgressChartCanvas.Children.Add(new Polyline
        {
            Points = linePts,
            Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            StrokeThickness = 2.4,
            StrokeLineJoin = PenLineJoin.Round
        });

        // Session nodes (double-click to jump straight to that session's best lap) + date labels
        int step = history.Count > 16 ? 3 : (history.Count > 9 ? 2 : 1);
        for (int i = 0; i < history.Count; i++)
        {
            var s = history[i];
            double x = MapX(i);
            double y = MapY(s.BestLapSeconds!.Value);
            bool isPb = pbFlags[i];
            double baseSize = isPb ? 11 : 8;
            double hoverSize = baseSize + 4;

            var dot = new Ellipse
            {
                Width = baseSize,
                Height = baseSize,
                Fill = new SolidColorBrush(isPb ? Color.FromRgb(192, 132, 252) : Color.FromRgb(56, 189, 248)),
                Stroke = Brushes.White,
                StrokeThickness = isPb ? 2 : 1.2,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, x - baseSize / 2);
            Canvas.SetTop(dot, y - baseSize / 2);
            ProgressChartCanvas.Children.Add(dot);

            // Generous invisible hit target so double-clicking any dot feels effortless
            const double hitSize = 24;
            var hitTarget = new Ellipse
            {
                Width = hitSize,
                Height = hitSize,
                Fill = Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"{s.SessionTimeText} · {s.SessionType}\n本场最快：{s.BestLapText}{(isPb ? " 🏆 刷新 PB!" : "")}\n有效圈：{s.ValidLaps}/{s.TotalLaps}\n💡 双击查看该场最佳圈详细数据"
            };
            Canvas.SetLeft(hitTarget, x - hitSize / 2);
            Canvas.SetTop(hitTarget, y - hitSize / 2);

            hitTarget.MouseEnter += (_, _) =>
            {
                dot.Width = hoverSize;
                dot.Height = hoverSize;
                Canvas.SetLeft(dot, x - hoverSize / 2);
                Canvas.SetTop(dot, y - hoverSize / 2);
            };
            hitTarget.MouseLeave += (_, _) =>
            {
                dot.Width = baseSize;
                dot.Height = baseSize;
                Canvas.SetLeft(dot, x - baseSize / 2);
                Canvas.SetTop(dot, y - baseSize / 2);
            };
            var capturedSession = s;
            hitTarget.MouseLeftButtonDown += (_, args) =>
            {
                if (args.ClickCount == 2)
                {
                    JumpToSessionBestLap(capturedSession);
                    args.Handled = true;
                }
            };
            ProgressChartCanvas.Children.Add(hitTarget);

            if (i % step == 0 || i == history.Count - 1)
            {
                var dateLbl = new TextBlock
                {
                    Text = s.SessionTime.ToString("MM-dd"),
                    Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                    FontSize = 10.5
                };
                Canvas.SetLeft(dateLbl, x - 16);
                Canvas.SetTop(dateLbl, topPad + plotH + 8);
                ProgressChartCanvas.Children.Add(dateLbl);
            }
        }
    }

    private void JumpToSessionBestLap(RaceSessionResult session)
    {
        TabSessionHistory.IsChecked = true;
        GridSessions.SelectedItem = session;
        GridSessions.ScrollIntoView(session);

        var bestLap = session.Laps.FirstOrDefault(l => l.IsBestLap)
                      ?? session.Laps
                          .Where(l => l.LapTimeSeconds.HasValue && l.LapTimeSeconds.Value > 10 && !l.IsPitLap)
                          .OrderBy(l => l.LapTimeSeconds!.Value)
                          .FirstOrDefault();

        if (bestLap != null)
        {
            Dispatcher.BeginInvoke(() =>
            {
                GridLapDetails.SelectedItem = bestLap;
                GridLapDetails.ScrollIntoView(bestLap);
            });
        }
    }

    private void LapChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (GridSessions.SelectedItem is RaceSessionResult session && LapChartBorder.Visibility == Visibility.Visible)
        {
            DrawLapTrendChart(session);
        }
    }

    private void DrawLapTrendChart(RaceSessionResult session)
    {
        LapChartCanvas.Children.Clear();

        double w = LapChartCanvas.ActualWidth;
        double h = LapChartCanvas.ActualHeight;
        if (w < 120 || h < 40)
            return;

        var validLaps = session.Laps
            .Where(l => l.LapTimeSeconds.HasValue && l.LapTimeSeconds.Value > 10 && !l.IsPitLap)
            .ToList();

        if (validLaps.Count < 2)
        {
            var emptyText = new TextBlock
            {
                Text = "本场有效圈不足 2 圈，暂不绘制圈速走势折线图",
                Foreground = (Brush)FindResource("TextMutedBrush"),
                FontSize = 12
            };
            Canvas.SetLeft(emptyText, 12);
            Canvas.SetTop(emptyText, (h - 18) / 2);
            LapChartCanvas.Children.Add(emptyText);
            return;
        }

        double minT = validLaps.Min(l => l.LapTimeSeconds!.Value);
        double maxT = validLaps.Max(l => l.LapTimeSeconds!.Value);

        // Include theoretical best in lower bound if close
        if (session.TheoreticalBestSeconds.HasValue && session.TheoreticalBestSeconds.Value < minT)
            minT = Math.Min(minT, session.TheoreticalBestSeconds.Value);

        double span = Math.Max(0.5, maxT - minT);
        minT -= span * 0.12;
        maxT += span * 0.12;

        const double leftPad = 68;
        const double rightPad = 18;
        const double topPad = 10;
        const double bottomPad = 18;
        double plotW = Math.Max(10, w - leftPad - rightPad);
        double plotH = Math.Max(10, h - topPad - bottomPad);

        // Remember: faster lap = smaller time -> placed closer to BOTTOM (lower Y value in racing pace charts, or higher = slower)
        double MapY(double sec) => topPad + ((maxT - sec) / (maxT - minT)) * plotH;
        double MapX(int i) => leftPad + (validLaps.Count == 1 ? plotW / 2 : (i / (double)(validLaps.Count - 1)) * plotW);

        // Horizontal grid lines + Y-axis labels (Top = slower, Bottom = faster)
        for (int g = 0; g <= 2; g++)
        {
            double frac = g / 2.0;
            double sec = maxT - frac * (maxT - minT);
            double y = topPad + frac * plotH;

            var gridLine = new Line
            {
                X1 = leftPad, X2 = w - rightPad,
                Y1 = y, Y2 = y,
                Stroke = new SolidColorBrush(Color.FromArgb(45, 148, 163, 184)),
                StrokeThickness = 1
            };
            LapChartCanvas.Children.Add(gridLine);

            var lbl = new TextBlock
            {
                Text = RaceSessionResult.FormatLapTime(sec),
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 10.5
            };
            Canvas.SetLeft(lbl, 4);
            Canvas.SetTop(lbl, y - 7);
            LapChartCanvas.Children.Add(lbl);
        }

        // Theoretical Best purple dashed reference line
        if (session.TheoreticalBestSeconds.HasValue)
        {
            double theoY = MapY(session.TheoreticalBestSeconds.Value);
            var theoLine = new Line
            {
                X1 = leftPad, X2 = w - rightPad,
                Y1 = theoY, Y2 = theoY,
                Stroke = new SolidColorBrush(Color.FromArgb(140, 192, 132, 252)),
                StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                ToolTip = $"理论最快圈：{session.TheoreticalBestText}"
            };
            LapChartCanvas.Children.Add(theoLine);
        }

        // Polyline & soft area fill
        var linePoints = new PointCollection();
        var areaPoints = new PointCollection { new Point(MapX(0), topPad + plotH) };

        for (int i = 0; i < validLaps.Count; i++)
        {
            var pt = new Point(MapX(i), MapY(validLaps[i].LapTimeSeconds!.Value));
            linePoints.Add(pt);
            areaPoints.Add(pt);
        }
        areaPoints.Add(new Point(MapX(validLaps.Count - 1), topPad + plotH));

        var area = new Polygon
        {
            Points = areaPoints,
            Fill = new LinearGradientBrush(
                Color.FromArgb(55, 56, 189, 248),
                Color.FromArgb(5, 56, 189, 248),
                90)
        };
        LapChartCanvas.Children.Add(area);

        var polyline = new Polyline
        {
            Points = linePoints,
            Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round
        };
        LapChartCanvas.Children.Add(polyline);

        // Data points (click/double-click to jump to that lap in table) + lap numbers
        for (int i = 0; i < validLaps.Count; i++)
        {
            var lap = validLaps[i];
            double x = MapX(i);
            double y = MapY(lap.LapTimeSeconds!.Value);
            double dotSize = lap.IsBestLap ? 9 : 6.5;

            var dot = new Ellipse
            {
                Width = dotSize,
                Height = dotSize,
                Fill = new SolidColorBrush(lap.IsBestLap ? Color.FromRgb(192, 132, 252) : Color.FromRgb(96, 165, 250)),
                Stroke = Brushes.White,
                StrokeThickness = lap.IsBestLap ? 1.5 : 0.8,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, x - dotSize / 2);
            Canvas.SetTop(dot, y - dotSize / 2);
            LapChartCanvas.Children.Add(dot);

            const double lapHitSize = 18;
            var lapHit = new Ellipse
            {
                Width = lapHitSize,
                Height = lapHitSize,
                Fill = Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"第 {lap.LapNumber} 圈 · {lap.LapTimeText}（S1 {lap.S1Text} / S2 {lap.S2Text} / S3 {lap.S3Text}）\n💡 点击定位到下方该圈明细"
            };
            Canvas.SetLeft(lapHit, x - lapHitSize / 2);
            Canvas.SetTop(lapHit, y - lapHitSize / 2);
            var capturedLap = lap;
            lapHit.MouseLeftButtonDown += (_, args) =>
            {
                GridLapDetails.SelectedItem = capturedLap;
                GridLapDetails.ScrollIntoView(capturedLap);
                args.Handled = true;
            };
            LapChartCanvas.Children.Add(lapHit);

            // Show lap number labels cleanly (thin out if many laps)
            int step = validLaps.Count > 24 ? 3 : (validLaps.Count > 14 ? 2 : 1);
            if (i % step == 0 || i == validLaps.Count - 1)
            {
                var lapLbl = new TextBlock
                {
                    Text = $"L{lap.LapNumber}",
                    Foreground = new SolidColorBrush(Color.FromRgb(107, 114, 128)),
                    FontSize = 10
                };
                Canvas.SetLeft(lapLbl, x - 8);
                Canvas.SetTop(lapLbl, topPad + plotH + 2);
                LapChartCanvas.Children.Add(lapLbl);
            }
        }
    }

    private void GenerateShareCard_Click(object sender, RoutedEventArgs e)
    {
        bool privacy = ChkPrivacyMode.IsChecked == true;

        if (TabPbList.IsChecked == true)
        {
            var pb = GridPbList.SelectedItem as TrackCarPb ?? _allPbs.FirstOrDefault();
            if (pb == null)
            {
                MessageBox.Show("当前还没有 PB 记录，跑完几圈后再来生成战绩卡片吧！", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var bmp = ShareCardRenderer.RenderPbCard(pb, privacy);
            var safeName = SanitizeExportName($"LMU_PB_{pb.TrackName}_{pb.CarName}.png");
            var preview = new ShareCardPreviewWindow(bmp, safeName) { Owner = this };
            preview.ShowDialog();
        }
        else
        {
            var session = GridSessions.SelectedItem as RaceSessionResult ?? _validSessions.FirstOrDefault();
            if (session == null)
            {
                MessageBox.Show("请先在上方选中一场包含有效圈速的比赛或练习记录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var bmp = ShareCardRenderer.RenderSessionCard(session, privacy, isPbMode: false);
            var safeName = SanitizeExportName($"LMU_{session.SessionType}_{session.TrackName}_{session.SessionTime:yyyyMMdd}.png");
            var preview = new ShareCardPreviewWindow(bmp, safeName) { Owner = this };
            preview.ShowDialog();
        }
    }

    private static string SanitizeExportName(string raw)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        return new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private void OpenResultsFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath)) return;
        var dir = Path.Combine(_config.LmuGamePath, "UserData", "Log", "Results");
        OpenFolderInExplorer(dir);
    }

}
