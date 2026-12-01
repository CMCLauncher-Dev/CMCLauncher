// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// LauncherCore 的部分类：游戏依赖库的准备逻辑 — 库坐标解析、平台 natives
// 选择、classpath 构建与 natives 解压。
//
// A partial class of LauncherCore: game dependency library preparation —
// library coordinate parsing, platform natives selection, classpath
// construction, and natives extraction.
// ============================================================================

using System.IO.Compression;
using System.Text.Json.Nodes;

namespace CMCLauncher;

/// <summary>
/// LauncherCore 的部分类：游戏依赖库的准备逻辑。
/// </summary>
/// <summary>
/// A partial class of LauncherCore: game dependency library preparation.
/// </summary>
public sealed partial class LauncherCore
{
    /// <summary>
    /// 生成库坐标的去重键（group:artifact[:classifier]@extension）。
    /// </summary>
    /// <summary>
    /// Generates the deduplication key for a library coordinate
    /// (group:artifact[:classifier]@extension).
    /// </summary>
    /// <param name="lib">库 JSON 节点。/ The library JSON node.</param>
    /// <returns>坐标键。/ The coordinate key.</returns>
    static string LibraryCoordinateKey(JsonNode lib)
    {
        var coordinate = lib.S("name").Split('@');
        var parts = coordinate[0].Split(':');
        return string.Join(':', parts.Take(2))
            + ":" + (parts.Length > 3 ? parts[3] : "")
            + "@" + (coordinate.Length > 1 ? coordinate[1] : "jar");
    }

    /// <summary>
    /// 获取当前平台的 natives 分类器名称（将 ${arch} 替换为 64/32）。
    /// </summary>
    /// <summary>
    /// Gets the natives classifier name for the current platform (replaces
    /// ${arch} with 64/32).
    /// </summary>
    /// <param name="lib">库 JSON 节点。/ The library JSON node.</param>
    /// <returns>分类器名称（无 natives 返回空字符串）。/ The classifier name (empty string if no natives).</returns>
    static string NativeClassifier(JsonNode lib) =>
        lib["natives"]?.S(MinecraftPlatform.OsName)
            .Replace("${arch}", Environment.Is64BitProcess ? "64" : "32") ?? "";

    /// <summary>
    /// 获取库的 natives 归档下载信息（按当前平台分类器）。
    /// </summary>
    /// <summary>
    /// Gets the natives archive download info for a library (by current
    /// platform classifier).
    /// </summary>
    /// <param name="lib">库 JSON 节点。/ The library JSON node.</param>
    /// <returns>natives 归档 JSON（无则返回 null）。/ The natives archive JSON (null if none).</returns>
    static JsonNode? NativeArchive(JsonNode lib)
    {
        var classifier = NativeClassifier(lib);
        return classifier.Length > 0 ? lib["downloads"]?["classifiers"]?[classifier] : null;
    }

    /// <summary>
    /// 获取当前平台生效的库列表（按规则过滤、按坐标+分类器去重）。
    /// 先选择平台。某些清单会为多个操作系统列出相同坐标，
    /// 然后重复列出以声明独立的 natives 归档。
    /// </summary>
    /// <summary>
    /// Gets the effective library list for the current platform (filtered by
    /// rules, deduplicated by coordinate + classifier).
    /// Select the platform first. Some manifests list the same coordinate for
    /// multiple OSes, then repeat it to declare a separate native archive.
    /// </summary>
    /// <param name="version">版本档案 JSON。/ The version profile JSON.</param>
    /// <returns>生效的库列表。/ The effective library list.</returns>
    internal static IReadOnlyList<JsonNode> EffectiveLibraries(JsonNode version) =>
        version["libraries"].Items()
            .Where(lib => Allowed(lib["rules"]))
            .DistinctBy(lib => (LibraryCoordinateKey(lib), NativeClassifier(lib)))
            .ToArray();

    /// <summary>
    /// 预下载与启动共用同一套库准备逻辑：
    /// 相同的顺序、平台规则与 natives 排除项。
    /// 下载全部 classpath 库与当前平台的 natives 库，
    /// 将 natives 解压到 natives 目录，返回去重后的 classpath 文件列表。
    /// </summary>
    /// <summary>
    /// Pre-download and launch share the same library preparation logic:
    /// the same order, platform rules, and natives exclusions.
    /// Downloads all classpath libraries and the current platform's natives
    /// libraries, extracts natives to the natives directory, and returns the
    /// deduplicated classpath file list.
    /// </summary>
    /// <param name="version">版本档案 JSON。/ The version profile JSON.</param>
    /// <param name="storage">存储目录。/ The storage directory.</param>
    /// <param name="natives">natives 解压目录（null 表示不处理 natives）。/ The natives extraction directory (null to skip natives).</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <param name="report">进度报告回调。/ The progress report callback.</param>
    /// <param name="transferFile">传输文件回调（实例传输用）。/ The transfer file callback (for instance transfer).</param>
    /// <returns>去重后的 classpath 文件列表。/ The deduplicated classpath file list.</returns>
    async Task<List<string>> PrepareLibraries(
        JsonNode version,
        string storage,
        string? natives,
        CancellationToken ct,
        Action<int, int>? report = null,
        Action<string>? transferFile = null
    )
    {
        IReadOnlyList<JsonNode> libraries = transferFile == null
            ? EffectiveLibraries(version)
            : version["libraries"].Items().ToArray();
        // classpath[index] 记录第 index 个库的 classpath 文件路径；
        // nativeFiles[index] 记录第 index 个库的 natives 文件与解压排除项。
        // classpath[index] records the classpath file path of the index-th
        // library; nativeFiles[index] records the natives file and extraction
        // exclusions of the index-th library.
        var classpath = new string?[libraries.Count];
        var nativeFiles = new (string File, string[] Exclusions)?[libraries.Count];
        var artifactKeys = new HashSet<string>(StringComparer.Ordinal);
        var downloads = libraries.Select((lib, index) =>
        {
            var key = LibraryCoordinateKey(lib);
            var artifact = lib["downloads"]?["artifact"];
            var includeArtifact = (artifact != null || lib["downloads"] == null) && (transferFile != null || artifactKeys.Add(key));
            var native = NativeArchive(lib);
            return (lib, index, includeArtifact, artifact, native);
        }).ToArray();
        var done = 0;
        await DownloadMany(
            downloads,
            async (item, token) =>
            {
                var (lib, index, includeArtifact, artifact, native) = item;
                // 下载 classpath 构件：优先使用 downloads.artifact，
                // 否则由 Maven 坐标推导路径与 URL。
                // Downloads the classpath artifact: prefers downloads.artifact,
                // otherwise derives the path and URL from the Maven coordinate.
                if (includeArtifact)
                {
                    var relative = artifact?.S("path") ?? Maven(lib.S("name"));
                    var file = Store.SafePath(storage, "libraries/" + relative);
                    await Download(
                        artifact?.S("url")
                            ?? lib.S("url", "https://libraries.minecraft.net/").TrimEnd('/')
                                + "/"
                                + relative,
                        file,
                        artifact?.S("sha1"),
                        size: artifact?["size"]?.GetValue<long>(),
                        ct: token
                    );
                    classpath[index] = file;
                    transferFile?.Invoke(file);
                }
                // 下载当前平台的 natives 库（按操作系统名选择 classifier，
                // 并将 ${arch} 替换为 64/32）。
                // Downloads the current platform's natives libraries (selects
                // the classifier by OS name and replaces ${arch} with 64/32).
                if (transferFile != null)
                {
                    var classifiers = lib["downloads"]?["classifiers"] as JsonObject;
                    if (classifiers != null && lib["natives"] is JsonObject platformNatives)
                    {
                        var names = platformNatives.SelectMany(entry =>
                        {
                            var name = entry.Value?.ToString() ?? "";
                            return new[] { name.Replace("${arch}", "64"), name.Replace("${arch}", "32") };
                        }).Distinct();
                        foreach (var name in names)
                        {
                            if (classifiers[name] is not JsonObject archive)
                                continue;
                            var file = Store.SafePath(storage, "libraries/" + archive.S("path"));
                            await Download(archive.S("url"), file, archive.S("sha1"), size: archive.Int("size"), ct: token);
                            transferFile(file);
                        }
                    }
                }
                else if (native != null)
                {
                    var file = Store.SafePath(storage, "libraries/" + native.S("path"));
                    await Download(
                        native.S("url"),
                        file,
                        native.S("sha1"),
                        size: native.Int("size"),
                        ct: token
                    );
                    nativeFiles[index] = (
                        file,
                        new[] { "META-INF/" }
                            .Concat(
                                lib["extract"]?["exclude"].Items().Select(n => n.ToString()) ?? []
                            )
                            .Distinct()
                            .ToArray()
                    );
                }
                report?.Invoke(Interlocked.Increment(ref done), libraries.Count);
            },
            ct
        );
        // 将各 natives 库（ZIP）解压到 natives 目录，
        // 跳过 META-INF/ 及版本 JSON 中声明的排除项。
        // Extracts each natives library (ZIP) to the natives directory,
        // skipping META-INF/ and exclusions declared in the version JSON.
        foreach (var entry in nativeFiles)
        {
            ct.ThrowIfCancellationRequested();
            if (entry is not { } native)
                continue;
            using var zip = ZipFile.OpenRead(native.File);
            await Extract(zip, natives!, exclusions: native.Exclusions, ct: ct);
        }
        // 返回去重后的 classpath 文件列表。
        // Returns the deduplicated classpath file list.
        return classpath
            .Where(p => p != null)
            .Select(p => p!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
