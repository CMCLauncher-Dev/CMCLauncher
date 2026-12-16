// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// CurseForge API 客户端：提供类型化的 Mod 搜索、项目/文件元数据查询、
// 文件下载访问判定与带 API 密钥的认证下载。
// 不复用 LauncherCore.Http：此服务需要直连，且不能随重定向泄露 x-api-key。
//
// CurseForge API client: provides typed Mod search, project/file metadata
// queries, file download access decisions, and authenticated downloads with
// an API key. Does not reuse LauncherCore.Http: this service requires a
// direct connection and must not leak x-api-key via redirects.
// ============================================================================

using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace CMCLauncher;

/// <summary>
/// CurseForge 类型化查询接口，独立于社区浏览入口可用。
/// </summary>
/// <summary>
/// Typed CurseForge query interface, available independently of the
/// community browsing entry point.
/// </summary>
public interface ICurseForgeClient
{
    bool IsEnabled { get; }
    Task<CurseForgePage<CurseForgeProject>> SearchAsync(
        string query,
        int index = 0,
        int pageSize = 20,
        CancellationToken ct = default
    );
    Task<CurseForgeProject> GetProjectAsync(int projectId, CancellationToken ct = default);
    Task<CurseForgePage<CurseForgeFile>> GetFilesAsync(
        int projectId,
        int index = 0,
        int pageSize = 20,
        CancellationToken ct = default
    );
    Task<CurseForgeFile> GetFileAsync(int projectId, int fileId, CancellationToken ct = default);
    Task<CurseForgeFileAccess> GetFileAccessAsync(
        int projectId,
        int fileId,
        CancellationToken ct = default
    );
}

/// <summary>
/// CurseForge 作者信息。
/// </summary>
/// <summary>
/// CurseForge author information.
/// </summary>
public sealed record CurseForgeAuthor(int Id, string Name, string Url);

/// <summary>
/// CurseForge 项目链接。
/// </summary>
/// <summary>
/// CurseForge project links.
/// </summary>
public sealed record CurseForgeLinks(string? WebsiteUrl);

/// <summary>
/// CurseForge 项目（Mod）元数据。
/// </summary>
/// <summary>
/// CurseForge project (Mod) metadata.
/// </summary>
public sealed record CurseForgeProject(
    int Id,
    int GameId,
    string Name,
    string Summary,
    bool? AllowModDistribution,
    bool IsAvailable,
    CurseForgeLinks? Links,
    List<CurseForgeAuthor>? Authors
);

/// <summary>
/// CurseForge 文件哈希（值 + 算法编号）。
/// </summary>
/// <summary>
/// CurseForge file hash (value + algorithm number).
/// </summary>
public sealed record CurseForgeHash(string Value, int Algo);

/// <summary>
/// CurseForge 文件元数据。
/// </summary>
/// <summary>
/// CurseForge file metadata.
/// </summary>
public sealed record CurseForgeFile(
    int Id,
    int GameId,
    int ModId,
    string DisplayName,
    string FileName,
    bool IsAvailable,
    bool IsEarlyAccessContent,
    long FileLength,
    string? DownloadUrl,
    List<string>? GameVersions,
    List<CurseForgeHash>? Hashes
);

/// <summary>
/// 分页信息。
/// </summary>
/// <summary>
/// Pagination information.
/// </summary>
public sealed record CurseForgePagination(int Index, int PageSize, int ResultCount, int TotalCount);

/// <summary>
/// 分页结果页。
/// </summary>
/// <summary>
/// Paginated result page.
/// </summary>
public sealed record CurseForgePage<T>(List<T> Data, CurseForgePagination Pagination);

/// <summary>
/// 文件下载访问判定：是否允许、原因、下载 URI。
/// </summary>
/// <summary>
/// File download access decision: whether allowed, reason, download URI.
/// </summary>
public sealed record CurseForgeFileAccess(bool IsAllowed, string? Reason, Uri? DownloadUri);

/// <summary>
/// CurseForge API 异常，携带 HTTP 状态码与可选的重试时间。
/// </summary>
/// <summary>
/// CurseForge API exception, carrying the HTTP status code and an optional
/// retry time.
/// </summary>
public sealed class CurseForgeApiException(HttpStatusCode statusCode, TimeSpan? retryAfter)
    : Exception($"CurseForge API returned HTTP {(int)statusCode}.")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>
/// CurseForge API 客户端实现。
/// 不复用 LauncherCore.Http：此服务需要直连，且不能随重定向泄露 x-api-key。
/// </summary>
/// <summary>
/// CurseForge API client implementation.
/// Does not reuse LauncherCore.Http: this service requires a direct
/// connection and must not leak x-api-key via redirects.
/// </summary>
public sealed class CurseForgeClient : ICurseForgeClient, IDisposable
{
    /// <summary>
    /// Minecraft 在 CurseForge 中的固定游戏 ID。
    /// </summary>
    /// <summary>
    /// The fixed game ID for Minecraft on CurseForge.
    /// </summary>
    public const int MinecraftGameId = 432;
    static readonly Uri ApiRoot = new("https://api.curseforge.com/v1/");
    static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    readonly HttpClient http;
    // API 密钥提供器，每次请求时调用以获取最新密钥。
    // API key provider, invoked on each request to get the latest key.
    readonly Func<string?> apiKeyProvider;
    public bool IsEnabled { get; }

    /// <summary>
    /// 只有运营方完成应用审批及条款确认后，才能在受控运行环境中显式启用。
    /// 不从配置、环境变量或程序集自动读取密钥，也不把密钥加入共享默认请求头。
    /// </summary>
    /// <summary>
    /// Can only be explicitly enabled in a controlled runtime environment
    /// after the operator completes application approval and terms
    /// confirmation. Does not automatically read the key from configuration,
    /// environment variables, or assemblies, and does not add the key to
    /// shared default request headers.
    /// </summary>
    public CurseForgeClient(
        Func<string?>? apiKeyProvider = null,
        bool applicationAccessApproved = false
    )
        : this(apiKeyProvider ?? (() => null), applicationAccessApproved, CreateTransport()) { }

    internal CurseForgeClient(
        Func<string?> apiKeyProvider,
        bool applicationAccessApproved,
        HttpMessageHandler handler
    )
    {
        this.apiKeyProvider =
            apiKeyProvider ?? throw new ArgumentNullException(nameof(apiKeyProvider));
        IsEnabled = applicationAccessApproved;
        http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = 8 * 1024 * 1024,
        };
    }

    /// <summary>
    /// 创建专用 HTTP 传输：禁用代理、自动重定向与 Cookie，
    /// 防止 x-api-key 随重定向泄露到第三方主机。
    /// </summary>
    /// <summary>
    /// Creates a dedicated HTTP transport: disables proxy, auto-redirect, and
    /// cookies to prevent x-api-key from leaking to third-party hosts via
    /// redirects.
    /// </summary>
    internal static SocketsHttpHandler CreateTransport()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            MaxConnectionsPerServer = 4,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
            CertificatePolicy.Validate(certificate, chain, errors, false);
        return handler;
    }

    /// <summary>
    /// 按关键词搜索 Mod 项目。
    /// </summary>
    /// <summary>
    /// Searches Mod projects by keyword.
    /// </summary>
    public Task<CurseForgePage<CurseForgeProject>> SearchAsync(
        string query,
        int index = 0,
        int pageSize = 20,
        CancellationToken ct = default
    )
    {
        ValidatePage(index, pageSize);
        ArgumentNullException.ThrowIfNull(query);
        return GetAsync<CurseForgePage<CurseForgeProject>>(
            $"mods/search?gameId={MinecraftGameId}&searchFilter={Uri.EscapeDataString(query)}&index={index}&pageSize={pageSize}",
            ct
        );
    }

    /// <summary>
    /// 获取单个 Mod 项目元数据，校验返回的 ID 与游戏 ID 一致。
    /// </summary>
    /// <summary>
    /// Gets metadata for a single Mod project, validating that the returned
    /// ID and game ID match.
    /// </summary>
    public async Task<CurseForgeProject> GetProjectAsync(
        int projectId,
        CancellationToken ct = default
    )
    {
        if (projectId <= 0)
            throw new ArgumentOutOfRangeException(nameof(projectId), projectId, null);
        var project = (
            await GetAsync<DataResponse<CurseForgeProject>>($"mods/{projectId}", ct)
        ).Data;
        if (project == null || project.Id != projectId || project.GameId != MinecraftGameId)
            throw new InvalidDataException("CurseForge returned an unexpected project.");
        return project;
    }

    /// <summary>
    /// 分页获取 Mod 项目的文件列表。
    /// </summary>
    /// <summary>
    /// Gets the file list for a Mod project with pagination.
    /// </summary>
    public Task<CurseForgePage<CurseForgeFile>> GetFilesAsync(
        int projectId,
        int index = 0,
        int pageSize = 20,
        CancellationToken ct = default
    )
    {
        if (projectId <= 0)
            throw new ArgumentOutOfRangeException(nameof(projectId), projectId, null);
        ValidatePage(index, pageSize);
        return GetAsync<CurseForgePage<CurseForgeFile>>(
            $"mods/{projectId}/files?index={index}&pageSize={pageSize}",
            ct
        );
    }

    /// <summary>
    /// 获取单个文件元数据，校验返回的 ID、ModId 与游戏 ID 一致。
    /// </summary>
    /// <summary>
    /// Gets metadata for a single file, validating that the returned ID,
    /// ModId, and game ID match.
    /// </summary>
    public async Task<CurseForgeFile> GetFileAsync(
        int projectId,
        int fileId,
        CancellationToken ct = default
    )
    {
        if (projectId <= 0)
            throw new ArgumentOutOfRangeException(nameof(projectId), projectId, null);
        if (fileId <= 0)
            throw new ArgumentOutOfRangeException(nameof(fileId), fileId, null);
        var file = (
            await GetAsync<DataResponse<CurseForgeFile>>($"mods/{projectId}/files/{fileId}", ct)
        ).Data;
        if (
            file == null
            || file.Id != fileId
            || file.ModId != projectId
            || file.GameId != MinecraftGameId
        )
            throw new InvalidDataException("CurseForge returned an unexpected file.");
        return file;
    }

    /// <summary>
    /// 判定文件是否允许第三方分发下载：
    /// 依次检查项目可用性、分发许可、文件可用性与下载 URL 合法性。
    /// </summary>
    /// <summary>
    /// Determines whether a file allows third-party distribution download:
    /// checks project availability, distribution license, file availability,
    /// and download URL validity in sequence.
    /// </summary>
    public async Task<CurseForgeFileAccess> GetFileAccessAsync(
        int projectId,
        int fileId,
        CancellationToken ct = default
    )
    {
        if (fileId <= 0)
            throw new ArgumentOutOfRangeException(nameof(fileId), fileId, null);
        // 每次重新查询作者设置；没有明确许可时保守拒绝，不用旧元数据推断授权。
        // Re-queries author settings each time; conservatively denies without
        // explicit permission, does not infer authorization from stale
        // metadata.
        var project = await GetProjectAsync(projectId, ct);
        if (!project.IsAvailable || project.AllowModDistribution != true)
            return new(
                false,
                "Third-party distribution is not explicitly allowed for this project.",
                null
            );
        var file = await GetFileAsync(projectId, fileId, ct);
        if (!file.IsAvailable || file.IsEarlyAccessContent)
            return new(
                false,
                "This file is unavailable or requires early-access authorization.",
                null
            );
        // 不根据文件 ID 拼接 CDN 地址，也不尝试网页抓取或镜像。
        // Does not construct CDN URLs from file IDs, nor attempts web
        // scraping or mirroring.
        if (!Uri.TryCreate(file.DownloadUrl, UriKind.Absolute, out var uri))
            return new(false, "The official API did not provide a download URL.", null);
        if (
            uri.Scheme != "https"
            || !uri.IsDefaultPort
            || uri.Host != "edge.forgecdn.net"
            || uri.UserInfo.Length != 0
            || uri.Query.Length != 0
            || uri.Fragment.Length != 0
        )
            return new(false, "The download URL requires a separate transport review.", null);
        return new(true, null, uri);
    }

    /// <summary>
    /// 内部查询接口，返回原始 JSON 节点。
    /// </summary>
    /// <summary>
    /// Internal query interface, returns the raw JSON node.
    /// </summary>
    internal Task<System.Text.Json.Nodes.JsonNode> Query(string relative, CancellationToken ct) =>
        GetAsync<System.Text.Json.Nodes.JsonNode>(relative, ct);

    /// <summary>
    /// 允许的下载重定向主机：只能落在 CurseForge 自有 CDN 域内，
    /// 防止认证头或凭据被带到第三方主机。
    /// </summary>
    /// <summary>
    /// Allowed download redirect hosts: only CurseForge-owned CDN domains,
    /// preventing authentication headers or credentials from leaving to a
    /// third-party host.
    /// </summary>
    static bool IsTrustedDownloadHost(Uri uri) =>
        uri.IdnHost is "edge.forgecdn.net" or "media.forgecdn.net" or "mediafilez.forgecdn.net";

    /// <summary>
    /// 使用 API 密钥下载文件：校验 URL、大小与 SHA-1 哈希，
    /// 先写临时文件再原子替换，失败时清理临时文件。
    /// </summary>
    /// <summary>
    /// Downloads a file using the API key: validates URL, size, and SHA-1
    /// hash; writes to a temporary file first then atomically replaces;
    /// cleans up the temporary file on failure.
    /// </summary>
    internal async Task DownloadAuthenticated(
        Uri uri,
        string target,
        string hash,
        long size,
        CancellationToken ct,
        Action<long>? received = null
    )
    {
        if (
            uri.Scheme != "https"
            || !uri.IsDefaultPort
            || uri.Host != "edge.forgecdn.net"
            || uri.UserInfo.Length != 0
            || uri.Query.Length != 0
            || uri.Fragment.Length != 0
        )
            throw new InvalidDataException("Unsupported CurseForge download URL.");
        if (!IsEnabled)
            throw new InvalidOperationException("CurseForge is not enabled in this build.");
        var key = apiKeyProvider();
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl))
            throw new InvalidOperationException("An authorized CurseForge API key is required.");
        if (
            hash.Length != 40
            || !hash.All(Uri.IsHexDigit)
            || size <= 0
            || size > 1024L * 1024 * 1024
        )
            throw new InvalidDataException("CurseForge file has an invalid size or SHA-1 hash.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            // 手动跟随 CDN 重定向：edge.forgecdn.net 可能返回 3xx 跳到自家 CDN
            // 节点，每次都重新校验目标主机，且 x-api-key 只在 edge 主机转发，
            // 绝不把密钥带给第三方主机。
            // Manually follows CDN redirects: edge.forgecdn.net may answer
            // 3xx toward a sibling CDN; every hop is re-validated and the API
            // key is only forwarded on the edge host, never to a third party.
            var current = uri;
            for (var redirects = 0; ; redirects++)
            {
                if (
                    redirects > 0
                    && (
                        current.Scheme != Uri.UriSchemeHttps
                        || !current.IsDefaultPort
                        || current.UserInfo.Length != 0
                        || current.Fragment.Length != 0
                        || !IsTrustedDownloadHost(current)
                    )
                )
                    throw new InvalidDataException(
                        "Unsupported CurseForge download redirect."
                    );
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                if (current.IdnHost == "edge.forgecdn.net")
                    request.Headers.Add("x-api-key", key);
                using var response = await http.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    ct
                );
                if (
                    (int)response.StatusCode is >= 300 and < 400
                    && response.Headers.Location is { } location
                )
                {
                    if (redirects >= 5)
                        throw new CurseForgeApiException(
                            response.StatusCode,
                            response.Headers.RetryAfter?.Delta
                        );
                    current = new Uri(current, location);
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    throw new CurseForgeApiException(
                        response.StatusCode,
                        response.Headers.RetryAfter?.Delta
                    );
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                using var digest = System.Security.Cryptography.IncrementalHash.CreateHash(
                    System.Security.Cryptography.HashAlgorithmName.SHA1
                );
                await using (
                    var output = new FileStream(
                        temporary,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        131072,
                        true
                    )
                )
                {
                    var buffer = new byte[131072];
                    long total = 0;
                    int count;
                    while ((count = await source.ReadAsync(buffer, ct)) > 0)
                    {
                        total += count;
                        if (total > size)
                            throw new InvalidDataException(
                                "CurseForge file exceeds its declared size."
                            );
                        digest.AppendData(buffer, 0, count);
                        await output.WriteAsync(buffer.AsMemory(0, count), ct);
                        received?.Invoke(count);
                    }
                    if (
                        total != size
                        || !Convert
                            .ToHexString(digest.GetHashAndReset())
                            .Equals(hash, StringComparison.OrdinalIgnoreCase)
                    )
                        throw new InvalidDataException(
                            "CurseForge file failed integrity verification."
                        );
                }
                ct.ThrowIfCancellationRequested();
                File.Move(temporary, target, false);
                return;
            }
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    // 通用 GET 请求：附加 API 密钥与缓存控制头，
    // 失败时抛出 CurseForgeApiException（不回显服务端正文）。
    //
    // Generic GET request: attaches the API key and cache-control headers;
    // throws CurseForgeApiException on failure (does not echo the server
    // body).
    async Task<T> GetAsync<T>(string relative, CancellationToken ct)
    {
        if (!IsEnabled)
            throw new InvalidOperationException(
                "CurseForge integration is reserved and disabled until application access is approved."
            );
        ct.ThrowIfCancellationRequested();
        var key = apiKeyProvider();
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl))
            throw new InvalidOperationException("An authorized CurseForge API key is required.");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ApiRoot, relative));
        request.Headers.Add("x-api-key", key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.CacheControl = new CacheControlHeaderValue
        {
            NoCache = true,
            NoStore = true,
        };
        request.Headers.UserAgent.ParseAdd("CMCLauncher/" + LauncherUpdates.CurrentVersion);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            // 不回显服务端正文或响应头；其中可能夹带密钥。限流交给调用方处理，不自动重试。
            // Does not echo the server body or response headers; they may
            // contain the key. Rate limiting is left to the caller; no
            // automatic retry.
            var retry = response.Headers.RetryAfter;
            var delay =
                retry?.Delta
                ?? (retry?.Date is { } date ? date - DateTimeOffset.UtcNow : (TimeSpan?)null);
            throw new CurseForgeApiException(
                response.StatusCode,
                delay is { } value && value < TimeSpan.Zero ? TimeSpan.Zero : delay
            );
        }
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, ct)
                ?? throw new InvalidDataException("CurseForge returned an empty response.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("CurseForge returned invalid metadata.");
        }
    }

    // 校验分页参数：pageSize 1-50，index + pageSize <= 10000。
    // Validates pagination parameters: pageSize 1-50, index + pageSize <= 10000.
    static void ValidatePage(int index, int pageSize)
    {
        if (index < 0 || pageSize is < 1 or > 50 || index > 10000 - pageSize)
            throw new ArgumentOutOfRangeException(
                nameof(index),
                "Use pageSize 1-50 and index + pageSize <= 10000."
            );
    }

    sealed record DataResponse<T>(T Data);

    public void Dispose() => http.Dispose();
}