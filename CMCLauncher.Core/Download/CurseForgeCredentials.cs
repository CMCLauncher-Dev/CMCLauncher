// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// CurseForge API 凭据管理：优先使用用户在设置中填写的 key（凭据库加密），
// 未填写时回退到程序集内嵌资源中构建时注入的官方 key。发布构建内嵌官方 key；
// 本地开发构建未注入时返回 null，相关功能不可用。
//
// CurseForge API credential management: prefers the user-supplied key from
// settings (encrypted via the credential vault) and falls back to the
// build-time injected key from an assembly-embedded resource. Release builds
// embed the official key; local development builds without injection return
// null, making the related features unavailable.
// ============================================================================

using System.Text.Json.Nodes;

namespace CMCLauncher;

/// <summary>
/// CurseForge API 凭据管理：优先使用用户在设置中填写的 key（凭据库加密），
/// 未填写时回退到构建时注入的官方 key。发布构建内嵌官方 key；本地开发构建
/// 未注入且用户未填写时返回 null，相关功能不可用。
/// </summary>
/// <summary>
/// CurseForge API credential management: prefers the user-supplied key from
/// settings (encrypted via the credential vault) and falls back to the
/// build-time injected key. Release builds embed the official key; local
/// development builds without injection and without a user key return null,
/// making the related features unavailable.
/// </summary>
public static class CurseForgeCredentials
{
    // 延迟加载的内嵌 key（只读取一次）。
    // Lazily loaded embedded key (read only once).
    static readonly Lazy<string?> Key = new(ReadEmbeddedKey);

    // 读取全局设置（用户自定义 API key 来源）的提供器，由 LauncherCore 在启动时注册。
    // Settings source for the user-supplied API key, registered by LauncherCore at startup.
    static Func<Settings?>? settingsProvider;

    /// <summary>
    /// 注册全局设置来源，供读取用户自定义的 CurseForge API key。
    /// </summary>
    /// <summary>
    /// Registers the global settings source used to read the user-supplied
    /// CurseForge API key.
    /// </summary>
    public static void Configure(Func<Settings?> provider) =>
        settingsProvider = provider ?? throw new ArgumentNullException(nameof(provider));

    /// <summary>
    /// 从全局设置读取用户自定义的 API key（凭据库解密）；未设置时为 null。
    /// </summary>
    /// <summary>
    /// Reads the user-supplied API key from global settings (decrypted from
    /// the credential vault); null when not set.
    /// </summary>
    public static string? UserApiKey
    {
        get
        {
            var settings = settingsProvider?.Invoke();
            if (
                settings == null
                || string.IsNullOrWhiteSpace(settings.CurseForgeApiKeyProtected)
            )
                return null;
            try
            {
                var key = ReadApiKey(settings);
                return string.IsNullOrWhiteSpace(key) ? null : key;
            }
            catch
            {
                // 凭据无法解密（例如更换系统用户）时视为未配置。
                // Treats undecryptable credentials (e.g. a changed OS user)
                // as not configured.
                return null;
            }
        }
    }

    /// <summary>
    /// 当前生效的 API key：用户自定义优先，未设置时回退到构建内嵌 key。
    /// </summary>
    /// <summary>
    /// The effective API key: prefers the user-supplied key and falls back to
    /// the build-embedded key when unset.
    /// </summary>
    public static string? ConfiguredApiKey => UserApiKey ?? Key.Value;

    /// <summary>
    /// 获取 API key，未配置时抛出异常（调用方保证仅在需要 CurseForge 功能时使用）。
    /// </summary>
    /// <summary>
    /// Gets the API key, throwing when not configured (callers guarantee it
    /// is only used when CurseForge features are needed).
    /// </summary>
    public static string RequireApiKey() =>
        ConfiguredApiKey
        ?? throw new InvalidOperationException(
            "CurseForge API key is not configured in this build."
        );

    /// <summary>
    /// 每次请求时读取最新生效 key 的提供器（用户自定义优先，回退到构建内嵌 key）。
    /// </summary>
    /// <summary>
    /// Provider that reads the latest effective key on each request (prefers
    /// the user-supplied key and falls back to the build-embedded key).
    /// </summary>
    public static Func<string?> Provider => () => ConfiguredApiKey;

    /// <summary>
    /// 将 API key 加密（凭据库）后返回密文，供存入全局设置。
    /// </summary>
    /// <summary>
    /// Encrypts the API key via the credential vault and returns the ciphertext
    /// for storage in global settings.
    /// </summary>
    public static string ProtectApiKey(string apiKey) =>
        CredentialVault.Protect(new JsonObject { ["apiKey"] = apiKey });

    /// <summary>
    /// 从全局设置的密文中解密 API key；未设置时返回空字符串。
    /// </summary>
    /// <summary>
    /// Decrypts the API key from the protected value in global settings;
    /// returns an empty string when not set.
    /// </summary>
    public static string ReadApiKey(Settings settings) =>
        settings.CurseForgeApiKeyProtected == null
            ? ""
            : CredentialVault
                .Read(
                    new Account
                    {
                        Type = "curseforge",
                        Secret = settings.CurseForgeApiKeyProtected,
                    }
                )
                .S("apiKey");

    // 从内嵌资源 "CMCLauncher.CurseForgeApi" 中解析 JSON 并提取 apiKey 字段。
    // Parses JSON from the embedded resource "CMCLauncher.CurseForgeApi"
    // and extracts the apiKey field.
    static string? ReadEmbeddedKey()
    {
        using var stream = typeof(CurseForgeCredentials).Assembly.GetManifestResourceStream(
            "CMCLauncher.CurseForgeApi"
        );
        if (stream == null)
            return null;
        try
        {
            var key = JsonNode.Parse(stream)?["apiKey"]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(key) ? null : key;
        }
        catch
        {
            throw new InvalidDataException("Invalid embedded CurseForge API configuration.");
        }
    }
}