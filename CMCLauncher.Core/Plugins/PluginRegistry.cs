// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件注册表客户端：从官方/自定义索引（GitHub raw）读取插件目录，
// 支持 ETag 缓存与离线回退、HTTPS 强制校验、图标/Logo 资源加载
// （Logo 校验为 32x32 PNG）、直连索引（DirectIndex）解析与
// 插件元数据完整性校验。
//
// Plugin registry client: reads the plugin catalog from the official/
// custom index (GitHub raw), with ETag caching and offline fallback,
// enforced HTTPS validation, icon/logo asset loading (logos are
// validated as 32x32 PNGs), direct index (DirectIndex) parsing, and
// plugin metadata integrity validation.
// ============================================================================

using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace CMCLauncher.Plugins;

// 插件注册表客户端：负责索引读取、缓存、资源加载与校验。
// Plugin registry client: responsible for index reading, caching, asset
// loading, and validation.
public sealed class PluginRegistry(HttpClient http, string cacheDirectory, Uri? index = null, Action<string>? diagnostic = null)
{
    // 官方插件索引地址。/ The official plugin index URL.
    public static readonly Uri OfficialIndex = new("https://raw.githubusercontent.com/CMCLauncher-Dev/CMCLauncher-Plugins/main/plugins/index.json");
    // 旧版索引地址（兼容）。/ The legacy index URL (for compatibility).
    internal static readonly Uri LegacyIndex = new("https://raw.githubusercontent.com/CMCLauncher-Dev/CMCLauncher-Plugins/main/registry/index.json");
    // 官方仓库 main 分支提交查询地址（用于固定快照版本）。
    // The official repository main-branch commit query URL (used to pin
    // the snapshot version).
    internal static readonly Uri OfficialRevision = new("https://api.github.com/repos/CMCLauncher-Dev/CMCLauncher-Plugins/commits/main");
    // Git 提交 SHA 记录。/ The Git commit SHA record.
    private sealed record GitRevision(string Sha);
    // 官方插件仓库地址。/ The official plugin repository URL.
    public static readonly Uri OfficialRepository = new("https://github.com/CMCLauncher-Dev/CMCLauncher-Plugins");
    // JSON 序列化选项（Web 默认：camelCase）。
    // JSON serialization options (Web defaults: camelCase).
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // 实际使用的索引地址（默认官方索引）。
    // The index URL actually used (defaults to the official index).
    internal const string OfficialAuthor = "CMCLauncher-Dev";
    private Dictionary<string, string> officialHashes = new();
    // 最近一次直连索引竞速的获胜来源基底：raw CDN 被阻断时，
    // 图标等后续相对资源解析走加速源（jsDelivr 镜像或加速前缀）。
    // The base of the most recent direct-index race winner: when the raw
    // CDN is blocked, subsequent relative assets (icons etc.) resolve
    // through the accelerated source (jsDelivr mirror or acceleration prefix).
    private Uri? acceleratedSource;

    internal bool MatchesOfficial(string id, string author, byte[] digest) =>
        MatchesOfficial(officialHashes, id, author, digest);

    // 恒定时间比较 SHA-512 摘要：先要求期望值是与摘要等长的十六进制，
    // 再逐字节比较，避免经字符串比较泄露时序信息；任何不匹配均不授予
    // 官方身份。
    // Constant-time SHA-512 digest comparison: requires an expectation the
    // same length as the digest in hex, then compares byte by byte to avoid
    // leaking timing information through string comparison; any mismatch
    // fails closed (community).
    private static bool MatchesOfficial(Dictionary<string, string> hashes, string id, string author, byte[] digest)
    {
        if (author != OfficialAuthor || !hashes.TryGetValue(id, out var expected) ||
            expected.Length != digest.Length * 2)
            return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expected), digest);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    // 官方身份只来自同一官方提交的哈希清单；第三方索引一律不授予
    // 官方徽标，防止第三方源伪造官方插件。清单缺失、损坏或网络
    // 不可用时返回空字典：按社区插件处理（安全降级，宁缺勿假），
    // 官方徽标短暂消失可通过重新刷新恢复。
    // Official status only comes from the pinned official hash list;
    // third-party indexes never grant the official badge, preventing a
    // third-party source from impersonating official plugins. A missing,
    // malformed, or unreachable list means community (fail closed: better
    // to under-claim than to over-claim); refreshing restores the badge.
    private async Task<Dictionary<string, string>> ReadHashesAsync(Uri snapshot, CancellationToken token)
    {
        if (source != OfficialIndex) return new();
        var bytes = await ReadAssetAsync(new Uri(snapshot, "official-sha512.json"), token).ConfigureAwait(false);
        if (bytes is null) return new();
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(bytes) ?? new(); }
        catch (JsonException) { return new(); }
    }

    private readonly Uri source = index ?? OfficialIndex;
    // 图标缓存（按路径去重，惰性加载）。
    // Icon cache (deduplicated by path, lazily loaded).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<byte[]?>>> icons = new();
    // 缓存条目：ETag 与响应体。/ Cache entry: the ETag and response body.
    private sealed record Cached(string? ETag, string Body);
    // 目录快照：插件详情数组与是否离线（使用缓存）。
    // Catalog snapshot: the plugin details array and whether it is
    // offline (served from cache).
    public record Snapshot(PluginDetails[] Plugins, bool Offline);

    // 将相对路径解析为索引下的资源 URI，并强制 HTTPS。
    // Resolves a relative path to an asset URI under the index, enforcing
    // HTTPS.
    public Uri AssetUri(string path)
    {
        var uri = new Uri(acceleratedSource ?? source, PluginFiles.Relative(path));
        RequireHttps(uri);
        return uri;
    }

    // 读取插件图标（按路径缓存，惰性加载）。
    // Reads a plugin icon (cached by path, lazily loaded).
    public Task<byte[]?> ReadIconAsync(string path) =>
        icons.GetOrAdd(path, key => new Lazy<Task<byte[]?>>(() => LoadIconAsync(key))).Value;

    // Logo 缓存（按 URI 去重，惰性加载）。
    // Logo cache (deduplicated by URI, lazily loaded).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Uri, Lazy<Task<byte[]?>>> logos = new();

    // 读取插件 Logo：仅接受 32x32 的 PNG（校验 PNG 魔数、
    // IHDR 块与宽高），否则返回 null。
    // Reads a plugin logo: only accepts 32x32 PNGs (validates the PNG
    // magic number, IHDR chunk, and dimensions), otherwise returns null.
    public Task<byte[]?> ReadLogoAsync(Uri uri) =>
        logos.GetOrAdd(uri, key => new Lazy<Task<byte[]?>>(async () =>
        {
            RequireHttps(key);
            var bytes = await ReadAssetAsync(key, CancellationToken.None).ConfigureAwait(false);
            if (bytes is not { Length: >= 24 } ||
                !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8) ||
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16, 4)) != 32 ||
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20, 4)) != 32)
                return null;
            return bytes;
        })).Value;

    // 加载图标资源。/ Loads an icon asset.
    private async Task<byte[]?> LoadIconAsync(string path)
        => await ReadAssetAsync(AssetUri(path), CancellationToken.None).ConfigureAwait(false);

    // 读取资源：5 秒超时、强制 HTTPS、限制 512KB；
    // 网络/IO 错误返回 null（资源加载失败不致命）。
    // Reads an asset: 5-second timeout, enforced HTTPS, 512KB limit;
    // network/IO errors return null (asset load failures are not fatal).
    private async Task<byte[]?> ReadAssetAsync(Uri uri, CancellationToken token, long? hashSize = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            RequireHttps(response.RequestMessage?.RequestUri ?? uri);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            if (hashSize is { } size)
            {
                using var hash = SHA512.Create();
                using var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
                var count = await PluginFiles.CopyAsync(stream, sink, size, null, timeout.Token).ConfigureAwait(false);
                sink.FlushFinalBlock();
                clock.Stop();
                diagnostic?.Invoke($"PluginRegistry asset {uri} hashed {count}/{size} bytes in {clock.ElapsedMilliseconds} ms");
                return count == size ? hash.Hash : null;
            }
            using var buffer = new MemoryStream();
            await PluginFiles.CopyAsync(stream, buffer, 512 * 1024, null, timeout.Token).ConfigureAwait(false);
            clock.Stop();
            diagnostic?.Invoke($"PluginRegistry asset {uri} read {buffer.Length} bytes in {clock.ElapsedMilliseconds} ms");
            return buffer.ToArray();
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or IOException or InvalidDataException)
        {
            clock.Stop();
            diagnostic?.Invoke($"PluginRegistry asset {uri} failed after {clock.ElapsedMilliseconds} ms: {error.GetType().Name}");
            return null;
        }
    }

    // 读取插件目录快照：直连索引走 ReadDirectAsync；
    // 常规索引先读索引再逐个读取插件详情，
    // 已安装但不在索引中的插件标记为 Delisted。
    // Reads the plugin catalog snapshot: the direct index goes through
    // ReadDirectAsync; the regular index reads the index first, then each
    // plugin detail; installed plugins missing from the index are marked
    // as Delisted.
    public async Task<Snapshot> ReadAsync(CancellationToken cancellationToken, IEnumerable<string>? installedIds = null)
    {
        if (source.AbsolutePath.EndsWith("/plugins/index.json", StringComparison.Ordinal))
            return await ReadDirectAsync(cancellationToken).ConfigureAwait(false);
        var (catalog, offline) = await GetAsync<PluginIndex>(source, item =>
        {
            if (item.SchemaVersion != 1 || item.Plugins is null)
                throw new InvalidDataException("Unsupported plugin index");
            if (item.Plugins.Select(p => p.Id).Distinct().Count() != item.Plugins.Length)
                throw new InvalidDataException("Duplicate plugin ID");
            foreach (var plugin in item.Plugins)
                PluginFiles.Id(plugin.Id);
        }, cancellationToken).ConfigureAwait(false);
        var details = new List<PluginDetails>();
        foreach (var entry in catalog.Plugins)
        {
            var uri = AssetUri(entry.Metadata);
            var (detail, cached) = await GetAsync<PluginDetails>(uri, item => Validate(entry.Id, entry, item), cancellationToken).ConfigureAwait(false);
            details.Add(detail);
            offline |= cached;
        }
        foreach (var id in installedIds ?? Array.Empty<string>())
        {
            if (details.Any(detail => detail.Id == id))
                continue;
            var uri = AssetUri($"plugins/{PluginFiles.Id(id)}.json");
            try
            {
                var (detail, cached) = await GetAsync<PluginDetails>(uri, item => Validate(id, null, item), cancellationToken).ConfigureAwait(false);
                details.Add(detail with { Delisted = true });
                offline |= cached;
            }
            catch (IOException)
            {
                // 历史详情可能已从该注册表完全消失。
                // Historical detail may have disappeared from this Registry
                // entirely.
            }
        }
        return new(details.ToArray(), offline);
    }

    // 读取直连索引：官方索引先查询 main 分支最新提交 SHA
    // 以固定快照版本，然后解析 DirectIndex 并逐个校验
    // 插件元数据（info.json），组装 PluginDetails。
    // Reads the direct index: for the official index, first queries the
    // latest main-branch commit SHA to pin the snapshot version, then
    // parses the DirectIndex and validates each plugin's metadata
    // (info.json), assembling PluginDetails.
    internal static readonly Uri DesktopCatalog = new("https://plugin.cmclauncher.org/plugins.json");
    private sealed record CatalogItem(DirectPluginInfo Info, string Changelog);
    private sealed record DesktopBundle(DirectIndex Index, Dictionary<string, CatalogItem> Details,
        Dictionary<string, string> OfficialHashes);

    private async Task<Snapshot> ReadDirectAsync(CancellationToken token)
    {
        if (source == OfficialIndex)
        {
            try
            {
                var (bundle, cached) = await GetAsync<DesktopBundle>(DesktopCatalog, data =>
                {
                    if (data.Index?.Plugins is not { Length: > 0 } entries || data.Details is null ||
                        data.OfficialHashes is null || entries.Any(e => e?.Id is null ||
                            !data.Details.TryGetValue(e.Id, out var item) || item?.Info is null || item.Changelog is null))
                        throw new InvalidDataException("Incomplete desktop plugin catalog");
                }, token).ConfigureAwait(false);
                return await ReadDirectSnapshotAsync(token, bundle, cached).ConfigureAwait(false);
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is IOException or InvalidDataException or JsonException or ArgumentException or FormatException)
            {
                diagnostic?.Invoke($"Desktop catalog unavailable, using repository: {error.Message}");
            }
        }
        return await ReadDirectSnapshotAsync(token, null, false).ConfigureAwait(false);
    }

    private async Task<Snapshot> ReadDirectSnapshotAsync(CancellationToken token, DesktopBundle? bundle, bool offline)
    {
        var snapshotSource = source;
        if (bundle is null && source == OfficialIndex)
        {
            try
            {
                // 提交查询 API 与每个 GitHub 加速前缀并行竞速，取最快成功回复；
                // 镜像代理转发同一 official 提交 JSON，快照固定逻辑不变。
                // The commit query API races against every GitHub acceleration
                // prefix and uses the fastest successful reply; the proxies
                // forward the same official commit JSON, so the snapshot
                // pinning logic is unchanged.
                var revisionCandidates = new List<Uri> { OfficialRevision };
                foreach (var prefix in LauncherUpdates.KnownMirrors)
                    revisionCandidates.Add(WithAccelerationPrefix(OfficialRevision, prefix));
                var (revision, cachedRevision, _) = await RaceGetAsync<GitRevision>(revisionCandidates, item =>
                {
                    if (item.Sha is not { Length: 40 } || !item.Sha.All(Uri.IsHexDigit))
                        throw new InvalidDataException("Invalid plugin repository commit");
                }, token).ConfigureAwait(false);
                snapshotSource = new Uri(source.AbsoluteUri.Replace("/main/plugins/", $"/{revision.Sha}/plugins/", StringComparison.Ordinal));
                offline = cachedRevision;
            }
            catch (IOException)
            {
                // GitHub API 不可达（无缓存可回退）时，不固定快照，直接读取
                // main 分支的官方索引，避免整个插件市场因单点接口故障不可用。
                // 仍从官方 HTTPS 源读取，SHA-512 哈希校验与官方徽标判定继续生效。
                // When the GitHub API is unreachable and no cached revision
                // exists, read the official index straight from the main
                // branch instead of pinning a snapshot, so a single API
                // endpoint failure cannot take down the whole marketplace.
                // The official HTTPS source and SHA-512 verification remain.
                snapshotSource = source;
            }
        }

        DirectIndex catalog;
        var cachedIndex = false;
        void ValidateIndex(DirectIndex item)
        {
            if (item.SchemaVersion != 1 || item.Plugins is null ||
                item.Plugins.Select(p => p.Id).Distinct().Count() != item.Plugins.Length)
                throw new InvalidDataException("Invalid direct plugin index");
        }
        if (bundle is not null)
        {
            catalog = bundle.Index;
            ValidateIndex(catalog);
        }
        else
        {
            var indexCandidates = new List<Uri> { snapshotSource };
            if (source == OfficialIndex)
            {
                indexCandidates.Add(ToJsDelivrMirror(snapshotSource));
                foreach (var prefix in LauncherUpdates.KnownMirrors)
                    indexCandidates.Add(WithAccelerationPrefix(snapshotSource, prefix));
            }
            (catalog, cachedIndex, snapshotSource) = await RaceGetAsync<DirectIndex>(indexCandidates, ValidateIndex, token).ConfigureAwait(false);
        }
        // 竞速获胜的源基底一路传递：info.json、哈希清单、下载与图标等
        // 后续相对资源都从获胜源解析，避免直连 raw CDN 被阻断。
        // The winning source base propagates through: info.json, the hash
        // list, downloads, icons and later relative assets all resolve from
        // the winner, avoiding the blocked raw CDN.
        acceleratedSource = snapshotSource;
        var hashes = bundle?.OfficialHashes ?? await ReadHashesAsync(snapshotSource, token).ConfigureAwait(false);

        // 先串行校验元数据路径格式与目录唯一性（纯本地校验，无网络开销）。
        // Validate metadata path format and directory uniqueness serially
        // first (purely local validation, no network cost).
        // Preserve existing install and rollback paths when the catalog groups UI variants.
        static string InstallDirectory(string[] path) => path switch
        {
            [var name, var ui, _] when name.StartsWith("tool-", StringComparison.Ordinal)
                => name + "-" + ui.ToLowerInvariant(),
            [var name, "WinUI", _] => name + "WinUI",
            _ => path[0]
        };

        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in catalog.Plugins)
        {
            PluginFiles.Id(entry.Id);
            var path = PluginFiles.Relative(entry.Metadata).Split('/');
            if (path is not ([_, "info.json"] or [_, "WinUI" or "Avalonia", "info.json"]) ||
                !directories.Add(InstallDirectory(path)))
                throw new InvalidDataException("Invalid direct plugin metadata path");
        }

        // info.json / changelog / 官方 DLL 校验相互独立，并行读取并限并发，
        // 避免加速源的高延迟在插件目录上逐项串行叠加（串行时每个插件
        // 要等若干秒，市场加载动辄一两分钟）。
        // info.json, changelog and the official DLL verification are
        // independent, so they are read in parallel with bounded concurrency
        // instead of stacking per-plugin latency serially (which made the
        // market take a minute or two to load).
        async ValueTask<(PluginDetails Detail, bool Cached)> ReadPluginAsync(DirectIndexEntry entry)
        {
            var path = PluginFiles.Relative(entry.Metadata).Split('/');
            var metadataUri = new Uri(snapshotSource, entry.Metadata);
            void ValidateInfo(DirectPluginInfo item)
            {
                if (item.SchemaVersion != 1 || item.Id != entry.Id || item.Name != entry.Name ||
                    item.Version != entry.Version || item.Description != entry.Description || item.Category != entry.Category ||
                    string.IsNullOrWhiteSpace(item.Author) || item.EntryPoints is not { Length: 1 } ||
                    item.Download?.Kind != "dll" || item.Download.Path != item.EntryPoints[0].Assembly ||
                    PluginFiles.Relative(item.Download.Path).Contains('/') ||
                    !item.Download.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(item.EntryPoints[0].Type))
                    throw new InvalidDataException("Direct plugin metadata disagrees with index");
                PluginFiles.Relative(item.Icon);
                PluginFiles.Relative(item.Changelog);
                PluginFiles.Relative(item.LicenseFile);
            }
            var embedded = bundle?.Details[entry.Id];
            DirectPluginInfo info;
            var cached = false;
            if (embedded is not null)
            {
                info = embedded.Info;
                ValidateInfo(info);
            }
            else
                (info, cached) = await GetAsync<DirectPluginInfo>(metadataUri, ValidateInfo, token).ConfigureAwait(false);
            var ep = info.EntryPoints[0];
            var package = new PluginPackage(ep.UiFramework, ep.Platforms, ep.Architectures,
                new Uri(metadataUri, info.Download.Path), info.Download.Sha256, info.Download.Size)
                {
                    DirectInfo = info, DirectoryName = InstallDirectory(path),
                    OfficialSha512 = embedded is not null && info.Author == OfficialAuthor
                        ? hashes.GetValueOrDefault(info.Id) : null
                };
            var changelog = embedded?.Changelog;
            if (changelog is null && await ReadAssetAsync(new Uri(metadataUri, info.Changelog), token).ConfigureAwait(false) is { } bytes)
                changelog = System.Text.Encoding.UTF8.GetString(bytes);
            var release = new PluginRelease(info.Version, info.ApiVersion, info.MinLauncherVersion, info.MaxLauncherVersion,
                info.Preview, info.Channel, default, false, false, null,
                changelog ?? info.Changelog, [package], info.Dependencies);
            var logo = info.Logo ?? entry.Logo;
            Uri? logoUri = null;
            if (logo is { Kind: "png", Path: { } logoPath } &&
                Path.GetExtension(logoPath).Equals(".png", StringComparison.OrdinalIgnoreCase))
                logoUri = new Uri(metadataUri, PluginFiles.Relative(logoPath));
            var detail = new PluginDetails(1, info.Id, info.Name, info.Author, info.Description, info.Category,
                string.Join('/', path[..^1]) + "/" + info.Icon, info.License, false, entry.Delisted || info.Delisted, new() { [info.Channel] = info.Version }, [release])
            {
                IsOfficial = info.Author == OfficialAuthor && hashes.TryGetValue(info.Id, out var approved) &&
                    package.Size is > 0 and <= 256L * 1024 * 1024 &&
                    (embedded is not null ? approved is { Length: 128 } && approved.All(Uri.IsHexDigit) :
                    await ReadAssetAsync(package.Url, token, package.Size).ConfigureAwait(false) is { } digest &&
                    MatchesOfficial(hashes, info.Id, info.Author, digest)),
                Localizations = info.Localizations ?? entry.Localizations, Logo = logo, LogoUri = logoUri
            };
            Validate(info.Id, null, detail);
            return (detail, cached);
        }

        var results = new PluginDetails[catalog.Plugins.Length];
        var cachedFlags = new bool[catalog.Plugins.Length];
        using var gate = new SemaphoreSlim(Math.Clamp(Environment.ProcessorCount, 2, 8));
        await Task.WhenAll(catalog.Plugins.Select(async (entry, index) =>
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                (results[index], cachedFlags[index]) = await ReadPluginAsync(entry).ConfigureAwait(false);
            }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
        foreach (var flag in cachedFlags)
            offline |= flag;
        officialHashes = hashes;
        return new(results, offline || cachedIndex);
    }

    // 校验插件详情与索引条目的一致性：
    // 模式版本、ID、名称/作者/描述/分类/图标/弃用标记、许可证、
    // 发布版本（SemVer 合法、渠道合法、包与依赖完整、HTTPS、
    // SHA-256 合法）。
    // Validates the consistency between a plugin detail and its index
    // entry: schema version, ID, name/author/description/category/icon/
    // deprecated flag, license, and releases (valid SemVer, valid channel,
    // complete packages and dependencies, HTTPS, valid SHA-256).
    private static void Validate(string id, PluginSummary? entry, PluginDetails item)
    {
        if (item.SchemaVersion != 1 || item.Id != id ||
            (entry is not null && (item.Name != entry.Name || item.Author != entry.Author || item.Description != entry.Description ||
            item.Category != entry.Category || item.Icon != entry.Icon || item.Deprecated != entry.Deprecated)) ||
            string.IsNullOrWhiteSpace(item.License) || item.Versions is not { Length: > 0 })
            throw new InvalidDataException("Plugin metadata disagrees with index");
        PluginFiles.Relative(item.Icon);
        if (item.Versions.Select(r => r.Version).Distinct().Count() != item.Versions.Length)
            throw new InvalidDataException("Duplicate release");
        foreach (var release in item.Versions)
        {
            _ = new SemVersion(release.Version);
            _ = new SemVersion(release.MinLauncherVersion);
            if (release.MaxLauncherVersion is not null)
                _ = new SemVersion(release.MaxLauncherVersion);
            if (release.Channel is not ("stable" or "beta" or "alpha") ||
                release.Packages is not { Length: > 0 } || release.Dependencies is null)
                throw new InvalidDataException("Invalid release");
            foreach (var dependency in release.Dependencies)
            {
                PluginFiles.Id(dependency.Id);
                _ = new SemVersion(dependency.MinVersion);
                if (dependency.MaxVersion is not null)
                    _ = new SemVersion(dependency.MaxVersion);
            }
            foreach (var package in release.Packages)
            {
                RequireHttps(package.Url);
                if (package.Size <= 0 || package.Sha256 is not { Length: 64 } ||
                    !package.Sha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ||
                    package.Platforms is not { Length: > 0 } || package.Architectures is not { Length: > 0 })
                    throw new InvalidDataException("Invalid package");
            }
        }
    }

    // 强制 HTTPS：URI 必须为绝对 HTTPS 地址且不含用户信息。
    // Enforces HTTPS: the URI must be an absolute HTTPS address without
    // user information.
    internal static void RequireHttps(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true, Scheme: "https" } || uri.UserInfo.Length != 0)
            throw new InvalidDataException("Plugin sources require HTTPS");
    }

    // 将 raw.githubusercontent.com 的官方索引 URI 映射为 jsDelivr 镜像：
    // https://raw.githubusercontent.com/{owner}/{repo}/{ref}/...
    // -> https://cdn.jsdelivr.net/gh/{owner}/{repo}@{ref}/...
    // 镜像提供与 GitHub 仓库同一 ref 的内容，用于 raw CDN 被阻断的网络。
    // Maps an official raw.githubusercontent.com index URI to the jsDelivr
    // mirror which serves the same ref from the GitHub repository, so the
    // marketplace stays reachable when the raw CDN is blocked.
    internal static Uri ToJsDelivrMirror(Uri raw)
    {
        const string host = "raw.githubusercontent.com/";
        var value = raw.AbsoluteUri;
        var start = value.IndexOf(host, StringComparison.Ordinal);
        if (start < 0)
            return raw;
        var parts = value[(start + host.Length)..].Split('/');
        if (parts.Length < 3 || parts[2].Length == 0)
            return raw;
        var tail = string.Join('/', parts.Skip(3));
        return new Uri($"https://cdn.jsdelivr.net/gh/{parts[0]}/{parts[1]}@{parts[2]}/" + tail);
    }

    // 把 GitHub 加速前缀拼到 URI 前（与 LauncherUpdates 相同的加速方案）。
    // Prepends a GitHub acceleration prefix to the URI (the same
    // acceleration scheme as LauncherUpdates).
    static Uri WithAccelerationPrefix(Uri uri, string prefix) =>
        new(prefix.TrimEnd('/') + "/" + uri.AbsoluteUri);

    // 对候选来源并行发起带缓存的 JSON 读取，返回最快成功回复及获胜源：
    // 单个候选失败静默忽略，胜出即返回，其余候选在后台自然收尾；
    // 全部失败时抛 IOException（保留 Registry unavailable 的既有语义）。
    // 开启 debug 日志时，每个候选的请求地址与耗时都会被记录。
    // Races a cached JSON read across the candidate sources and returns the
    // fastest successful reply together with the winning source: a single
    // candidate failure is silently ignored, the winner is returned as soon
    // as it appears while the rest finish in the background, and IOException
    // (with the existing "Registry unavailable" semantics) is thrown only
    // when every candidate fails. When debug logging is enabled, each
    // candidate's request URL and elapsed time are recorded.
    private async Task<(T Data, bool Offline, Uri Winner)> RaceGetAsync<T>(IReadOnlyList<Uri> candidates, Action<T> validate, CancellationToken token)
    {
        Exception? failure = null;
        var totalMs = System.Diagnostics.Stopwatch.StartNew();
        var winner = new TaskCompletionSource<(T Data, bool Offline, Uri Winner)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var whenAll = Task.WhenAll(candidates.Select(CandidateAsync));
        // 观察后台任务的异常，避免取消场景下的未观察任务异常。
        // Observe the background tasks' exceptions to avoid unobserved task faults on cancellation.
        _ = whenAll.ContinueWith(static _ => { }, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        var finished = await Task.WhenAny(winner.Task, whenAll).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        // whenAll 可能在超级度并发下先于 winner.Task 完成（例如镜像候选全部早于
        // 官方源失败，Task.WhenAll 立即收尾）；此时 winner 未必未设置，不能据此
        // 判定失败，需以 winner.Task 的真实完成状态为准。
        // In hyper-concurrent scenarios whenAll may complete before winner.Task
        // (e.g. every mirror candidate fails earlier while the official source is
        // still in flight), which by itself does not mean the race failed; the
        // winner task's actual completion state decides.
        if (finished != winner.Task && !winner.Task.IsCompleted)
        {
            diagnostic?.Invoke($"PluginRegistry race failed for {candidates.Count} sources ({TimeSpan.FromMilliseconds(totalMs.ElapsedMilliseconds):g})");
            throw new IOException($"Registry unavailable: {candidates[0]}", failure);
        }
        var result = await winner.Task.ConfigureAwait(false);
        diagnostic?.Invoke($"PluginRegistry race won by {result.Winner} in {totalMs.ElapsedMilliseconds} ms (offline={result.Offline})");
        return result;

        // 每个候选使用独立秒表计时，成功后记录其源与耗时。
        // Each candidate uses its own stopwatch; success records the source
        // and elapsed time.
        async Task CandidateAsync(Uri uri)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var (data, offline) = await GetAsync<T>(uri, validate, token).ConfigureAwait(false);
                clock.Stop();
                diagnostic?.Invoke($"PluginRegistry candidate {uri} succeeded in {clock.ElapsedMilliseconds} ms (offline={offline})");
                winner.TrySetResult((data, offline, uri));
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or IOException or
                InvalidDataException or JsonException or FormatException or ArgumentException or OperationCanceledException or KeyNotFoundException)
            {
                clock.Stop();
                diagnostic?.Invoke($"PluginRegistry candidate {uri} failed after {clock.ElapsedMilliseconds} ms: {error.GetType().Name}");
                Interlocked.CompareExchange(ref failure, error, null);
            }
        }
    }

    // 带缓存的 JSON 读取：先尝试本地缓存（按 URI 的 SHA-256 命名），
    // 再发起网络请求（12 秒超时、ETag 协商、4 大小限制）；
    // 网络失败时回退到缓存（标记离线），无缓存则抛出 IOException。
    // Cached JSON read: first tries the local cache (named by the URI's
    // SHA-256), then makes a network request (12-second timeout, ETag
    // negotiation, 4MB limit); on network failure falls back to the
    // cache (marked offline), or throws IOException when no cache exists.
    private async Task<(T Data, bool Offline)> GetAsync<T>(Uri uri, Action<T> validate, CancellationToken token)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        RequireHttps(uri);
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
        var file = Path.Combine(cacheDirectory, key + ".json");
        Cached? cache = null;
        T? cachedValue = default;
        // 解析并校验响应体。/ Parses and validates the response body.
        T Parse(string body)
        {
            var value = JsonSerializer.Deserialize<T>(body, Json) ?? throw new InvalidDataException("Empty Registry response");
            validate(value);
            return value;
        }
        try
        {
            if (File.Exists(file))
            {
                cache = JsonSerializer.Deserialize<Cached>(await File.ReadAllTextAsync(file, token).ConfigureAwait(false), Json);
                if (cache is not null)
                    cachedValue = Parse(cache.Body);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or FormatException or ArgumentException)
        {
            cache = null;
        }

        Exception? failure = null;
        // 最多尝试 2 次网络请求。/ Up to 2 network request attempts.
        for (var attempt = 0; attempt < (uri == DesktopCatalog ? 1 : 2); attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(uri == DesktopCatalog ? 3 : 12));
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                if (uri == OfficialRevision)
                    request.Headers.UserAgent.ParseAdd("CMCLauncher/" + LauncherUpdates.CurrentVersion);
                if (cache?.ETag is { } tag && System.Net.Http.Headers.EntityTagHeaderValue.TryParse(tag, out var parsed))
                    request.Headers.IfNoneMatch.Add(parsed);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                RequireHttps(response.RequestMessage?.RequestUri ?? uri);
                if (response.StatusCode == HttpStatusCode.NotModified && cache is not null)
                {
                    clock.Stop();
                    diagnostic?.Invoke($"PluginRegistry get {uri} not-modified in {clock.ElapsedMilliseconds} ms");
                    return (cachedValue!, false);
                }
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                await PluginFiles.CopyAsync(stream, buffer, 4 * 1024 * 1024, null, timeout.Token).ConfigureAwait(false);
                var body = System.Text.Encoding.UTF8.GetString(buffer.ToArray());
                var data = Parse(body);
                try
                {
                    await PluginFiles.WriteAsync(file, new Cached(response.Headers.ETag?.ToString(), body), token).ConfigureAwait(false);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                clock.Stop();
                diagnostic?.Invoke($"PluginRegistry get {uri} succeeded in {clock.ElapsedMilliseconds} ms (attempt {attempt + 1})");
                return (data, false);
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                (error is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or JsonException or FormatException or ArgumentException))
            {
                failure = error;
            }
        }
        clock.Stop();
        if (cache is not null)
        {
            diagnostic?.Invoke($"PluginRegistry get {uri} cache fallback in {clock.ElapsedMilliseconds} ms: {failure?.GetType().Name}");
            return (cachedValue!, true);
        }
        diagnostic?.Invoke($"PluginRegistry get {uri} unavailable after {clock.ElapsedMilliseconds} ms: {failure?.GetType().Name}");
        throw new IOException($"Registry unavailable: {uri}", failure);
    }
}