// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 账号凭据保险库：负责把账号令牌等敏感数据加密后落盘，以及读取时解密还原。
// 实际加解密由平台层（Windows 下为 DPAPI）通过 TransformCredential 完成。
//
// Account credential vault: responsible for encrypting sensitive data such as
// account tokens before persisting them to disk, and decrypting them back on
// read. The actual encryption/decryption is performed by the platform layer
// (DPAPI on Windows) via TransformCredential.
// ============================================================================

using System.Text;
using System.Text.Json.Nodes;

namespace CMCLauncher;

/// <summary>
/// 账号凭据保险库：负责把账号令牌等敏感数据加密后落盘，以及读取时解密还原。
/// 实际加解密由平台层（Windows 下为 DPAPI）通过 TransformCredential 完成。
/// </summary>
/// <summary>
/// Account credential vault: responsible for encrypting sensitive data such as
/// account tokens before persisting them to disk, and decrypting them back on
/// read. The actual encryption/decryption is performed by the platform layer
/// (DPAPI on Windows) via TransformCredential.
/// </summary>
public static class CredentialVault
{
    /// <summary>
    /// 加密凭据：将 JSON 凭据序列化为 UTF-8 字节，经平台层加密后转为 Base64 字符串存储。
    /// </summary>
    /// <summary>
    /// Protects credentials: serializes the JSON credential to UTF-8 bytes,
    /// encrypts it via the platform layer, and returns a Base64 string for storage.
    /// </summary>
    /// <param name="value">要加密的 JSON 凭据对象。/ The JSON credential object to encrypt.</param>
    /// <returns>加密后的 Base64 字符串。/ The encrypted Base64 string.</returns>
    public static string Protect(JsonNode value) =>
        Convert.ToBase64String(
            LauncherPlatform.Current.TransformCredential(
                Encoding.UTF8.GetBytes(value.ToJsonString()),
                true
            )
        );

    /// <summary>
    /// 读取凭据：离线账号直接返回固定的 accessToken；
    /// 在线账号则把存储的 Base64 密文解密还原为 JSON 凭据对象。
    /// </summary>
    /// <summary>
    /// Reads credentials: offline accounts return a fixed accessToken directly;
    /// online accounts decrypt the stored Base64 ciphertext back into a JSON
    /// credential object.
    /// </summary>
    /// <param name="account">要读取凭据的账号。/ The account whose credentials to read.</param>
    /// <returns>解密后的 JSON 凭据对象。/ The decrypted JSON credential object.</returns>
    public static JsonNode Read(Account account) =>
        account.Type == "offline"
            ? new JsonObject { ["accessToken"] = "0" }
            : JsonNode.Parse(
                Encoding.UTF8.GetString(
                    LauncherPlatform.Current.TransformCredential(
                        Convert.FromBase64String(
                            account.Secret ?? throw new Exception("账号凭据不存在，请重新登录")
                        ),
                        false
                    )
                )
            )!;
}
