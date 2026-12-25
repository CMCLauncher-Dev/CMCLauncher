// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// CurseForge 社区内容服务：元数据查询与文件下载均使用独立的、带认证且
// 不跟随重定向的传输通道。
// 提供搜索、项目详情、版本列表、文件下载、模组包安装与依赖解析等功能。
//
// CurseForge community content service: metadata queries and file downloads
// both use a dedicated, authenticated transport that does not follow
// redirects. Provides search, project details, version lists, file
// downloads, modpack installation, and dependency resolution.
// ============================================================================

using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CMCLauncher;

/// <summary>
/// CurseForge 社区内容服务：元数据查询与文件下载均使用独立的、带认证且
/// 不跟随重定向的传输通道。
/// 提供搜索、项目详情、版本列表、文件下载、模组包安装与依赖解析等功能。
/// </summary>
/// <summary>
/// CurseForge community content service: metadata queries and file downloads
/// both use a dedicated, authenticated transport that does not follow
/// redirects. Provides search, project details, version lists, file
/// downloads, modpack installation, and dependency resolution.
/// </summary>
public sealed class CurseForgeCommunityService : IDisposable
{
    readonly LauncherCore core;
    readonly Store store;
    readonly ModrinthService packs;
    readonly CurseForgeClient client;
    // 客户端是否由本服务默认构造（用户自定义 key 场景下动态判断可用性）。
    // Whether the client was created by this service (enables the dynamic
    // availability check for user-supplied keys).
    readonly bool dynamicKey;
    public bool IsEnabled =>
        dynamicKey
            ? CurseForgeCredentials.ConfiguredApiKey != null
            : client.IsEnabled;
    public event Action<string>? Status;
    public event Action<long>? DownloadBytes;

    public CurseForgeCommunityService(
        LauncherCore core,
        Store store,
        ModrinthService packs,
        CurseForgeClient? client = null
    )
    {
        this.core = core;
        this.store = store;
        this.packs = packs;
        dynamicKey = client == null;
        this.client =
            client
            ?? new CurseForgeClient(
                CurseForgeCredentials.Provider,
                applicationAccessApproved: true
            );
    }

    /// <summary>
    /// 判断项目 ID 是否为 CurseForge 格式（"curseforge:<数字>"）。
    /// </summary>
    /// <summary>
    /// Determines whether a project ID is in CurseForge format
    /// ("curseforge:<number>").
    /// </summary>
    public static bool IsProject(string id) =>
        id.StartsWith("curseforge:", StringComparison.Ordinal);

    /// <summary>
    /// 从 "curseforge:<数字>" 格式的项目 ID 中解析出数字部分。
    /// </summary>
    /// <summary>
    /// Parses the numeric part from a "curseforge:<number>" project ID.
    /// </summary>
    public static int Number(string id)
    {
        if (!IsProject(id) || !int.TryParse(id[11..], out var number) || number <= 0)
            throw new ArgumentException("Invalid CurseForge identifier.");
        return number;
    }

    // 将数字 ID 转换为 "curseforge:<数字>" 格式。
    // Converts a numeric ID to "curseforge:<number>" format.
    static string Id(int id) => "curseforge:" + id;

    // 从项目 JSON 中安全提取下载量（支持 long 和 double 两种类型）。
    // Safely extracts the download count from project JSON (supports both
    // long and double types).
    static long Downloads(JsonNode project)
    {
        if (project["downloadCount"] is not JsonValue value)
            return 0;
        if (value.TryGetValue<long>(out var count))
            return Math.Max(0, count);
        return value.TryGetValue<double>(out var number) && double.IsFinite(number)
            ? (long)Math.Clamp(number, 0, long.MaxValue - 1024d)
            : 0;
    }

    // 校验并返回文件名（必须是非空且不含路径分隔符的纯文件名）。
    // Validates and returns the file name (must be a non-empty plain file
    // name without path separators).
    static string FileName(JsonNode file)
    {
        var name = file.S("fileName");
        if (name.Length == 0 || Path.GetFileName(name) != name)
            throw new InvalidDataException("Invalid CurseForge file name.");
        return name;
    }

    // 发起 CurseForge API 查询（需已配置 API Key）。
    // Performs a CurseForge API query (requires a configured API key).
    async Task<JsonNode> Query(string path, CancellationToken ct)
    {
        if (!IsEnabled)
            throw new InvalidOperationException(
                "CurseForge API key is not configured in this build."
            );
        return await client.Query(path, ct);
    }

    // 查询 API 并提取 "data" 字段。
    // Queries the API and extracts the "data" field.
    async Task<JsonNode> Data(string path, CancellationToken ct) =>
        (await Query(path, ct))["data"]
        ?? throw new InvalidDataException("CurseForge returned no data.");

    // 将资源类型映射为 CurseForge 的类别 slug。
    // Maps a resource type to its CurseForge category slug.
    static string Slug(string type) =>
        type switch
        {
            "mod" => "mc-mods",
            "modpack" => "modpacks",
            "resourcepack" => "texture-packs",
            "shader" => "shaders",
            "datapack" => "data-packs",
            "world" => "worlds",
            _ => throw new ArgumentException("Unsupported resource type."),
        };

    // 查询 CurseForge 类别列表，返回指定资源类型对应的类别 ID。
    // Queries the CurseForge category list and returns the category ID for
    // the given resource type.
    async Task<int> Class(string type, CancellationToken ct)
    {
        var classes = await Data("categories?gameId=432&classesOnly=true", ct);
        var match = classes
            .Items()
            .FirstOrDefault(c =>
                c.S("slug") == Slug(type)
                || (type == "mod" && c.S("slug") == "mods")
                || (type == "datapack" && c.S("slug") == "datapacks")
                || (type == "resourcepack" && c.S("slug") == "resource-packs")
            );
        return match?.Int("id") is > 0 and var id
            ? id
            : throw new InvalidDataException("CurseForge does not expose this resource class.");
    }

    // 将加载器名称映射为 CurseForge 的 modLoaderType 数字编码。
    // Maps a loader name to its CurseForge modLoaderType numeric code.
    static int Loader(string loader) =>
        loader switch
        {
            "" => 0,
            "forge" => 1,
            "fabric" => 4,
            "quilt" => 5,
            "neoforge" => 6,
            _ => throw new ArgumentException("This loader filter is not supported by CurseForge."),
        };

    /// <summary>
    /// 获取指定资源类型的筛选目录（类别列表、支持的加载器等）。
    /// </summary>
    /// <summary>
    /// Gets the filter catalog for a resource type (category list, supported
    /// loaders, etc.).
    /// </summary>
    public async Task<CommunityFilterCatalog> FilterCatalog(string type, CancellationToken ct)
    {
        var classId = await Class(type, ct);
        var categories = await Data($"categories?gameId=432&classId={classId}", ct);
        return new(
            await core.VersionCatalog(ct),
            categories
                .Items()
                .Where(c => c.Int("id") != classId)
                .Select(c => new CommunityCategory(
                    c.Int("id").ToString(),
                    type,
                    "categories",
                    c.S("name")
                ))
                .ToArray(),
            new[] { "forge", "fabric", "quilt", "neoforge" }
                .Select(l => new CommunityLoader(l, ["mod", "modpack"]))
                .ToArray(),
            []
        );
    }

    /// <summary>
    /// 搜索 CurseForge 项目：
    /// 支持按关键词、游戏版本、加载器、类别筛选，最多返回 10000 条结果。
    /// 部分高级筛选条件（环境、许可证、开源等）仅 Modrinth 支持，传入时抛出异常。
    /// </summary>
    /// <summary>
    /// Searches CurseForge projects:
    /// supports filtering by keyword, game version, loader, and category,
    /// returning up to 10,000 results. Some advanced filters (environment,
    /// license, open source, etc.) are Modrinth-only and throw when passed.
    /// </summary>
    public async Task<CommunitySearchPage> SearchPage(
        string query,
        string type,
        CancellationToken ct,
        int offset,
        int limit,
        CommunitySearchFilters? filters = null
    )
    {
        filters ??= new();
        if (offset < 0 || limit is < 1 or > 50 || offset >= 10000)
            throw new ArgumentOutOfRangeException(
                nameof(offset),
                "CurseForge search is limited to 10,000 results."
            );
        limit = Math.Min(limit, 10000 - offset);
        if (
            filters.Environment.Length
                + filters.License.Length
                + filters.OpenSource.Length
                + filters.Author.Length
                + filters.Title.Length
                + filters.ProjectId.Length
                + filters.MinDownloads.Length
                + filters.MinFollows.Length
                + filters.CreatedAfter.Length
                + filters.UpdatedAfter.Length
                > 0
            || filters.Disclosures?.Count > 0
        )
            throw new ArgumentException("These additional filters are available on Modrinth only.");
        var classId = await Class(type, ct);
        var sort = filters.Sort switch
        {
            "" => string.IsNullOrWhiteSpace(query) ? 6 : 2,
            "downloads" => 6,
            "newest" => 11,
            "updated" => 3,
            _ => throw new ArgumentException("This sorting mode is not supported by CurseForge."),
        };
        var path =
            $"mods/search?gameId=432&classId={classId}&index={offset}&pageSize={limit}&sortField={sort}&sortOrder=desc&searchFilter={Uri.EscapeDataString(query)}";
        if (filters.GameVersion.Length > 0)
            path += "&gameVersion=" + Uri.EscapeDataString(filters.GameVersion);
        if (filters.Loader.Length > 0)
            path += "&modLoaderType=" + Loader(filters.Loader);
        if (filters.Categories is { Count: > 0 })
        {
            if (
                filters.Categories.Count > 10
                || filters.Categories.Any(c => !int.TryParse(c, out var n) || n <= 0)
            )
                throw new ArgumentException("Invalid CurseForge categories.");
            path +=
                "&categoryIds="
                + Uri.EscapeDataString("[" + string.Join(',', filters.Categories) + "]");
        }
        var response = await Query(path, ct);
        var hits = response["data"]
            .Items()
            .Where(p => p.Int("gameId") == 432)
            .Select(p => new SearchResult(
                Id(p.Int("id")),
                p.S("name"),
                p.S("summary"),
                type,
                p["logo"].S("thumbnailUrl"),
                Downloads(p),
                "curseforge"
            ))
            .ToArray();
        return new(
            hits,
            offset,
            limit,
            Math.Min(10000, Math.Max(0, response["pagination"].Int("totalCount")))
        );
    }

    /// <summary>
    /// 获取项目详情：名称、摘要、描述（HTML 转纯文本）、封面、下载量、类别、网站与作者。
    /// </summary>
    /// <summary>
    /// Gets project details: name, summary, description (HTML converted to
    /// plain text), cover, download count, categories, website, and authors.
    /// </summary>
    public async Task<CommunityProject> ProjectDetails(string project, CancellationToken ct)
    {
        var id = Number(project);
        var metadata = await Project(id, ct);
        var body = (await Data($"mods/{id}/description", ct)).GetValue<string>();
        body = Regex.Replace(
            body,
            @"<(?:br\s*/?|/(?:p|div|li|h[1-6]))>",
            "\n",
            RegexOptions.IgnoreCase
        );
        body = WebUtility.HtmlDecode(Regex.Replace(body, "<[^>]*>", ""));
        return new(
            metadata.S("name"),
            metadata.S("summary"),
            body,
            metadata["logo"].S("thumbnailUrl"),
            Downloads(metadata),
            0,
            metadata["categories"].Items().Select(c => c.S("name")).ToList(),
            metadata["links"].S("websiteUrl"),
            string.Join(", ", metadata["authors"].Items().Select(a => a.S("name")))
        );
    }

    // 获取项目元数据并校验 ID 与游戏 ID 一致性。
    // Gets project metadata and validates ID and game ID consistency.
    async Task<JsonNode> Project(int id, CancellationToken ct)
    {
        var project = await Data($"mods/{id}", ct);
        if (project.Int("id") != id || project.Int("gameId") != 432)
            throw new InvalidDataException("CurseForge returned an unexpected project.");
        return project;
    }

    // 获取项目下指定文件的元数据并校验归属关系。
    // Gets metadata for a specific file under a project and validates the
    // ownership relationship.
    async Task<JsonNode> File(int project, int file, CancellationToken ct)
    {
        var result = await Data($"mods/{project}/files/{file}", ct);
        if (
            result.Int("id") != file
            || result.Int("modId") != project
            || result.Int("gameId") != 432
        )
            throw new InvalidDataException(
                "CurseForge returned a file belonging to another project."
            );
        return result;
    }

    // 将文件 JSON 转换为 CommunityVersion（提取显示名、文件名、发布类型、日期、游戏版本与加载器）。
    // Converts file JSON to a CommunityVersion (extracts display name, file
    // name, release type, date, game versions, and loaders).
    static CommunityVersion Version(JsonNode file)
    {
        var tags = file["gameVersions"].Items().Select(v => v.ToString()).ToArray();
        var loaders = new[] { "forge", "fabric", "neoforge", "quilt" }
            .Where(l => tags.Contains(l, StringComparer.OrdinalIgnoreCase))
            .ToList();
        return new(
            Id(file.Int("id")),
            file.S("displayName"),
            file.S("fileName"),
            file.Int("releaseType") switch
            {
                1 => "release",
                2 => "beta",
                _ => "alpha",
            },
            file.S("fileDate"),
            tags.Where(t =>
                    Regex.IsMatch(t, @"^(?:\d+\.\d+|\d{2}w\d{2}[a-z])")
                    || GameRelease.IsAprilFoolsVersion(t)
                )
                .ToList(),
            loaders
        );
    }

    /// <summary>
    /// 分页获取项目全部可用版本（跳过不可用、抢先体验与服务器包文件）。
    /// </summary>
    /// <summary>
    /// Gets all available versions of a project with pagination (skips
    /// unavailable, early-access, and server-pack files).
    /// </summary>
    public async Task<List<CommunityVersion>> ProjectVersions(string project, CancellationToken ct)
    {
        var id = Number(project);
        var result = new List<CommunityVersion>();
        for (var offset = 0; offset < 10000; offset += 50)
        {
            var response = await Query($"mods/{id}/files?index={offset}&pageSize=50", ct);
            var files = response["data"].Items().ToArray();
            foreach (var file in files)
            {
                if (file.Int("modId") != id || file.Int("gameId") != 432)
                    throw new InvalidDataException("CurseForge returned an unexpected file list.");
                if (
                    file.S("isAvailable") == "true"
                    && file.S("isEarlyAccessContent") != "true"
                    && file.S("isServerPack") != "true"
                )
                    result.Add(Version(file));
            }
            if (
                files.Length == 0
                || offset + files.Length >= response["pagination"].Int("totalCount")
            )
                break;
        }
        return result;
    }

    /// <summary>
    /// 按原始 API 行分页（包含被过滤的文件），确保不可用条目不会导致分页重复或停滞。
    /// </summary>
    /// <summary>
    /// Paginates by raw API rows (including filtered-out files) to ensure
    /// unavailable entries do not cause pagination duplication or stalling.
    /// </summary>
    public async Task<CommunityVersionPage> ProjectVersionPage(
        string project,
        int offset,
        int limit,
        CancellationToken ct
    )
    {
        var id = Number(project);
        if (offset < 0 || offset >= 10000 || limit is < 1 or > 50)
            throw new ArgumentOutOfRangeException(nameof(offset));
        limit = Math.Min(limit, 10000 - offset);
        var response = await Query($"mods/{id}/files?index={offset}&pageSize={limit}", ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var files = response["data"].Items().ToArray();
        if (
            files.Length > limit
            || files.Any(file => file.Int("modId") != id || file.Int("gameId") != 432)
        )
            throw new InvalidDataException("CurseForge returned an unexpected file list.");
        var versions = files
            .Where(file =>
                file.S("isAvailable") == "true"
                && file.S("isEarlyAccessContent") != "true"
                && file.S("isServerPack") != "true"
            )
            .Select(Version)
            .ToArray();
        var next = offset + files.Length;
        var total = Math.Min(10000, Math.Max(next, response["pagination"].Int("totalCount", next)));
        return new(versions, offset, next, total);
    }

    /// <summary>
    /// 下载指定文件到目标路径：
    /// 校验作者是否允许第三方分发、文件是否可用，
    /// 获取 SHA-1 哈希与授权下载 URL 后通过认证通道下载。
    /// </summary>
    /// <summary>
    /// Downloads a specific file to the target path:
    /// validates whether the author allows third-party distribution and
    /// whether the file is available, then downloads via the authenticated
    /// channel using the SHA-1 hash and authorized download URL.
    /// </summary>
    public async Task DownloadFile(int projectId, int fileId, string target, CancellationToken ct)
    {
        var project = await Project(projectId, ct);
        if (project.S("allowModDistribution") != "true" || project.S("isAvailable") == "false")
            throw new InvalidOperationException(
                "The author does not allow third-party distribution. Open the project on CurseForge."
            );
        var file = await File(projectId, fileId, ct);
        if (
            file.S("isAvailable") != "true"
            || file.S("isEarlyAccessContent") == "true"
            || file.S("isServerPack") == "true"
        )
            throw new InvalidOperationException(
                "The selected CurseForge file is unavailable for client installation."
            );
        var hash = file["hashes"].Items().FirstOrDefault(h => h.Int("algo") == 1).S("value");
        if (!Uri.TryCreate(file.S("downloadUrl"), UriKind.Absolute, out var uri))
            throw new InvalidOperationException(
                "CurseForge did not provide an authorized download URL. Open the project on CurseForge."
            );
        Status?.Invoke("Downloading " + file.S("fileName"));
        await client.DownloadAuthenticated(
            uri,
            target,
            hash,
            file["fileLength"]?.GetValue<long>() ?? 0,
            ct,
            bytes => DownloadBytes?.Invoke(bytes)
        );
    }

    /// <summary>
    /// 下载项目文件到暂存目录并返回本地路径。
    /// </summary>
    /// <summary>
    /// Downloads a project file to the staging directory and returns the
    /// local path.
    /// </summary>
    public async Task<string> DownloadProjectFile(
        string project,
        string version,
        string stage,
        CancellationToken ct
    )
    {
        var metadata = await File(Number(project), Number(version), ct);
        Directory.CreateDirectory(stage);
        var target = Store.SafePath(stage, FileName(metadata));
        await DownloadFile(Number(project), Number(version), target, ct);
        return target;
    }

    /// <summary>
    /// 下载并安装 CurseForge 模组包（ZIP 格式），委托给 ModrinthService 执行实际安装。
    /// </summary>
    /// <summary>
    /// Downloads and installs a CurseForge modpack (ZIP format), delegating
    /// the actual installation to ModrinthService.
    /// </summary>
    public async Task<Instance> InstallPack(
        string project,
        string version,
        CancellationToken ct,
        Func<Instance, CancellationToken, Task>? resolveName
    )
    {
        var metadata = await Project(Number(project), ct);
        var icon = metadata["logo"].S("thumbnailUrl");
        var stage = Store.SafePath(store.Library, "curseforge-stage/" + Guid.NewGuid());
        Directory.CreateDirectory(stage);
        try
        {
            var file = await File(Number(project), Number(version), ct);
            var target = Store.SafePath(stage, FileName(file));
            if (!target.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("CurseForge modpacks must be ZIP files.");
            await DownloadFile(Number(project), Number(version), target, ct);
            return await packs.InstallPack(target, ct, resolveName, icon);
        }
        finally
        {
            Directory.Delete(stage, true);
        }
    }

    /// <summary>
    /// 获取文件依赖列表（最多 100 条），将关系类型映射为可读名称。
    /// </summary>
    /// <summary>
    /// Gets the file dependency list (up to 100 entries), mapping relation
    /// types to readable names.
    /// </summary>
    public async Task<List<CommunityDependency>> Dependencies(
        string project,
        string version,
        CancellationToken ct
    )
    {
        var file = await File(Number(project), Number(version), ct);
        var result = new List<CommunityDependency>();
        foreach (var dep in file["dependencies"].Items().Take(100))
        {
            var metadata = await Project(dep.Int("modId"), ct);
            var relation = dep.Int("relationType") switch
            {
                1 => "embedded",
                2 => "optional",
                3 => "required",
                4 => "tool",
                5 => "incompatible",
                6 => "include",
                _ => "unknown",
            };
            result.Add(new(metadata.S("name"), relation, ""));
        }
        return result;
    }

    /// <summary>
    /// 查找已跟踪模组的可用更新：
    /// 读取实例的 .craft-mods-native.json 记录，查询 CurseForge 是否有更新的 release 版本。
    /// </summary>
    /// <summary>
    /// Finds available updates for tracked mods:
    /// reads the instance's .craft-mods-native.json records and queries
    /// CurseForge for a newer release version.
    /// </summary>
    public async Task<(string Project, string Version, string Name)?> FindTrackedModUpdate(
        Instance instance,
        string file,
        CancellationToken ct
    )
    {
        var recordsFile = Path.Combine(store.GameDirectory(instance), ".craft-mods-native.json");
        if (!System.IO.File.Exists(recordsFile))
            return null;
        var records = await ModrinthService.ReadModRecords(recordsFile, ct);
        var record = records
            .Items()
            .FirstOrDefault(r => r.S("file") == file && IsProject(r.S("project")));
        if (record == null)
            return null;
        var project = record.S("project");
        var response = await Query(
            $"mods/{Number(project)}/files?gameVersion={Uri.EscapeDataString(instance.GameVersion)}&modLoaderType={Loader(instance.Loader)}&pageSize=50",
            ct
        );
        var candidate = response["data"]
            .Items()
            .Where(f =>
                f.S("isAvailable") == "true"
                && f.S("isEarlyAccessContent") != "true"
                && f.S("isServerPack") != "true"
                && f.Int("releaseType") == 1
                && Version(f).GameVersions.Contains(instance.GameVersion)
                && Version(f).Loaders.Contains(instance.Loader)
            )
            .OrderByDescending(f => f.S("fileDate"), StringComparer.Ordinal)
            .FirstOrDefault();
        if (
            candidate == null
            || record.S("version").Length == 0
            || candidate.Int("id") <= Number(record.S("version"))
        )
            return null;
        return (project, Id(candidate.Int("id")), candidate.S("displayName"));
    }

    /// <summary>
    /// 将 CurseForge 内容安装到实例：
    /// 支持 mod/shader/datapack/world 四种类型，
    /// 递归解析必需依赖（最多 100 个），校验版本与加载器兼容性，
    /// 下载后导入到实例目录，mod 类型额外写入跟踪记录。
    /// </summary>
    /// <summary>
    /// Installs CurseForge content into an instance:
    /// supports four types (mod/shader/datapack/world), recursively resolves
    /// required dependencies (up to 100), validates version and loader
    /// compatibility, downloads and imports into the instance directory;
    /// mod type additionally writes tracking records.
    /// </summary>
    public async Task InstallContent(
        Instance instance,
        string project,
        string version,
        string type,
        string? world,
        CancellationToken ct,
        Func<string, string, Task>? retire = null,
        Func<ResourcePackWarning, CancellationToken, Task<bool>>? confirmResourcePack = null
    )
    {
        if (type == "mod" && ContentManager.ModInstallUnsupportedReason(instance) is { } reason)
            throw new InvalidOperationException(reason);
        if (
            type == "shader"
            && !ContentManager.HasShaderSupport(instance, store.GameDirectory(instance))
        )
            throw new InvalidOperationException("The selected instance does not support shaders.");
        if (
            type == "datapack"
            && (
                world == null
                || !ContentManager.Worlds(store.GameDirectory(instance)).Contains(world)
            )
        )
            throw new InvalidOperationException("Select a valid target world for the data pack.");
        var stage = Store.SafePath(store.Library, "curseforge-stage/" + Guid.NewGuid());
        var visited = new HashSet<(int Project, int File)>();
        var pending = new List<string>();
        var resourceRequirements = new List<ResourcePackDependency>();
        var game = store.GameDirectory(instance);
        var modRoot = ContentManager.Folder(game, "mod");
        var records = type == "mod"
            ? await ModrinthService.ReadModRecords(Path.Combine(game, ".craft-mods-native.json"), ct)
            : new JsonArray();
        var installed = type == "mod" ? ModFileTransaction.ReadInstalled(game) : [];
        var mods = new Dictionary<int, (int File, string Source, string Target,
            HashSet<string> Ids, ModFileTransaction.Installed[] Replaced)>();
        var rootProject = Number(project);
        ModFileTransaction.Installed[] Tracked(int id) => installed.Where(mod =>
            records.Items().Any(record => record.S("project") == Id(id) && mod.MatchesRecord(record))
        ).ToArray();
        // 递归访问依赖：去重、限制数量、校验类型与兼容性、下载文件。
        // Recursively visits dependencies: deduplicates, limits the count,
        // validates type and compatibility, and downloads files.
        async Task Visit(int projectId, int fileId, bool root, bool pinned = false,
            IReadOnlyList<ModDependencyMinimum>? minimums = null)
        {
            minimums ??= [];
            if (!root && (projectId == rootProject
                || mods.TryGetValue(projectId, out var staged) && (!pinned || staged.File >= fileId)))
                return;
            if (!visited.Add((projectId, fileId)))
                return;
            var tracked = Tracked(projectId);
            if (tracked.Length > 0)
            {
                if (root)
                    throw new InvalidOperationException("This mod is already installed or disabled.");
                if (tracked.Any(mod => !ModDependencyMinimum.RequiresUpgrade(minimums, mod)
                    && (!pinned || records.Items().Any(record =>
                        record.S("project") == Id(projectId) && mod.MatchesRecord(record)
                        && record.S("version") == Id(fileId)))))
                    return;
            }
            if (visited.Count > 100)
                throw new InvalidDataException("Too many CurseForge dependencies.");
            var file = await File(projectId, fileId, ct);
            var metadata = await Project(projectId, ct);
            if (metadata.Int("classId") != await Class(type, ct))
                throw new InvalidDataException(
                    "The CurseForge project has an unexpected resource type."
                );
            var compatible = Version(file);
            if (
                !compatible.GameVersions.Contains(instance.GameVersion)
                || (type == "mod" && !compatible.Loaders.Contains(instance.Loader))
            )
                throw new InvalidOperationException(
                    "The selected CurseForge file is incompatible with the game version or loader."
                );
            var name = FileName(file);
            if (
                !(
                    type == "mod"
                        ? name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                        : name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                )
            )
                throw new InvalidDataException("Unexpected CurseForge file extension.");
            var target = Store.SafePath(stage, Guid.NewGuid().ToString("N") + "/" + name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await DownloadFile(projectId, fileId, target, ct);
            if (type == "mod")
            {
                var ids = ContentManager.ModIds(target);
                var replaced = installed.Where(mod => tracked.Contains(mod) || mod.Ids.Overlaps(ids)).ToArray();
                if (replaced.Length > 0)
                {
                    if (root)
                        throw new InvalidOperationException(
                            "This mod is already installed or disabled."
                        );
                    var required = pinned ? ContentManager.Inspect(target, "mod").Version : "";
                    if (replaced.Any(mod =>
                        !(pinned && ModFileTransaction.IsNewer(required, ContentManager.Inspect(mod.Path, "mod").Version))
                        && !ModDependencyMinimum.RequiresUpgrade(minimums, mod)))
                        return;
                    if (replaced.Any(mod => !mod.Ids.IsSubsetOf(ids)))
                        throw new InvalidDataException("The required update would remove another installed mod identity.");
                }
                ModDependencyMinimum.Validate(minimums, ids, target);
                var destination = Store.SafePath(replaced.Length > 0 && replaced.All(mod => !mod.Enabled)
                    ? modRoot + ".craft-disabled" : modRoot, name);
                if (mods.Any(item => item.Key != projectId &&
                    (item.Value.Ids.Overlaps(ids) || JavaManager.PathComparer.Equals(item.Value.Target, destination))))
                    throw new InvalidDataException(
                        "Duplicate mod identities in CurseForge dependencies."
                    );
                mods[projectId] = (fileId, target, destination, ids, replaced);
                var requiredMinimums = ModDependencyMinimum.Read(target, instance.Loader);
                foreach (var dep in file["dependencies"].Items().Where(d => d.Int("relationType") == 3))
                {
                    var depId = dep.Int("modId");
                    var requiredFile = dep.Int("fileId");
                    if (requiredFile > 0)
                    {
                        await Visit(depId, requiredFile, false, pinned: true, minimums: requiredMinimums);
                        continue;
                    }
                    if (depId == rootProject || mods.ContainsKey(depId)
                        || Tracked(depId).Any(mod => !ModDependencyMinimum.RequiresUpgrade(requiredMinimums, mod)))
                        continue;
                    var response = await Query(
                        $"mods/{depId}/files?gameVersion={Uri.EscapeDataString(instance.GameVersion)}&modLoaderType={Loader(instance.Loader)}&pageSize=50",
                        ct);
                    var candidate = response["data"].Items().FirstOrDefault(f =>
                        f.S("isAvailable") == "true" && f.S("isEarlyAccessContent") != "true"
                        && f.S("isServerPack") != "true"
                        && Version(f).GameVersions.Contains(instance.GameVersion)
                        && Version(f).Loaders.Contains(instance.Loader))
                        ?? throw new InvalidOperationException("A compatible required CurseForge dependency is unavailable.");
                    await Visit(depId, candidate.Int("id"), false, minimums: requiredMinimums);
                }
                return;
            }
            if (type == "resourcepack" && root)
                foreach (var dependency in file["dependencies"].Items().Where(dep => dep.Int("relationType") == 3).Take(100))
                {
                    var id = dependency.Int("modId");
                    if (id <= 0)
                        continue;
                    JsonNode? dependencyProject = null;
                    try { dependencyProject = await Project(id, ct); }
                    catch (HttpRequestException) { }
                    var title = dependencyProject.S("name");
                    var website = dependencyProject?["links"].S("websiteUrl");
                    var url = Uri.TryCreate(website, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps &&
                        link.Host is "curseforge.com" or "www.curseforge.com" ? link.AbsoluteUri : null;
                    var names = dependencyProject?["latestFiles"].Items().Select(entry => entry.S("fileName")).ToArray() ?? [];
                    resourceRequirements.Add(new(title.Length > 0 ? title : $"CurseForge #{id}", url, Id(id), "", names));
                }
            pending.Add(target);
        }
        Directory.CreateDirectory(stage);
        try
        {
            await Visit(rootProject, Number(version), true);
            ct.ThrowIfCancellationRequested();
            if (type == "mod")
            {
                var replaced = mods.Values.SelectMany(mod => mod.Replaced).Distinct().ToArray();
                var projects = mods.Keys.Select(Id).ToHashSet(StringComparer.Ordinal);
                var updated = new JsonArray(records.Items()
                    .Where(record => !projects.Contains(record.S("project")) && !replaced.Any(mod => mod.MatchesRecord(record)))
                    .Select(record => record.DeepClone()).ToArray());
                foreach (var (id, mod) in mods)
                    updated.Add(new JsonObject
                    {
                        ["project"] = Id(id),
                        ["version"] = Id(mod.File),
                        ["file"] = Path.GetFileName(mod.Target),
                    });
                await ModFileTransaction.Commit(game, mods.Values.Select(mod => (mod.Source, mod.Target)),
                    replaced.Select(mod => mod.Path), updated, ct, retire ?? ModFileTransaction.Recycle);
            }
            else if (type == "world")
            {
                var archive = pending.Single();
                using var zip = System.IO.Compression.ZipFile.OpenRead(archive);
                var levels = zip
                    .Entries.Where(e =>
                        e.FullName.Replace('\\', '/').Split('/').Last() == "level.dat"
                    )
                    .ToArray();
                var rootLevel =
                    levels.FirstOrDefault(e => e.FullName == "level.dat")
                    ?? levels.SingleOrDefault(e =>
                        e.FullName.Replace('\\', '/').Split('/').Length == 2
                    )
                    ?? throw new InvalidDataException(
                        "The map archive must contain one Minecraft world with level.dat."
                    );
                var rootPath = rootLevel.FullName.Replace('\\', '/');
                var archiveRoot = rootPath.Contains('/') ? rootPath.Split('/')[0] : "";
                var saves = Store.SafePath(store.GameDirectory(instance), "saves");
                var name = Path.GetFileNameWithoutExtension(archive);

                var destination = Store.SafePath(saves, name);
                for (
                    var suffix = 2;
                    Directory.Exists(destination) || System.IO.File.Exists(destination);
                    suffix++
                )
                    destination = Store.SafePath(saves, name + "-" + suffix);
                await WorldArchive.Import(archive, destination, archiveRoot, ct);
            }
            else if (type == "resourcepack")
                await ResourcePackDependencies.ImportAsync(game, instance, pending.Single(), Id(rootProject),
                    Id(Number(version)), resourceRequirements.ToArray(), confirmResourcePack, ct);
            else
                ContentManager.Import(store.GameDirectory(instance), type, world, pending);
        }
        finally
        {
            Directory.Delete(stage, true);
        }
    }

    public void Dispose() => client.Dispose();
}