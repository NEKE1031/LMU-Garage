using System.IO;
using System.IO.Compression;
using System.Text.Json;
using LMUGarage.Models;

namespace LMUGarage.Services;

public static class BackupService
{
    private const string ManifestEntryName = "lmu-garage-manifest.json";

    private static readonly string[] CoreRelativeFiles =
    [
        @"UserData\Config_DX11.ini",
        @"UserData\player\Settings.JSON",
        @"UserData\player\current controls.json",
        @"UserData\player\gamepad.json",
        @"UserData\player\Multiplayer.JSON",
        @"UserData\player\CustomPluginVariables.JSON",
        @"UserData\player\FavoriteAndFixedSetups.gal"
    ];

    private sealed class SnapshotManifest
    {
        public DateTime CreatedAt { get; set; }
        public string Note { get; set; } = string.Empty;
        public bool IncludesSetups { get; set; }
        public int FileCount { get; set; }
    }

    public static List<DetectedPluginInfo> DetectInstalledPlugins(string lmuGamePath)
    {
        var list = new List<DetectedPluginInfo>();
        var pluginsDir = Path.Combine(lmuGamePath, "Plugins");
        if (!Directory.Exists(pluginsDir))
            return list;

        foreach (var dll in Directory.EnumerateFiles(pluginsDir, "*.dll", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(dll);
            string hint = name.Contains("SharedMemory", StringComparison.OrdinalIgnoreCase)
                ? "实时遥测数据共享插件"
                : name.Contains("ChatTransceiver", StringComparison.OrdinalIgnoreCase)
                    ? "游戏内聊天收发插件"
                    : "第三方 LMU 插件";

            list.Add(new DetectedPluginInfo
            {
                FileName = name,
                SourceHint = hint
            });
        }

        return list;
    }

    public static BackupSnapshot CreateBackup(string lmuGamePath, string backupsDir, string note, bool includeSetups)
    {
        Directory.CreateDirectory(backupsDir);
        var now = DateTime.Now;
        var safeNote = SanitizeFileName(string.IsNullOrWhiteSpace(note) ? "手动备份" : note.Trim());
        var baseName = $"LMU_Backup_{now:yyyyMMdd_HHmmss}_{safeNote}";
        var fileName = $"{baseName}.zip";
        var zipPath = Path.Combine(backupsDir, fileName);
        int suffix = 1;
        while (File.Exists(zipPath))
        {
            fileName = $"{baseName}_{suffix++}.zip";
            zipPath = Path.Combine(backupsDir, fileName);
        }

        int count = 0;
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (var relPath in CoreRelativeFiles)
            {
                var fullPath = Path.Combine(lmuGamePath, relPath);
                if (File.Exists(fullPath))
                {
                    archive.CreateEntryFromFile(fullPath, relPath.Replace('\\', '/'), CompressionLevel.Optimal);
                    count++;
                }
            }

            if (includeSetups)
            {
                var settingsDir = Path.Combine(lmuGamePath, "UserData", "player", "Settings");
                if (Directory.Exists(settingsDir))
                {
                    foreach (var svm in Directory.EnumerateFiles(settingsDir, "*.svm", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(lmuGamePath, svm).Replace('\\', '/');
                        archive.CreateEntryFromFile(svm, rel, CompressionLevel.Optimal);
                        count++;
                    }
                }
            }

            var manifest = new SnapshotManifest
            {
                CreatedAt = now,
                Note = string.IsNullOrWhiteSpace(note) ? "手动备份" : note.Trim(),
                IncludesSetups = includeSetups,
                FileCount = count
            };
            var manifestEntry = archive.CreateEntry(ManifestEntryName);
            using var writer = new StreamWriter(manifestEntry.Open());
            writer.Write(JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        }

        var fi = new FileInfo(zipPath);
        return new BackupSnapshot
        {
            FilePath = zipPath,
            FileName = fileName,
            CreatedAt = now,
            Note = string.IsNullOrWhiteSpace(note) ? "手动备份" : note.Trim(),
            SizeBytes = fi.Length,
            FileCount = count,
            IncludesSetups = includeSetups
        };
    }

    public static List<BackupSnapshot> ListBackups(string backupsDir)
    {
        var list = new List<BackupSnapshot>();
        if (!Directory.Exists(backupsDir))
            return list;

        foreach (var zipPath in Directory.EnumerateFiles(backupsDir, "*.zip", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var fi = new FileInfo(zipPath);
                SnapshotManifest? manifest = null;
                int entryCount = 0;

                using (var archive = ZipFile.OpenRead(zipPath))
                {
                    entryCount = archive.Entries.Count;
                    var manifestEntry = archive.GetEntry(ManifestEntryName);
                    if (manifestEntry != null)
                    {
                        using var reader = new StreamReader(manifestEntry.Open());
                        manifest = JsonSerializer.Deserialize<SnapshotManifest>(reader.ReadToEnd());
                    }
                }

                list.Add(new BackupSnapshot
                {
                    FilePath = zipPath,
                    FileName = fi.Name,
                    CreatedAt = manifest?.CreatedAt ?? fi.LastWriteTime,
                    Note = manifest?.Note ?? Path.GetFileNameWithoutExtension(fi.Name),
                    SizeBytes = fi.Length,
                    FileCount = manifest?.FileCount ?? Math.Max(0, entryCount - 1),
                    IncludesSetups = manifest?.IncludesSetups ?? false
                });
            }
            catch
            {
                // Skip corrupted zip
            }
        }

        return list.OrderByDescending(b => b.CreatedAt).ToList();
    }

    public static (int restoredFiles, BackupSnapshot safetyBackup) RestoreBackup(
        string lmuGamePath,
        string backupsDir,
        BackupSnapshot snapshot)
    {
        // Always create an automatic safety backup before touching any file!
        var safety = CreateBackup(lmuGamePath, backupsDir, "恢复前自动保护备份", snapshot.IncludesSetups);

        int restored = 0;
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(lmuGamePath)) + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(snapshot.FilePath);
        foreach (var entry in archive.Entries)
        {
            if (string.Equals(entry.FullName, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            var destPath = Path.GetFullPath(Path.Combine(normalizedRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            // Strict Zip-slip guard (requires trailing directory separator on root)
            if (!destPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                continue;

            var dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            entry.ExtractToFile(destPath, overwrite: true);
            restored++;
        }

        return (restored, safety);
    }

    public static void DeleteBackup(BackupSnapshot snapshot)
    {
        if (File.Exists(snapshot.FilePath))
            File.Delete(snapshot.FilePath);
    }

    private static string SanitizeFileName(string input)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(input.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return cleaned.Length > 24 ? cleaned[..24] : cleaned;
    }
}
