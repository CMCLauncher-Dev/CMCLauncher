// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 启动器网络与下载核心 — HTTP 客户端、代理探测、并发下载、版本解析
//
// Launcher network and download core — HTTP client, proxy probing,
// concurrent downloads, and version resolution.
// ============================================================================

using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CMCLauncher;

/// <summary>
/// 启动器网络与下载核心 — HTTP 客户端、代理探测、并发下载、版本解析
/// </summary>
/// <summary>
/// Launcher network and download core — HTTP client, proxy probing,
/// concurrent downloads, and version resolution.
/// </summary>
public sealed partial class LauncherCore : IDisposable
{
    readonly Store store;
    HttpClient http = new();

    // 事件：状态变更 / 原始日志 / 下载进度百分比 / 瞬时下载字节数
    // Events: status change / raw log / download progress percentage /
    // instantaneous download bytes
    public event Action<string>? Status;
    public event Action<string>? Log;

    // 桌面前端可在汇总日志中标注实例名。默认保留脱敏后的原始游戏输出，供逐行解析。
    // Desktop clients can label combined logs. Keep redacted game output unprefixed by default for line parsers.
    public bool IncludeInstanceNameInGameLog { get; init; }

    public event Action<string>? DebugLog;
    public event Action<double?>? DownloadProgress;
    public event Action<long>? DownloadBytes;
    const int DownloadBufferSize = 256 * 1024;
    const int ProgressIntervalMs = 500;
    static readonly SemaphoreSlim[] downloadGates = Enumerable
        .Range(0, 4096)
        .Select(_ => new SemaphoreSlim(1, 1))
        .ToArray();

    /// <summary>
    /// 获取下载并发数（限制在 1-256 之间）。
    /// </summary>
    /// <summary>
    /// Gets the download concurrency (clamped between 1 and 256).
    /// </summary>
    /// <param name="settings">启动器设置。/ Launcher settings.</param>
    /// <returns>并发数。/ The concurrency count.</returns>
    public static int DownloadConcurrency(Settings settings) =>
        Math.Clamp(settings.DownloadThreads, 1, Settings.MaxDownloadThreads);

    /// <summary>
    /// 并行下载 — 使用 Parallel.ForEachAsync 控制并发数
    /// </summary>
    /// <summary>
    /// Parallel download — uses Parallel.ForEachAsync to control concurrency.
    /// </summary>
    /// <param name="items">要下载的项目集合。/ The collection of items to download.</param>
    /// <param name="download">下载回调。/ The download callback.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>完成所有下载的 Task。/ The Task that completes when all downloads finish.</returns>
    public Task DownloadMany<T>(
        IEnumerable<T> items,
        Func<T, CancellationToken, Task> download,
        CancellationToken ct = default
    )
    {
        var concurrency = DownloadConcurrency(store.Config.Settings);
        var batch = new DownloadBatch(concurrency);
        return Parallel.ForEachAsync(
            items,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = concurrency,
                CancellationToken = ct,
            },
            async (item, token) =>
            {
                var previous = downloadBatch.Value;
                downloadBatch.Value = batch;
                try { await download(item, token); }
                finally
                {
                    downloadBatch.Value = previous;
                }
            }
        );
    }

    /// <summary>
    /// 初始化启动器核心，配置网络或注入自定义 HTTP Handler。
    /// </summary>
    /// <summary>
    /// Initializes the launcher core, configuring the network or injecting a
    /// custom HTTP handler.
    /// </summary>
    /// <param name="store">存储实例。/ The store instance.</param>
    /// <param name="handler">自定义 HTTP Handler（null 表示自动配置）。/ Custom HTTP handler (null for auto-configuration).</param>
    public LauncherCore(Store store, HttpMessageHandler? handler = null)
    {
        this.store = store;
        CurseForgeCredentials.Configure(() => store.Config.Settings);
        OptionsBackups = new OptionsBackups(store);
        if (handler == null)
            ConfigureNetwork();
        else
        {
            http.Dispose();
            http = new HttpClient(new DiagnosticHandler(this, handler));
        }
    }

    /// <summary>
    /// 根据用户代理设置重新配置 HTTP 客户端（代理地址、SSL 验证、User-Agent）
    /// </summary>
    /// <summary>
    /// Reconfigures the HTTP client based on user proxy settings (proxy
    /// address, SSL verification, User-Agent).
    /// </summary>
    public void ConfigureNetwork()
    {
        var selectedProxy = NetworkProxy.Create(store.Config.Settings) ?? new WebProxy();
        http.Dispose();
        http = new HttpClient(
            new DiagnosticHandler(
                this,
                new ReachableProxyHandler(
                    selectedProxy,
                    store.Config.Settings.IgnoreSslErrors,
                    authority =>
                        Log?.Invoke(
                            "TLS connection rejected: compromised CA public key · " + authority
                        ),
                    store.Config.Settings.ProxyDirectFallback
                )
            ),
            disposeHandler: true
        )
        {
            Timeout = TimeSpan.FromMinutes(3),
        };
        // Apply only to known public game endpoints; authentication and community APIs bypass it.
        // The transport wrapper is installed below in DiagnosticHandler for both real and test clients.
        http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "CMCLauncher/" + LauncherUpdates.CurrentVersion
        );
    }

    /// <summary>
    /// 获取底层 HTTP 客户端实例。
    /// </summary>
    /// <summary>
    /// Gets the underlying HTTP client instance.
    /// </summary>
    public HttpClient Http => http;

    /// <summary>
    /// 将 Mojang 官方游戏资源 URL 映射到 BMCLAPI 国内镜像地址。
    /// </summary>
    /// <summary>
    /// Maps Mojang official game resource URLs to BMCLAPI domestic mirror
    /// addresses.
    /// </summary>
    /// <param name="uri">原始 URL。/ The original URL.</param>
    /// <returns>映射后的 URL（非官方域名原样返回）。/ The mapped URL (non-official domains returned as-is).</returns>
    public static Uri BmclUrl(Uri uri)
    {
        if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            return uri;
        var prefix = uri.Host.ToLowerInvariant() switch
        {
            "piston-meta.mojang.com"
            or "launchermeta.mojang.com"
            or "piston-data.mojang.com"
            or "launcher.mojang.com" => "",
            "resources.download.minecraft.net" => "/assets",
            "libraries.minecraft.net" or "maven.minecraftforge.net" or "maven.fabricmc.net" =>
                "/maven",
            _ => null,
        };
        return prefix == null
            ? uri
            : new Uri("https://bmclapi2.bangbang93.com" + prefix + uri.PathAndQuery);
    }

    /// <summary>
    /// BMCLAPI 镜像回退 Handler — 根据下载源策略在官方与镜像之间自动切换。
    /// </summary>
    /// <summary>
    /// BMCLAPI mirror fallback handler — automatically switches between
    /// official and mirror sources based on the download source policy.
    /// </summary>
    sealed class BmclHandler(LauncherCore owner, HttpMessageHandler inner)
        : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            var original = request.RequestUri!;
            var mirror = GameMirrorUrl(original);
            if (
                request.Method != HttpMethod.Get
                || request.Options.TryGetValue(ExplicitDownloadSource, out _)
                || request.Headers.Authorization != null
                || mirror == original
            )
                return await base.SendAsync(request, ct);
            var policy = owner.store.Config.Settings.EffectiveGameDownloadSource;
            var first = policy == "mirror" ? mirror : original;
            var second = policy == "mirror" ? original : mirror;
            HttpRequestMessage Copy(Uri uri)
            {
                var copy = new HttpRequestMessage(HttpMethod.Get, uri)
                {
                    Version = request.Version,
                    VersionPolicy = request.VersionPolicy,
                };
                foreach (var header in request.Headers)
                    copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
                return copy;
            }
            using var primary = Copy(first);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // Automatic mode limits waiting for official response headers. Body reads
            // continue to use the caller's cancellation and existing file verification.
            if (policy == "auto")
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
            else if (policy == "mirror")
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                var response = await base.SendAsync(primary, timeout.Token);
                if (response.IsSuccessStatusCode)
                    return response;
                response.Dispose();
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            ct.ThrowIfCancellationRequested();
            owner.DebugLog?.Invoke("Download source fallback: " + second.Host);
            using var fallback = Copy(second);
            return await base.SendAsync(fallback, ct);
        }
    }

    /// <summary>
    /// 诊断日志 Handler — 记录每个 HTTP 请求的耗时、状态码和异常（仅调试模式启用）。
    /// </summary>
    /// <summary>
    /// Diagnostic log handler — records the duration, status code, and
    /// exceptions of each HTTP request (enabled only in debug mode).
    /// </summary>
    sealed class DiagnosticHandler(LauncherCore owner, HttpMessageHandler inner)
        : DelegatingHandler(new BmclHandler(owner, inner))
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            if (!owner.store.Config.Settings.DebugLogging)
                return await base.SendAsync(request, ct);
            var id = Guid.NewGuid().ToString("N")[..8];
            // 只记录主机和路径，不输出查询参数、请求头或认证响应。
            var endpoint = request.RequestUri?.GetLeftPart(UriPartial.Path);
            var clock = Stopwatch.StartNew();
            owner.DebugLog?.Invoke($"HTTP {id} start: {request.Method} {endpoint}");
            try
            {
                var response = await base.SendAsync(request, ct);
                owner.DebugLog?.Invoke(
                    $"HTTP {id} end: status={(int)response.StatusCode}; headersMs={clock.ElapsedMilliseconds}; length={response.Content.Headers.ContentLength}; type={response.Content.Headers.ContentType}"
                );
                return response;
            }
            catch (Exception ex)
            {
                owner.DebugLog?.Invoke(
                    $"HTTP {id} failed: elapsedMs={clock.ElapsedMilliseconds}; canceled={ct.IsCancellationRequested}; exception={ex.GetType().Name}"
                );
                throw;
            }
        }
    }

    /// <summary>
    /// 代理可达性感知的 HTTP Handler — 先用 TCP 探测代理是否可达，不可达时走直连
    /// </summary>
    /// <summary>
    /// Proxy reachability-aware HTTP handler — first probes whether the proxy
    /// is reachable via TCP; falls back to direct connection when unreachable.
    /// </summary>
    sealed class ReachableProxyHandler(
        IWebProxy proxy,
        bool ignoreSslErrors,
        Action<string> blocked,
        bool directFallback = true
    ) : HttpMessageHandler
    {
        readonly HttpMessageInvoker proxied = new(
            CreateTransportHandler(proxy, true, ignoreSslErrors, blocked)
        );
        readonly HttpMessageInvoker direct = new(
            CreateTransportHandler(null, false, ignoreSslErrors, blocked)
        );
#if NET6_0
        readonly LegacyPackTransport legacy = new(blocked);
#endif
        readonly SemaphoreSlim probeLock = new(1, 1);
        readonly Dictionary<string, (bool Reachable, DateTime Expires)> proxyReachability = new(
            StringComparer.OrdinalIgnoreCase
        );
        const int MaxProbeEntries = 64;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            var target = request.RequestUri!;
            var endpoint = proxy.IsBypassed(target) ? null : proxy.GetProxy(target);
            if (endpoint == null || endpoint == target)
            {
#if NET6_0
                // 只对旧版 Windows 的直连下载启用兼容处理，保留原有代理路径。
                // Use the legacy fallback only for direct downloads on older Windows. Keep proxied requests on their existing route.
                if (OperatingSystem.IsWindows() && !OperatingSystem.IsWindowsVersionAtLeast(10)
                    && request.Options.TryGetValue(ExplicitDownloadSource, out var download) && download
                    && LegacyPackTransport.Supports(target))
                    return await legacy.SendAsync(direct, request, ct);
#endif
                return await direct.SendAsync(request, ct);
            }
            bool reachable;
            var key = endpoint!.AbsoluteUri;
            await probeLock.WaitAsync(ct);
            try
            {
                if (
                    proxyReachability.TryGetValue(key, out var cached)
                    && cached.Expires > DateTime.UtcNow
                )
                {
                    reachable = cached.Reachable;
                }
                else
                {
                    // 命中的是过期条目，顺手移除旧键，避免缓存只增不减。
                    if (proxyReachability.TryGetValue(key, out _))
                        proxyReachability.Remove(key);
                    TrimReachability();
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(1));
                    try
                    {
                        using var socket = new System.Net.Sockets.TcpClient();
                        await socket.ConnectAsync(endpoint.Host, endpoint.Port, timeout.Token);
                        reachable = true;
                    }
                    // 外部取消需要向上传播；探测超时或传输层的各类异常均按不可达回退直连。
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        reachable = false;
                    }
                    proxyReachability[key] = (
                        reachable,
                        DateTime.UtcNow.AddSeconds(reachable ? 30 : 3)
                    );
                }
            }
            finally
            {
                probeLock.Release();
            }
            if (!reachable && !directFallback)
                throw new HttpRequestException(
                    "The configured proxy is unreachable. Direct fallback is disabled."
                );
            return await (reachable ? proxied : direct).SendAsync(request, ct);
        }

        // 在 probeLock 保护下调用：先剔除过期条目，仍超限则清空全部缓存，保证有界。
        void TrimReachability()
        {
            foreach (var stale in proxyReachability
                .Where(kv => kv.Value.Expires <= DateTime.UtcNow)
                .Select(kv => kv.Key)
                .ToArray())
                proxyReachability.Remove(stale);
            if (proxyReachability.Count >= MaxProbeEntries)
                proxyReachability.Clear();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                proxied.Dispose();
                direct.Dispose();
#if NET6_0
                legacy.Dispose();
#endif
                probeLock.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 创建底层传输 Handler — 配置连接池、SSL 证书验证、代理
    /// </summary>
    /// <summary>
    /// Creates the underlying transport handler — configures connection pool,
    /// SSL certificate validation, and proxy.
    /// </summary>
    /// <param name="proxy">代理实例。/ The proxy instance.</param>
    /// <param name="useProxy">是否使用代理。/ Whether to use the proxy.</param>
    /// <param name="ignoreSslErrors">是否忽略 SSL 错误。/ Whether to ignore SSL errors.</param>
    /// <param name="blocked">证书被阻止时的回调。/ Callback when a certificate is blocked.</param>
    /// <returns>配置好的 SocketsHttpHandler。/ The configured SocketsHttpHandler.</returns>
    static SocketsHttpHandler CreateTransportHandler(
        IWebProxy? proxy,
        bool useProxy,
        bool ignoreSslErrors,
        Action<string> blocked
    )
    {
        var handler = new SocketsHttpHandler
        {
            Proxy = proxy,
            UseProxy = useProxy,
            MaxConnectionsPerServer = HostPolicy.Maximum,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
            CertificatePolicy.Validate(certificate, chain, errors, ignoreSslErrors, blocked);
        return handler;
    }

    /// <summary>
    /// 安全的 HTTPS GET 并解析 JSON — 强制 HTTPS、检查状态码
    /// </summary>
    /// <summary>
    /// Safe HTTPS GET and parse JSON — enforces HTTPS and checks status code.
    /// </summary>
    /// <param name="url">HTTPS URL。/ The HTTPS URL.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>解析后的 JSON 节点。/ The parsed JSON node.</returns>
    public async Task<JsonNode> Json(string url, CancellationToken ct = default)
    {
        await new BackgroundWork(ct);
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new Exception("服务地址必须使用 HTTPS");
        using var response = await http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))
            ?? throw new Exception("服务器返回空数据");
    }

    /// <summary>
    /// 文件下载 — 分块流式下载 + 哈希校验 + 进度事件 + .part 临时文件
    /// </summary>
    /// <summary>
    /// File download — chunked streaming download + hash verification +
    /// progress events + .part temporary file.
    /// </summary>
    /// <param name="url">下载 URL。/ The download URL.</param>
    /// <param name="target">目标文件路径。/ The target file path.</param>
    /// <param name="hash">期望的哈希值（null 表示不校验）。/ The expected hash (null for no verification).</param>
    /// <param name="algorithm">哈希算法（默认 sha1）。/ The hash algorithm (default sha1).</param>
    /// <param name="size">预期文件大小（null 表示未知）。/ The expected file size (null for unknown).</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>下载完成的 Task。/ The Task that completes when the download finishes.</returns>
    public Task Download(
        string url,
        string target,
        string? hash = null,
        string algorithm = "sha1",
        long? size = null,
        CancellationToken ct = default
    ) => DownloadChecked(url, target, hash, algorithm, size, ct);

    // 同一目标文件不能同时写入。
    // Only one writer may update a target file at a time.
    static SemaphoreSlim DownloadGate(string target)
    {
        var index =
            (uint)StringComparer.OrdinalIgnoreCase.GetHashCode(Path.GetFullPath(target))
            % (uint)downloadGates.Length;
        return downloadGates[index];
    }

    // 只有元数据命中可复用目录检查结果。读写或映射前必须在目标锁内重新验证完整路径。
    // Only metadata hits may reuse directory checks. Reads, writes and mappings require full path validation under the target lock.
    internal sealed class AssetBatch(
        LauncherCore core,
        string storage,
        AssetVerificationCache cache
    )
    {
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> directories =
            new();

        public async Task<string> Verify(string hash, long size, bool mapping, CancellationToken ct)
        {
            if (hash.Length != 40 || !Regex.IsMatch(hash, "^[a-f0-9]{40}$"))
                throw new InvalidDataException("资源哈希不合法");
            var prefix = hash[..2];
            var directory = directories.GetOrAdd(
                prefix,
                static (key, root) => Store.SafePath(root, "assets/objects/" + key),
                storage
            );
            var target = Path.Combine(directory, hash);
            var gate = DownloadGate(target);
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!mapping)
                {
                    var info = new FileInfo(target);
                    if (
                        info.Exists
                        && (info.Attributes & FileAttributes.ReparsePoint) == 0
                        && cache.Matches(info, hash, size)
                    )
                        return target;
                }
                var location = prefix + "/" + hash;
                target = Store.SafePath(storage, "assets/objects/" + location);
                await core.DownloadUnlocked(
                        "https://resources.download.minecraft.net/" + location,
                        target,
                        hash,
                        "sha1",
                        size,
                        ct,
                        null,
                        cache
                    )
                    .ConfigureAwait(false);
                return target;
            }
            finally
            {
                gate.Release();
            }
        }

        public void CheckDirectories(CancellationToken ct)
        {
            foreach (var prefix in directories.Keys)
            {
                ct.ThrowIfCancellationRequested();
                Store.SafePath(storage, "assets/objects/" + prefix);
            }
        }
    }

    async Task DownloadChecked(
        string url,
        string target,
        string? hash,
        string algorithm,
        long? size,
        CancellationToken ct,
        Func<string, CancellationToken, Task<bool>>? validate = null
    )
    {
        // Shared libraries/assets can be requested concurrently, including by separate core instances.
        var gate = DownloadGate(target);
        await gate.WaitAsync(ct);
        try
        {
            await DownloadUnlocked(url, target, hash, algorithm, size, ct, validate, null);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// 获取 Minecraft 正式版 ID 列表
    /// </summary>
    /// <summary>
    /// Gets the list of Minecraft release version IDs.
    /// </summary>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>正式版 ID 列表。/ The list of release version IDs.</returns>
    public async Task<List<string>> Versions(CancellationToken ct = default) =>
        (await VersionCatalog(ct)).Where(v => v.Category == "正式版").Select(v => v.Id).ToList();

    /// <summary>
    /// 获取完整的 Minecraft 版本目录（含快照）
    /// </summary>
    /// <summary>
    /// Gets the complete Minecraft version catalog (including snapshots).
    /// </summary>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>版本目录列表。/ The version catalog list.</returns>
    public async Task<List<GameRelease>> VersionCatalog(CancellationToken ct = default)
    {
        await new BackgroundWork(ct);
        var manifest = await Json(
            "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json",
            ct
        );
        return manifest["versions"]
            .Items()
            .Where(v => v.S("type") is
                "release" or "snapshot" or "old_alpha" or "old_beta")
            .Select(v => new GameRelease(v.S("id"), v.S("type")))
            .ToList();
    }

    static async Task<JsonObject?> ReadMetadata(string path, CancellationToken ct)
    {
        try
        {
            return JsonNode.Parse(await File.ReadAllTextAsync(path, ct)) as JsonObject;
        }
        catch (Exception ex)
            when (ex is JsonException or FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    async Task<JsonObject> DownloadMetadata(
        string url,
        string file,
        CancellationToken ct,
        string? hash = null,
        long? size = null,
        Func<JsonObject, bool>? shape = null
    )
    {
        await new BackgroundWork(ct);
        JsonObject? parsed = null;
        await DownloadChecked(
            url,
            file,
            hash,
            "sha1",
            size,
            ct,
            async (path, token) =>
            {
                parsed = await ReadMetadata(path, token);
                return parsed != null && (shape == null || shape(parsed));
            }
        );
        return parsed
            ?? throw new InvalidDataException("Cannot read metadata: " + Path.GetFileName(file));
    }

    static bool IsAssetIndex(JsonObject index) => index["objects"] is JsonObject;

    /// <summary>
    /// 获取 vanilla 版本 JSON（首次从 Mojang 下载并缓存）
    /// </summary>
    /// <summary>
    /// Gets the vanilla version JSON (downloads from Mojang on first access
    /// and caches it).
    /// </summary>
    /// <param name="id">版本 ID。/ The version ID.</param>
    /// <param name="storage">存储目录。/ The storage directory.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>版本 JSON 节点。/ The version JSON node.</returns>
    async Task<JsonNode> Vanilla(string id, string storage, CancellationToken ct)
    {
        var file = Store.SafePath(storage, $"versions/{id}/{id}.json");
        if (await ReadMetadata(file, ct) is { } cached)
            return cached;
        var manifest = await Json(
            "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json",
            ct
        );
        var entry =
            manifest["versions"].Items().FirstOrDefault(v => v.S("id") == id)
            ?? throw new Exception("找不到游戏版本：" + id);
        return await DownloadMetadata(entry.S("url"), file, ct, entry.S("sha1"));
    }

    /// <summary>
    /// 合并父子版本 JSON — 用于加载器继承 vanilla 基版本的 libraries 和 arguments
    /// </summary>
    /// <summary>
    /// Merges parent and child version JSON — used for loaders inheriting
    /// the vanilla base version's libraries and arguments.
    /// </summary>
    /// <param name="parent">父版本 JSON。/ The parent version JSON.</param>
    /// <param name="child">子版本 JSON。/ The child version JSON.</param>
    /// <returns>合并后的 JSON 节点。/ The merged JSON node.</returns>
    public static JsonNode Merge(JsonNode parent, JsonNode child)
    {
        var merged = parent.DeepClone();
        foreach (var pair in child.AsObject())
            merged[pair.Key] = pair.Value?.DeepClone();
        merged["downloads"] = parent["downloads"]?.DeepClone();
        if (child["downloads"] is JsonObject downloads)
            foreach (var pair in downloads)
            {
                merged["downloads"] ??= new JsonObject();
                merged["downloads"]![pair.Key] = pair.Value?.DeepClone();
            }
        var parentClient = parent["downloads"]?["client"];
        var ownClient = child["downloads"]?["client"];
        var overridesClient =
            ownClient != null
            && (
                parentClient == null
                || ownClient.S("sha1") != parentClient.S("sha1")
                || ownClient.S("url") != parentClient.S("url")
            );
        var clientJar = child.S(
            "jar",
            overridesClient ? child.S("id") : parent.S("jar", parent.S("id"))
        );
        if (clientJar.Length > 0)
            merged["jar"] = clientJar;
        // Keep conditional and native variants until the target platform is known.
        var variants = new HashSet<(string Coordinate, string? Rules, string? Natives)>();
        var libs = new JsonArray();
        foreach (var lib in child["libraries"].Items().Concat(parent["libraries"].Items()))
            if (variants.Add((LibraryCoordinateKey(lib), lib["rules"]?.ToJsonString(), lib["natives"]?.ToJsonString())))
                libs.Add(lib.DeepClone());
        merged["libraries"] = libs;
        merged["arguments"] = new JsonObject();
        foreach (var kind in new[] { "game", "jvm" })
        {
            var inherited = (parent["arguments"]?[kind]).Items().ToArray();
            var own = (child["arguments"]?[kind]).Items().ToArray();
            // Older exported profiles may already contain the parent's complete argument list.
            var includesParent =
                own.Length >= inherited.Length
                && inherited
                    .Select(n => n.ToJsonString())
                    .SequenceEqual(own.Take(inherited.Length).Select(n => n.ToJsonString()));
            merged["arguments"]![kind] = new JsonArray(
                (includesParent ? own : inherited.Concat(own)).Select(n => n.DeepClone()).ToArray()
            );
        }
        return merged;
    }

    /// <summary>
    /// 递归解析版本继承链 — 沿 inheritsFrom 向上合并，防止循环
    /// </summary>
    /// <summary>
    /// Recursively resolves the version inheritance chain — merges upward
    /// along inheritsFrom, preventing cycles.
    /// </summary>
    /// <param name="id">版本 ID。/ The version ID.</param>
    /// <param name="storage">存储目录。/ The storage directory.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <param name="seen">已访问的版本 ID 集合（防止循环）。/ The set of visited version IDs (prevents cycles).</param>
    /// <returns>解析后的完整版本 JSON。/ The resolved complete version JSON.</returns>
    public async Task<JsonNode> Resolve(
        string id,
        string storage,
        CancellationToken ct,
        HashSet<string>? seen = null
    )
    {
        seen ??= [];
        if (!seen.Add(id) || seen.Count > 10)
            throw new Exception("版本继承循环");
        var version = await Vanilla(id, storage, ct);
        return version.S("inheritsFrom") is { Length: > 0 } parent
            ? Merge(await Resolve(parent, storage, ct, seen), version)
            : version;
    }

    /// <summary>
    /// 识别版本档案中的加载器类型和版本。
    /// 入口点和加载器参数优先于偶然的兼容性库。
    /// </summary>
    /// <summary>
    /// Identifies the loader type and version in a version profile.
    /// Entry points and loader arguments outrank incidental compatibility
    /// libraries.
    /// </summary>
    /// <param name="profile">版本档案 JSON。/ The version profile JSON.</param>
    /// <returns>加载器类型和版本（无法识别返回 null）。/ The loader type and version (null if unidentifiable).</returns>
    public static (string Loader, string? Version)? IdentifyLoader(JsonNode profile)
    {
        var main = profile.S("mainClass");
        var libraries = profile["libraries"].Items().Select(l => l.S("name").Split(':')).ToArray();
        var arguments = (profile["arguments"]?["game"])
            .Items()
            .Where(n => n is JsonValue value && value.TryGetValue<string>(out _))
            .Select(n => n.ToString())
            .ToArray();
        string? Argument(string name)
        {
            var index = Array.IndexOf(arguments, name);
            return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : null;
        }
        string? Library(string group, string artifact) =>
            libraries.FirstOrDefault(p => p.Length >= 3 && p[0] == group && p[1] == artifact)?[2];
        if (main.StartsWith("org.quiltmc.loader.", StringComparison.Ordinal))
            return ("quilt", Library("org.quiltmc", "quilt-loader"));
        if (main.StartsWith("net.fabricmc.loader.", StringComparison.Ordinal))
            return ("fabric", Library("net.fabricmc", "fabric-loader"));
        var neo =
            Argument("--fml.neoForgeVersion")
            ?? Library("net.neoforged", "neoforge")
            ?? Library("net.neoforged", "forge");
        if (
            neo != null
            || libraries.Any(p =>
                p.Length >= 2 && p[0] == "net.neoforged.fancymodloader" && p[1] == "loader"
            )
        )
            return ("neoforge", neo);
        var quilt = Library("org.quiltmc", "quilt-loader");
        if (quilt != null)
            return ("quilt", quilt);
        var forge = Argument("--fml.forgeVersion") ?? Library("net.minecraftforge", "forge");
        if (forge != null || main.StartsWith("net.minecraftforge.", StringComparison.Ordinal))
            return ("forge", forge);
        var fabric = Library("net.fabricmc", "fabric-loader");
        if (fabric != null)
            return ("fabric", fabric);
        return main == "net.minecraft.client.main.Main" ? ("vanilla", null) : null;
    }

    static bool UpdateImportedMetadata(Instance instance, JsonNode profile)
    {
        var changed = false;
        var game = profile.S("clientVersion");
        if (game.Length == 0)
            game =
                profile["patches"]
                    .Items()
                    .FirstOrDefault(p => p.S("id") is "game" or "minecraft")
                    ?.S("version")
                ?? "";
        if (game.Length > 0 && instance.GameVersion != game)
        {
            instance.GameVersion = game;
            changed = true;
        }
        if (IdentifyLoader(profile) is { } detected)
        {
            var loaderVersion =
                detected.Version
                ?? (instance.Loader == detected.Loader ? instance.LoaderVersion : null);
            if (instance.Loader != detected.Loader || instance.LoaderVersion != loaderVersion)
            {
                instance.Loader = detected.Loader;
                instance.LoaderVersion = loaderVersion;
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// 在本地重新检查导入的记录；缺失的父版本绝不应在启动时触发网络下载。
    /// </summary>
    /// <summary>
    /// Rechecks imported records locally; missing parents must never trigger
    /// network downloads at startup.
    /// </summary>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    public async Task RefreshImportedMetadata(CancellationToken ct = default)
    {
        var changed = false;
        foreach (var instance in store.Config.Instances.Where(i => i.ImportRoot != null).ToArray())
        {
            try
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                async Task<JsonNode> Read(string id)
                {
                    if (!seen.Add(id) || seen.Count > 10)
                        throw new InvalidDataException("Version inheritance cycle");
                    var file = Store.SafePath(instance.ImportRoot!, $"versions/{id}/{id}.json");
                    var profile =
                        JsonNode.Parse(await File.ReadAllTextAsync(file, ct))
                        ?? throw new InvalidDataException("Empty version profile");
                    if (profile is not JsonObject)
                        throw new InvalidDataException("Version profile must be an object");
                    return profile.S("inheritsFrom") is { Length: > 0 } parent
                        ? Merge(await Read(parent), profile)
                        : profile;
                }
                changed |= UpdateImportedMetadata(instance, await Read(instance.VersionId!));
            }
            catch (Exception ex)
                when (ex
                        is IOException
                            or InvalidDataException
                            or UnauthorizedAccessException
                            or System.Text.Json.JsonException
                            or ArgumentException
                )
            {
                DebugLog?.Invoke(
                    $"Imported version metadata unavailable: {instance.Name}; {ex.Message}"
                );
            }
        }
        if (changed)
            await store.Save();
    }

    /// <summary>
    /// 导入实例解析本地继承链；新建 Fabric 实例则把加载器配置叠到原版配置上。
    /// </summary>
    /// <summary>
    /// Imported instances resolve the local inheritance chain; new Fabric
    /// instances overlay the loader configuration onto the vanilla
    /// configuration.
    /// </summary>
    readonly SemaphoreSlim transferredLoaderGate = new(1, 1);

    /// <summary>
    /// 获取实例的完整版本档案（解析继承链、处理加载器配置）。
    /// </summary>
    /// <summary>
    /// Gets the complete version profile for an instance (resolves the
    /// inheritance chain and handles loader configuration).
    /// </summary>
    /// <param name="instance">游戏实例。/ The game instance.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>完整版本档案 JSON。/ The complete version profile JSON.</returns>
    public async Task<JsonNode> VersionFor(Instance instance, CancellationToken ct)
    {
        if (instance.HasTransferredRuntime)
        {
            var runtimeProfile = Store.SafePath(TransferRuntimeDirectory(instance), "profile.json");
            return await ReadMetadata(runtimeProfile, ct)
                ?? throw new InvalidDataException("The transferred game profile is missing or invalid.");
        }
        var storage = store.StorageDirectory(instance);
        if (instance.ImportRoot != null)
        {
            var imported = await Resolve(instance.VersionId!, instance.ImportRoot, ct);
            if (UpdateImportedMetadata(instance, imported))
                await store.Save();
            return imported;
        }
        if (instance.PendingTransferredLoaderSetup)
        {
            await transferredLoaderGate.WaitAsync(ct);
            try
            {
                if (instance.PendingTransferredLoaderSetup)
                {
                    var build = TransferredLoaderBuild(instance);
                    await InstallLoader(instance, build, ct);
                    instance.PendingTransferredLoaderSetup = false;
                    try { await store.Save(); }
                    catch
                    {
                        instance.PendingTransferredLoaderSetup = true;
                        throw;
                    }
                }
            }
            finally
            {
                transferredLoaderGate.Release();
            }
        }
        if (instance.Loader is "forge" or "neoforge" && instance.VersionId is { Length: > 0 })
        {
            var original = Store.SafePath(
                storage,
                $"versions/{instance.VersionId}/{instance.VersionId}.json"
            );
            if (await ReadMetadata(original, ct) != null)
                return await Resolve(instance.VersionId, storage, ct);
            // The installer profile may have been removed after exporting the complete isolated profile.
            // Use only this instance's directory; another instance can use a different loader build.
            var game = store.GameDirectory(instance);
            if (
                string.Equals(
                    Path.GetDirectoryName(game),
                    Path.Combine(storage, "versions"),
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                var id = Path.GetFileName(game);
                var local = Store.SafePath(game, id + ".json");
                if (await ReadMetadata(local, ct) != null)
                {
                    var isolatedProfile = await Resolve(id, storage, ct);
                    var detected = IdentifyLoader(isolatedProfile);
                    if (
                        detected is { } loader
                        && loader.Loader == instance.Loader
                        && (
                            string.IsNullOrEmpty(instance.LoaderVersion)
                            || loader.Version == instance.LoaderVersion
                        )
                    )
                    {
                        instance.VersionId = id;
                        await store.Save();
                        return isolatedProfile;
                    }
                }
            }
            throw new FileNotFoundException(
                "The installed loader profile is missing or invalid. Repair this version: "
                    + instance.VersionId,
                original
            );
        }
        if (instance.Loader is "forge" or "neoforge")
            throw new Exception("加载器尚未安装，请先在下载游戏中完成安装。");
        if (instance.Loader == "optifine")
            return await OptiFineVersion(instance, storage, ct);
        if (instance.Loader is not ("vanilla" or "fabric"))
            throw new InvalidOperationException("This loader requires an imported local profile.");
        var version = await Vanilla(instance.GameVersion, storage, ct);
        if (instance.Loader != "fabric")
            return version;
        if (string.IsNullOrEmpty(instance.LoaderVersion))
        {
            var loaders = await Json(
                $"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(instance.GameVersion)}",
                ct
            );
            instance.LoaderVersion =
                (
                    loaders.Items().FirstOrDefault(l => l["loader"]?.S("stable") == "true")
                    ?? loaders.Items().FirstOrDefault()
                )?["loader"]?.S("version") ?? throw new Exception("此版本暂无 Fabric 加载器");
        }
        var file = Store.SafePath(
            storage,
            $"profiles/fabric-{instance.GameVersion}-{instance.LoaderVersion}.json"
        );
        var profile = await DownloadMetadata(
            $"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(instance.GameVersion)}/{Uri.EscapeDataString(instance.LoaderVersion)}/profile/json",
            file,
            ct
        );
        return Merge(version, profile);
    }

    /// <summary>
    /// 查询指定游戏版本的可用加载器构建列表（Fabric / Forge / NeoForge）。
    /// </summary>
    /// <summary>
    /// Queries the available loader build list for a specified game version
    /// (Fabric / Forge / NeoForge).
    /// </summary>
    /// <param name="gameVersion">游戏版本号。/ The game version number.</param>
    /// <param name="loader">加载器类型。/ The loader type.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>可用构建版本列表。/ The list of available build versions.</returns>
    public async Task<List<string>> LoaderBuilds(
        string gameVersion,
        string loader,
        CancellationToken ct
    )
    {
        if (loader == "optifine")
        {
            using var catalog = await http.GetAsync(new Uri(OptiFineSite, "downloads"), ct);
            catalog.EnsureSuccessStatusCode();
            return OptiFineBuilds(await catalog.Content.ReadAsStringAsync(ct), gameVersion);
        }
        if (loader == "fabric")
        {
            var versions = await Json(
                $"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(gameVersion)}",
                ct
            );
            return versions
                .Items()
                .OrderByDescending(item => item["loader"].S("stable") == "true")
                .Select(item => item["loader"].S("version"))
                .Where(value => value.Length > 0)
                .Distinct()
                .ToList();
        }
        var url = loader switch
        {
            "forge" =>
                "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml",
            "neoforge" =>
                "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml",
            _ => throw new Exception("仅支持查询 Forge 与 NeoForge 版本"),
        };
        using var response = await http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        var xml = XDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var prefix = LoaderBuildPrefix(gameVersion, loader);
        return xml.Descendants("version")
            .Select(e => e.Value.Trim())
            .Where(v => v.StartsWith(prefix, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(v => v.Contains("beta") || v.Contains("alpha"))
            .ThenByDescending(
                v => Regex.Replace(v, @"\d+", m => m.Value.PadLeft(10, '0')),
                StringComparer.Ordinal
            )
            .ToList();
    }

    /// <summary>
    /// 根据加载器类型生成构建版本前缀，用于过滤 Maven 仓库中的版本列表。
    /// </summary>
    /// <summary>
    /// Generates a build version prefix based on the loader type, used to
    /// filter the version list in the Maven repository.
    /// </summary>
    /// <param name="gameVersion">游戏版本号。/ The game version number.</param>
    /// <param name="loader">加载器类型。/ The loader type.</param>
    /// <returns>版本前缀。/ The version prefix.</returns>
    public static string LoaderBuildPrefix(string gameVersion, string loader)
    {
        if (loader == "forge")
            return gameVersion + "-";
        var parts = gameVersion.Split('.');
        if (parts[0] == "1" && parts.Length >= 2)
            return parts[1] + "." + (parts.Length > 2 ? parts[2] : "0") + ".";
        return gameVersion + ".";
    }

    internal static string TransferredLoaderBuild(Instance instance)
    {
        var build = instance.LoaderVersion ?? "";
        var prefix = LoaderBuildPrefix(instance.GameVersion, instance.Loader);
        return instance.Loader == "forge" && !build.StartsWith(prefix, StringComparison.Ordinal)
            ? prefix + build
            : build;
    }

    async Task<string> MatchInstanceJava(Instance instance, int required, CancellationToken ct)
    {
        try
        {
            return await JavaManager.Match(store, required, ct);
        }
        catch (FileNotFoundException) when (CanPrepareTransferredJava(instance))
        {
            Status?.Invoke($"Downloading Java {required}");
            var runtime = await JavaManager.Download(this, store, required, ct, stage => Status?.Invoke(stage));
            JavaManager.Register(store.Config.Settings, runtime);
            await store.Save();
            return runtime.Path;
        }
    }

    bool CanPrepareTransferredJava(Instance instance)
    {
        if (instance.TransferredFromDevice || instance.PendingTransferredLoaderSetup)
            return true;
        // Earlier transfers registered isolated directories before writing a local version profile.
        if (instance.ImportRoot != null || instance.Directory == null || instance.StorageRoot == null)
            return false;
        var directory = store.GameDirectory(instance);
        var versions = Path.Combine(store.StorageDirectory(instance), "versions");
        return string.Equals(Path.GetDirectoryName(directory), versions, StringComparison.OrdinalIgnoreCase)
            && !File.Exists(Path.Combine(directory, Path.GetFileName(directory) + ".json"));
    }

    static string PendingLoaderInstall(string storage, string loader, string build) =>
        Store.SafePath(storage, $"installers/{loader}-{Uri.EscapeDataString(build)}-installer.pending");

    /// <summary>
    /// 下载并运行 Forge/NeoForge 安装器，安装完成后更新实例的 VersionId 和 LoaderVersion。
    /// </summary>
    /// <summary>
    /// Downloads and runs the Forge/NeoForge installer; after installation,
    /// updates the instance's VersionId and LoaderVersion.
    /// </summary>
    /// <param name="instance">游戏实例。/ The game instance.</param>
    /// <param name="build">加载器构建版本。/ The loader build version.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>更新后的实例。/ The updated instance.</returns>
    public async Task<Instance> InstallLoader(Instance instance, string build, CancellationToken ct)
    {
        instance.StorageRoot ??= store.MinecraftRoot;
        var storage = store.StorageDirectory(instance);
        if (instance.Loader is not ("forge" or "neoforge"))
            throw new Exception("仅支持安装 Forge 与 NeoForge");
        var prefix = LoaderBuildPrefix(instance.GameVersion, instance.Loader);
        if (!build.StartsWith(prefix, StringComparison.Ordinal))
            throw new Exception("加载器构建版本与 Minecraft 版本不匹配");
        var installerProxyMode = NetworkProxy.Mode(store.Config.Settings);
        var proxyOptions = string.Join(" ", InstallerProxyArguments(store.Config.Settings));
        var (group, artifact, repository) =
            instance.Loader == "forge"
                ? ("net/minecraftforge", "forge", "https://maven.minecraftforge.net/")
                : ("net/neoforged", "neoforge", "https://maven.neoforged.net/releases/");
        var encoded = Uri.EscapeDataString(build);
        var installer = Store.SafePath(
            storage,
            $"installers/{instance.Loader}-{encoded}-installer.jar"
        );
        var installerUrl =
            $"{repository}{group}/{artifact}/{encoded}/{artifact}-{encoded}-installer.jar";
        Status?.Invoke($"下载 {instance.Loader} 安装器 · {build}");
        var checksum = await InstallerChecksum(installerUrl + ".sha1", ct);
        await InstallerRequest(
            async () =>
            {
                await Download(installerUrl, installer, checksum, ct: ct);
                return true;
            },
            "installer JAR",
            ct
        );
        var baseProfile = await Vanilla(instance.GameVersion, storage, ct);
        if (baseProfile["downloads"]?["client"] is JsonNode baseClient)
            await Download(
                baseClient.S("url"),
                Store.SafePath(
                    storage,
                    $"versions/{instance.GameVersion}/{instance.GameVersion}.jar"
                ),
                baseClient.S("sha1"),
                size: baseClient.Int("size"),
                ct: ct
            );
        Status?.Invoke("Preparing installer dependencies");
        await PrefetchInstallerLibraries(installer, storage, baseProfile, ct);
        // Forge 和 NeoForge 安装器会改写共享配置和依赖库。预下载结束后再串行执行安装。
        // Forge installers mutate shared profiles and libraries in the storage root.
        using var loaderLease = await store.LoaderInstaller.EnterAsync(ct);
        var profiles = Path.Combine(storage, "launcher_profiles.json");
        if (!File.Exists(profiles))
            await Store.AtomicJson(profiles, new JsonObject { ["profiles"] = new JsonObject() });
        var java = await MatchInstanceJava(
            instance,
            JavaManager.RequiredMajor(
                instance.GameVersion,
                baseProfile["javaVersion"].Int("majorVersion")
            ),
            ct
        );
        var start = new ProcessStartInfo(java)
        {
            WorkingDirectory = storage,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        // Installer processors spawn additional JVMs. Scope proxy options to this process's
        // environment so children inherit them; never put proxy credentials in process arguments.
        start.Environment.TryGetValue("JAVA_TOOL_OPTIONS", out var previousJavaOptions);
        start.Environment["JAVA_TOOL_OPTIONS"] = string.IsNullOrWhiteSpace(previousJavaOptions)
            ? proxyOptions
            : previousJavaOptions + " " + proxyOptions;
        DebugLog?.Invoke("Installer Java proxy mode: " + installerProxyMode);
        start.ArgumentList.Add("-jar");
        start.ArgumentList.Add(installer);
        start.ArgumentList.Add("--installClient");
        start.ArgumentList.Add(storage);
        Log?.Invoke(
            "执行加载器安装命令 · " + java + " -jar " + installer + " --installClient " + storage
        );
        var pendingInstall = PendingLoaderInstall(storage, instance.Loader, build);
        await File.WriteAllTextAsync(pendingInstall, "", ct);
        Status?.Invoke("Running loader installer…");
        using var installerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        installerTimeout.CancelAfter(TimeSpan.FromMinutes(15));
        var installToken = installerTimeout.Token;
        using var process =
            Process.Start(CMCLauncher.Platform.PlatformCommand.SystemEnvironment(start))
            ?? throw new Exception("无法启动加载器安装器");
        var output = new Queue<string>();
        string? networkFailure = null;
        int patching = 0;
        async Task ReadOutput(StreamReader reader)
        {
            while (await reader.ReadLineAsync(installToken) is string line)
            {
                lock (output)
                {
                    if (
                        networkFailure == null
                        && (
                            line.Contains("java.net.Socket", StringComparison.Ordinal)
                            || line.Contains("SSLHandshakeException", StringComparison.Ordinal)
                            || line.Contains("PKIX path building failed", StringComparison.Ordinal)
                        )
                    )
                        networkFailure = line.Length > 300 ? line[..300] : line;
                    output.Enqueue(line);
                    while (output.Count > 30)
                        output.Dequeue();
                }
                if (line.Contains("binarypatcher:", StringComparison.OrdinalIgnoreCase)
                    && Interlocked.Exchange(ref patching, 1) == 0)
                    Status?.Invoke("Applying Minecraft patches…");
                Log?.Invoke(line);
            }
        }
        var stdout = ReadOutput(process.StandardOutput);
        var stderr = ReadOutput(process.StandardError);
        try
        {
            await process.WaitForExitAsync(installToken);
            await Task.WhenAll(stdout, stderr).WaitAsync(installToken);
        }
        catch (OperationCanceledException) when (installToken.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (OperationCanceledException) { }
            catch (TimeoutException) { }
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException("The loader installer did not finish in time.");
        }
        if (process.ExitCode != 0)
        {
            string details;
            lock (output)
                details = string.Join(Environment.NewLine, output);
            if (networkFailure != null)
                throw new IOException(
                    $"{instance.Loader}: installer network request failed. {networkFailure}"
                );
            throw new IOException(
                $"{instance.Loader}: installer exited with code {process.ExitCode}. "
                    + string.Join(
                        " ",
                        details
                            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                            .TakeLast(3)
                    )
            );
        }
        var profileId = await FindLoaderProfile(
            storage,
            instance.Loader,
            instance.GameVersion,
            ct,
            build
        );
        if (profileId != null)
        {
            File.Delete(pendingInstall);
            instance.HasTransferredRuntime = false;
            instance.VersionId = profileId;
            instance.LoaderVersion = instance.Loader == "forge" ? build[prefix.Length..] : build;
            return instance;
        }
        throw new Exception(
            $"{instance.Loader} 安装器已结束，但没有找到 Minecraft {instance.GameVersion} 的版本档案"
        );
    }

    /// <summary>
    /// 在本地 versions 目录中查找匹配指定加载器和构建的版本档案 ID。
    /// </summary>
    /// <summary>
    /// Finds the version profile ID matching the specified loader and build
    /// in the local versions directory.
    /// </summary>
    /// <param name="storage">存储目录。/ The storage directory.</param>
    /// <param name="loader">加载器类型。/ The loader type.</param>
    /// <param name="gameVersion">游戏版本号。/ The game version number.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <param name="build">构建版本（null 表示不限制）。/ The build version (null for no restriction).</param>
    /// <returns>版本档案 ID（未找到返回 null）。/ The version profile ID (null if not found).</returns>
    public static async Task<string?> FindLoaderProfile(
        string storage,
        string loader,
        string gameVersion,
        CancellationToken ct,
        string? build = null
    )
    {
        var prefixes = loader switch
        {
            "forge" => new[] { "net.minecraftforge:forge:", "net.minecraftforge:fmlloader:" },
            "neoforge" => new[] { "net.neoforged:neoforge:" },
            _ => throw new Exception("仅支持查找 Forge 与 NeoForge 版本档案"),
        };
        var versions = Store.SafePath(storage, "versions");
        if (!Directory.Exists(versions))
            return null;
        foreach (
            var file in Directory
                .EnumerateDirectories(versions)
                .Where(dir => !File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                .Select(dir => Store.SafePath(dir, Path.GetFileName(dir) + ".json"))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
        )
        {
            ct.ThrowIfCancellationRequested();
            JsonNode profile;
            try
            {
                profile = JsonNode.Parse(await File.ReadAllTextAsync(file, ct))!;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (System.Text.Json.JsonException)
            {
                continue;
            }
            catch (IOException)
            {
                continue;
            }
            if (
                profile.S("inheritsFrom") == gameVersion
                && (
                    // Modern NeoForge profiles identify the build in game arguments,
                    // while their library list contains FancyModLoader rather than neoforge.
                    (
                        loader == "neoforge"
                        && IdentifyLoader(profile)
                            is { Loader: "neoforge", Version: { } neoVersion }
                        && (build == null || neoVersion == build)
                    )
                    || profile["libraries"]
                        .Items()
                        .Any(lib =>
                            prefixes.Any(prefix =>
                                build == null
                                    ? lib.S("name").StartsWith(prefix, StringComparison.Ordinal)
                                    : lib.S("name") == prefix + build
                                        || lib.S("name")
                                            .StartsWith(
                                                prefix + build + ":",
                                                StringComparison.Ordinal
                                            )
                            )
                        )
                )
            )
                return Path.GetFileNameWithoutExtension(file);
        }
        return null;
    }

    /// <summary>
    /// 全新安装游戏：创建隔离实例 → 安装加载器（如需要）→ 下载游戏文件，失败时回滚清理。
    /// 仅全新安装拥有其目标目录；修复和导入实例绝不应回滚。
    /// </summary>
    /// <summary>
    /// Fresh game installation: creates an isolated instance → installs the
    /// loader (if needed) → downloads game files, rolling back on failure.
    /// Only fresh installations own their destination; repairs and imported
    /// instances must never roll it back.
    /// </summary>
    /// <param name="instance">游戏实例。/ The game instance.</param>
    /// <param name="build">加载器构建版本。/ The loader build version.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    public async Task InstallNewGame(Instance instance, string build, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (
            instance.Directory != null
            || instance.ImportRoot != null
            || store.Config.Instances.Any(i => i.Id == instance.Id)
        )
            throw new InvalidOperationException(
                "Only new isolated instances can be installed here."
            );
        store.EnsureUniqueInstanceName(instance);
        using var install = store.ReserveInstall(instance);
        if (instance.Loader == "optifine")
        {
            // Reserve the vanilla version directory before choosing an isolated instance path.
            await Vanilla(instance.GameVersion, store.StorageDirectory(instance), ct);
        }
        store.PrepareIsolatedInstance(instance);
        var directory = Path.GetFullPath(store.GameDirectory(instance));
        var versions = Path.GetFullPath(
            Store.SafePath(store.StorageDirectory(instance), "versions")
        );
        if (
            !string.Equals(
                Path.GetDirectoryName(directory),
                versions,
                StringComparison.OrdinalIgnoreCase
            ) || Directory.Exists(directory)
        )
            throw new IOException("The installation directory must be a new version directory.");
        Directory.CreateDirectory(directory);
        try
        {
            if (instance.Loader is "forge" or "neoforge")
                await InstallLoader(instance, build, ct);
            if (instance.Loader == "optifine")
                instance.LoaderVersion = build;
            await DownloadGame(instance, ct);
            ct.ThrowIfCancellationRequested();
        }
        catch
        {
            // Parallel downloads have finished disposing their streams before this rollback runs.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var target = Path.GetFullPath(directory);
                    if (
                        !string.Equals(
                            Path.GetDirectoryName(target),
                            versions,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                        throw new IOException("Unexpected installation cleanup path.");
                    if (Directory.Exists(target))
                    {
                        if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException(
                                "The installation directory was replaced by a link."
                            );
                        Directory.Delete(target, recursive: true);
                    }
                    break;
                }
                catch (Exception cleanupError)
                    when (cleanupError is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 2)
                        Log?.Invoke(
                            "Could not remove incomplete installation: "
                                + directory
                                + " · "
                                + cleanupError.Message
                        );
                    else
                        await Task.Delay(80);
                }
            }
            throw;
        }
    }

    /// <summary>
    /// 下载游戏客户端 JAR、依赖库和资源文件到实例存储目录。
    /// </summary>
    /// <summary>
    /// Downloads the game client JAR, dependency libraries, and resource
    /// files to the instance storage directory.
    /// </summary>
    /// <param name="instance">游戏实例。/ The game instance.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    public async Task DownloadGame(Instance instance, CancellationToken ct)
    {
        var version = await VersionFor(instance, ct);
        var game = store.GameDirectory(instance);
        Directory.CreateDirectory(game);
        var natives = Path.Combine(game, ".craft-natives");
        Directory.CreateDirectory(natives);
        await PrepareGameFiles(instance, version, GameRuntimeDirectory(instance), natives, ct);
        await ContentManager.Language(game, store.Config.Settings.GameLanguage);
        await WriteIsolatedProfile(instance, version);
    }

    public const string TransferredRuntimeFolder = ".cmc-transfer-runtime";

    string TransferRuntimeDirectory(Instance instance) =>
        Store.SafePath(store.GameDirectory(instance), TransferredRuntimeFolder);

    string GameRuntimeDirectory(Instance instance) =>
        instance.HasTransferredRuntime ? TransferRuntimeDirectory(instance) : store.StorageDirectory(instance);

    public async Task<(JsonNode Profile, string Root, string[] Files)> PrepareTransferRuntime(
        Instance instance, CancellationToken ct)
    {
        var version = (await VersionFor(instance, ct)).DeepClone();
        version.AsObject().Remove("inheritsFrom");
        version["jar"] = version.S("jar", instance.ImportRoot != null ? instance.VersionId! : instance.GameVersion);
        var storage = GameRuntimeDirectory(instance);
        var files = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        await PrepareGameFiles(instance, version, storage, null, ct, path =>
            files.TryAdd(Path.GetRelativePath(storage, path).Replace('\\', '/'), 0));
        return (version, storage, files.Keys.OrderBy(path => path, StringComparer.Ordinal).ToArray());
    }

    async Task PrepareGameFiles(
        Instance instance, JsonNode version, string storage, string? natives, CancellationToken ct,
        Action<string>? transferFile = null
    )
    {
        await new BackgroundWork(ct);
        var jarId = version.S("jar", instance.ImportRoot != null ? instance.VersionId! : instance.GameVersion);
        var jar = Store.SafePath(storage, $"versions/{jarId}/{jarId}.jar");
        if (version["downloads"]?["client"] is JsonNode client)
            await Download(
                client.S("url"),
                jar,
                client.S("sha1"),
                size: client.Int("size"),
                ct: ct
            );
        if (transferFile != null)
        {
            if (!File.Exists(jar))
                throw new FileNotFoundException("The instance is missing its client JAR.", jar);
            transferFile(jar);
        }
        await PrepareLibraries(
            version,
            storage,
            natives,
            ct,
            (done, total) => Status?.Invoke($"下载游戏依赖 {done}/{total}"),
            transferFile
        );
        if (version["assetIndex"] is JsonNode asset)
        {
            var indexPath = Store.SafePath(storage, "assets/indexes/" + asset.S("id") + ".json");
            var index = await DownloadMetadata(
                asset.S("url"),
                indexPath,
                ct,
                asset.S("sha1"),
                asset.Int("size"),
                IsAssetIndex
            );
            transferFile?.Invoke(indexPath);
            var objects = index["objects"]!.AsObject().ToArray();
            int finished = 0;
            await DownloadMany(
                objects,
                async (pair, token) =>
                {
                    var value = pair.Value!;
                    var hash = value.S("hash");
                    if (!Regex.IsMatch(hash, "^[a-f0-9]{40}$"))
                        throw new Exception("资源哈希不合法");
                    var relative = hash[..2] + "/" + hash;
                    var target = Store.SafePath(storage, "assets/objects/" + relative);
                    await Download(
                        "https://resources.download.minecraft.net/" + relative,
                        target,
                        hash,
                        size: value.Int("size"),
                        ct: token
                    );
                    transferFile?.Invoke(target);
                    var progress = Interlocked.Increment(ref finished);
                    if (progress % 100 == 0 || progress == objects.Length)
                        Status?.Invoke($"下载游戏资源 {progress}/{objects.Length}");
                },
                ct
            );
        }
        if (version["logging"]?["client"]?["file"] is JsonNode log)
        {
            var logPath = Store.SafePath(storage, "assets/log_configs/" + log.S("id"));
            await Download(log.S("url"), logPath, log.S("sha1"), size: log.Int("size"), ct: ct);
            transferFile?.Invoke(logPath);
        }
    }

    /// <summary>
    /// 将合并后的完整版本档案写入实例目录，供后续启动时直接读取（无需再次解析继承链）。
    /// </summary>
    /// <summary>
    /// Writes the merged complete version profile to the instance directory
    /// for direct reading on subsequent launches (no need to re-resolve the
    /// inheritance chain).
    /// </summary>
    /// <param name="instance">游戏实例。/ The game instance.</param>
    /// <param name="version">完整版本档案 JSON。/ The complete version profile JSON.</param>
    public async Task WriteIsolatedProfile(Instance instance, JsonNode version)
    {
        if (instance.ImportRoot != null)
            return;
        var game = store.GameDirectory(instance);
        if (
            !string.Equals(
                Path.GetDirectoryName(game),
                Path.Combine(store.StorageDirectory(instance), "versions"),
                StringComparison.OrdinalIgnoreCase
            )
        )
            return;
        var id = Path.GetFileName(game);
        await Store.AtomicJson(Store.SafePath(game, id + ".json"), IsolatedProfile(instance, version, id));
        Directory.CreateDirectory(Store.SafePath(game, "mods"));
        Directory.CreateDirectory(Store.SafePath(game, "saves"));
        await LauncherInstanceFormat.WriteIsolationMetadata(game);
    }

    internal static JsonNode IsolatedProfile(Instance instance, JsonNode version, string id)
    {
        var profile = version.DeepClone();
        profile["id"] = id;
        profile["clientVersion"] = instance.GameVersion;
        profile["jar"] = version.S("jar", instance.GameVersion);
        // This is a complete merged profile; retaining its parent merges arguments a second time on import.
        profile.AsObject().Remove("inheritsFrom");
        // PCL 按实例名展开版本占位符，但实际加载的是 jar 字段指定的原版客户端。
        // PCL expands version_name to the instance ID but loads the vanilla client named by jar.
        if (profile["arguments"]?["jvm"] is JsonArray arguments
            && IdentifyLoader(profile)?.Loader is "forge" or "neoforge")
            UpdateIgnoreList(arguments, profile.S("jar") + ".jar");
        return profile;
    }

    static void UpdateIgnoreList(JsonArray arguments, string clientFile)
    {
        for (var i = 0; i < arguments.Count; i++)
        {
            var rule = arguments[i] as JsonObject;
            var value = rule == null ? arguments[i] : rule["value"];
            if (value is JsonArray values)
                UpdateIgnoreList(values, clientFile);
            else if (value is JsonValue item && item.TryGetValue<string>(out var text))
            {
                var updated = IgnoreClientJar(text, clientFile);
                if (updated == text)
                    continue;
                if (rule == null)
                    arguments[i] = updated;
                else
                    rule["value"] = updated;
            }
        }
    }

    static string IgnoreClientJar(string argument, string clientFile)
    {
        const string prefix = "-DignoreList=";
        if (!argument.StartsWith(prefix, StringComparison.Ordinal)
            || argument[prefix.Length..].Split(',').Contains(clientFile, StringComparer.OrdinalIgnoreCase))
            return argument;
        return argument + "," + clientFile;
    }

    /// <summary>
    /// 按清单顺序应用匹配规则，后面的规则可以覆盖前面的结果。
    /// </summary>
    /// <summary>
    /// Applies matching rules in manifest order; later rules can override
    /// earlier results.
    /// </summary>
    /// <param name="rules">规则 JSON 节点。/ The rules JSON node.</param>
    /// <returns>是否允许。/ Whether it is allowed.</returns>
    public static bool Allowed(JsonNode? rules)
    {
        if (!rules.Items().Any())
            return true;
        bool allowed = false;
        foreach (var r in rules.Items())
        {
            if (r["os"]?.S("name") is { Length: > 0 } name && name != MinecraftPlatform.OsName)
                continue;
            if (
                r["os"]?.S("arch") is { Length: > 0 } arch
                && !Regex.IsMatch(MinecraftPlatform.Architecture, "^(?:" + arch + ")$")
            )
                continue;
            if (
                r["os"]?.S("version") is { Length: > 0 } version
                && !Regex.IsMatch(Environment.OSVersion.Version.ToString(), version)
            )
                continue;
            if (
                r["features"] is JsonObject features
                && features.Any(f => f.Value?.ToString() == "true")
            )
                continue;
            allowed = r.S("action") == "allow";
        }
        return allowed;
    }

    static string Maven(string coordinate)
    {
        var format = coordinate.Split('@');
        var p = format[0].Split(':');
        if (p.Length < 3)
            throw new Exception("无效的依赖坐标");
        return $"{p[0].Replace('.', '/')}/{p[1]}/{p[2]}/{p[1]}-{p[2]}{(p.Length > 3 ? "-" + p[3] : "")}.{(format.Length > 1 ? format[1] : "jar")}";
    }

    /// <summary>
    /// 解压前检查条目类型和展开大小，目标路径仍统一交给 SafePath 校验。
    /// </summary>
    /// <summary>
    /// Checks entry types and extraction sizes before extracting; target
    /// paths are still uniformly validated by SafePath.
    /// </summary>
    /// <param name="zip">ZIP 归档。/ The ZIP archive.</param>
    /// <param name="target">目标目录。/ The target directory.</param>
    /// <param name="prefix">路径前缀过滤。/ The path prefix filter.</param>
    /// <param name="exclusions">排除的路径前缀。/ The excluded path prefixes.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <param name="enforceSizeLimits">是否强制大小限制。/ Whether to enforce size limits.</param>
    /// <param name="include">包含过滤器。/ The include filter.</param>
    public static async Task Extract(
        ZipArchive zip,
        string target,
        string prefix = "",
        string[]? exclusions = null,
        CancellationToken ct = default,
        bool enforceSizeLimits = true,
        Func<string, bool>? include = null
    )
    {
        await new BackgroundWork(ct);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (
                !name.StartsWith(prefix)
                || name.EndsWith('/')
                || exclusions?.Any(name.StartsWith) == true
            )
                continue;
            if (((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000)
                throw new Exception("压缩包包含符号链接");
            ct.ThrowIfCancellationRequested();
            var relative = name[prefix.Length..];
            var file = Store.SafePath(target, relative);
            if (include != null && !include(relative))
                continue;
            total = checked(total + entry.Length);
            if (
                enforceSizeLimits
                && (entry.Length > 512L * 1024 * 1024 || total > 4L * 1024 * 1024 * 1024)
            )
                throw new Exception("压缩包展开超过大小上限");
            if (
                !enforceSizeLimits
                && entry.Length
                    > new DriveInfo(Path.GetPathRoot(Path.GetFullPath(target))!).AvailableFreeSpace
            )
                throw new IOException("Not enough disk space to extract this modpack.");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await using var source = entry.Open();
            await using var output = File.Create(file);
            await source.CopyToAsync(output, ct);
        }
    }

    /// <summary>
    /// 启动游戏：校验版本、匹配 Java、下载客户端/依赖/资源、构建启动参数、创建进程。
    /// </summary>
    /// <summary>
    /// Launches the game: validates the version, matches Java, downloads
    /// client/dependencies/resources, builds launch arguments, and creates
    /// the process.
    /// </summary>
    /// <param name="instance">游戏实例。/ The game instance.</param>
    /// <param name="account">游戏账户。/ The game account.</param>
    /// <param name="credentials">认证凭据。/ The authentication credentials.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <param name="progress">进度报告。/ The progress reporter.</param>
    /// <returns>游戏进程。/ The game process.</returns>
    public async Task<Process> Launch(
        Instance instance,
        Account account,
        JsonNode credentials,
        CancellationToken ct,
        IProgress<(double Value, string Stage)>? progress = null,
        LocalizationCatalog? locales = null,
        Action<string>? gameOutput = null
    )
    {
        var language = store.Config.Settings.LauncherLanguage;
        string Localize(string key) => locales?.Translate(language, key) ?? key;

        progress?.Report((5, "Reading game version"));
        if (account.Type == "yggdrasil")
            MicrosoftAuth.EnsureAccountAllowed(store.Config.Accounts, account);
        var version = await VersionFor(instance, ct);
        progress?.Report((10, "Checking Java runtime"));
        var requiredJava = JavaManager.RequiredMajor(
            instance.GameVersion,
            version["javaVersion"].Int("majorVersion")
        );
        var java = await MatchInstanceJava(instance, requiredJava, ct);
        Status?.Invoke(
            locales?.Format(language, "Selected Java {0}: {1}", requiredJava, java)
                ?? $"Selected Java {requiredJava}: {java}"
        );
        // CVE-2026-114938 (Java4Shell)：识别受影响运行时，稍后自动注入官方缓解参数。
        // 识别失败（进程无法运行等）不应阻断游戏启动。
        JavaInstallation? javaInfo = null;
        try
        {
            javaInfo = await JavaManager.InspectForLaunch(java, ct);
        }
        catch (Exception ex)
        {
            Log?.Invoke("未能识别 Java 环境：" + ex.Message);
        }
        var game = store.GameDirectory(instance);
        var storage = GameRuntimeDirectory(instance);
        Directory.CreateDirectory(game);
        using var nativeDirectory = new NativeDirectoryLease(game, message => Log?.Invoke(message));
        var natives = nativeDirectory.Path;
        var jarId = version.S(
            "jar",
            instance.ImportRoot != null ? instance.VersionId! : instance.GameVersion
        );
        var jar = Store.SafePath(storage, $"versions/{jarId}/{jarId}.jar");
        progress?.Report((15, "Verifying and downloading the game client"));
        if (version["downloads"]?["client"] is JsonNode client)
            await Download(
                client.S("url"),
                jar,
                client.S("sha1"),
                size: client.Int("size"),
                ct: ct
            );
        else if (!File.Exists(jar))
            throw new Exception(Localize("The client JAR is missing."));
        progress?.Report((20, "Verifying and downloading game libraries"));
        var classpath = await PrepareLibraries(
            version,
            storage,
            natives,
            ct,
            (done, total) =>
            {
                var stage = $"{Localize("Game libraries")} {done}/{total}";
                Status?.Invoke(stage);
                progress?.Report((20 + 30.0 * done / total, stage));
            }
        );
        classpath.Add(jar);
        progress?.Report((50, "Reading asset index"));
        JsonNode? index = null;
        if (version["assetIndex"] is JsonNode asset)
        {
            var file = Store.SafePath(storage, "assets/indexes/" + asset.S("id") + ".json");
            index = await DownloadMetadata(
                asset.S("url"),
                file,
                ct,
                asset.S("sha1"),
                asset.Int("size"),
                IsAssetIndex
            );
            var objects = index!["objects"]!.AsObject().ToArray();
            var cache = await AssetVerificationCache.Open(store.Root, file, ct);
            var batch = new AssetBatch(this, storage, cache);
            var resources = index.S("map_to_resources") == "true";
            var mapping =
                resources ? Path.Combine(game, "resources")
                : index.S("virtual") == "true"
                    ? Store.SafePath(storage, "assets/virtual/" + asset.S("id"))
                : null;
            int finished = 0;
            await DownloadMany(
                objects,
                async (pair, token) =>
                {
                    var value = pair.Value!;
                    var hash = value.S("hash");
                    var size = value.Int("size");
                    var target = await batch.Verify(hash, size, mapping != null, token);
                    if (mapping != null)
                        cache.Map(target, Store.SafePath(mapping, pair.Key), hash, size);
                    var completed = Interlocked.Increment(ref finished);
                    if (completed % 25 == 0 || completed == objects.Length)
                    {
                        var stage = $"{Localize("Game assets")} {completed}/{objects.Length}";
                        Status?.Invoke(stage);
                        progress?.Report((50 + 40.0 * completed / objects.Length, stage));
                    }
                },
                ct
            );
            // 批次结束时，资源目录仍须位于允许的根目录内。
            // Asset directories must still be within the allowed root when the batch finishes.
            await Task.Run(() => batch.CheckDirectories(ct), ct);
            await cache.Save(ct);
        }
        progress?.Report((90, "Configuring language and launch arguments"));
        if (version["logging"]?["client"]?["file"] is JsonNode logFile)
            await Download(
                logFile.S("url"),
                Store.SafePath(storage, "assets/log_configs/" + logFile.S("id")),
                logFile.S("sha1"),
                size: logFile.Int("size"),
                ct: ct
            );
        await ContentManager.Language(game, store.Config.Settings.GameLanguage);
        IReadOnlyList<string>? authenticationArguments = null;
        if (account.Type == "yggdrasil")
        {
            MicrosoftAuth.EnsureAccountAllowed(store.Config.Accounts, account);
            using var external = new ExternalAuth(store.Config.Settings);
            authenticationArguments = await external.LaunchArguments(account, store.Root, ct);
        }
        var platform = LauncherPlatform.Current;
        if (platform.SupportsMemoryOptimization &&
            (instance.OptimizeMemoryBeforeLaunch ?? store.Config.Settings.OptimizeMemoryBeforeLaunch))
        {
            Status?.Invoke("Optimizing memory");
            try
            {
                if (await Task.Run(() => platform.OptimizeMemoryBeforeLaunch(ct), ct) is { } result)
                    Log?.Invoke(
                        $"Memory optimization: {result.SystemOperationsCompleted} system operations completed ({result.CompletedOperations}), "
                        + $"available memory {result.AvailableBeforeMb} → {result.AvailableAfterMb} MiB."
                    );
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or MemoryOptimizationDeclinedException)
            {
                Log?.Invoke("Memory optimization could not run: " + ex.Message);
            }
        }
        ct.ThrowIfCancellationRequested();
        var args = BuildArguments(
            version,
            storage,
            game,
            natives,
            classpath,
            account,
            credentials,
            store.Config.Settings,
            account.Type == "microsoft" ? MicrosoftAuth.ConfiguredClientId : null,
            clientJar: jar,
            authenticationArguments: authenticationArguments
        );
        // CVE-2026-114938 (Java4Shell)：为受影响的 Java 运行时自动追加官方建议缓解参数。
        // 影响 17.0.6+ / 21 / 25 / 27 x86-64 且落后于官方修复版本的 OpenJDK。
        if (javaInfo != null && JavaManager.AffectedByJava4Shell(javaInfo))
        {
            if (!args.Contains(JavaManager.Java4ShellMitigationArgument, StringComparer.Ordinal))
                args.Insert(0, JavaManager.Java4ShellMitigationArgument);
            Log?.Invoke(
                $"Java {javaInfo.Version} 受 Java4Shell (CVE-2026-114938) 影响，"
                    + $"已自动添加官方建议缓解参数 {JavaManager.Java4ShellMitigationArgument}"
            );
        }
        // Like HMCL, prefer the GUI Java executable for the game, while keeping
        // java.exe for runtime inspection and loader installers.
        if (
            MinecraftPlatform.OsName == "windows"
            && Path.GetFileName(java).Equals("java.exe", StringComparison.OrdinalIgnoreCase)
        )
        {
            var javaw = Path.Combine(Path.GetDirectoryName(java)!, "javaw.exe");
            if (File.Exists(javaw))
                java = javaw;
        }
        try
        {
            if (
                MinecraftPlatform.OsName == "windows"
                && store.Config.Settings.PreferHighPerformanceGpu
            )
            {
                await GameGpuPreference.Apply(store, java);
                Log?.Invoke(
                    "Windows GPU preference verified: high performance · " + Path.GetFullPath(java)
                );
            }
            else if (
                MinecraftPlatform.OsName == "windows"
                && store.Config.Settings.ManagedGpuPreferences.Count > 0
            )
                await GameGpuPreference.Restore(store);
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
            )
        {
            Log?.Invoke("Could not apply GPU preference: " + ex.Message);
        }
        var start = new ProcessStartInfo(java)
        {
            WorkingDirectory = game,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        // 逐个添加参数，让运行时处理带空格的路径，不自行拼接命令行引号。
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        Log?.Invoke(
            "执行游戏命令 · "
                + java
                + " "
                + string.Join(
                    " ",
                    args.Select(arg => RedactCommandArgument(arg, credentials.S("accessToken")))
                )
                + " · 工作目录="
                + game
        );
        var process = new Process
        {
            StartInfo = CMCLauncher.Platform.PlatformCommand.SystemEnvironment(start),
            EnableRaisingEvents = true,
        };
        GameCrashArchive.Remember(process, java, game, args, credentials.S("accessToken"));
        nativeDirectory.Watch(process);
        OptionsBackup? optionsSnapshot = null;
        var optionsInstance = new Instance { Id = instance.Id, Directory = game, OptionsBackupLimit = instance.OptionsBackupLimit };
        var optionsFailureObserved = 0;
        void Output(object _, DataReceivedEventArgs e)
        {
            if (e.Data != null)
            {
                var text = e.Data;
                var secret = credentials.S("accessToken");
                if (secret.Length > 8)
                    text = text.Replace(secret, "[REDACTED]");
                if (optionsSnapshot != null && CMCLauncher.OptionsBackups.IsResourceReloadFailure(text)
                    && Interlocked.Exchange(ref optionsFailureObserved, 1) == 0)
                {
                    try { OptionsBackups.Observe(optionsInstance, optionsSnapshot.Id, text); }
                    catch (Exception ex) { Log?.Invoke("Could not record options reload failure: " + ex.Message); }
                }
                Log?.Invoke(IncludeInstanceNameInGameLog ? $"[{instance.Name}] {text}" : text);
                gameOutput?.Invoke(text);
            }
        }
        process.OutputDataReceived += Output;
        process.ErrorDataReceived += Output;
        if (account.Type == "yggdrasil")
            MicrosoftAuth.EnsureAccountAllowed(store.Config.Accounts, account);
        ct.ThrowIfCancellationRequested();
        progress?.Report((97, "Back up game options"));
        try
        {
            optionsSnapshot = await Task.Run(() => OptionsBackups.BeforeLaunch(optionsInstance, ct), ct);
            ct.ThrowIfCancellationRequested();
            progress?.Report((98, "Starting game process"));
            if (!process.Start())
                throw new Exception(Localize("Failed to start the game process."));
            nativeDirectory.Started();
            if (optionsSnapshot != null)
            {
                OptionsBackups.Attach(optionsInstance, optionsSnapshot.Id, process);
                optionsLaunches.Add(process, new OptionsLaunch(optionsInstance, optionsSnapshot.Id));
                process.Exited += async (_, _) =>
                {
                    try { await CompleteOptionsLaunch(process); }
                    catch (Exception ex) { Log?.Invoke("Could not finalize options backup: " + ex.Message); }
                };
                if (process.HasExited) await CompleteOptionsLaunch(process);
            }
            ApplyPlayerPriority(process, store.Config.Settings.PlayerPriority);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(true);
            }
            catch (InvalidOperationException) { }
            finally
            {
                process.Dispose();
            }
            throw;
        }
        return process;
    }

    /// <summary>
    /// 把用户配置的进程优先级应用到已启动的游戏进程；异常时忽略，不阻断启动。
    /// </summary>
    /// <summary>
    /// Applies the user-configured process priority to the launched game
    /// process; exceptions are ignored and do not block the launch.
    /// </summary>
    /// <param name="process">游戏进程。/ The game process.</param>
    /// <param name="setting">优先级设置。/ The priority setting.</param>
    static void ApplyPlayerPriority(Process process, string setting)
    {
        ProcessPriorityClass priority;
        switch (setting)
        {
            case "realtime":
                priority = ProcessPriorityClass.RealTime;
                break;
            case "high":
                priority = ProcessPriorityClass.High;
                break;
            case "above":
                priority = ProcessPriorityClass.AboveNormal;
                break;
            case "below":
                priority = ProcessPriorityClass.BelowNormal;
                break;
            case "idle":
                priority = ProcessPriorityClass.Idle;
                break;
            default:
                priority = ProcessPriorityClass.Normal;
                break;
        }
        try
        {
            process.PriorityClass = priority;
        }
        catch (System.ComponentModel.Win32Exception) { }
        catch (InvalidOperationException) { }
    }

    static string RedactCommandArgument(string value, string secret)
    {
        if (secret.Length > 8)
            value = value.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
        return
            value.Contains("accessToken", StringComparison.OrdinalIgnoreCase)
            || value.Length > 40 && value.All(c => char.IsLetterOrDigit(c) || c is '-' or '_')
            ? "[REDACTED]"
            : value;
    }

    /// <summary>
    /// 兼容新版 arguments 和旧版 minecraftArguments；未知占位符直接报错，避免传给游戏。
    /// </summary>
    /// <summary>
    /// Compatible with both the new arguments format and the legacy
    /// minecraftArguments; unknown placeholders throw an error to avoid
    /// passing them to the game.
    /// </summary>
    /// <param name="version">版本档案 JSON。/ The version profile JSON.</param>
    /// <param name="storage">存储目录。/ The storage directory.</param>
    /// <param name="game">游戏目录。/ The game directory.</param>
    /// <param name="natives">本地库目录。/ The natives directory.</param>
    /// <param name="classpath">类路径列表。/ The classpath list.</param>
    /// <param name="account">游戏账户。/ The game account.</param>
    /// <param name="credentials">认证凭据。/ The authentication credentials.</param>
    /// <param name="settings">启动器设置。/ Launcher settings.</param>
    /// <param name="clientId">Microsoft 客户端 ID。/ The Microsoft client ID.</param>
    /// <param name="clientJar">客户端 JAR 路径。/ The client JAR path.</param>
    /// <param name="authenticationArguments">外部认证参数。/ The external authentication arguments.</param>
    /// <returns>完整的启动参数列表。/ The complete launch argument list.</returns>
    public static List<string> BuildArguments(
        JsonNode version,
        string storage,
        string game,
        string natives,
        List<string> classpath,
        Account account,
        JsonNode credentials,
        Settings settings,
        string? clientId = null,
        string? clientJar = null,
        IReadOnlyList<string>? authenticationArguments = null
    )
    {
        // Flattened profiles may repeat libraries; NeoForge's union filesystem rejects duplicate paths.
        classpath = classpath.Select(Path.GetFullPath).Distinct(JavaManager.PathComparer).ToList();
        var values = new Dictionary<string, string>
        {
            ["natives_directory"] = natives,
            ["launcher_name"] = "CMCLauncher",
            ["launcher_version"] = LauncherUpdates.CurrentVersion,
            ["classpath"] = string.Join(Path.PathSeparator, classpath),
            ["classpath_separator"] = Path.PathSeparator.ToString(),
            ["library_directory"] = Path.Combine(storage, "libraries"),
            ["auth_player_name"] = account.Name,
            ["auth_uuid"] = account.Uuid.Replace("-", ""),
            ["auth_access_token"] = credentials.S("accessToken", "0"),
            ["auth_session"] = credentials.S("accessToken", "0"),
            ["game_directory"] = game,
            ["version_name"] = version.S("id"),
            ["version_type"] = version.S("type", "release"),
            ["assets_root"] = Path.Combine(storage, "assets"),
            ["game_assets"] = Path.Combine(
                storage,
                "assets",
                "virtual",
                version["assetIndex"].S("id", "legacy")
            ),
            ["assets_index_name"] = version["assetIndex"].S("id", version.S("assets")),
            ["user_type"] =
                account.Type == "microsoft" ? "msa"
                : account.Type == "yggdrasil" ? "mojang"
                : "legacy",
            ["user_properties"] = "{}",
            ["clientid"] = clientId ?? settings.MicrosoftClientId,
            ["auth_xuid"] = credentials.S("xuid"),
            ["resolution_width"] = "1280",
            ["resolution_height"] = "720",
        };
        string Substitute(string text) =>
            Regex.Replace(
                text,
                @"\$\{([^}]+)\}",
                m =>
                    values.TryGetValue(m.Groups[1].Value, out var value)
                        ? value
                        : throw new Exception("不支持的启动参数：" + m.Value)
            );
        List<string> Flatten(JsonNode? args) =>
            args.Items()
                .SelectMany(a =>
                    a is JsonValue ? new[] { a.ToString() }
                    : Allowed(a["rules"])
                        ? a["value"] is JsonArray array ? array.Select(x => x!.ToString())
                            : new[] { a.S("value") }
                    : []
                )
                .Select(Substitute)
                .ToList();
        var result = new List<string> { "-Xms512M", $"-Xmx{GameMemory.Resolve(settings)}M" };
        foreach (var token in SplitJvmArgs(settings.CustomJvmArgs))
            result.Add(token);
        var jvm = Flatten(version["arguments"]?["jvm"]);
        for (var i = 0; i + 1 < jvm.Count; i++)
            if (jvm[i] is "-p" or "--module-path")
                jvm[i + 1] = string.Join(
                    Path.PathSeparator,
                    jvm[i + 1]
                        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                        .Distinct(JavaManager.PathComparer)
                );
        if (!jvm.Any(a => a.StartsWith("-Djava.library.path=", StringComparison.Ordinal)))
            jvm.Add("-Djava.library.path=" + natives);
        // Legacy LWJGL 3 profiles extract classifier archives outside the classpath.
        // Point LWJGL at those files directly, even when the profile sets java.library.path.
        const string lwjglLibraryPath = "-Dorg.lwjgl.librarypath";
        if (
            !result.Concat(jvm).Any(a =>
                a == lwjglLibraryPath || a.StartsWith(lwjglLibraryPath + "=", StringComparison.Ordinal)
            )
            && EffectiveLibraries(version).Any(lib =>
                lib.S("name").StartsWith("org.lwjgl:lwjgl:", StringComparison.Ordinal)
                && NativeArchive(lib) != null
            )
        )
            jvm.Add(lwjglLibraryPath + "=" + natives);
        if (
            !jvm.Any(a =>
                a is "-cp" or "-classpath" or "--class-path"
                || a.StartsWith("--class-path=", StringComparison.Ordinal)
                || a.StartsWith("-Djava.class.path=", StringComparison.Ordinal)
            )
        )
            jvm.AddRange(["-cp", values["classpath"]]);
        // Forge's module scanner must ignore the actual vanilla JAR, even when
        // the instance/profile has a different display name.
        if (clientJar != null && IdentifyLoader(version)?.Loader is "forge" or "neoforge")
        {
            var clientFile = Path.GetFileName(clientJar);
            for (var i = 0; i < jvm.Count; i++)
                jvm[i] = IgnoreClientJar(jvm[i], clientFile);
        }
        // GLFW requires Cocoa's first thread. Some imported/modded profiles omit Mojang's JVM section.
        // Do not force this on LWJGL 2/AWT profiles or add a second copy of an existing option.
        if (
            MinecraftPlatform.OsName == "osx"
            && EffectiveLibraries(version)
                .Any(lib =>
                    lib.S("name").StartsWith("org.lwjgl:lwjgl-glfw:", StringComparison.Ordinal)
                )
            && !result.Concat(jvm).Contains("-XstartOnFirstThread", StringComparer.Ordinal)
        )
            result.Add("-XstartOnFirstThread");
        result.AddRange(jvm);
        if (version["logging"]?["client"] is JsonNode log)
            result.Add(
                log.S("argument")
                    .Replace(
                        "${path}",
                        Store.SafePath(storage, "assets/log_configs/" + log["file"].S("id"))
                    )
            );
        var mainClass = version.S("mainClass");
        if (mainClass.Length == 0)
            throw new InvalidDataException("The game profile is missing its main class.");
        if (authenticationArguments != null)
            result.AddRange(authenticationArguments);
        result.Add(mainClass);
        var gameArgs = Flatten(version["arguments"]?["game"]);
        result.AddRange(
            gameArgs.Count > 0
                ? gameArgs
                : Regex
                    .Split(version.S("minecraftArguments"), @"\s+")
                    .Where(x => x.Length > 0)
                    .Select(Substitute)
        );
        return result;
    }

    /// <summary>
    /// 把用户输入的自定义 JVM 参数按空白拆分，尊重引号包裹的含空格项。
    /// </summary>
    /// <summary>
    /// Splits user-input custom JVM arguments by whitespace, respecting
    /// quote-wrapped items containing spaces.
    /// </summary>
    /// <param name="input">原始参数字符串。/ The raw argument string.</param>
    /// <returns>拆分后的参数列表。/ The split argument list.</returns>
    public static List<string> SplitJvmArgs(string input)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        char quote = '\0';
        foreach (var c in input)
        {
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                else
                    current.Append(c);
                continue;
            }
            if (c is '"' or '\'')
            {
                quote = c;
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0)
            tokens.Add(current.ToString());
        return tokens;
    }

    /// <summary>
    /// 运行 java -version 并解析主版本号。
    /// </summary>
    /// <summary>
    /// Runs java -version and parses the major version number.
    /// </summary>
    /// <param name="executable">Java 可执行文件路径。/ The Java executable path.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>Java 主版本号。/ The Java major version number.</returns>
    public static async Task<int> InspectJava(string executable, CancellationToken ct)
    {
        var start = new ProcessStartInfo(executable, "-version")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        // This helper has no instance logger; callers record the surrounding action.
        using var p =
            Process.Start(CMCLauncher.Platform.PlatformCommand.SystemEnvironment(start))
            ?? throw new Exception("无法启动 Java");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var stderr = p.StandardError.ReadToEndAsync(timeout.Token);
        var stdout = p.StandardOutput.ReadToEndAsync(timeout.Token);
        try
        {
            await p.WaitForExitAsync(timeout.Token);
        }
        catch
        {
            if (!p.HasExited)
                p.Kill();
            throw;
        }
        var match = Regex.Match(await stderr + await stdout, "version\\s+\"(\\d+)(?:\\.(\\d+))?");
        if (!match.Success || p.ExitCode != 0)
            throw new Exception("无法识别 Java 版本");
        return int.Parse(
            match.Groups[1].Value == "1" ? match.Groups[2].Value : match.Groups[1].Value
        );
    }

    public void Dispose() => http.Dispose();
}
