using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace LMUGarage.Services;

public sealed class UpdateCheckResult
{
    public bool Success { get; init; }
    public bool HasUpdate { get; init; }
    public string CurrentVersion { get; init; } = string.Empty;
    public string LatestVersion { get; init; } = string.Empty;
    public string ReleaseUrl { get; init; } = UpdateCheckService.ReleasesPageUrl;
    public string ReleaseNotes { get; init; } = string.Empty;
    public string ErrorMessage { get; init; } = string.Empty;
}

public static class UpdateCheckService
{
    public const string RepoUrl = "https://github.com/NEKE1031/LMU-Garage";
    public const string ReleasesPageUrl = "https://github.com/NEKE1031/LMU-Garage/releases";
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/NEKE1031/LMU-Garage/releases/latest";

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    static UpdateCheckService()
    {
        SharedHttp.DefaultRequestHeaders.UserAgent.ParseAdd($"LMUGarage/{GetCurrentVersionString()}");
        SharedHttp.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public static Version GetCurrentVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v == null ? new Version(1, 0, 0) : new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
    }

    public static string GetCurrentVersionString()
    {
        var v = GetCurrentVersion();
        return $"{v.Major}.{v.Minor}.{v.Build}";
    }

    public static async Task<UpdateCheckResult> CheckLatestReleaseAsync()
    {
        var currentVer = GetCurrentVersion();
        var currentText = $"v{currentVer.Major}.{currentVer.Minor}.{currentVer.Build}";

        try
        {
            using var resp = await SharedHttp.GetAsync(LatestReleaseApiUrl);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    CurrentVersion = currentText,
                    ErrorMessage = $"GitHub 返回状态 {(int)resp.StatusCode}，请稍后再试或直接打开仓库主页查看。"
                };
            }

            await using var stream = await resp.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            var root = doc.RootElement;

            string tagName = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? string.Empty).Trim() : string.Empty;
            string htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? (urlEl.GetString() ?? ReleasesPageUrl).Trim() : ReleasesPageUrl;
            string body = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? string.Empty).Trim() : string.Empty;

            if (string.IsNullOrWhiteSpace(tagName))
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    CurrentVersion = currentText,
                    ErrorMessage = "未解析到最新版本号，请前往 GitHub Releases 查看。"
                };
            }

            string cleanTag = tagName.TrimStart('v', 'V');
            bool parsed = Version.TryParse(cleanTag, out var latestVer);
            bool hasUpdate = parsed && latestVer != null && latestVer > currentVer;

            return new UpdateCheckResult
            {
                Success = true,
                HasUpdate = hasUpdate,
                CurrentVersion = currentText,
                LatestVersion = tagName.StartsWith('v') || tagName.StartsWith('V') ? tagName : $"v{tagName}",
                ReleaseUrl = string.IsNullOrWhiteSpace(htmlUrl) ? ReleasesPageUrl : htmlUrl,
                ReleaseNotes = body
            };
        }
        catch (TaskCanceledException)
        {
            return new UpdateCheckResult
            {
                Success = false,
                CurrentVersion = currentText,
                ErrorMessage = "连接 GitHub 超时，请检查网络或手动访问仓库主页。"
            };
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult
            {
                Success = false,
                CurrentVersion = currentText,
                ErrorMessage = $"检查更新失败：{ex.Message}"
            };
        }
    }
}
