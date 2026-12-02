namespace LMUGarage.Models;

public sealed class BackupSnapshot
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public string Note { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public int FileCount { get; set; }
    public bool IncludesSetups { get; set; }

    public string CreatedAtText => CreatedAt.ToString("yyyy-MM-dd HH:mm:ss");
    public string SizeText => SizeBytes >= 1024 * 1024
        ? $"{SizeBytes / (1024.0 * 1024.0):F2} MB"
        : $"{SizeBytes / 1024.0:F1} KB";
    public string ScopeText => IncludesSetups ? "核心设置 + 全部调校" : "仅核心游戏设置";
}

public sealed class DetectedPluginInfo
{
    public string FileName { get; set; } = string.Empty;
    public string SourceHint { get; set; } = string.Empty;
}
