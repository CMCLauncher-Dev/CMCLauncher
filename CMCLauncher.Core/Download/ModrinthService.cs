// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Modrinth 社区服务：项目搜索、详情查询、版本管理、MOD 安装与整合包导入。
// 支持 Modrinth API 搜索、依赖解析、哈希校验下载和 .mrpack / MultiMC ZIP 安装。
//
// Modrinth community service: project search, detail queries, version
// management, MOD installation, and modpack import. Supports Modrinth API
// search, dependency resolution, hash-verified downloads, and .mrpack /
// MultiMC ZIP installation.
// ============================================================================

using System.IO.Compression;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CMCLauncher;

// Modrinth 搜索结果条目，用于社区搜索和榜单展示。
// A Modrinth search result entry, used for community search and leaderboard
// display.
public sealed record SearchResult(
    string Id,
    string Name,
    string Description,
    string Type,
    string IconUrl,
    long Downloads = 0,
    string Source = "modrinth"
)
{
    public override string ToString() => Name;
}

// 社区项目详情，包含名称、描述、正文、图标、下载量、关注者和分类。
// Community project details, including name, description, body, icon,
// downloads, followers, and categories.
public sealed record CommunityProject(
    string Name,
    string Description,
    string Body,
    string IconUrl,
    long Downloads,
    long Followers,
    List<string> Categories,
    string WebsiteUrl = "",
    string Authors = ""
);

// 社区版本分页容器，HasNext 判断是否还有下一页。
// Community version pagination container; HasNext determines whether there
// is a next page.
public sealed record CommunityVersionPage(
    IReadOnlyList<CommunityVersion> Versions,
    int Offset,
    int NextOffset,
    int TotalHits
)
{
    public bool HasNext => NextOffset > Offset && NextOffset < TotalHits;
}

// 单个社区版本信息，包含游戏版本和加载器兼容性列表。
// A single community version entry, including game version and loader
// compatibility lists.
public sealed record CommunityVersion(
    string Id,
    string Name,
    string Number,
    string Type,
    string Published,
    List<string> GameVersions,
    List<string> Loaders
);

// 社区搜索分页结果，HasNext 基于 total_hits 判断而非本页是否填满。
// Community search pagination result; HasNext is based on total_hits rather
// than whether the current page is full.
public sealed record CommunitySearchPage(
    IReadOnlyList<SearchResult> Hits,
    int Offset,
    int Limit,
    int TotalHits,
    string? Warning = null
)
{
    public bool HasNext => Hits.Count > 0 && (long)Offset + Hits.Count < TotalHits;
}

// 社区搜索筛选条件，所有字段为空字符串时表示不筛选。
// Community search filter criteria; all fields as empty strings mean no
// filtering.
public sealed record CommunitySearchFilters(
    string GameVersion = "",
    string Loader = "",
    IReadOnlyList<string>? Categories = null,
    string Environment = "",
    string License = "",
    string OpenSource = "",
    string Sort = "",
    string Author = "",
    string Title = "",
    string ProjectId = "",
    string MinDownloads = "",
    string MinFollows = "",
    string CreatedAfter = "",
    string UpdatedAfter = "",
    IReadOnlyList<string>? Disclosures = null,
    bool ShowSnapshots = false,
    bool ShowAprilFools = false,
    string Source = "modrinth"
);

// 社区分类标签，按项目类型分组。
// Community category tag, grouped by project type.
public sealed record CommunityCategory(
    string Name,
    string ProjectType,
    string Header,
    string? DisplayName = null
);

// 社区加载器标签，列出支持的项目类型。
// Community loader tag, listing supported project types.
public sealed record CommunityLoader(string Name, IReadOnlyList<string> ProjectTypes);

// 社区许可证标签。
// Community license tag.
public sealed record CommunityLicense(string Id, string Name);

// 社区筛选目录，聚合游戏版本、分类、加载器和许可证供筛选面板使用。
// Community filter catalog, aggregating game versions, categories, loaders,
// and licenses for the filter panel.
public sealed record CommunityFilterCatalog(
    IReadOnlyList<GameRelease> GameVersions,
    IReadOnlyList<CommunityCategory> Categories,
    IReadOnlyList<CommunityLoader> Loaders,
    IReadOnlyList<CommunityLicense> Licenses
);

// 社区查询与安装共用 LauncherCore 的网络设置，页面只接收整理后的项目和版本信息。
// Community queries and installation share LauncherCore's network settings;
// pages only receive organized project and version information.
public sealed partial class ModrinthService(LauncherCore core, Store store)
{
    CommunityFilterCatalog? filterCatalog;
    readonly SemaphoreSlim filterCatalogLock = new(1, 1);

    // 只缓存完整的标签目录；失败不缓存，下次可以重新获取。
    // Only caches the complete tag catalog; failures are not cached so the
    // next call can retry.
    internal static async Task<JsonArray> ReadModRecords(string path, CancellationToken ct)
    {
        try
        {
            if (
                JsonNode.Parse(await System.IO.File.ReadAllTextAsync(path, ct)) is JsonArray records
                && records.All(record =>
                    record is JsonObject && !string.IsNullOrWhiteSpace(record.S("file"))
                )
            )
                return records;
        }
        catch (Exception ex)
            when (ex
                    is System.Text.Json.JsonException
                        or FileNotFoundException
                        or DirectoryNotFoundException
            ) { }
        return new JsonArray();
    }

    public async Task<CommunityFilterCatalog> FilterCatalog(CancellationToken ct)
    {
        await filterCatalogLock.WaitAsync(ct);
        try
        {
            if (filterCatalog != null)
                return filterCatalog;
            var versions = core.Json("https://api.modrinth.com/v2/tag/game_version", ct);
            var categories = core.Json("https://api.modrinth.com/v2/tag/category", ct);
            var loaders = core.Json("https://api.modrinth.com/v2/tag/loader", ct);
            var licenses = core.Json("https://api.modrinth.com/v2/tag/license", ct);
            await Task.WhenAll(versions, categories, loaders, licenses);
            return filterCatalog = new(
                (await versions)
                    .Items()
                    .Select(v => new GameRelease(v.S("version"), v.S("version_type")))
                    .ToArray(),
                (await categories)
                    .Items()
                    .Select(c => new CommunityCategory(
                        c.S("name"),
                        c.S("project_type"),
                        c.S("header")
                    ))
                    .ToArray(),
                (await loaders)
                    .Items()
                    .Select(l => new CommunityLoader(
                        l.S("name"),
                        l["supported_project_types"].Items().Select(t => t.ToString()).ToArray()
                    ))
                    .ToArray(),
                (await licenses)
                    .Items()
                    .Select(l => new CommunityLicense(l.S("short"), l.S("name")))
                    .ToArray()
            );
        }
        finally
        {
            filterCatalogLock.Release();
        }
    }

    // 将筛选条件转换为 Modrinth API 的 facets 表达式列表。
    // Converts filter criteria into a list of Modrinth API facet expressions.
    static void AddSearchFilters(List<string[]> facets, string type, CommunitySearchFilters filters)
    {
        // 值单独引用，避免输入中的空格、冒号或运算符变成额外的筛选表达式。
        // Values are individually quoted to prevent spaces, colons, or
        // operators in the input from becoming extra filter expressions.
        void Add(string key, string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                facets.Add([key + ":" + System.Text.Json.JsonSerializer.Serialize(value.Trim())]);
        }
        Add("versions", filters.GameVersion);
        if (type is "mod" or "modpack" or "shader")
            Add("categories", filters.Loader);
        foreach (var category in filters.Categories ?? [])
            Add("categories", category);
        Add("environment", filters.Environment);
        Add("license", filters.License);
        Add("author", filters.Author);
        Add("title", filters.Title);
        Add("project_id", filters.ProjectId);
        if (filters.OpenSource.Length > 0)
        {
            if (filters.OpenSource is not ("true" or "false"))
                throw new ArgumentException("Invalid source availability filter.");
            facets.Add(["open_source:" + filters.OpenSource]);
        }
        foreach (var disclosure in filters.Disclosures ?? [])
            Add("disclosure_types", disclosure);
        void Minimum(string key, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            if (
                !long.TryParse(
                    text,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var value
                )
            )
                throw new ArgumentException("A minimum count must be a non-negative whole number.");
            facets.Add([$"{key}>={value}"]);
        }
        Minimum("downloads", filters.MinDownloads);
        Minimum("follows", filters.MinFollows);
        void After(string key, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            if (
                !DateTimeOffset.TryParseExact(
                    text,
                    "yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal,
                    out var date
                )
            )
                throw new ArgumentException("Dates must use YYYY-MM-DD.");
            facets.Add([$"{key}>={date.ToUnixTimeSeconds()}"]);
        }
        After("created_timestamp", filters.CreatedAfter);
        After("modified_timestamp", filters.UpdatedAfter);
    }

    // 获取项目详情（名称、描述、正文、图标、下载量、关注者、分类）。
    // Gets project details (name, description, body, icon, downloads,
    // followers, categories).
    public async Task<CommunityProject> ProjectDetails(string project, CancellationToken ct)
    {
        var data = await core.Json(
            "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(project),
            ct
        );
        return new(
            data.S("title"),
            data.S("description"),
            data.S("body"),
            data.S("icon_url"),
            data["downloads"]?.GetValue<long>() ?? 0,
            data["followers"]?.GetValue<long>() ?? 0,
            data["categories"].Items().Select(n => n.ToString()).ToList()
        );
    }

    // 获取项目的所有版本列表。
    // Gets the full version list for a project.
    public async Task<List<CommunityVersion>> ProjectVersions(string project, CancellationToken ct)
    {
        var data = await core.Json(
            $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(project)}/version",
            ct
        );
        return data.Items()
            .Select(v => new CommunityVersion(
                v.S("id"),
                v.S("name"),
                v.S("version_number"),
                v.S("version_type"),
                v.S("date_published"),
                v["game_versions"].Items().Select(n => n.ToString()).ToList(),
                v["loaders"].Items().Select(n => n.ToString()).ToList()
            ))
            .ToList();
    }

    // 获取指定版本的依赖列表（仅查看声明，不下载文件）。
    // Gets the dependency list for a specific version (view-only, no file
    // downloads).
    public async Task<List<CommunityDependency>> Dependencies(
        string project,
        string versionId,
        CancellationToken ct
    )
    {
        var version = await ExactVersion(project, versionId, ct);
        var result = new List<CommunityDependency>();
        // 仅查看该版本声明的依赖列表（最多 100 条），不会下载任何文件
        // Only views the dependency list declared by this version (up to 100
        // entries); no files are downloaded.
        foreach (var dep in version["dependencies"].Items().Take(100))
        {
            var id = dep.S("project_id");
            var exact = dep.S("version_id");
            var number = "";
            if (exact.Length > 0)
            {
                var target = await core.Json(
                    "https://api.modrinth.com/v2/version/" + Uri.EscapeDataString(exact),
                    ct
                );
                id = target.S("project_id");
                number = target.S("version_number");
            }
            var name = dep.S("file_name");
            if (id.Length > 0)
                name = (await ProjectDetails(id, ct)).Name;
            result.Add(
                new(name.Length > 0 ? name : "Unknown dependency", dep.S("dependency_type"), number)
            );
        }
        return result;
    }

    // 版本 ID 来自页面选择，仍要核对所属项目，不能把其他项目的文件装进当前请求。
    // The version ID comes from page selection, but the owning project must
    // still be verified to prevent installing files from other projects.
    async Task<JsonNode> ExactVersion(string project, string versionId, CancellationToken ct)
    {
        var data = await core.Json(
            "https://api.modrinth.com/v2/version/" + Uri.EscapeDataString(versionId),
            ct
        );
        if (data.S("project_id") != project)
            throw new Exception("所选文件不属于此项目");
        return data;
    }

    public event Action<string>? Status;

    public static string? ModInstallUnsupportedReason(Instance? instance) =>
        ContentManager.ModInstallUnsupportedReason(instance);

    // 搜索 Modrinth 项目；支持按实例版本/加载器过滤，多版本时自动分批并发查询。
    // Searches Modrinth projects; supports filtering by instance version /
    // loader, with automatic batched concurrent queries for multiple
    // versions.
    public async Task<List<SearchResult>> Search(
        string query,
        string type,
        Instance? instance,
        CancellationToken ct,
        bool browse = false,
        IReadOnlyCollection<string>? gameVersions = null
    )
    {
        if (gameVersions is { Count: 0 })
            return [];
        if (gameVersions is { Count: > 40 })
        {
            // 版本数超过 40 时按批并发查询，避免 URL 过长超出代理/服务器限制
            // When the version count exceeds 40, queries are batched
            // concurrently to avoid URLs that are too long for proxy /
            // server limits.
            using var concurrency = new SemaphoreSlim(3);
            var batches = await Task.WhenAll(
                gameVersions
                    .Chunk(40)
                    .Select(async batch =>
                    {
                        await concurrency.WaitAsync(ct);
                        try
                        {
                            return await Search(query, type, instance, ct, browse, batch);
                        }
                        finally
                        {
                            concurrency.Release();
                        }
                    })
            );
            var ranked = batches.SelectMany(batch =>
                batch.Select((hit, index) => (Hit: hit, Rank: index))
            );
            return (
                string.IsNullOrWhiteSpace(query)
                    ? ranked.OrderByDescending(x => x.Hit.Downloads)
                    : ranked.OrderBy(x => x.Rank).ThenByDescending(x => x.Hit.Downloads)
            )
                .DistinctBy(x => x.Hit.Id)
                .Take(16)
                .Select(x => x.Hit)
                .ToList();
        }
        var facets = new List<string[]> { new[] { "project_type:" + type } };
        if (gameVersions != null)
            facets.Add(gameVersions.Select(v => "versions:" + v).ToArray());
        if (
            instance != null
            && type == "mod"
            && (!browse || ModInstallUnsupportedReason(instance) == null)
        )
        {
            var reason = ModInstallUnsupportedReason(instance);
            if (reason != null)
                throw new Exception(reason);
            facets.Add(["versions:" + instance.GameVersion]);
            facets.Add(["categories:" + instance.Loader]);
        }
        else if (type == "mod" && !browse && instance == null)
            throw new Exception(ModInstallUnsupportedReason(null)!);
        else if (instance != null && type != "modpack")
            facets.Add(["versions:" + instance.GameVersion]);
        return (await FetchSearchPage(query, type, facets, 0, 16, ct)).Hits.ToList();
    }

    // 搜索和榜单共用服务端分页；总数来自 total_hits，不能用"本页是否填满"猜下一页。
    // Search and leaderboards share server-side pagination; the total comes
    // from total_hits, so "is this page full" cannot be used to guess the
    // next page.
    public Task<CommunitySearchPage> SearchPage(
        string query,
        string type,
        CancellationToken ct,
        int offset = 0,
        int limit = 16,
        CommunitySearchFilters? filters = null
    )
    {
        if (offset < 0)
            throw new ArgumentOutOfRangeException(nameof(offset), offset, null);
        if (limit is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(limit));
        ArgumentNullException.ThrowIfNull(query);
        var facets = new List<string[]> { new[] { "project_type:" + type } };
        if (filters != null)
            AddSearchFilters(facets, type, filters);
        return FetchSearchPage(query, type, facets, offset, limit, ct, filters?.Sort);
    }

    // 调用 Modrinth 搜索 API 并解析分页结果。
    // Calls the Modrinth search API and parses the paginated results.
    async Task<CommunitySearchPage> FetchSearchPage(
        string query,
        string type,
        List<string[]> facets,
        int offset,
        int limit,
        CancellationToken ct,
        string? sort = null
    )
    {
        if (
            !string.IsNullOrEmpty(sort)
            && sort is not ("relevance" or "downloads" or "follows" or "newest" or "updated")
        )
            throw new ArgumentException("Invalid search ordering.");
        var url =
            $"https://api.modrinth.com/v2/search?limit={limit}&offset={offset}&index="
            + (
                string.IsNullOrEmpty(sort)
                    ? (string.IsNullOrWhiteSpace(query) ? "downloads" : "relevance")
                    : sort
            )
            + "&query="
            + Uri.EscapeDataString(query)
            + "&facets="
            + Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(facets));
        var response = await core.Json(url, ct);
        var hits = response["hits"]
            .Items()
            .Select(h => new SearchResult(
                h.S("project_id"),
                h.S("title"),
                h.S("description"),
                type,
                h.S("icon_url"),
                h["downloads"]?.GetValue<long>() ?? 0
            ))
            .ToList();
        return new(
            hits,
            offset,
            limit,
            Math.Max(0, response.Int("total_hits", offset + hits.Count))
        );
    }

    // 通过文件 SHA512 哈希查询 Modrinth，判断当前 Mod 是否有更新版本。
    // Queries Modrinth by file SHA512 hash to determine whether the current
    // Mod has an updated version.
    public async Task<(string Project, string Version, string Name)?> FindModUpdate(
        Instance instance,
        string file,
        CancellationToken ct
    )
    {
        await using var stream = System.IO.File.OpenRead(file);
        var hash = Convert
            .ToHexString(await StreamHash.ComputeAsync(System.Security.Cryptography.SHA512.Create(), stream, ct))
            .ToLowerInvariant();
        JsonNode current;
        try
        {
            current = await core.Json(
                "https://api.modrinth.com/v2/version_file/" + hash + "?algorithm=sha512",
                ct
            );
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        var project = current.S("project_id");
        var latest = await ProjectVersion(project, instance.GameVersion, instance.Loader, ct);
        if (
            latest.S("id") == current.S("id")
            || string.CompareOrdinal(latest.S("date_published"), current.S("date_published")) <= 0
        )
            return null;
        return (project, latest.S("id"), latest.S("version_number"));
    }

    // Stage the installation against the current instance, then commit only changed files.
    public async Task UpdateMod(
        Instance instance,
        string file,
        string project,
        string version,
        CancellationToken ct,
        Func<Instance, Func<string, string, Task>, CancellationToken, Task>? install = null
    )
    {
        var game = store.GameDirectory(instance);
        var mods = ContentManager.Folder(game, "mod");
        var original = ContentManager.Locate(game, "mod", null, file);
        if (!File.Exists(original))
            throw new IOException("The mod file no longer exists.");
        var stage = Store.SafePath(game, ".mod-update-" + Guid.NewGuid().ToString("N"));
        var replacements = new HashSet<string>(JavaManager.PathComparer) { original };
        var copied = new HashSet<string>(JavaManager.PathComparer);
        var folders = new[] { mods, mods + ".craft-disabled" };
        Directory.CreateDirectory(Path.Combine(stage, "mods"));
        try
        {
            foreach (var folder in folders)
            {
                if (!Directory.Exists(folder))
                    continue;
                if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Linked mod folders cannot be updated.");
                foreach (var source in Directory.EnumerateFiles(folder))
                {
                    ct.ThrowIfCancellationRequested();
                    if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("Linked mod files cannot be updated.");
                    if (JavaManager.PathComparer.Equals(source, original))
                        continue;
                    var destination = Store.SafePath(stage, Path.GetRelativePath(game, source));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    await Task.Run(() => File.Copy(source, destination), ct);
                    copied.Add(source);
                }
            }
            var records = await ReadModRecords(Path.Combine(game, ".craft-mods-native.json"), ct);
            var stageRecord = Path.Combine(stage, ".craft-mods-native.json");
            await Store.AtomicJson(stageRecord, new JsonArray(records.Items()
                .Where(record => record.S("project") != project && record.S("file") != file)
                .Select(record => record.DeepClone()).ToArray()));
            var temporary = new Instance
            {
                GameVersion = instance.GameVersion,
                Loader = instance.Loader,
                Directory = stage,
            };
            Task RetireStaged(string stagedOriginal, string saved)
            {
                replacements.Add(Store.SafePath(game, Path.GetRelativePath(stage, stagedOriginal)));
                File.Delete(saved);
                return Task.CompletedTask;
            }
            if (install == null)
                await InstallModCore(temporary, project, ct, "", version, RetireStaged);
            else
                await install(temporary, RetireStaged, ct);

            var changes = new List<(string Source, string Target)>();
            foreach (var folder in folders)
            {
                var stagedFolder = Store.SafePath(stage, Path.GetRelativePath(game, folder));
                if (!Directory.Exists(stagedFolder))
                    continue;
                foreach (var source in Directory.EnumerateFiles(stagedFolder))
                {
                    var target = Store.SafePath(folder, Path.GetFileName(source));
                    if (replacements.Contains(target) || !copied.Contains(target))
                        changes.Add((source, target));
                }
            }
            if (changes.Count == 0)
                throw new InvalidDataException("The Mod update did not produce a replacement file.");
            await ModFileTransaction.Commit(game, changes, replacements,
                await ReadModRecords(stageRecord, ct), ct, ModFileTransaction.Recycle);
        }
        finally
        {
            Directory.Delete(stage, true);
        }
    }

    // 查询项目兼容指定游戏版本和加载器的最新版本，优先选择 release 类型。
    // Queries the latest version of a project compatible with the specified
    // game version and loader, preferring release type.
    async Task<JsonNode> ProjectVersion(
        string project,
        string? gameVersion,
        string? loader,
        CancellationToken ct
    )
    {
        var query = "";
        if (gameVersion != null)
            query +=
                "game_versions="
                + Uri.EscapeDataString(new JsonArray(gameVersion).ToJsonString())
                + "&";
        if (loader != null)
            query += "loaders=" + Uri.EscapeDataString(new JsonArray(loader).ToJsonString());
        var versions = (
            await core.Json(
                $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(project)}/version?{query}",
                ct
            )
        )
            .Items()
            .ToList();
        return versions.FirstOrDefault(v => v.S("version_type") == "release")
            ?? versions.FirstOrDefault()
            ?? throw new Exception("没有兼容当前版本与加载器的文件");
    }

    // 下载单个文件并校验哈希（优先 SHA512，回退 SHA1）。
    // Downloads a single file and verifies its hash (prefers SHA512, falls
    // back to SHA1).
    internal static JsonNode RequireDownloadFile(JsonNode version)
    {
        var files = version["files"].Items().Where(file =>
            file is JsonObject && file.S("url").Length > 0 && file.S("filename").Length > 0).ToArray();
        return files.FirstOrDefault(file => file.S("primary") == "true")
            ?? files.FirstOrDefault()
            ?? throw new IOException($"Modrinth 版本「{version.S("name", version.S("id", "未知版本"))}」未提供可下载的文件。");
    }

    internal async Task DownloadFile(JsonNode file, string target, CancellationToken ct)
    {
        var hashes = file["hashes"];
        var sha512 = hashes.S("sha512");
        var hash = sha512.Length > 0 ? sha512 : hashes.S("sha1");
        if (hash.Length == 0)
            throw new Exception("文件缺少哈希校验值");
        var url = file.S("url");
        Task Fetch(string address) => core.Download(address, target, hash,
            sha512.Length > 0 ? "sha512" : "sha1", file["size"]?.GetValue<long>(), ct);
        try
        {
            await Fetch(url);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound
            && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == "https" && uri.IdnHost == "edge.forgecdn.net" && uri.IsDefaultPort
            && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            && uri.AbsolutePath.StartsWith("/files/", StringComparison.Ordinal))
        {
            // 旧整合包清单中的 edge 地址可能已失效。切换主机时仍按原清单校验哈希和大小。
            // Older pack manifests contain stale edge URLs. Keep the manifest hash and size.
            await Fetch(new UriBuilder(uri) { Host = "mediafilez.forgecdn.net" }.Uri.AbsoluteUri);
        }
    }

    // 安装资源包/数据包/光影到实例，先校验兼容性和前置条件再下载导入。
    // Installs resource packs / data packs / shaders to an instance,
    // verifying compatibility and prerequisites before downloading and
    // importing.
    public async Task InstallContent(
        Instance instance,
        string project,
        string type,
        string? world,
        CancellationToken ct,
        string? versionId = null,
        Func<ResourcePackWarning, CancellationToken, Task<bool>>? confirmResourcePack = null
    )
    {
        if (type is not ("resourcepack" or "datapack" or "shader"))
            throw new Exception("不支持的内容类型");
        var game = store.GameDirectory(instance);
        if (type == "shader" && !ContentManager.HasShaderSupport(instance, game))
            throw new Exception("目标实例尚未安装或启用 Iris、Oculus 或 OptiFine，无法使用光影。");
        if (type == "datapack" && (world == null || !ContentManager.Worlds(game).Contains(world)))
            throw new Exception("请先选择数据包目标存档");
        var version =
            versionId == null
                ? await ProjectVersion(
                    project,
                    instance.GameVersion,
                    type == "datapack" ? "datapack" : null,
                    ct
                )
                : await ExactVersion(project, versionId, ct);
        if (!version["game_versions"].Items().Any(n => n.ToString() == instance.GameVersion))
            throw new Exception("此文件不支持当前实例的 Minecraft 版本");
        var file = RequireDownloadFile(version);
        if (!file.S("filename").EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new Exception("此项目未提供可导入的 ZIP 文件");
        var stage = Store.SafePath(store.Library, "content-stage/" + Guid.NewGuid());
        Directory.CreateDirectory(stage);
        try
        {
            var target = Store.SafePath(stage, file.S("filename"));
            Status?.Invoke("下载内容 · " + file.S("filename"));
            await DownloadFile(file, target, ct);
            ct.ThrowIfCancellationRequested();
            if (type == "resourcepack")
            {
                var requirements = new List<ResourcePackDependency>();
                foreach (var dependency in version["dependencies"].Items().Where(dep => dep.S("dependency_type") == "required").Take(100))
                {
                    var id = dependency.S("project_id");
                    var exact = dependency.S("version_id");
                    var filenames = new List<string>();
                    if (dependency.S("file_name") is { Length: > 0 } filename)
                        filenames.Add(filename);
                    var title = "";
                    try
                    {
                        if (exact.Length > 0)
                        {
                            var release = await core.Json("https://api.modrinth.com/v2/version/" + Uri.EscapeDataString(exact), ct);
                            id = release.S("project_id");
                            filenames.AddRange(release["files"].Items().Select(file => file.S("filename")));
                        }
                        if (id.Length > 0)
                            title = (await ProjectDetails(id, ct)).Name;
                    }
                    catch (HttpRequestException) { }
                    var label = new[] { title, filenames.FirstOrDefault(), id, exact }.FirstOrDefault(value => !string.IsNullOrEmpty(value));
                    if (label is not null)
                        requirements.Add(new(label, id.Length > 0 ? "https://modrinth.com/project/" + Uri.EscapeDataString(id) : null,
                            id, exact, filenames.ToArray()));
                }
                await ResourcePackDependencies.ImportAsync(game, instance, target, project, version.S("id"),
                    requirements.ToArray(), confirmResourcePack, ct);
            }
            else
                ContentManager.Import(game, type, world, [target]);
        }
        finally
        {
            Directory.Delete(stage, true);
        }
    }

    // 先在暂存目录下载必要依赖，并按 Mod ID 检查重复，再复制到实例中。
    // First downloads required dependencies in a staging directory, checks
    // for duplicates by Mod ID, then copies them into the instance.
    public Task InstallMod(
        Instance instance,
        string project,
        CancellationToken ct,
        string iconUrl = "",
        string? selectedVersionId = null
    ) => InstallModCore(instance, project, ct, iconUrl, selectedVersionId, ModFileTransaction.Recycle);

    async Task InstallModCore(
        Instance instance,
        string project,
        CancellationToken ct,
        string iconUrl,
        string? selectedVersionId,
        Func<string, string, Task> retire
    )
    {
        var reason = ModInstallUnsupportedReason(instance);
        if (reason != null)
            throw new InvalidOperationException(reason);
        var game = store.GameDirectory(instance);
        var modRoot = ContentManager.Folder(game, "mod");
        var records = await ReadModRecords(Path.Combine(game, ".craft-mods-native.json"), ct);
        var installed = ModFileTransaction.ReadInstalled(game);
        ModFileTransaction.Installed[] Tracked(string id) => installed.Where(mod =>
            records.Items().Any(record => record.S("project") == id && mod.MatchesRecord(record))
        ).ToArray();

        if (Tracked(project).Length > 0)
            throw new InvalidOperationException("此 Mod 已安装到当前实例");
        var stage = Store.SafePath(game, ".craft-stage-" + Guid.NewGuid());
        Directory.CreateDirectory(stage);
        var visited = new HashSet<(string Project, string Version)>();
        var pending = new Dictionary<string, (JsonNode Version, string Source, string Target,
            HashSet<string> Ids, ModFileTransaction.Installed[] Replaced)>();
        string? rootProject = null;

        bool RequiresUpgrade(JsonNode required, ModFileTransaction.Installed existing)
        {
            var tracked = records.Items().FirstOrDefault(record =>
                record.S("project") == required.S("project_id") && existing.MatchesRecord(record));
            if (tracked.S("version") == required.S("id"))
                return false;
            var current = tracked.S("versionNumber");
            if (current.Length == 0)
                current = ContentManager.Inspect(existing.Path, "mod").Version;
            return ModFileTransaction.IsNewer(required.S("version_number"), current);
        }

        async Task Visit(JsonNode version, bool pinned, bool root = false,
            IReadOnlyList<ModDependencyMinimum>? minimums = null)
        {
            minimums ??= [];
            var id = version.S("project_id");
            if (root)
                rootProject = id;
            else if (id == rootProject)
                return;
            if (pending.TryGetValue(id, out var previous)
                && (!pinned || !ModFileTransaction.IsNewer(
                    version.S("version_number"), previous.Version.S("version_number"))))
                return;
            if (!visited.Add((id, version.S("id"))))
                return;
            if (visited.Count > 100)
                throw new InvalidOperationException("Mod 依赖数量过多");

            var tracked = Tracked(id);
            if (tracked.Length > 0)
            {
                if (root)
                    throw new InvalidOperationException("此 Mod 已安装到当前实例");
                if (tracked.Any(mod => !(pinned && RequiresUpgrade(version, mod))
                    && !ModDependencyMinimum.RequiresUpgrade(minimums, mod)))
                    return;
            }
            if (!version["game_versions"].Items().Any(n => n.ToString() == instance.GameVersion)
                || !version["loaders"].Items().Any(n => n.ToString() == instance.Loader))
                throw new InvalidOperationException("依赖与此实例不兼容：" + version.S("name"));

            var file = RequireDownloadFile(version);
            var filename = file.S("filename");
            if (!filename.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Mod 文件不是 JAR");
            var source = Store.SafePath(stage, Guid.NewGuid().ToString("N") + "/" + filename);
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            Status?.Invoke("下载 Mod 与依赖 · " + filename);
            await DownloadFile(file, source, ct);
            var ids = ContentManager.ModIds(source);
            var replaced = installed.Where(mod => tracked.Contains(mod) || mod.Ids.Overlaps(ids)).ToArray();
            if (replaced.Length > 0)
            {
                if (root)
                    throw new InvalidOperationException("此 Mod 已安装（可能是其他版本或已停用），请先在 Mod 管理中移除旧版本");
                if (replaced.Any(mod => !(pinned && RequiresUpgrade(version, mod))
                    && !ModDependencyMinimum.RequiresUpgrade(minimums, mod)))
                    return;
                if (replaced.Any(mod => !mod.Ids.IsSubsetOf(ids)))
                    throw new InvalidDataException("The required update would remove another installed mod identity.");
            }
            ModDependencyMinimum.Validate(minimums, ids, source);
            var target = Store.SafePath(replaced.Length > 0 && replaced.All(mod => !mod.Enabled)
                ? modRoot + ".craft-disabled" : modRoot, filename);
            if (pending.Any(item => item.Key != id &&
                (item.Value.Ids.Overlaps(ids) || JavaManager.PathComparer.Equals(item.Value.Target, target))))
                throw new InvalidDataException("依赖包含重复 Mod，请检查项目依赖声明");
            pending[id] = (version, source, target, ids, replaced);

            var requiredMinimums = ModDependencyMinimum.Read(source, instance.Loader);
            foreach (var dep in version["dependencies"].Items().Where(d => d.S("dependency_type") == "required"))
            {
                var depProject = dep.S("project_id");
                var depVersion = dep.S("version_id");
                if (depVersion.Length > 0)
                {
                    var required = await core.Json(
                        "https://api.modrinth.com/v2/version/" + Uri.EscapeDataString(depVersion), ct);
                    if (depProject.Length > 0 && required.S("project_id") != depProject)
                        throw new InvalidDataException("The required Modrinth version belongs to another project.");
                    await Visit(required, pinned: true, minimums: requiredMinimums);
                }
                else if (depProject.Length == 0)
                    throw new InvalidDataException("无法解析必要依赖");
                else if (!pending.ContainsKey(depProject) && depProject != rootProject
                    && Tracked(depProject).All(mod => ModDependencyMinimum.RequiresUpgrade(requiredMinimums, mod)))
                    await Visit(await ProjectVersion(depProject, instance.GameVersion, instance.Loader, ct),
                        pinned: false, minimums: requiredMinimums);
            }
        }
        try
        {
            var version = selectedVersionId == null
                ? await ProjectVersion(project, instance.GameVersion, instance.Loader, ct)
                : await ExactVersion(project, selectedVersionId, ct);
            await Visit(version, pinned: selectedVersionId != null, root: true);

            var replaced = pending.Values.SelectMany(item => item.Replaced).Distinct().ToArray();
            var updated = new JsonArray(records.Items()
                .Where(record => !pending.ContainsKey(record.S("project")) && !replaced.Any(mod => mod.MatchesRecord(record)))
                .Select(record => record.DeepClone()).ToArray());
            foreach (var (id, item) in pending)
                updated.Add(new JsonObject
                {
                    ["project"] = id,
                    ["version"] = item.Version.S("id"),
                    ["versionNumber"] = item.Version.S("version_number"),
                    ["file"] = Path.GetFileName(item.Target),
                    ["iconUrl"] = id == rootProject ? iconUrl : records.Items()
                        .FirstOrDefault(record => record.S("project") == id).S("iconUrl"),
                });
            await ModFileTransaction.Commit(game, pending.Values.Select(item => (item.Source, item.Target)),
                replaced.Select(mod => mod.Path), updated, ct, retire);
            if (iconUrl.StartsWith("https://cdn.modrinth.com/", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var response = await core.Http.GetAsync(
                        iconUrl,
                        HttpCompletionOption.ResponseHeadersRead,
                        ct
                    );
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentLength is > 0 and <= 8 * 1024 * 1024)
                    {
                        var extension = Path.GetExtension(new Uri(iconUrl).AbsolutePath);
                        if (!Regex.IsMatch(extension, @"^\.[a-zA-Z0-9]{2,5}$"))
                            extension = ".img";
                        var target = Store.SafePath(
                            store.Library,
                            $"mod-icons/{project}{extension}"
                        );
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        await using var source = await response.Content.ReadAsStreamAsync(ct);
                        await using var output = File.Create(target);
                        await source.CopyToAsync(output, ct);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Status?.Invoke("Mod 已安装，图标稍后可重试加载");
                }
            }
        }
        finally
        {
            Directory.Delete(stage, true);
        }
    }

    // 下载项目指定版本的主文件到暂存目录，返回本地路径。
    // Downloads the primary file of a project's specified version to a
    // staging directory, returning the local path.
    public async Task<string> DownloadProjectFile(string project, string version, string stage, CancellationToken ct)
    {
        var metadata = await ExactVersion(project, version, ct);
        var file = metadata["files"].Items().FirstOrDefault(f => f.S("primary") == "true") ?? metadata["files"].Items().FirstOrDefault() ?? throw new IOException("No downloadable file.");
        var target = Store.SafePath(stage, file.S("filename"));
        Directory.CreateDirectory(stage);
        await DownloadFile(file, target, ct);
        return target;
    }

    // 从 Modrinth 下载 .mrpack 整合包并安装为新实例。
    // Downloads a .mrpack modpack from Modrinth and installs it as a new
    // instance.
    public async Task<Instance> InstallProjectPack(
        string project,
        CancellationToken ct,
        string? versionId = null,
        Func<Instance, CancellationToken, Task>? resolveName = null
    )
    {
        var version =
            versionId == null
                ? await ProjectVersion(project, null, null, ct)
                : await ExactVersion(project, versionId, ct);
        var file =
            version["files"].Items().FirstOrDefault(f => f.S("filename").EndsWith(".mrpack"))
            ?? throw new Exception("此项目没有 .mrpack 文件");
        var cache = Store.SafePath(store.Library, "pack-cache/" + version.S("id") + ".mrpack");
        Status?.Invoke("下载整合包 · " + version.S("name"));
        await DownloadFile(file, cache, ct);
        return await InstallPack(cache, ct, resolveName, await PackProjectIcon(project, ct));
    }

    // 清单统一为 Modrinth 格式处理；文件就绪后再把暂存目录移到实例目录。
    // Manifests are unified into the Modrinth format; after files are ready,
    // the staging directory is moved to the instance directory.
    public async Task<Instance> InstallPack(
        string file,
        CancellationToken ct,
        Func<Instance, CancellationToken, Task>? resolveName = null,
        string? iconUrl = null
    )
    {
        var (manifest, contentPrefixes) = await Task.Run(
            () => ReadPack(file, Path.GetFileNameWithoutExtension(file)),
            ct
        );
        using var zip = ZipFile.OpenRead(file);
        var instance = PackInstance(manifest);
        if (resolveName != null)
            await resolveName(instance, ct);
        store.EnsureUniqueInstanceName(instance);
        store.PrepareIsolatedInstance(instance);
        var stage = Store.SafePath(store.StorageDirectory(instance), "staging/" + instance.Id);
        Directory.CreateDirectory(stage);
        try
        {
            await PreparePackContent(manifest, zip, contentPrefixes, stage, ct, installRuntime: instance);
            await Store.AtomicJson(Store.SafePath(stage, PackFileIndex),
                System.Text.Json.JsonSerializer.SerializeToNode(await IndexPackFiles(stage, ct))!);
            store.PrepareIsolatedInstance(instance);
            var destination = store.GameDirectory(instance);
            Status?.Invoke("Finalizing modpack installation");
            var installedProfile = await core.VersionFor(instance, ct);
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            Directory.Move(stage, destination);
            try
            {
                await core.WriteIsolatedProfile(instance, installedProfile);
            }
            catch
            {
                // 目录移动已成功，说明该目录属于本次全新安装，可安全清理
                // The directory move succeeded, indicating this directory
                // belongs to this fresh installation and can be safely
                // cleaned up.
                try
                {
                    var owned = Store.SafePath(
                        store.StorageDirectory(instance),
                        Path.GetRelativePath(store.StorageDirectory(instance), destination)
                    );
                    Directory.Delete(owned, true);
                }
                catch (Exception cleanup)
                    when (cleanup is IOException or UnauthorizedAccessException)
                {
                    Status?.Invoke("Could not remove incomplete modpack: " + cleanup.Message);
                }
                throw;
            }
            try
            {
                await TrySetPackIcon(instance, zip, manifest, iconUrl, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                TryDeletePackIcon(PackIconTarget(store, instance));
                Status?.Invoke("整合包图标不可用 · " + ex.Message);
            }
            return instance;
        }
        finally
        {
            if (Directory.Exists(stage))
                Directory.Delete(stage, true);
        }
    }

    // 从 Modrinth 项目接口读取整合包图标地址；不可用或查询失败时返回空字符串。
    // Reads the modpack icon URL from the Modrinth project API; returns an
    // empty string when unavailable or the lookup fails.
    async Task<string> PackProjectIcon(string project, CancellationToken ct)
    {
        try
        {
            var data = await core.Json(
                "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(project),
                ct
            );
            return data.S("icon_url");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return "";
        }
    }

    // 整合包图标保存在启动器自身目录，随实例配置持久化，与游戏目录无关。
    // The modpack icon lives in the launcher's own directory, persists with
    // the instance config, and is independent of the game directory.
    static string PackIconTarget(Store store, Instance instance) =>
        Store.SafePath(store.Root, "instance-icons/" + instance.Id + "-pack-icon.png");

    static void TryDeletePackIcon(string target)
    {
        try
        {
            if (File.Exists(target))
                File.Delete(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // 优先应用在线项目图标，其次提取 mrpack 清单声明的内嵌图标；
    // 不满足 HTTPS 或不是常见图片格式时静默放弃，不影响安装本身。
    // Prefers the online project icon, then extracts the embedded icon
    // declared by the mrpack manifest; silently skips when the URL is not
    // HTTPS or the bytes are not a common image format.
    async Task TrySetPackIcon(
        Instance instance,
        ZipArchive zip,
        JsonNode manifest,
        string? iconUrl,
        CancellationToken ct
    )
    {
        if (
            iconUrl is { Length: > 0 }
            && Uri.TryCreate(iconUrl, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.UserInfo.Length == 0
        )
        {
            var remote = PackIconTarget(store, instance);
            Directory.CreateDirectory(Path.GetDirectoryName(remote)!);
            var valid = false;
            try
            {
                await core.Download(uri.AbsoluteUri, remote, null, "sha1", null, ct);
                valid = LooksLikeImage(remote);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
            if (valid)
            {
                instance.IconPath = remote;
                return;
            }
            TryDeletePackIcon(remote);
        }
        var embedded = manifest.S("icon");
        if (embedded.Length == 0)
            return;
        var entry = zip.Entries.FirstOrDefault(e =>
            e.FullName.Equals(embedded, StringComparison.OrdinalIgnoreCase)
            || e.FullName.EndsWith("/" + embedded, StringComparison.OrdinalIgnoreCase)
        );
        if (entry == null || entry.Length is < 4 or > 4 * 1024 * 1024)
            return;
        var target = PackIconTarget(store, instance);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            await using var source = entry.Open();
            await using var output = File.Create(target);
            await source.CopyToAsync(output, ct);
        }
        catch
        {
            TryDeletePackIcon(target);
            throw;
        }
        if (LooksLikeImage(target))
            instance.IconPath = target;
        else
            TryDeletePackIcon(target);
    }

    // 仅接受常见图片格式，且大小不超过 4 MB。
    // Accepts only common image formats, at most 4 MB.
    static bool LooksLikeImage(string path)
    {
        try
        {
            if (new FileInfo(path).Length is < 4 or > 4 * 1024 * 1024)
                return false;
            using var stream = File.OpenRead(path);
            var magic = new byte[4];
            if (stream.Read(magic, 0, magic.Length) < magic.Length)
                return false;
            var png = magic[0] == 0x89 && magic[1] == 0x50 && magic[2] == 0x4E && magic[3] == 0x47;
            var jpeg = magic[0] == 0xFF && magic[1] == 0xD8 && magic[2] == 0xFF;
            var gif = magic[0] == (byte)'G' && magic[1] == (byte)'I' && magic[2] == (byte)'F' && magic[3] == (byte)'8';
            var ico = magic[0] == 0x00 && magic[1] == 0x00 && magic[2] == 0x01 && magic[3] == 0x00;
            return png || jpeg || gif || ico;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static Instance PackInstance(JsonNode manifest)
    {
        if (
            manifest.Int("formatVersion") != 1
            || manifest.S("game") != "minecraft"
            || manifest["dependencies"].S("minecraft").Length == 0
        )
            throw new Exception("整合包清单无效");
        if (
            manifest["dependencies"]!
                .AsObject()
                .Any(d => d.Key is not ("minecraft" or "fabric-loader" or "forge" or "neoforge"))
        )
            throw new Exception("整合包使用了暂不支持的加载器");
        if (
            new[] { "fabric-loader", "forge", "neoforge" }.Count(key =>
                manifest["dependencies"].S(key).Length > 0
            ) > 1
        )
            throw new Exception("整合包声明了多个加载器");
        var instance = new Instance
        {
            Name = manifest.S("name", "整合包"),
            GameVersion = manifest["dependencies"].S("minecraft"),
            Loader = manifest["dependencies"].S("fabric-loader").Length > 0 ? "fabric" : "vanilla",
            LoaderVersion = manifest["dependencies"].S("fabric-loader"),
        };
        foreach (var loader in new[] { "forge", "neoforge" })
            if (manifest["dependencies"].S(loader) is { Length: > 0 } build)
            {
                instance.Loader = loader;
                instance.LoaderVersion = build;
            }
        return instance;
    }

    internal const string PackRuntimeMarker = ".cmc-pack-runtime";

    async Task PreparePackRuntime(Instance instance, CancellationToken ct)
    {
        // The installer chooses the Forge profile ID. Preserve all pre-existing versions.
        var versions = Store.SafePath(store.StorageDirectory(instance), "versions");
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(versions))
            existing.UnionWith(Directory.EnumerateDirectories(versions));

        void MarkDependency(string id)
        {
            var directory = Store.SafePath(versions, id);
            if (!existing.Contains(directory) && File.Exists(Store.SafePath(directory, id + ".json")))
                File.WriteAllText(Store.SafePath(directory, PackRuntimeMarker), id);
        }

        var baseGame = new Instance
        {
            Name = instance.Name + "-base",
            GameVersion = instance.GameVersion,
            Loader = "vanilla",
            StorageRoot = instance.StorageRoot,
            Directory = Store.SafePath(
                store.StorageDirectory(instance),
                "staging/" + instance.Id + "-base-" + Guid.NewGuid().ToString("N")
            ),
        };
        try
        {
            Status?.Invoke($"下载整合包原版游戏文件 · Minecraft {instance.GameVersion}");
            await core.DownloadGame(baseGame, ct);
            MarkDependency(instance.GameVersion);
        }
        finally
        {
            var baseDirectory = store.GameDirectory(baseGame);
            if (Directory.Exists(baseDirectory))
                Directory.Delete(baseDirectory, true);
        }
        if (instance.Loader is "forge" or "neoforge")
        {
            var build =
                instance.Loader == "forge"
                    ? instance.GameVersion + "-" + instance.LoaderVersion
                    : instance.LoaderVersion!;
            await core.InstallLoader(instance, build, ct);
            MarkDependency(instance.VersionId!);
        }
        else
            await core.VersionFor(instance, ct);
    }

    async Task PreparePackContent(JsonNode manifest, ZipArchive zip, string[] contentPrefixes,
        string stage, CancellationToken ct,
        (string Root, System.Collections.Concurrent.ConcurrentDictionary<string, string> Files)? existing = null,
        Instance? installRuntime = null)
    {
        var files = manifest["files"]
            .Items()
            .Where(f => f["env"].S("client") != "unsupported")
            .ToArray();
        // CurseForge paths are populated by ResolveFiles.
        // CurseForge 路径由 ResolveFiles 填充。
        if (files.Any(f => f["projectID"] != null && f["fileID"] != null))
        {
            Status?.Invoke("解析 CurseForge 文件链接…");
            await new CurseForgeService(core).ResolveFiles(manifest["files"]!.AsArray(), ct);
        }
        if (existing is { } targetInstance)
            files = files.Where(f => ApplicablePackPath(targetInstance.Root, f.S("path"))).ToArray();
        if (
            files.Length > 20000
            || files.Sum(f => f["fileSize"]?.GetValue<long>() ?? 0) > 20L * 1024 * 1024 * 1024
        )
            throw new Exception("整合包内容超过支持上限");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var jobs = files
            .Select(f =>
            {
                var target = Store.SafePath(stage, f.S("path"));
                if (!seen.Add(target))
                    throw new Exception("整合包包含重复文件");
                var urls = f["downloads"].Items().Select(url => url.ToString()).ToArray();
                if (urls.Length == 0)
                    throw new Exception("文件缺少下载地址");
                return (File: f, Target: target, Urls: urls);
            })
            .ToArray();
        if (installRuntime != null)
            await PreparePackRuntime(installRuntime, ct);
        int count = 0;
        await core.DownloadMany(
            jobs,
            async (job, token) =>
            {
                var current = Interlocked.Increment(ref count);
                Status?.Invoke($"安装整合包 {current}/{files.Length} · {job.File.S("path")}");
                if (existing is { } source
                    && await ExistingPackFileHash(source.Root, job.File, token) is { } fingerprint)
                {
                    var relative = Path.GetRelativePath(stage, job.Target).Replace('\\', '/');
                    source.Files.TryAdd(relative, fingerprint);
                    return;
                }
                if (job.File["projectID"] != null && job.File["fileID"] != null)
                {
                    using var cf = new CurseForgeCommunityService(core, store, this);
                    await cf.DownloadFile(
                        job.File.Int("projectID"),
                        job.File.Int("fileID"),
                        job.Target,
                        token
                    );
                    return;
                }
                Exception? failure = null;
                foreach (var url in job.Urls)
                {
                    try
                    {
                        await DownloadFile(
                            new JsonObject
                            {
                                ["url"] = url,
                                ["hashes"] = job.File["hashes"]?.DeepClone(),
                                ["size"] = job.File["fileSize"]?.DeepClone(),
                            },
                            job.Target,
                            token
                        );
                        failure = null;
                        break;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failure = ex;
                    }
                }
                if (failure != null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            },
            ct
        );
        foreach (var prefix in contentPrefixes)
            await LauncherCore.Extract(zip, stage, prefix, ct: ct, enforceSizeLimits: false,
                include: existing is { } target ? relative => ApplicablePackPath(target.Root, relative) : null);
    }

    // ZIP 只是容器而非整合包格式，仅导入由已知清单（modrinth.index.json / mmc-pack.json / manifest.json）描述的游戏内容
    // A ZIP is merely a container, not a modpack format; only game content
    // described by a known manifest (modrinth.index.json / mmc-pack.json /
    // manifest.json) is imported.
    internal static (JsonNode Manifest, string[] ContentPrefixes) ReadPack(string path, string fallbackName)
    {
        using var zip = ZipFile.OpenRead(path);
        if (zip.Entries.Count > 30000)
            throw new Exception("The modpack archive contains too many entries.");
        var indexes = zip
            .Entries.Where(e => e.Name is "modrinth.index.json" or "mmc-pack.json")
            .ToArray();
        if (indexes.Length != 1)
        {
            // CurseForge ZIP — 使用 CurseForgeService 将 manifest.json 转换为内部格式
            // CurseForge ZIP — uses CurseForgeService to convert
            // manifest.json to the internal format.
            if (zip.Entries.Any(e => e.Name == "manifest.json"))
            {
                var cfEntry = zip.Entries.First(e => e.Name == "manifest.json");
                var cfPrefix = cfEntry.FullName[..^cfEntry.Name.Length];
                using var cfReader = new StreamReader(cfEntry.Open());
                var cfManifest =
                    JsonNode.Parse(cfReader.ReadToEnd())
                    ?? throw new Exception("CurseForge 整合包清单无效");
                return CurseForgeService.ParseManifest(cfManifest, fallbackName);
            }
            throw new Exception(
                "Unrecognized modpack. Choose a Modrinth .mrpack or ZIP, or a MultiMC/Prism ZIP export containing mmc-pack.json."
            );
        }
        var index = indexes[0];
        var prefix = index.FullName[..^index.Name.Length];
        // 即使压缩包中没有 overrides 目录，也要校验前缀路径的合法性
        // Even if the archive has no overrides directory, the prefix path
        // must still be validated for safety.
        Store.SafePath(Path.GetTempPath(), prefix + "manifest.json");
        if (index.Length > 8 * 1024 * 1024)
            throw new Exception("整合包清单过大");
        using var reader = new StreamReader(index.Open());
        var source = JsonNode.Parse(reader.ReadToEnd()) ?? throw new Exception("整合包清单无效");
        if (index.Name == "modrinth.index.json")
            return (source, [prefix + "overrides/", prefix + "client-overrides/"]);

        if (source.Int("formatVersion") != 1)
            throw new Exception("Unsupported MultiMC pack format version.");
        var dependencies = new JsonObject();
        foreach (var component in source["components"].Items())
        {
            var key = component.S("uid") switch
            {
                "net.minecraft" => "minecraft",
                "net.fabricmc.fabric-loader" => "fabric-loader",
                "net.minecraftforge" => "forge",
                "net.neoforged" => "neoforge",
                "org.lwjgl" or "org.lwjgl3" or "net.fabricmc.intermediary" => null,
                _ => throw new Exception("Unsupported modpack component: " + component.S("uid")),
            };
            if (key == null)
                continue;
            if (dependencies.ContainsKey(key) || component.S("version").Length == 0)
                throw new Exception(
                    "Invalid or duplicate modpack component: " + component.S("uid")
                );
            var version = component.S("version");
            dependencies[key] = version;
        }
        var minecraft = dependencies.S("minecraft");
        if (dependencies.S("forge").StartsWith(minecraft + "-", StringComparison.Ordinal))
            dependencies["forge"] = dependencies.S("forge")[(minecraft.Length + 1)..];
        var name = fallbackName;
        if (zip.GetEntry(prefix + "instance.cfg") is { Length: < 65536 } config)
        {
            using var configReader = new StreamReader(config.Open());
            foreach (var line in configReader.ReadToEnd().Split('\n'))
                if (
                    line.StartsWith("name=", StringComparison.Ordinal)
                    && line[5..].Trim().Length > 0
                )
                {
                    name = line[5..].Trim();
                    break;
                }
        }
        // MultiMC/Prism 只导入明确的游戏目录，避免把启动器自己的配置也复制进去。
        // MultiMC/Prism only imports the explicit game directory, avoiding
        // copying the launcher's own configuration.
        var gameFolders = new[] { prefix + ".minecraft/", prefix + "minecraft/" }
            .Where(folder =>
                zip.Entries.Any(e => e.FullName.StartsWith(folder, StringComparison.Ordinal))
            )
            .ToArray();
        if (gameFolders.Length != 1)
            throw new Exception(
                "The MultiMC/Prism ZIP must contain exactly one .minecraft or minecraft game folder."
            );
        return (
            new JsonObject
            {
                ["formatVersion"] = 1,
                ["game"] = "minecraft",
                ["name"] = name,
                ["dependencies"] = dependencies,
                ["files"] = new JsonArray(),
            },
            gameFolders
        );
    }
}