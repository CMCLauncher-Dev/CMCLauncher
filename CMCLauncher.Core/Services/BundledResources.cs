// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 捆绑资源管理：访问与管理随启动器分发的内置资源。
//
// Bundled  resources  management:  accesses  and  manages  built-in  resources 
// shipped  with  the  launcher.
// ============================================================================

// ============================================================================
// 自带资源管理：语言包与主题的自带/用户文件合并、清理与哈希比较。
//
// Bundled resource management: merging and cleanup of bundled vs. user
// locale/theme files, plus content hashing for comparison.
// ============================================================================

using System.Security.Cryptography;
using System.Text;

namespace CMCLauncher;

// 自带的语言包和主题放在 locales/Default、themes/Default，随每次发布整体替换；
// 外层目录只放用户新增或修改的文件，同名时优先于自带文件。
// Bundled locales and themes live in locales/Default and themes/Default and are
// replaced wholesale on every release; the outer directory holds only user-added
// or modified files, which take precedence over bundled files with the same name.
public static class BundledResources
{
    // 自带资源子目录名。
    // Name of the bundled-resource subdirectory.
    public const string DefaultFolder = "Default";

    // 历史版本自带文件的 SHA-256 哈希集合（懒加载自内嵌资源 BundledHistory）。
    // SHA-256 hash set of bundled files from previous releases (lazily loaded
    // from the embedded resource BundledHistory).
    static readonly Lazy<HashSet<string>> History = new(LoadHistory);

    // 返回某资源目录下自带资源子目录（Default）的完整路径。
    // Returns the full path of the bundled-resource subdirectory (Default)
    // under the given resource directory.
    public static string DefaultDirectory(string directory) =>
        Path.Combine(directory, DefaultFolder);

    // 自带文件在前、用户文件在后，调用方按顺序合并即可让用户文件覆盖自带文件。
    // Yields bundled files first, then user files; callers merge in order so
    // user files override bundled files with the same name.
    public static IEnumerable<(string Path, bool Bundled)> JsonFiles(string directory)
    {
        foreach (var (folder, bundled) in new[] { (DefaultDirectory(directory), true), (directory, false) })
        {
            if (!Directory.Exists(folder))
                continue;
            foreach (
                var path in Directory
                    .EnumerateFiles(folder, "*.json")
                    .OrderBy(p => p, StringComparer.Ordinal)
            )
                yield return (path, bundled);
        }
    }

    // 旧版本把自带文件直接复制到外层目录，且之后从不覆盖，会一直遮住新版的 Default。
    // 内容与历史自带版本或当前 Default 完全一致的文件说明用户没改过，删除后即可回落到 Default。
    // Older versions copied bundled files directly into the outer directory and
    // never overwrote them, so they kept shadowing the new Default files. Files
    // whose content exactly matches a historical bundled version or the current
    // Default were never modified by the user; deleting them falls back to Default.
    public static int RemoveStaleCopies(
        string directory, string resourceGroup, Action<string>? diagnostic = null
    )
    {
        var removed = 0;
        try
        {
            if (!Directory.Exists(directory))
                return 0;
            foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
            {
                try
                {
                    if (new FileInfo(path).Length > 4_000_000)
                        continue;
                    var hash = ContentHash(File.ReadAllBytes(path));
                    var current = Path.Combine(DefaultDirectory(directory), Path.GetFileName(path));
                    if (
                        !History.Value.Contains(hash)
                        && !(File.Exists(current) && ContentHash(File.ReadAllBytes(current)) == hash)
                        && !MatchesEmbedded(resourceGroup, Path.GetFileName(path), hash)
                    )
                        continue;
                    File.Delete(path);
                    removed++;
                    diagnostic?.Invoke("Removed unmodified bundled copy: " + Path.GetFileName(path));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    diagnostic?.Invoke(
                        "Bundled copy cleanup skipped: " + Path.GetFileName(path) + " · " + ex.Message
                    );
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diagnostic?.Invoke("Bundled copy cleanup unavailable: " + ex.Message);
        }
        return removed;
    }

    // 判断文件哈希是否与程序集内嵌的同名资源一致（即用户未修改过）。
    // Checks whether the file hash matches the same-named embedded assembly
    // resource (i.e. the user never modified it).
    static bool MatchesEmbedded(string resourceGroup, string name, string hash)
    {
        using var stream = typeof(BundledResources).Assembly.GetManifestResourceStream(
            $"CMCLauncher.{resourceGroup}.{name.ToLowerInvariant()}"
        );
        if (stream == null)
            return false;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return ContentHash(bytes.ToArray()) == hash;
    }

    // 换行符、BOM 和末尾空白随签出与打包方式变化，比较前统一去掉。
    // Line endings, BOM, and trailing whitespace vary with checkout and
    // packaging; they are normalized away before comparison.
    public static string ContentHash(byte[] data)
    {
        var text = new UTF8Encoding(false).GetString(data);
        if (text.Length > 0 && text[0] == '\uFEFF')
            text = text[1..];
        text = text.Replace("\r\n", "\n").TrimEnd();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    // 从内嵌资源 BundledHistory 加载历史自带文件的哈希集合。
    // Loads the hash set of historical bundled files from the embedded
    // resource BundledHistory.
    static HashSet<string> LoadHistory()
    {
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        using var stream = typeof(BundledResources).Assembly.GetManifestResourceStream(
            "CMCLauncher.BundledHistory"
        );
        if (stream == null)
            return hashes;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.Length == 64 && !line.StartsWith('#'))
                hashes.Add(line);
        }
        return hashes;
    }
}