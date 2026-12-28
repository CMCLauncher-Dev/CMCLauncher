// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 自动切换背景辅助逻辑：扫描指定文件夹中的背景图片/视频、规范化切换间隔，
// 并按顺序轮换当前激活的背景路径。
//
// Auto-switch background helper: scans a configured folder for supported
// background images/videos, clamps the switching interval, and cycles through
// active background paths in deterministic order.
// ============================================================================

using System.IO;

namespace CMCLauncher;

public static class BackgroundSlideshow
{
    public const int MinIntervalSeconds = 5;
    public const int MaxIntervalSeconds = 86400;
    public const int DefaultIntervalSeconds = 60;

    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ".png",
        ".jpg",
        ".jpeg",
        ".bmp",
        ".webp",
        ".gif",
    };

    public static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ".mp4",
        ".mkv",
        ".webm",
        ".mov",
        ".m4v",
        ".avi",
        ".wmv",
        ".mpg",
        ".mpeg",
    };

    public static int ClampIntervalSeconds(int seconds) =>
        Math.Clamp(seconds, MinIntervalSeconds, MaxIntervalSeconds);

    public static bool IsSupportedFile(string? path, bool includeVideos)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        var ext = Path.GetExtension(path);
        return ImageExtensions.Contains(ext) || (includeVideos && VideoExtensions.Contains(ext));
    }

    public static IReadOnlyList<string> EnumerateFiles(string? folder, bool includeVideos)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return [];
        try
        {
            if (!Directory.Exists(folder))
                return [];
            return Directory
                .EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly)
                .Where(path => IsSupportedFile(path, includeVideos))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    public static string? NextBackground(string? folder, string? currentPath, bool includeVideos)
    {
        var files = EnumerateFiles(folder, includeVideos);
        if (files.Count == 0)
            return null;
        if (!string.IsNullOrWhiteSpace(currentPath))
        {
            for (var i = 0; i < files.Count; i++)
            {
                if (string.Equals(files[i], currentPath, StringComparison.OrdinalIgnoreCase))
                    return files[(i + 1) % files.Count];
            }
        }
        return files[0];
    }

    public static string? ResolveActiveBackground(
        Settings settings,
        string? currentAutoPath,
        bool includeVideos
    )
    {
        if (!settings.AutoSwitchBackground)
            return settings.CustomBackground;

        var files = EnumerateFiles(settings.AutoSwitchBackgroundFolder, includeVideos);
        if (files.Count == 0)
            return null;
        if (
            !string.IsNullOrWhiteSpace(currentAutoPath)
            && files.Any(path => string.Equals(path, currentAutoPath, StringComparison.OrdinalIgnoreCase))
        )
            return currentAutoPath;
        return files[0];
    }
}
