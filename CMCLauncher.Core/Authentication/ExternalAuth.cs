// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 外部（Yggdrasil / authlib-injector）认证客户端：负责与第三方认证服务器
// 通信，完成账号登录、令牌刷新，以及生成启动时注入 authlib-injector 的
// JVM 参数。Yggdrasil 凭据从不与 Microsoft 登录共享传输通道或令牌。
//
// External (Yggdrasil / authlib-injector) authentication client: communicates
// with third-party authentication servers to perform account login, token
// refresh, and to generate the JVM arguments that inject authlib-injector at
// launch. Yggdrasil credentials never share a transport channel or token with
// Microsoft login.
// ============================================================================

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace CMCLauncher;

/// <summary>
/// 外部（Yggdrasil）认证的玩家档案：UUID 与显示名称。
/// </summary>
/// <summary>
/// Player profile for external (Yggdrasil) authentication: UUID and display name.
/// </summary>
/// <param name="Id">玩家 UUID（无连字符的十六进制字符串）。/ Player UUID (hyphen-less hex string).</param>
/// <param name="Name">玩家显示名称。/ Player display name.</param>
public sealed record ExternalProfile(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// Yggdrasil 凭据从不与 Microsoft 登录共享传输通道或令牌。
/// 仅持久化令牌，使用与 Microsoft 账号相同的 Windows 凭据库。
/// </summary>
/// <summary>
/// Yggdrasil credentials never share a transport channel or token with
/// Microsoft login. Only the token is persisted, using the same Windows
/// credential store as Microsoft accounts.
/// </summary>
public sealed class ExternalAuth : IDisposable
{
    readonly HttpClient http;
    static readonly SemaphoreSlim injectorLock = new(1, 1);
    const string InjectorApi = "https://authlib-injector.yushi.moe/artifact/latest.json";

    /// <summary>
    /// 创建外部认证客户端，使用给定设置构建 HTTP 处理器（支持代理）。
    /// </summary>
    /// <summary>
    /// Creates an external authentication client, building the HTTP handler
    /// from the given settings (proxy support included).
    /// </summary>
    /// <param name="settings">启动器设置（用于代理等）。/ Launcher settings (for proxy, etc.).</param>
    /// <param name="handler">可选的自定义 HTTP 处理器（测试用）。/ Optional custom HTTP handler (for testing).</param>
    public ExternalAuth(Settings settings, HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? Transport(settings))
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "CMCLauncher/" + LauncherUpdates.CurrentVersion
        );
    }

    // 创建 HTTP 处理器：禁用自动重定向与 Cookie，支持用户配置的代理。
    static HttpClientHandler Transport(Settings settings)
    {
        var proxy = NetworkProxy.Create(settings);
        return new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            Proxy = proxy,
            UseProxy = proxy != null,
        };
    }

    /// <summary>
    /// 解析并校验认证服务器地址：
    /// 支持 authlib-injector:yggdrasil-server: 前缀、自动补全 https://，
    /// 仅允许 HTTPS 且不含凭据/查询/片段。
    /// </summary>
    /// <summary>
    /// Parses and validates an authentication server address:
    /// supports the authlib-injector:yggdrasil-server: prefix, auto-completes
    /// https://, and only allows HTTPS without credentials/query/fragment.
    /// </summary>
    /// <param name="input">用户输入的服务器地址。/ The server address entered by the user.</param>
    /// <returns>规范化后的服务器 Uri（以 / 结尾）。/ The normalized server Uri (ending with /).</returns>
    public static Uri ServerUri(string input)
    {
        input = input.Trim();
        const string prefix = "authlib-injector:yggdrasil-server:";
        if (input.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            input = Uri.UnescapeDataString(input[prefix.Length..]);
        if (!input.Contains("://", StringComparison.Ordinal))
            input = "https://" + input;
        if (
            !Uri.TryCreate(input, UriKind.Absolute, out var uri)
            || uri.Scheme != "https"
            || uri.UserInfo.Length != 0
            || uri.Query.Length != 0
            || uri.Fragment.Length != 0
            || input.Any(char.IsControl)
        )
            throw new InvalidOperationException(
                "Enter an HTTPS authentication server URL without credentials, query, or fragment."
            );
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    // 从 JSON 节点解析玩家档案，校验 UUID 格式与名称长度。
    static ExternalProfile Profile(JsonNode? node)
    {
        if (!Guid.TryParse(node.S("id"), out var id) || node.S("name").Length is < 1 or > 64)
            throw new InvalidDataException(
                "The authentication server returned an invalid player profile."
            );
        return new(id.ToString("N"), node.S("name"));
    }

    // 读取响应体，限制声明长度与流式大小均不超过 1MB。
    async Task<string> ReadBody(HttpResponseMessage response, CancellationToken ct)
    {
        // 同时限制声明长度与流式读取大小；元数据稍后传递给 Java。
        if (response.Content.Headers.ContentLength > 1024 * 1024)
            throw new InvalidDataException("The authentication response is too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (output.Length + count > 1024 * 1024)
                throw new InvalidDataException("The authentication response is too large.");
            output.Write(buffer, 0, count);
        }
        return Encoding.UTF8.GetString(output.ToArray());
    }

    // 仅使用 GET 解析重定向与 API 位置指示。密码/令牌 POST 请求
    // 从不跟随重定向，因此服务器无法将凭据转发到其他主机。
    async Task<(Uri Server, string Metadata)> Discover(string input, CancellationToken ct)
    {
        var uri = ServerUri(input);
        for (var hops = 0; hops < 6; hops++)
        {
            using var response = await http.GetAsync(
                uri,
                HttpCompletionOption.ResponseHeadersRead,
                ct
            );
            if (
                (int)response.StatusCode is >= 300 and < 400
                && response.Headers.Location is { } location
            )
            {
                uri = ServerUri(new Uri(uri, location).AbsoluteUri);
                continue;
            }
            EnsureSuccess(response);
            if (response.Headers.TryGetValues("X-Authlib-Injector-API-Location", out var values))
            {
                var indicated = ServerUri(new Uri(uri, values.First()).AbsoluteUri);
                if (indicated != uri)
                {
                    uri = indicated;
                    continue;
                }
            }
            var metadata = await ReadBody(response, ct);
            if (
                JsonNode.Parse(metadata) is not JsonObject obj
                || obj.S("signaturePublickey").Length == 0
            )
                throw new InvalidDataException(
                    "The URL did not return authlib-injector server metadata."
                );
            return (uri, metadata);
        }
        throw new InvalidOperationException("Too many authentication server redirects.");
    }

    // 校验 HTTP 状态码，非 2xx 时抛出异常（不携带响应体以防凭据泄露）。
    static void EnsureSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            // 不携带响应体：某些提供商会在错误中回显凭据。
            throw new InvalidOperationException(
                $"External authentication failed (HTTP {(int)response.StatusCode}). Check your server, credentials, or sign in again."
            );
    }

    // 向认证服务器的 authserver/{action} 端点发送 POST 请求并解析 JSON 响应。
    async Task<JsonNode> Post(Uri server, string action, JsonObject body, CancellationToken ct)
    {
        using var content = new StringContent(
            body.ToJsonString(),
            Encoding.UTF8,
            "application/json"
        );
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(server, "authserver/" + action)
        )
        {
            Content = content,
        };
        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            ct
        );
        EnsureSuccess(response);
        return JsonNode.Parse(await ReadBody(response, ct))
            ?? throw new InvalidDataException("The authentication response is empty.");
    }

    // 从认证响应构建 Account 对象：
    // 校验 accessToken、clientToken 与预期档案一致，凭据经 CredentialVault 加密存储。
    static Account AccountFrom(
        Uri server,
        string login,
        JsonNode response,
        string expectedClient,
        ExternalProfile? expected = null
    )
    {
        var profile = Profile(response["selectedProfile"]);
        if (
            response.S("accessToken").Length == 0
            || response.S("clientToken") != expectedClient
            || expected != null && profile.Id != expected.Id
        )
            throw new InvalidDataException(
                "The authentication server returned a different session or profile."
            );
        return new Account
        {
            Type = "yggdrasil",
            Name = profile.Name,
            Uuid = profile.Id,
            AuthServer = server.AbsoluteUri,
            LoginName = login,
            Secret = CredentialVault.Protect(
                new JsonObject
                {
                    ["accessToken"] = response.S("accessToken"),
                    ["clientToken"] = expectedClient,
                }
            ),
        };
    }

    /// <summary>
    /// 外部账号登录流程：
    /// 发现服务器 → authenticate → 多档案时由用户选择 → refresh 获取最终令牌。
    /// </summary>
    /// <summary>
    /// External account login flow:
    /// discover server → authenticate → user selects when multiple profiles →
    /// refresh to obtain the final token.
    /// </summary>
    /// <param name="accounts">现有账号列表（用于校验外部登录是否被允许）。/ Existing accounts (to check if external login is allowed).</param>
    /// <param name="server">认证服务器地址。/ Authentication server address.</param>
    /// <param name="login">登录名。/ Login name.</param>
    /// <param name="password">密码。/ Password.</param>
    /// <param name="selectProfile">多档案时的用户选择回调。/ User selection callback when multiple profiles exist.</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <returns>登录成功后的 Account 对象。/ The Account object after successful login.</returns>
    public async Task<Account> Login(
        IEnumerable<Account> accounts,
        string server,
        string login,
        string password,
        Func<IReadOnlyList<ExternalProfile>, Task<ExternalProfile?>> selectProfile,
        CancellationToken ct
    )
    {
        MicrosoftAuth.EnsureExternalAllowed(accounts);
        if (string.IsNullOrWhiteSpace(login) || password.Length == 0)
            throw new InvalidOperationException("Enter your external account and password.");
        var discovered = await Discover(server, ct);
        var client = Guid.NewGuid().ToString("N");
        var response = await Post(
            discovered.Server,
            "authenticate",
            new JsonObject
            {
                ["agent"] = new JsonObject { ["name"] = "Minecraft", ["version"] = 1 },
                ["username"] = login.Trim(),
                ["password"] = password,
                ["clientToken"] = client,
                ["requestUser"] = true,
            },
            ct
        );
        ExternalProfile? selected = null;
        if (response["selectedProfile"] == null)
        {
            var profiles = response["availableProfiles"].Items().Select(Profile).ToArray();
            if (profiles.Length == 0)
                throw new InvalidOperationException(
                    "This external account has no player profiles."
                );
            selected = profiles.Length == 1 ? profiles[0] : await selectProfile(profiles);
            if (selected == null)
                throw new OperationCanceledException(ct);
            if (!profiles.Contains(selected))
                throw new InvalidOperationException("Select a profile belonging to this account.");
            if (response.S("accessToken").Length == 0 || response.S("clientToken") != client)
                throw new InvalidDataException(
                    "The authentication server returned an invalid session."
                );
            response = await Post(
                discovered.Server,
                "refresh",
                new JsonObject
                {
                    ["accessToken"] = response.S("accessToken"),
                    ["clientToken"] = client,
                    ["requestUser"] = true,
                    ["selectedProfile"] = new JsonObject
                    {
                        ["id"] = selected.Id,
                        ["name"] = selected.Name,
                    },
                },
                ct
            );
        }
        MicrosoftAuth.EnsureExternalAllowed(accounts);
        return AccountFrom(discovered.Server, login.Trim(), response, client, selected);
    }

    /// <summary>
    /// 刷新外部账号令牌：
    /// 先 validate 验证当前令牌，失败（401/403）时通过 refresh 获取新令牌。
    /// </summary>
    /// <summary>
    /// Refreshes an external account token:
    /// first validates the current token; on failure (401/403) obtains a new
    /// token via refresh.
    /// </summary>
    /// <param name="accounts">现有账号列表（用于校验外部登录是否被允许）。/ Existing accounts (to check if external login is allowed).</param>
    /// <param name="account">要刷新的账号。/ The account to refresh.</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <returns>刷新后的 Account 对象。/ The refreshed Account object.</returns>
    public async Task<Account> Refresh(
        IEnumerable<Account> accounts,
        Account account,
        CancellationToken ct
    )
    {
        MicrosoftAuth.EnsureExternalAllowed(accounts);
        var server = ServerUri(account.AuthServer);
        var credentials = CredentialVault.Read(account);
        var client = credentials.S("clientToken");
        if (
            account.Type != "yggdrasil"
            || credentials.S("accessToken").Length == 0
            || client.Length == 0
        )
            throw new InvalidOperationException("Sign in to this external account again.");
        var body = new JsonObject
        {
            ["accessToken"] = credentials.S("accessToken"),
            ["clientToken"] = client,
        };
        using var content = new StringContent(
            body.ToJsonString(),
            Encoding.UTF8,
            "application/json"
        );
        using var validation = await http.PostAsync(
            new Uri(server, "authserver/validate"),
            content,
            ct
        );
        if (validation.IsSuccessStatusCode)
            return account;
        // 传输错误与重定向不得静默轮换一个本有效的令牌。
        if (validation.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized))
            EnsureSuccess(validation);
        body["requestUser"] = true;
        var response = await Post(server, "refresh", body, ct);
        return AccountFrom(
            server,
            account.LoginName,
            response,
            client,
            new(account.Uuid, account.Name)
        );
    }

    /// <summary>
    /// 生成启动时注入 authlib-injector 的 JVM 参数：
    /// -javaagent 指向本地 jar，prefetched 携带服务器元数据的 Base64。
    /// </summary>
    /// <summary>
    /// Generates the JVM arguments to inject authlib-injector at launch:
    /// -javaagent points to the local jar, prefetched carries the Base64 of the
    /// server metadata.
    /// </summary>
    /// <param name="account">要启动的账号。/ The account to launch.</param>
    /// <param name="cacheRoot">缓存根目录。/ Cache root directory.</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <returns>要追加到 JVM 的参数列表。/ The list of arguments to append to the JVM.</returns>
    public async Task<IReadOnlyList<string>> LaunchArguments(
        Account account,
        string cacheRoot,
        CancellationToken ct
    )
    {
        var metadata = await Discover(account.AuthServer, ct);
        // 已保存的账号始终绑定其原始服务器，即使后续发现结果发生变化。
        if (metadata.Server != ServerUri(account.AuthServer))
            throw new InvalidOperationException(
                "The authentication server address changed. Sign in again."
            );
        var jar = await Injector(cacheRoot, ct);
        return
        [
            "-javaagent:" + jar + "=" + metadata.Server.AbsoluteUri,
            "-Dauthlibinjector.yggdrasil.prefetched="
                + Convert.ToBase64String(Encoding.UTF8.GetBytes(metadata.Metadata)),
        ];
    }

    // 下载并缓存 authlib-injector jar：
    // 从官方 API 获取清单，校验 SHA256 与下载域名，
    // 本地缓存命中时跳过下载，下载过程使用临时文件 + 原子移动。
    async Task<string> Injector(string root, CancellationToken ct)
    {
        using var manifestResponse = await http.GetAsync(InjectorApi, ct);
        EnsureSuccess(manifestResponse);
        var manifest = JsonNode.Parse(await ReadBody(manifestResponse, ct));
        var hash = manifest?["checksums"].S("sha256").ToLowerInvariant() ?? "";
        if (
            hash.Length != 64
            || !hash.All(Uri.IsHexDigit)
            || !Uri.TryCreate(manifest.S("download_url"), UriKind.Absolute, out var uri)
            || uri.Scheme != "https"
            || uri.Host != "authlib-injector.yushi.moe"
            || uri.UserInfo.Length != 0
        )
            throw new InvalidDataException("Invalid authlib-injector download metadata.");
        var path = Store.SafePath(root, "authlib-injector/" + hash + ".jar");
        await injectorLock.WaitAsync(ct);
        try
        {
            if (
                File.Exists(path)
                && new FileInfo(path).Length <= 16 * 1024 * 1024
                && await MatchesInjectorHash(path, hash, ct)
            )
                return path;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                using var response = await http.GetAsync(
                    uri,
                    HttpCompletionOption.ResponseHeadersRead,
                    ct
                );
                EnsureSuccess(response);
                await using (var input = await response.Content.ReadAsStreamAsync(ct))
                await using (var output = File.Create(temp))
                {
                    var buffer = new byte[81920];
                    int count;
                    while ((count = await input.ReadAsync(buffer, ct)) > 0)
                    {
                        if (output.Length + count > 16 * 1024 * 1024)
                            throw new InvalidDataException(
                                "authlib-injector exceeds the size limit."
                            );
                        await output.WriteAsync(buffer.AsMemory(0, count), ct);
                    }
                }
                if (!await MatchesInjectorHash(temp, hash, ct))
                    throw new InvalidDataException(
                        "authlib-injector checksum verification failed."
                    );
                ct.ThrowIfCancellationRequested();
                File.Move(temp, path, true);
                return path;
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }
        finally
        {
            injectorLock.Release();
        }
    }

    // 流式校验已有和新下载的 JAR，避免把整个文件载入内存。
    // Stream both cached and newly downloaded JARs through SHA-256 to avoid a whole-file allocation.
    static async Task<bool> MatchesInjectorHash(string path, string hash, CancellationToken ct)
    {
        using var input = File.OpenRead(path);
        var digest = await StreamHash.ComputeAsync(SHA256.Create(), input, ct);
        return Convert.ToHexString(digest).Equals(hash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 释放底层 HttpClient 资源。
    /// </summary>
    /// <summary>
    /// Disposes the underlying HttpClient resources.
    /// </summary>
    public void Dispose() => http.Dispose();
}
