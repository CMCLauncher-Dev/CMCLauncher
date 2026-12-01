// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Microsoft OAuth 设备代码登录 — 流程：设备代码 → Xbox Live → XSTS → Minecraft 服务。
// 负责 Microsoft 账号的登录、令牌刷新、玩家档案验证，以及离线/外部账号的
// 可用性判断。
//
// Microsoft OAuth device code login — flow: device code → Xbox Live → XSTS →
// Minecraft services. Handles Microsoft account login, token refresh, player
// profile verification, and availability checks for offline/external accounts.
// ============================================================================

using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CMCLauncher;

/// <summary>
/// Microsoft OAuth 设备代码登录 — 流程：设备代码 → Xbox Live → XSTS → Minecraft 服务。
/// 负责 Microsoft 账号的登录、令牌刷新、玩家档案验证，以及离线/外部账号的
/// 可用性判断。
/// </summary>
/// <summary>
/// Microsoft OAuth device code login — flow: device code → Xbox Live → XSTS →
/// Minecraft services. Handles Microsoft account login, token refresh, player
/// profile verification, and availability checks for offline/external accounts.
/// </summary>
/// <param name="core">启动器核心服务（提供 HTTP 客户端等）。/ Launcher core service (provides HTTP client, etc.).</param>
public sealed class MicrosoftAuth(LauncherCore core)
{
    const string LoginBase = "https://login.microsoftonline.com/consumers/oauth2/v2.0/";

    /// <summary>
    /// 构建期输入不纳入源码管理；公开的 OAuth 标识符
    /// 内嵌于程序集中，并非客户端密钥。
    /// </summary>
    /// <summary>
    /// Build-time input not tracked in source control; the public OAuth
    /// identifier is embedded in the assembly and is not a client secret.
    /// </summary>
    public static string ConfiguredClientId
    {
        get
        {
            using var input =
                typeof(MicrosoftAuth).Assembly.GetManifestResourceStream(
                    "CMCLauncher.MicrosoftClient"
                ) ?? throw new Exception("此构建未配置 Microsoft 登录，请联系发行者");
            using var reader = new StreamReader(input, Encoding.UTF8);
            var clientId = JsonNode.Parse(reader.ReadToEnd())?.S("clientId");
            if (!Guid.TryParse(clientId, out _))
                throw new Exception("内置 Microsoft Client ID 无效");
            return clientId!;
        }
    }

    // OAuth POST 请求 — 自动识别 form/json 两种 Content-Type，处理 AuthException
    async Task<JsonNode> Post(
        string url,
        JsonNode payload,
        bool form,
        CancellationToken ct,
        bool polling = false
    )
    {
        using HttpContent content = form
            ? new FormUrlEncodedContent(
                payload
                    .AsObject()
                    .Select(p => new KeyValuePair<string, string>(p.Key, p.Value?.ToString() ?? ""))
            )
            : new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await core.Http.PostAsync(url, content, ct);
        if (polling && IsRetryableStatus((int)response.StatusCode))
            response.EnsureSuccessStatusCode();
        JsonObject? result = null;
        try
        {
            result = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) as JsonObject;
        }
        catch (JsonException)
        {
            // Gateway and proxy errors can return HTML, plain text, or an empty body.
        }
        if (!response.IsSuccessStatusCode)
        {
            var status = $"登录服务返回 HTTP {(int)response.StatusCode}";
            var xerr = result.S("XErr");
            var error = result.S(
                "error_description",
                result.S(
                    "errorMessage",
                    xerr.Length > 0 ? $"{status}（XErr {xerr}）" : status
                )
            );
            var stage = new Uri(url).Host switch
            {
                "user.auth.xboxlive.com" => "Xbox Live 登录",
                "xsts.auth.xboxlive.com" => "Xbox XSTS 授权",
                "api.minecraftservices.com" => "Minecraft 服务登录",
                _ => "Microsoft 授权",
            };
            var explanation = error.Contains(
                "Invalid app registration",
                StringComparison.OrdinalIgnoreCase
            )
                ? "\n浏览器完成授权不代表 Minecraft 登录完成。服务端拒绝了此应用注册，请由应用所有者检查应用配置和 Minecraft API 访问资格：https://aka.ms/AppRegInfo\n重新输入设备代码无法解决应用注册问题。"
                : "";
            throw new AuthException(result.S("error"), $"{stage}失败：{error}{explanation}");
        }
        return result ?? throw new AuthException(
            "invalid_response", $"登录服务返回无效响应（HTTP {(int)response.StatusCode}）");
    }

    /// <summary>
    /// 设备代码登录流程：
    /// 请求设备代码 → 展示给用户 → 轮询 token 端点等待浏览器授权 → 换取三层令牌。
    /// 轮询间隔遵循服务端 interval，slow_down 时递增，过期后抛出异常。
    /// </summary>
    /// <summary>
    /// Device code login flow:
    /// request device code → show to user → poll token endpoint waiting for
    /// browser authorization → exchange for three-layer tokens.
    /// Polling interval follows the server's interval, increments on slow_down,
    /// and throws an exception on expiry.
    /// </summary>
    /// <param name="clientId">OAuth 客户端 ID（将被替换为内置值）。/ OAuth client ID (will be replaced with built-in value).</param>
    /// <param name="showCode">展示设备代码和验证 URL 的回调。/ Callback to display device code and verification URL.</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <param name="status">状态更新回调。/ Status update callback.</param>
    /// <returns>登录成功后的 Account 对象。/ The Account object after successful login.</returns>
    public async Task<Account> Login(
        string clientId,
        Action<string, string> showCode,
        CancellationToken ct,
        Action<string>? status = null
    )
    {
        clientId = ConfiguredClientId;
        var code = await Post(
            LoginBase + "devicecode",
            new JsonObject
            {
                ["client_id"] = clientId,
                ["scope"] = "XboxLive.signin offline_access",
            },
            true,
            ct
        );
        var lifetime = TimeSpan.FromSeconds(
            Math.Clamp(code.Int("expires_in", 900), 0, int.MaxValue / 1000)
        );
        var issued = System.Diagnostics.Stopwatch.StartNew();
        showCode(code.S("user_code"), VerificationUrl(code));
        status?.Invoke("等待浏览器授权；完成后将继续验证 Xbox 和 Minecraft 账号…");
        var token = await PollDeviceToken(
            clientId,
            code.S("device_code"),
            TimeSpan.FromSeconds(Math.Clamp(code.Int("interval", 5), 5, int.MaxValue / 1000)),
            lifetime - issued.Elapsed,
            ct
        );
        return await Exchange(token, ct, status);
    }

    internal async Task<JsonNode> PollDeviceToken(
        string clientId,
        string deviceCode,
        TimeSpan interval,
        TimeSpan lifetime,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();
        if (lifetime <= TimeSpan.Zero)
            throw new TimeoutException("登录代码已过期");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        deadline.CancelAfter(lifetime);
        var payload = new JsonObject
        {
            ["client_id"] = clientId,
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["device_code"] = deviceCode,
        };
        try
        {
            while (true)
            {
                var remaining = lifetime - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero)
                    break;
                if (interval >= remaining)
                {
                    await Task.Delay(remaining, deadline.Token);
                    break;
                }
                await Task.Delay(interval, deadline.Token);
                if (elapsed.Elapsed >= lifetime)
                    break;
                try
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    var token = await Post(
                        LoginBase + "token",
                        payload,
                        true,
                        deadline.Token,
                        polling: true
                    );
                    deadline.Token.ThrowIfCancellationRequested();
                    if (
                        token["access_token"] is JsonValue accessToken
                        && accessToken.TryGetValue<string>(out var value)
                        && !string.IsNullOrWhiteSpace(value)
                    )
                        return token;
                }
                catch (AuthException e) when (e.Code == "authorization_pending") { }
                catch (AuthException e) when (e.Code == "slow_down")
                {
                    interval += TimeSpan.FromSeconds(5);
                }
                catch (Exception ex)
                    when (!deadline.IsCancellationRequested && IsPollingFailure(ex)) { }
            }
        }
        catch (OperationCanceledException)
            when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException("登录代码已过期");
        }
        ct.ThrowIfCancellationRequested();
        throw new TimeoutException("登录代码已过期");
    }

    static bool IsRetryableStatus(int status) => status is 408 or 429 or >= 500 and <= 599;

    static bool IsPollingFailure(Exception ex) =>
        ex switch
        {
            HttpRequestException request => request.StatusCode == null
                || IsRetryableStatus((int)request.StatusCode.Value),
            IOException or JsonException or OperationCanceledException => true,
            AuthException { Code: "invalid_response" } => true,
            _ => false,
        };

    /// <summary>
    /// 只向用户展示允许的 Microsoft 登录域名，设备码单独显示和复制。
    /// </summary>
    /// <summary>
    /// Only shows allowed Microsoft login domains to the user; the device code
    /// is displayed and copied separately.
    /// </summary>
    /// <param name="response">设备代码响应。/ Device code response.</param>
    /// <returns>验证 URL。/ Verification URL.</returns>
    public static string VerificationUrl(JsonNode response)
    {
        var basic = response.S("verification_uri");
        if (!IsVerificationUrl(basic))
            throw new Exception("Microsoft 返回的登录地址无效");
        return basic;
    }

    /// <summary>
    /// 校验登录地址是否为受信任的 Microsoft 域名（HTTPS、默认端口、无凭据）。
    /// </summary>
    /// <summary>
    /// Validates whether a login URL is a trusted Microsoft domain
    /// (HTTPS, default port, no credentials).
    /// </summary>
    /// <param name="value">要校验的 URL。/ The URL to validate.</param>
    /// <returns>是否为受信任的 Microsoft 域名。/ Whether it is a trusted Microsoft domain.</returns>
    public static bool IsVerificationUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == "https"
        && uri.IsDefaultPort
        && string.IsNullOrEmpty(uri.UserInfo)
        && uri.Host
            is "microsoft.com"
                or "www.microsoft.com"
                or "login.microsoftonline.com"
                or "login.live.com";

    /// <summary>
    /// 判断账号是否已通过 Minecraft Java Edition 正版验证：
    /// 优先检查显式验证标记，旧版凭据回退到 refreshToken + xuid 存在性检查。
    /// </summary>
    /// <summary>
    /// Determines whether an account has passed Minecraft Java Edition
    ///正版 verification: prefers the explicit verification flag, falls back to
    /// refreshToken + xuid presence check for legacy credentials.
    /// </summary>
    /// <param name="account">要检查的账号。/ The account to check.</param>
    /// <returns>是否已通过正版验证。/ Whether the account is verified.</returns>
    public static bool IsVerifiedMinecraftPlayer(Account account)
    {
        if (account.Type != "microsoft")
            return false;
        try
        {
            var credentials = CredentialVault.Read(account);
            if (credentials.S("source") == "pcl")
                return false;

            // 成功获取 /minecraft/profile 响应即为所有权校验。Xbox 刷新
            // 令牌与 XUID 声明是有用的账号数据，但二者并不保证出现在
            // 每个本有效的响应中。
            if (
                credentials is JsonObject obj
                && obj.TryGetPropertyValue("minecraftProfileVerified", out var verified)
            )
                return verified?.GetValue<bool>() == true;

            // 旧版 CMC 凭据早于显式的档案验证标记。
            return credentials.S("refreshToken").Length > 0 && credentials.S("xuid").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public const string OfflineLockedMessage =
        "请先通过 Microsoft 登录并验证 Minecraft Java Edition 正版档案，才能使用离线身份。";

    /// <summary>
    /// 使用系统区域信息，而非启动器所选的界面语言。
    /// </summary>
    /// <summary>
    /// Uses system regional information, not the launcher's selected UI language.
    /// </summary>
    /// <param name="zone">时区 ID。/ Time zone ID.</param>
    /// <param name="region">区域代码。/ Region code.</param>
    /// <param name="geoId">GeoID。/ GeoID.</param>
    /// <returns>是否为中国大陆环境。/ Whether it is a mainland China environment.</returns>
    public static bool IsMainlandEnvironment(string zone, string region, int geoId) =>
        zone is "Asia/Shanghai" or "Asia/Urumqi"
        || zone == "China Standard Time" && (region == "CN" || geoId == 45)
        || string.IsNullOrEmpty(zone) && (region == "CN" || geoId == 45);

    /// <summary>
    /// 根据系统时区、区域代码与 GeoID 判断是否为中国大陆环境。
    /// </summary>
    /// <summary>
    /// Determines whether the system is in a mainland China environment based
    /// on system time zone, region code, and GeoID.
    /// </summary>
    public static bool IsMainlandMachine
    {
        get
        {
            try
            {
                return IsMainlandEnvironment(
                    TimeZoneInfo.Local.Id,
                    System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName,
                    LauncherPlatform.Current.GeoId
                );
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 离线身份可用性：中国大陆环境或已有正版验证账号。
    /// </summary>
    /// <summary>
    /// Offline identity availability: mainland China environment or an existing
    /// verified account.
    /// </summary>
    /// <param name="accounts">现有账号列表。/ Existing accounts list.</param>
    /// <returns>是否可以使用离线身份。/ Whether offline identity can be used.</returns>
    public static bool CanUseOffline(IEnumerable<Account> accounts) =>
        IsMainlandMachine || accounts.Any(IsVerifiedMinecraftPlayer);

    /// <summary>
    /// 外部（Yggdrasil）账号可用性：与离线身份相同的门槛。
    /// </summary>
    /// <summary>
    /// External (Yggdrasil) account availability: same threshold as offline identity.
    /// </summary>
    /// <param name="accounts">现有账号列表。/ Existing accounts list.</param>
    /// <returns>是否可以使用外部账号。/ Whether external accounts can be used.</returns>
    public static bool CanUseExternal(IEnumerable<Account> accounts) =>
        IsMainlandMachine || accounts.Any(IsVerifiedMinecraftPlayer);

    public const string ExternalLockedMessage =
        "Sign in with Microsoft and verify ownership of Minecraft Java Edition before using external accounts.";

    /// <summary>
    /// 外部账号使用前置检查，不满足时抛出锁定提示。
    /// </summary>
    /// <summary>
    /// Pre-check for external account usage; throws a lock message if not met.
    /// </summary>
    /// <param name="accounts">现有账号列表。/ Existing accounts list.</param>
    public static void EnsureExternalAllowed(IEnumerable<Account> accounts)
    {
        if (!CanUseExternal(accounts))
            throw new InvalidOperationException(ExternalLockedMessage);
    }

    /// <summary>
    /// 判断指定账号是否可用：
    /// 正版验证账号始终可用；离线/外部账号需满足对应环境条件。
    /// </summary>
    /// <summary>
    /// Determines whether a specific account is usable:
    /// verified accounts are always available; offline/external accounts must
    /// meet the corresponding environment conditions.
    /// </summary>
    /// <param name="accounts">现有账号列表。/ Existing accounts list.</param>
    /// <param name="account">要检查的账号。/ The account to check.</param>
    /// <returns>是否可用。/ Whether the account is usable.</returns>
    public static bool CanUseAccount(IEnumerable<Account> accounts, Account account) =>
        IsVerifiedMinecraftPlayer(account)
        || account.Type == "offline" && CanUseOffline(accounts)
        || account.Type == "yggdrasil" && CanUseExternal(accounts);

    /// <summary>
    /// 账号使用前置检查，按类型抛出对应的锁定提示。
    /// </summary>
    /// <summary>
    /// Pre-check for account usage; throws the corresponding lock message by type.
    /// </summary>
    /// <param name="accounts">现有账号列表。/ Existing accounts list.</param>
    /// <param name="account">要检查的账号。/ The account to check.</param>
    public static void EnsureAccountAllowed(IEnumerable<Account> accounts, Account account)
    {
        if (!CanUseAccount(accounts, account))
            throw new Exception(
                account.Type == "yggdrasil" ? ExternalLockedMessage
                : account.Type == "offline" ? OfflineLockedMessage
                : "此账号尚未通过 Minecraft Java Edition 正版验证，请重新通过 Microsoft 登录。"
            );
    }

    /// <summary>
    /// 尚有一分钟有效期则复用会话，否则重新换取 Minecraft 令牌并验证玩家档案。
    /// </summary>
    /// <summary>
    /// Reuses the session if more than one minute of validity remains; otherwise
    /// re-exchanges the Minecraft token and verifies the player profile.
    /// </summary>
    /// <param name="account">要刷新的账号。/ The account to refresh.</param>
    /// <param name="clientId">OAuth 客户端 ID（将被替换为内置值）。/ OAuth client ID (will be replaced with built-in value).</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <param name="force">是否强制刷新。/ Whether to force refresh.</param>
    /// <returns>刷新后的 Account 对象。/ The refreshed Account object.</returns>
    public async Task<Account> Refresh(
        Account account,
        string clientId,
        CancellationToken ct,
        bool force = false
    )
    {
        var credentials = CredentialVault.Read(account);
        if (credentials.S("source") == "pcl")
            throw new Exception(
                "此账号来自旧版 PCL 同步，不能用于 CMCLauncher。请重新通过 Microsoft 登录。"
            );
        if (!IsVerifiedMinecraftPlayer(account))
            throw new Exception(
                "此 Microsoft 账号尚未验证 Minecraft Java Edition 档案，请重新登录并确认账号拥有 Java 版游戏。"
            );
        if (
            !force
            && long.TryParse(credentials.S("expiresAt"), out var expiry)
            && expiry > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60
        )
            return account;
        if (credentials.S("refreshToken").Length == 0)
            throw new Exception("Microsoft 登录凭据缺少刷新令牌，请重新登录此账号。");
        clientId = ConfiguredClientId;
        var token = await Post(
            LoginBase + "token",
            new JsonObject
            {
                ["client_id"] = clientId,
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = credentials.S("refreshToken"),
                ["scope"] = "XboxLive.signin offline_access",
            },
            true,
            ct
        );
        if (token.S("refresh_token").Length == 0)
            token["refresh_token"] = credentials.S("refreshToken");
        return await Exchange(token, ct);
    }

    // 用 OAuth token 换取 Xbox Live → XSTS → Minecraft 三层令牌，最终返回 Account
    async Task<Account> Exchange(
        JsonNode token,
        CancellationToken ct,
        Action<string>? status = null
    )
    {
        status?.Invoke("Microsoft 授权完成，正在登录 Xbox Live…");
        var xbox = await Post(
            "https://user.auth.xboxlive.com/user/authenticate",
            new JsonObject
            {
                ["Properties"] = new JsonObject
                {
                    ["AuthMethod"] = "RPS",
                    ["SiteName"] = "user.auth.xboxlive.com",
                    ["RpsTicket"] = "d=" + token.S("access_token"),
                },
                ["RelyingParty"] = "http://auth.xboxlive.com",
                ["TokenType"] = "JWT",
            },
            false,
            ct
        );
        status?.Invoke("正在获取 Xbox XSTS 授权…");
        var xsts = await Post(
            "https://xsts.auth.xboxlive.com/xsts/authorize",
            new JsonObject
            {
                ["Properties"] = new JsonObject
                {
                    ["SandboxId"] = "RETAIL",
                    ["UserTokens"] = new JsonArray(xbox.S("Token")),
                },
                ["RelyingParty"] = "rp://api.minecraftservices.com/",
                ["TokenType"] = "JWT",
            },
            false,
            ct
        );
        var claim = xsts["DisplayClaims"]!["xui"]![0]!;
        status?.Invoke("正在登录 Minecraft 服务…");
        var minecraft = await Post(
            "https://api.minecraftservices.com/authentication/login_with_xbox",
            new JsonObject { ["identityToken"] = $"XBL3.0 x={claim.S("uhs")};{xsts.S("Token")}" },
            false,
            ct
        );
        status?.Invoke("正在获取 Minecraft Java 玩家档案…");
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://api.minecraftservices.com/minecraft/profile"
        );
        request.Headers.Authorization = new("Bearer", minecraft.S("access_token"));
        using var response = await core.Http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var message = response.StatusCode switch
            {
                System.Net.HttpStatusCode.NotFound =>
                    "未找到 Minecraft Java 玩家档案（HTTP 404）。请确认此账号已拥有 Java 版并完成角色创建；若已完成，请重新登录刷新账号状态。",
                System.Net.HttpStatusCode.Unauthorized =>
                    "Minecraft 会话令牌无效（HTTP 401），请重新登录。",
                System.Net.HttpStatusCode.Forbidden =>
                    "Minecraft 服务拒绝访问（HTTP 403），这不能单独证明账号未拥有游戏；请确认应用/API 访问配置后重试。",
                _ =>
                    $"获取 Minecraft Java 玩家档案失败（HTTP {(int)response.StatusCode}）。请稍后重试。",
            };
            throw new Exception(message);
        }
        var profile = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
        if (profile.S("id").Length == 0 || profile.S("name").Length == 0)
            throw new Exception("Minecraft 服务未返回有效的 Java 玩家档案。");
        var credentials = new JsonObject
        {
            ["accessToken"] = minecraft.S("access_token"),
            ["refreshToken"] = token.S("refresh_token"),
            ["expiresAt"] =
                DateTimeOffset.UtcNow.ToUnixTimeSeconds() + minecraft.Int("expires_in", 86400),
            ["xuid"] = claim.S("xid"),
            ["minecraftProfileVerified"] = true,
        };
        return new Account
        {
            Type = "microsoft",
            Name = profile.S("name"),
            Uuid = profile.S("id"),
            Secret = CredentialVault.Protect(credentials),
        };
    }

    // OAuth 流程专用异常，携带服务端错误代码（如 authorization_pending、slow_down）。
    sealed class AuthException(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }
}
