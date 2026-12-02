using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using LMUGarage.Services;

namespace LMUGarage;

public partial class ImportSetupDialog : Window
{
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly string _sourceFilePath;
    private readonly string _settingsRootDir;

    public string? ImportedFilePath { get; private set; }

    private static readonly string[] DefaultTrackFolders =
    [
        "Monza", "Spa", "LeMans", "Imola", "Fuji", "Bahrain",
        "Interlagos", "Portimao", "Qatar", "Sebring", "Silverstone",
        "COTA", "Barcelona", "PaulRicard"
    ];

    public ImportSetupDialog(string sourceFilePath, string lmuGamePath, string detectedCarName)
    {
        _sourceFilePath = sourceFilePath;
        _settingsRootDir = Path.Combine(lmuGamePath, "UserData", "player", "Settings");

        InitializeComponent();

        TxtSourceFile.Text = $"源文件：{Path.GetFileName(sourceFilePath)}";
        TxtDetectedCar.Text = $"识别车型：{(string.IsNullOrWhiteSpace(detectedCarName) ? "未知车型" : detectedCarName)}";
        TxtTargetFileName.Text = Path.GetFileNameWithoutExtension(sourceFilePath);

        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(_settingsRootDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(_settingsRootDir))
            {
                var name = Path.GetFileName(dir);
                if (!string.IsNullOrWhiteSpace(name))
                    folders.Add(name);
            }
        }
        foreach (var def in DefaultTrackFolders)
            folders.Add(def);

        var sortedFolders = folders.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        ComboTrackFolder.ItemsSource = sortedFolders;

        // Auto-guess best matching track folder from source filename/path
        var probe = sourceFilePath.ToLowerInvariant();
        string? guessed = sortedFolders.FirstOrDefault(f => probe.Contains(f.ToLowerInvariant()));
        if (guessed == null)
        {
            if (probe.Contains("蒙扎") || probe.Contains("monza")) guessed = sortedFolders.FirstOrDefault(f => f.Contains("monza", StringComparison.OrdinalIgnoreCase));
            else if (probe.Contains("斯帕") || probe.Contains("spa")) guessed = sortedFolders.FirstOrDefault(f => f.Contains("spa", StringComparison.OrdinalIgnoreCase));
            else if (probe.Contains("勒芒") || probe.Contains("sarthe") || probe.Contains("lemans")) guessed = sortedFolders.FirstOrDefault(f => f.Contains("lemans", StringComparison.OrdinalIgnoreCase) || f.Contains("mans", StringComparison.OrdinalIgnoreCase));
            else if (probe.Contains("富士") || probe.Contains("fuji")) guessed = sortedFolders.FirstOrDefault(f => f.Contains("fuji", StringComparison.OrdinalIgnoreCase));
            else if (probe.Contains("伊莫拉") || probe.Contains("imola")) guessed = sortedFolders.FirstOrDefault(f => f.Contains("imola", StringComparison.OrdinalIgnoreCase));
            else if (probe.Contains("巴林") || probe.Contains("bahrain")) guessed = sortedFolders.FirstOrDefault(f => f.Contains("bahrain", StringComparison.OrdinalIgnoreCase));
            else if (probe.Contains("赛百灵") || probe.Contains("sebring")) guessed = sortedFolders.FirstOrDefault(f => f.Contains("sebring", StringComparison.OrdinalIgnoreCase));
            else if (probe.Contains("银石") || probe.Contains("silverstone")) guessed = sortedFolders.FirstOrDefault(f => f.Contains("silverstone", StringComparison.OrdinalIgnoreCase));
            else if (probe.Contains("卡塔尔") || probe.Contains("qatar") || probe.Contains("lusail")) guessed = sortedFolders.FirstOrDefault(f => f.Contains("qatar", StringComparison.OrdinalIgnoreCase) || f.Contains("lusail", StringComparison.OrdinalIgnoreCase));
        }

        ComboTrackFolder.Text = guessed ?? sortedFolders.FirstOrDefault() ?? "Monza";

        ComboTrackFolder.SelectionChanged += (_, _) => UpdatePreview();
        ComboTrackFolder.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new RoutedEventHandler((_, _) => UpdatePreview()));
        TxtTargetFileName.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int useDark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int));
            }
        }
        catch { }
    }

    private void UpdatePreview()
    {
        var folder = SanitizeSegment(ComboTrackFolder.Text);
        var name = SanitizeSegment(TxtTargetFileName.Text);
        if (string.IsNullOrWhiteSpace(name)) name = "ImportedSetup";
        if (!name.EndsWith(".svm", StringComparison.OrdinalIgnoreCase)) name += ".svm";

        var trackCn = SvmDictionary.GetTrackNameCn(folder);
        var target = Path.Combine(_settingsRootDir, folder, name);
        TxtTargetPathPreview.Text = $"目标位置（{trackCn}）：{target}";
    }

    private void ConfirmImport_Click(object sender, RoutedEventArgs e)
    {
        var folder = SanitizeSegment(ComboTrackFolder.Text);
        var name = SanitizeSegment(TxtTargetFileName.Text);

        if (string.IsNullOrWhiteSpace(folder))
        {
            MessageBox.Show("请选择或输入目标赛道文件夹名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show("请输入保存的文件名。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!name.EndsWith(".svm", StringComparison.OrdinalIgnoreCase))
            name += ".svm";

        var destDir = Path.Combine(_settingsRootDir, folder);
        var destPath = Path.Combine(destDir, name);

        if (File.Exists(destPath))
        {
            var confirm = MessageBox.Show($"目标位置已存在同名调校：\n{destPath}\n\n是否覆盖？", "文件已存在", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
                return;
        }

        try
        {
            Directory.CreateDirectory(destDir);
            File.Copy(_sourceFilePath, destPath, overwrite: true);
            ImportedFilePath = destPath;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导入调校失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private static string SanitizeSegment(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var invalid = Path.GetInvalidFileNameChars();
        return new string(raw.Trim().Where(c => !invalid.Contains(c)).ToArray());
    }
}
