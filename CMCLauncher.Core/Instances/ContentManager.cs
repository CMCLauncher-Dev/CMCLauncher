// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 内容管理：Mod/资源包/着色器/数据包元数据解析、图标提取、语言识别、
// 文件夹定位、启停切换与外部导入。
//
// Content management: Mod/resource pack/shader/data pack metadata parsing,
// icon extraction, language detection, folder location, enable/disable
// toggling, and external import.
// ============================================================================

using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CMCLauncher;

/// <summary>
/// Mod/资源包元数据容器。
/// </summary>
/// <summary>
/// Mod/resource pack metadata container.
/// </summary>
public sealed record ContentItem(
    string File,
    string Name,
    string Version,
    string Loader,
    string Description,
    bool Enabled,
    bool Recognized
)
{
    public override string ToString() => $"{Name}  {Version}  {Loader}\n{Description}\n{File}";
}

/// <summary>
/// 内容管理 — Mod 元数据解析、图标提取、语言识别、文件夹定位。
/// </summary>
/// <summary>
/// Content management — Mod metadata parsing, icon extraction, language
/// detection, folder location.
/// </summary>
public static class ContentManager
{
    /// <summary>
    /// 从 JAR 包中提取 Mod ID（支持 Fabric/Quilt/Forge/NeoForge/Legacy 格式）。
    /// </summary>
    /// <summary>
    /// Extracts Mod IDs from a JAR package (supports Fabric/Quilt/Forge/
    /// NeoForge/Legacy formats).
    /// </summary>
    /// <param name="file">JAR 文件路径。/ JAR file path.</param>
    /// <returns>提取到的 Mod ID 集合。/ The set of extracted Mod IDs.</returns>
    public static HashSet<string> ModIds(string file)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var zip = ZipFile.OpenRead(file);
            // 从 JAR 中读取指定路径的文本条目，超过 2MB 视为异常直接跳过
            // Reads a text entry at the given path from the JAR; entries
            // exceeding 2MB are treated as abnormal and skipped.
            string? Read(string path)
            {
                var entry = zip.GetEntry(path);
                if (entry == null || entry.Length > 2 * 1024 * 1024)
                    return null;
                using var reader = new StreamReader(entry.Open());
                return reader.ReadToEnd();
            }
            // 按加载器优先级依次尝试：Fabric/Quilt JSON → Forge/NeoForge TOML → 旧版 mcmod.info
            // Tries loaders in priority order: Fabric/Quilt JSON →
            // Forge/NeoForge TOML → legacy mcmod.info.
            foreach (var path in new[] { "fabric.mod.json", "quilt.mod.json" })
                if (Read(path) is string json)
                {
                    var data = JsonNode.Parse(json) as JsonObject;
                    var id = (path.StartsWith("quilt") ? data?["quilt_loader"] as JsonObject : data).S("id");
                    if (id.Length > 0)
                        ids.Add(id);
                }
            foreach (var path in new[] { "META-INF/mods.toml", "META-INF/neoforge.mods.toml" })
                if (Read(path) is string toml)
                    foreach (
                        Match block in Regex.Matches(
                            toml,
                            @"(?ms)^\s*\[\[mods\]\]\s*$(.*?)(?=^\s*\[|\z)"
                        )
                    )
                    foreach (
                        Match match in Regex.Matches(
                            block.Groups[1].Value,
                            "(?m)^\\s*modId\\s*=\\s*[\"']([^\"']+)"
                        )
                    )
                        ids.Add(match.Groups[1].Value);
            if (Read("mcmod.info") is string legacy)
            {
                var data = JsonNode.Parse(legacy);
                foreach (
                    var mod in (
                        data is JsonArray array ? array : (data as JsonObject)?["modList"] as JsonArray
                    ).Items().OfType<JsonObject>()
                )
                    if (mod.S("modid").Length > 0)
                        ids.Add(mod.S("modid"));
            }
        }
        catch (Exception ex)
            when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { }
        return ids;
    }

    /// <summary>
    /// 从 JAR 包中提取 Mod 图标（返回 PNG 字节数组）。
    /// </summary>
    /// <summary>
    /// Extracts the Mod icon from a JAR package (returns PNG byte array).
    /// </summary>
    /// <param name="file">JAR 文件路径。/ JAR file path.</param>
    /// <returns>图标字节数组，未找到时返回 null。/ Icon byte array, or null if not found.</returns>
    public static byte[]? Icon(string file)
    {
        try
        {
            using var zip = ZipFile.OpenRead(file);
            string? Metadata(string path)
            {
                var entry = zip.Entries.FirstOrDefault(e =>
                    e.FullName.Equals(path, StringComparison.OrdinalIgnoreCase)
                );
                if (entry == null || entry.Length > 2 * 1024 * 1024)
                    return null;
                using var reader = new StreamReader(entry.Open());
                return reader.ReadToEnd();
            }
            // 图标解析优先级：Fabric icon 字段（多尺寸时选最接近 64px 的）→ Quilt metadata.icon → Forge/NeoForge logoFile → 旧版 mcmod.info logoFile
            // Icon resolution priority: Fabric icon field (picks the size
            // closest to 64px when multiple) → Quilt metadata.icon →
            // Forge/NeoForge logoFile → legacy mcmod.info logoFile.
            string? icon = null;
            if (Metadata("fabric.mod.json") is string fabric)
            {
                var value = JsonNode.Parse(fabric)?["icon"];
                icon =
                    value is JsonValue ? value.ToString()
                    : value is JsonObject icons
                        ? icons
                            .OrderBy(p =>
                                int.TryParse(p.Key, out var n) ? Math.Abs(n - 64) : int.MaxValue
                            )
                            .FirstOrDefault()
                            .Value?.ToString()
                    : null;
            }
            if (icon == null && Metadata("quilt.mod.json") is string quilt)
                icon = JsonNode.Parse(quilt)?["quilt_loader"]?["metadata"]?.S("icon");
            foreach (var path in new[] { "META-INF/neoforge.mods.toml", "META-INF/mods.toml" })
                if (icon == null && Metadata(path) is string toml)
                    icon = Regex
                        .Match(toml, "(?m)^\\s*logoFile\\s*=\\s*[\\\"']([^\\\"']+)")
                        .Groups[1]
                        .Value;
            if (string.IsNullOrEmpty(icon) && Metadata("mcmod.info") is string legacy)
            {
                var data = JsonNode.Parse(legacy);
                icon = (data is JsonArray a ? a : data?["modList"] as JsonArray)
                    ?.FirstOrDefault()
                    ?.S("logoFile");
            }
            var image = zip.Entries.FirstOrDefault(e =>
                !string.IsNullOrWhiteSpace(icon)
                && e.FullName.Equals(icon.TrimStart('/'), StringComparison.OrdinalIgnoreCase)
            );
            if (image == null || image.Length <= 0 || image.Length > 4 * 1024 * 1024)
                return null;
            using var source = image.Open();
            using var bytes = new MemoryStream();
            source.CopyTo(bytes);
            return bytes.ToArray();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 将系统 locale 映射为 Minecraft 语言标识符 (zh_cn / en_us / ja_jp 等)。
    /// </summary>
    /// <summary>
    /// Maps a system locale to a Minecraft language identifier
    /// (zh_cn / en_us / ja_jp, etc.).
    /// </summary>
    /// <param name="locale">系统 locale 字符串。/ System locale string.</param>
    /// <returns>Minecraft 语言标识符。/ Minecraft language identifier.</returns>
    public static string LanguageFor(string locale)
    {
        var tag = locale.ToLowerInvariant().Replace('_', '-');
        if (tag.StartsWith("zh"))
            return Regex.IsMatch(tag, "tw|hk|mo|hant") ? "zh_tw" : "zh_cn";
        return tag.Split('-')[0] switch
        {
            "ja" => "ja_jp",
            "ko" => "ko_kr",
            "de" => "de_de",
            "fr" => "fr_fr",
            "ru" => "ru_ru",
            "es" => "es_es",
            "pt" => "pt_br",
            _ => "en_us",
        };
    }

    /// <summary>
    /// 写入游戏 options.txt 中的 lang 设置（原子写入：先写 .tmp 再 move）。
    /// </summary>
    /// <summary>
    /// Writes the lang setting into the game's options.txt (atomic write:
    /// writes to .tmp first, then moves).
    /// </summary>
    /// <param name="directory">游戏目录。/ Game directory.</param>
    /// <param name="preference">语言偏好（preserve/auto/具体语言代码）。/ Language preference (preserve/auto/specific language code).</param>
    /// <param name="systemLocale">系统 locale（auto 模式下使用）。/ System locale (used in auto mode).</param>
    public static async Task Language(
        string directory,
        string preference,
        string? systemLocale = null
    )
    {
        await new BackgroundWork();
        if (preference == "preserve")
            return;
        var language =
            preference == "auto"
                ? LanguageFor(systemLocale ?? CultureInfo.CurrentUICulture.Name)
                : preference;
        if (!Regex.IsMatch(language, "^[a-z]{2}_[a-z]{2}$"))
            throw new Exception("游戏语言格式错误");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "options.txt");
        var lines = File.Exists(file)
            ? (await File.ReadAllLinesAsync(file)).Where(x => !x.StartsWith("lang:")).ToList()
            : [];
        lines.Add("lang:" + language);
        var temp = file + "." + Guid.NewGuid() + ".tmp";
        try
        {
            await File.WriteAllLinesAsync(temp, lines);
            File.Move(temp, file, true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    /// <summary>
    /// 根据内容类型返回游戏目录下的对应文件夹路径。
    /// </summary>
    /// <summary>
    /// Returns the corresponding folder path under the game directory based
    /// on the content type.
    /// </summary>
    /// <param name="game">游戏目录。/ Game directory.</param>
    /// <param name="kind">内容类型（mod/resourcepack/shader/datapack）。/ Content type (mod/resourcepack/shader/datapack).</param>
    /// <param name="world">目标世界名（datapack 类型需要）。/ Target world name (required for datapack type).</param>
    /// <returns>内容文件夹路径。/ Content folder path.</returns>
    public static string Folder(string game, string kind, string? world = null)
    {
        if (kind == "datapack")
        {
            if (string.IsNullOrWhiteSpace(world) || Path.GetFileName(world) != world)
                throw new Exception("请选择目标世界");
            var worldDir = Store.SafePath(game, "saves/" + world);
            if (!File.Exists(Path.Combine(worldDir, "level.dat")))
                throw new Exception("目标世界不存在");
            return Store.SafePath(game, $"saves/{world}/datapacks");
        }
        return Store.SafePath(
            game,
            kind switch
            {
                "mod" => "mods",
                "resourcepack" => "resourcepacks",
                "shader" => "shaderpacks",
                _ => throw new Exception("内容类型不支持"),
            }
        );
    }

    /// <summary>
    /// 枚举游戏 saves/ 下所有有效存档（含 level.dat 且非联接目录）。
    /// </summary>
    /// <summary>
    /// Enumerates all valid saves under the game's saves/ directory
    /// (containing level.dat and not a junction directory).
    /// </summary>
    /// <param name="game">游戏目录。/ Game directory.</param>
    /// <returns>有效存档名称列表。/ List of valid save names.</returns>
    public static List<string> Worlds(string game)
    {
        var root = Store.SafePath(game, "saves");
        return Directory.Exists(root)
            ? Directory
                .EnumerateDirectories(root)
                .Where(p =>
                    !File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)
                    && File.Exists(Path.Combine(p, "level.dat"))
                )
                .Select(p => Path.GetFileName(p))
                .ToList()
            : [];
    }

    // 把 Minecraft 富文本节点（text/translate/extra）拍平成纯文本用于展示。
    // Flattens Minecraft rich text nodes (text/translate/extra) into plain
    // text for display.
    static string Plain(JsonNode? value) =>
        value switch
        {
            JsonValue v => v.ToString(),
            JsonArray a => string.Join("", a.Select(Plain)),
            JsonObject o => o.S("text", o.S("translate")) + Plain(o["extra"]),
            _ => "",
        };

    /// <summary>
    /// 识别失败仍返回可展示的条目，用户可以继续管理这个文件。
    /// </summary>
    /// <summary>
    /// Even when recognition fails, returns a displayable entry so the user
    /// can continue managing the file.
    /// </summary>
    /// <param name="file">文件路径。/ File path.</param>
    /// <param name="kind">内容类型。/ Content type.</param>
    /// <param name="enabled">是否启用。/ Whether it is enabled.</param>
    /// <returns>识别后的内容条目。/ The inspected content item.</returns>
    public static ContentItem Inspect(string file, string kind, bool enabled = true)
    {
        var name = Regex.Replace(
            Path.GetFileName(file),
            @"\.(jar|zip)(\.disabled)?$",
            "",
            RegexOptions.IgnoreCase
        );
        string version = "",
            loader = "",
            description = "";
        bool recognized = false;
        try
        {
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                throw new Exception("不支持符号链接");
            bool directory = Directory.Exists(file);
            if (!directory && new FileInfo(file).Length > 512L * 1024 * 1024)
                throw new Exception("文件过大，跳过元数据识别");
            using var zip = directory ? null : ZipFile.OpenRead(file);
            string? Read(string relative)
            {
                if (zip != null)
                {
                    var entry = zip.Entries.FirstOrDefault(e =>
                        e.FullName.Equals(relative, StringComparison.OrdinalIgnoreCase)
                    );
                    if (entry == null)
                        return null;
                    if (entry.Length > 2 * 1024 * 1024)
                        throw new Exception("元数据过大");
                    using var reader = new StreamReader(entry.Open());
                    return reader.ReadToEnd();
                }
                var target = Store.SafePath(file, relative);
                return File.Exists(target) && new FileInfo(target).Length <= 2 * 1024 * 1024
                    ? System.IO.File.ReadAllText(target)
                    : null;
            }
            if (kind == "mod")
            {
                // 依次尝试各加载器的元数据文件，命中即停止
                // Tries each loader's metadata file in order, stopping on
                // the first hit.
                var fabric = Read("fabric.mod.json");
                var quilt = Read("quilt.mod.json");
                var neo = Read("META-INF/neoforge.mods.toml");
                var forge = Read("META-INF/mods.toml");
                if (fabric != null || quilt != null)
                {
                    var data = JsonNode.Parse(fabric ?? quilt!)!;
                    var mod = fabric != null ? data : data["quilt_loader"]!;
                    var metadata = fabric != null ? data : mod["metadata"];
                    name = metadata.S("name", mod.S("id", name));
                    version = mod.S("version");
                    description = Plain(metadata?["description"]);
                    loader = fabric != null ? "fabric" : "quilt";
                    recognized = true;
                }
                else if (neo != null || forge != null)
                {
                    var text = neo ?? forge!;
                    // 仅用正则提取展示字段（displayName/version/description），不做完整 TOML 解析
                    // Uses regex only to extract display fields
                    // (displayName/version/description), without full TOML
                    // parsing.
                    string Field(string key)
                    {
                        var match = Regex.Match(
                            text,
                            @"(?m)^\s*" + key + "\\s*=\\s*([\"'])(.*?)\\1\\s*(?:#.*)?$"
                        );
                        return match.Success ? match.Groups[2].Value : "";
                    }
                    name = Field("displayName") is { Length: > 0 } display
                        ? display
                        : Field("modId");
                    version = Field("version");
                    if (version == "${file.jarVersion}")
                        version = Regex
                            .Match(
                                Read("META-INF/MANIFEST.MF") ?? "",
                                @"(?m)^Implementation-Version:\s*(.+)$"
                            )
                            .Groups[1]
                            .Value.Trim();
                    loader = neo != null ? "neoforge" : "forge";
                    recognized = name.Length > 0;
                    description = Field("description");
                }
                else if (Read("mcmod.info") is string legacy)
                {
                    var data = JsonNode.Parse(legacy);
                    var mod = (
                        data is JsonArray array ? array : data?["modList"] as JsonArray
                    )?.FirstOrDefault();
                    if (mod != null)
                    {
                        name = mod.S("name", mod.S("modid", name));
                        version = mod.S("version");
                        description = mod.S("description");
                        loader = "forge";
                        recognized = true;
                    }
                }
                // 所有标准元数据均未命中时，回退到 JAR 清单的 Implementation-Title 作为名称
                // When no standard metadata is found, falls back to the JAR
                // manifest's Implementation-Title as the name.
                if (!recognized && Read("META-INF/MANIFEST.MF") is string manifest)
                {
                    string ManifestField(string key) =>
                        Regex
                            .Match(manifest, @"(?im)^" + Regex.Escape(key) + @":\s*(.+)$")
                            .Groups[1]
                            .Value.Trim();
                    var title = ManifestField("Implementation-Title");
                    if (title.Length == 0)
                        title = ManifestField("Specification-Title");
                    if (title.Length > 0)
                    {
                        name = title;
                        version = ManifestField("Implementation-Version");
                        if (version.Length == 0)
                            version = ManifestField("Specification-Version");
                        description = "已读取 JAR 清单，但未发现标准 Mod 元数据，无法确定加载器。";
                    }
                }
            }
            else if (kind == "shader")
            {
                recognized =
                    zip?.Entries.Any(e => e.FullName.StartsWith("shaders/"))
                    ?? Directory.Exists(Path.Combine(file, "shaders"));
                description = "需要 Iris 或 OptiFine，在游戏视频设置中选择。";
            }
            else if (Read("pack.mcmeta") is string meta)
            {
                var pack = JsonNode.Parse(meta)?["pack"];
                recognized = pack != null;
                description = Plain(pack?["description"]);
                version = "格式 " + pack.S("pack_format", pack.S("min_format", "?"));
            }
        }
        catch (Exception e)
        {
            description = "无法识别元数据：" + e.Message;
        }
        return new(
            Path.GetFileName(file),
            name.Length > 0 ? name : Path.GetFileName(file),
            version,
            loader,
            description,
            enabled,
            recognized
        );
    }

    /// <summary>
    /// 判断当前实例是否支持安装 Mod；返回 null 表示支持，否则返回面向用户的提示文案。
    /// </summary>
    /// <summary>
    /// Determines whether the current instance supports Mod installation;
    /// returns null if supported, otherwise a user-facing message.
    /// </summary>
    /// <param name="instance">当前实例。/ Current instance.</param>
    /// <returns>不支持时的提示文案，支持时为 null。/ Message when unsupported, null when supported.</returns>
    public static string? ModInstallUnsupportedReason(Instance? instance)
    {
        if (instance == null)
            return "请先选择实例。";
        if (string.IsNullOrWhiteSpace(instance.GameVersion))
            return "此实例缺少 Minecraft 版本信息，无法安装 Mod。";
        var loader = instance.Loader.Trim().ToLowerInvariant();
        if (loader is not ("fabric" or "forge" or "neoforge" or "quilt"))
            return $"此实例使用 {instance.Loader}，当前不支持安装 Mod。请选择 Fabric、Forge、NeoForge 或 Quilt 实例。";
        return null;
    }

    /// <summary>
    /// 检测实例是否具备着色器支持：已启用的 Iris/Oculus/OptiFine Mod，或版本档案中的 OptiFine 库。
    /// </summary>
    /// <summary>
    /// Detects whether the instance has shader support: an enabled
    /// Iris/Oculus/OptiFine Mod, or an OptiFine library in the version
    /// profile.
    /// </summary>
    /// <param name="instance">当前实例。/ Current instance.</param>
    /// <param name="game">游戏目录。/ Game directory.</param>
    /// <returns>是否具备着色器支持。/ Whether shader support is available.</returns>
    public static bool HasShaderSupport(Instance instance, string game)
    {
        // 第一阶段：扫描 mods 目录中已启用 JAR 的内部元数据，按 Mod ID 识别（而非文件名，因为 JAR 可能被重命名）
        // Phase 1: scans the internal metadata of enabled JARs in the mods
        // directory, identifying by Mod ID (not file name, since JARs may be
        // renamed).
        var mods = Path.Combine(game, "mods");
        if (Directory.Exists(mods))
            foreach (
                var file in Directory
                    .EnumerateFiles(mods)
                    .Where(f =>
                        Path.GetExtension(f).Equals(".jar", StringComparison.OrdinalIgnoreCase)
                    )
            )
            {
                try
                {
                    using var zip = ZipFile.OpenRead(file);
                    foreach (
                        var name in new[]
                        {
                            "fabric.mod.json",
                            "quilt.mod.json",
                            "META-INF/mods.toml",
                            "META-INF/neoforge.mods.toml",
                            "mcmod.info",
                        }
                    )
                    {
                        var entry = zip.Entries.FirstOrDefault(e =>
                            e.FullName.Equals(name, StringComparison.OrdinalIgnoreCase)
                        );
                        if (entry == null || entry.Length > 2 * 1024 * 1024)
                            continue;
                        using var reader = new StreamReader(entry.Open());
                        var text = reader.ReadToEnd();
                        if (name.EndsWith(".json"))
                        {
                            var json = JsonNode.Parse(text);
                            var id = name.StartsWith("quilt")
                                ? json?["quilt_loader"].S("id")
                                : json.S("id");
                            if (id is "iris" or "oculus" or "optifine")
                                return true;
                        }
                        else if (
                            Regex.IsMatch(
                                text,
                                "(?im)^\\s*modId\\s*=\\s*[\"'](?:iris|oculus|optifine)[\"']"
                            )
                        )
                            return true;
                    }
                    if (
                        zip.GetEntry("optifine/OptiFineClassTransformer.class") != null
                        || zip.GetEntry("optifine/OptiFineTransformationService.class") != null
                    )
                        return true;
                }
                catch (Exception ex)
                    when (ex
                            is IOException
                                or InvalidDataException
                                or System.Text.Json.JsonException
                    ) { }
            }
        return HasOptiFineLibrary(instance, game);
    }

    internal static bool HasOptiFineLibrary(Instance instance, string game)
    {
        // 第二阶段：检查版本档案 JSON 中是否声明了 OptiFine 库依赖
        // Phase 2: checks whether the version profile JSON declares an
        // OptiFine library dependency.
        var profile =
            instance.ImportRoot != null && instance.VersionId != null
                ? Store.SafePath(
                    instance.ImportRoot,
                    $"versions/{instance.VersionId}/{instance.VersionId}.json"
                )
                : Path.Combine(game, instance.Name + ".json");
        try
        {
            if (File.Exists(profile))
            {
                var json = JsonNode.Parse(File.ReadAllText(profile));
                if (
                    json?["libraries"].Items()
                        .Any(l =>
                            l.S("name")
                                .StartsWith(
                                    "optifine:OptiFine:",
                                    StringComparison.OrdinalIgnoreCase
                                )
                            || l.S("name")
                                .StartsWith(
                                    "net.optifine:optifine:",
                                    StringComparison.OrdinalIgnoreCase
                                )
                        ) == true
                )
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
        return false;
    }

    /// <summary>
    /// 列出某类内容（mod/resourcepack/shader/datapack）的完整元数据，逐项打开包识别。
    /// </summary>
    /// <summary>
    /// Lists the full metadata for a content type
    /// (mod/resourcepack/shader/datapack), opening each package for
    /// inspection.
    /// </summary>
    /// <param name="game">游戏目录。/ Game directory.</param>
    /// <param name="kind">内容类型。/ Content type.</param>
    /// <param name="world">目标世界名（datapack 类型需要）。/ Target world name (required for datapack type).</param>
    /// <returns>内容条目列表。/ List of content items.</returns>
    public static List<ContentItem> List(string game, string kind, string? world = null)
    {
        return ListFiles(game, kind, world)
            .Select(item =>
                Inspect(Locate(game, kind, world, item.File), kind, item.Enabled) with
                {
                    File = item.File,
                }
            )
            .ToList();
    }

    /// <summary>
    /// 这里只枚举文件，不打开每个压缩包；界面随后再逐项识别元数据。
    /// </summary>
    /// <summary>
    /// Only enumerates files here without opening each archive; the UI
    /// inspects metadata item by item afterwards.
    /// </summary>
    /// <param name="game">游戏目录。/ Game directory.</param>
    /// <param name="kind">内容类型。/ Content type.</param>
    /// <param name="world">目标世界名（datapack 类型需要）。/ Target world name (required for datapack type).</param>
    /// <returns>内容条目列表（未识别元数据）。/ List of content items (metadata not inspected).</returns>
    public static List<ContentItem> ListFiles(string game, string kind, string? world = null)
    {
        var root = Folder(game, kind, world);
        var result = new List<ContentItem>();
        foreach (var (folder, enabled) in new[] { (root, true), (root + ".craft-disabled", false) })
        {
            if (!Directory.Exists(folder))
                continue;
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                throw new Exception("内容目录包含联接");
            foreach (var file in Directory.EnumerateFileSystemEntries(folder))
            {
                if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                    continue;
                if (
                    kind == "mod"
                        ? !Regex.IsMatch(file, @"\.jar(\.disabled)?$", RegexOptions.IgnoreCase)
                        : !Directory.Exists(file)
                            && !Regex.IsMatch(file, @"\.zip(\.disabled)?$", RegexOptions.IgnoreCase)
                )
                    continue;
                var filename = Path.GetFileName(file) + (enabled ? "" : ".disabled");
                var name = Regex.Replace(
                    filename,
                    @"\.(jar|zip)(\.disabled)?$",
                    "",
                    RegexOptions.IgnoreCase
                );
                result.Add(
                    new ContentItem(
                        filename,
                        name,
                        "",
                        "",
                        "",
                        enabled && !filename.EndsWith(".disabled"),
                        false
                    )
                );
            }
        }
        return result;
    }

    /// <summary>
    /// 停用条目的 .disabled 是列表标记，实际文件可能在旁边的保管目录里。
    /// </summary>
    /// <summary>
    /// The .disabled suffix on a disabled entry is a list marker; the actual
    /// file may be in the adjacent holding directory.
    /// </summary>
    /// <param name="game">游戏目录。/ Game directory.</param>
    /// <param name="kind">内容类型。/ Content type.</param>
    /// <param name="world">目标世界名（datapack 类型需要）。/ Target world name (required for datapack type).</param>
    /// <param name="file">文件名。/ File name.</param>
    /// <returns>实际文件路径。/ Actual file path.</returns>
    public static string Locate(string game, string kind, string? world, string file)
    {
        if (Path.GetFileName(file) != file)
            throw new Exception("内容文件不存在");
        var root = Folder(game, kind, world);
        string Checked(string candidate)
        {
            if (
                (!File.Exists(candidate) && !Directory.Exists(candidate))
                || File.GetAttributes(candidate).HasFlag(FileAttributes.ReparsePoint)
                || File.GetAttributes(Path.GetDirectoryName(candidate)!)
                    .HasFlag(FileAttributes.ReparsePoint)
            )
                throw new Exception("内容文件不存在或包含联接");
            return candidate;
        }
        if (file.EndsWith(".disabled"))
        {
            var held = Store.SafePath(root + ".craft-disabled", file[..^9]);
            if (File.Exists(held) || Directory.Exists(held))
                return Checked(held);
        }
        return Checked(Store.SafePath(root, file));
    }

    /// <summary>
    /// 移入独立停用目录，整包目录和 JAR 都能停用，也不会被游戏继续扫描到。
    /// </summary>
    /// <summary>
    /// Moves into a separate disabled directory; both whole package
    /// directories and JARs can be disabled, and the game will no longer
    /// scan them.
    /// </summary>
    /// <param name="game">游戏目录。/ Game directory.</param>
    /// <param name="kind">内容类型。/ Content type.</param>
    /// <param name="world">目标世界名（datapack 类型需要）。/ Target world name (required for datapack type).</param>
    /// <param name="file">文件名。/ File name.</param>
    public static void Toggle(string game, string kind, string? world, string file)
    {
        var source = Locate(game, kind, world, file);
        var root = Folder(game, kind, world);
        bool enabling = file.EndsWith(".disabled");
        var target = Store.SafePath(
            enabling ? root : root + ".craft-disabled",
            enabling ? file[..^9] : file
        );
        if (File.Exists(target) || Directory.Exists(target))
            throw new Exception("目标已存在");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (Directory.Exists(source))
            Directory.Move(source, target);
        else
            File.Move(source, target);
    }

    /// <summary>
    /// 把外部文件导入到对应内容目录；先整体校验再统一复制，避免半途失败留下部分文件。
    /// </summary>
    /// <summary>
    /// Imports external files into the corresponding content directory;
    /// validates all files first, then copies them together, to avoid
    /// leaving partial files on a mid-way failure.
    /// </summary>
    /// <param name="game">游戏目录。/ Game directory.</param>
    /// <param name="kind">内容类型。/ Content type.</param>
    /// <param name="world">目标世界名（datapack 类型需要）。/ Target world name (required for datapack type).</param>
    /// <param name="files">要导入的文件路径列表。/ List of file paths to import.</param>
    public static void Import(string game, string kind, string? world, IEnumerable<string> files)
    {
        var root = Folder(game, kind, world);
        Directory.CreateDirectory(root);
        var sources = files.ToList();
        foreach (var file in sources)
        {
            if (!Inspect(file, kind).Recognized && kind != "mod")
                throw new Exception("未识别为有效内容包：" + Path.GetFileName(file));
            var target = Store.SafePath(root, Path.GetFileName(file));
            if (File.Exists(target) || Directory.Exists(target))
                throw new Exception("文件已存在：" + Path.GetFileName(file));
        }
        foreach (var file in sources)
            File.Copy(file, Store.SafePath(root, Path.GetFileName(file)), false);
    }
}
