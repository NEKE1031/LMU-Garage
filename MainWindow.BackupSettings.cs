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
    // ==================== PAGE 3: BACKUP VAULT ====================

    private void LoadBackupsAndPlugins(List<BackupSnapshot>? preloadedBackups = null, List<DetectedPluginInfo>? preloadedPlugins = null)
    {
        GridBackups.ItemsSource = preloadedBackups ?? BackupService.ListBackups(_store.BackupsDirectory);
        GridPlugins.ItemsSource = preloadedPlugins ?? BackupService.DetectInstalledPlugins(_config.LmuGamePath);
    }

    private void DeleteBackup_Click(object sender, RoutedEventArgs e)
    {
        if (GridBackups.SelectedItem is not BackupSnapshot selected)
        {
            MessageBox.Show("请先在列表中选中一份要删除的历史备份。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"确定要永久删除这份备份快照吗？\n\n时间：{selected.CreatedAtText}\n备注：{selected.Note}\n大小：{selected.SizeText}",
            "确认删除备份",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            BackupService.DeleteBackup(selected);
            LoadBackupsAndPlugins();
            UpdateHomeOverview(activeGameCarName: null);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"删除备份失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        if (!LmuPathDetector.IsValidLmuRoot(_config.LmuGamePath))
        {
            MessageBox.Show("请先设置正确的 LMU 游戏目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var note = TxtBackupNote.Text.Trim();
            var includeSetups = ChkBackupSetups.IsChecked == true;
            var snap = BackupService.CreateBackup(_config.LmuGamePath, _store.BackupsDirectory, note, includeSetups);
            LoadBackupsAndPlugins();
            MessageBox.Show($"备份成功！已打包 {snap.FileCount} 个文件（{snap.SizeText}）。", "备份完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"备份失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (GridBackups.SelectedItem is not BackupSnapshot selected)
        {
            MessageBox.Show("请先在列表中选中一份要恢复的历史备份。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"确定要恢复这份备份吗？\n\n时间：{selected.CreatedAtText}\n备注：{selected.Note}\n范围：{selected.ScopeText}\n\n（请先关闭 LMU 游戏。恢复前本软件会自动为你再存一份“恢复前保护备份”，不用担心覆盖出错！）",
            "确认恢复备份",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            var (restored, _) = BackupService.RestoreBackup(_config.LmuGamePath, _store.BackupsDirectory, selected);
            RefreshAllData();
            MessageBox.Show($"恢复完成！共还原了 {restored} 个文件，并已自动生成一份保护备份。", "恢复成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"恢复失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenBackupsFolder_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderInExplorer(_store.BackupsDirectory);
    }

    // ==================== PAGE 4: PATH SETTINGS ====================

    private void AutoDetectPath_Click(object sender, RoutedEventArgs e)
    {
        var detected = LmuPathDetector.DetectLmuGamePath();
        if (string.IsNullOrWhiteSpace(detected))
        {
            MessageBox.Show("未能自动找到 LMU 目录，请点击「手动选择」指定游戏根目录。", "未找到", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _config.LmuGamePath = detected;
        _store.SaveConfig(_config);
        RefreshAllData();
        MessageBox.Show($"已自动识别到 LMU 目录：\n{detected}", "识别成功", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BrowseGamePath_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择 Le Mans Ultimate 游戏根目录（包含 UserData 文件夹）"
        };

        if (dialog.ShowDialog() != true)
            return;

        if (!LmuPathDetector.IsValidLmuRoot(dialog.FolderName))
        {
            MessageBox.Show("该文件夹下没有找到 UserData 目录，请确认选的是 Le Mans Ultimate 根目录。", "目录无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _config.LmuGamePath = dialog.FolderName;
        _store.SaveConfig(_config);
        RefreshAllData();
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        BtnCheckUpdate.IsEnabled = false;
        BtnCheckUpdate.Content = "⏳ 正在检查...";
        TxtUpdateStatus.Visibility = Visibility.Visible;
        TxtUpdateStatus.Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253));
        TxtUpdateStatus.Text = "正在查询 GitHub 最新 Release 版本...";

        try
        {
            var result = await UpdateCheckService.CheckLatestReleaseAsync();
            if (!result.Success)
            {
                TxtUpdateStatus.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                TxtUpdateStatus.Text = $"⚠️ {result.ErrorMessage}";
                return;
            }

            if (!result.HasUpdate)
            {
                TxtUpdateStatus.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
                TxtUpdateStatus.Text = $"✅ 当前已是最新版本 ({result.CurrentVersion})，无需更新。";
                return;
            }

            TxtUpdateStatus.Foreground = new SolidColorBrush(Color.FromRgb(253, 164, 175));
            TxtUpdateStatus.Text = $"🎉 发现新版本 {result.LatestVersion}（当前 {result.CurrentVersion}），可前往 GitHub Releases 下载更新！";

            string previewNotes = string.IsNullOrWhiteSpace(result.ReleaseNotes)
                ? "（请前往 GitHub Release 页面查看完整更新日志）"
                : (result.ReleaseNotes.Length > 480 ? result.ReleaseNotes[..480] + "\n..." : result.ReleaseNotes);

            var choice = MessageBox.Show(
                $"发现新版本：{result.LatestVersion}（当前版本：{result.CurrentVersion}）\n\n更新内容：\n{previewNotes}\n\n是否现在在浏览器打开 GitHub 下载页面？",
                "发现新版本",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (choice == MessageBoxResult.Yes)
                OpenUrlInBrowser(result.ReleaseUrl);
        }
        finally
        {
            BtnCheckUpdate.IsEnabled = true;
            BtnCheckUpdate.Content = "🔄 检查新版本";
        }
    }

    private void OpenGitHubRepo_Click(object sender, RoutedEventArgs e)
    {
        OpenUrlInBrowser(UpdateCheckService.RepoUrl);
    }

    private static void OpenUrlInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开浏览器：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static void OpenFolderInExplorer(string dir)
    {
        if (!Directory.Exists(dir))
        {
            MessageBox.Show($"目录不存在：\n{dir}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = dir,
            UseShellExecute = true
        });
    }
}
