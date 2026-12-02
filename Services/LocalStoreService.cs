using System.IO;
using System.Text.Json;
using LMUGarage.Models;

namespace LMUGarage.Services;

public sealed class LocalStoreService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string DataDirectory { get; }
    public string ConfigPath { get; }
    public string BackupsDirectory { get; }

    public LocalStoreService()
    {
        var baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LMUGarage");

        DataDirectory = baseDir;
        ConfigPath = Path.Combine(baseDir, "config.json");
        BackupsDirectory = Path.Combine(baseDir, "backups");

        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(BackupsDirectory);
    }

    public AppConfig LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (cfg != null)
                {
                    cfg.SetupAnnotations ??= new Dictionary<string, SetupAnnotation>(StringComparer.OrdinalIgnoreCase);
                    return cfg;
                }
            }
        }
        catch
        {
            // Fall back to fresh config
        }

        return new AppConfig();
    }

    public void SaveConfig(AppConfig config)
    {
        Directory.CreateDirectory(DataDirectory);
        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(ConfigPath, json);
    }
}
