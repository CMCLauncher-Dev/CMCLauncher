// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 启动器自己的 TLS 策略，不会修改 Windows 的证书存储。
// 维护一份被吊销/受影响的中间 CA 公钥指纹拒绝列表，在 TLS 握手验证时
// 按 SPKI 指纹匹配，命中即拒绝连接。
//
// The launcher's own TLS policy; does not modify the Windows certificate
// store. Maintains a deny-list of revoked/impacted intermediate CA public
// key fingerprints, matched by SPKI fingerprint during TLS handshake
// validation; a match rejects the connection.
// ============================================================================

using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CMCLauncher;

/// <summary>
/// 启动器自己的 TLS 策略，不会修改 Windows 的证书存储。
/// 维护一份被吊销/受影响的中间 CA 公钥指纹拒绝列表，在 TLS 握手验证时
/// 按 SPKI 指纹匹配，命中即拒绝连接。
/// </summary>
/// <summary>
/// The launcher's own TLS policy; does not modify the Windows certificate
/// store. Maintains a deny-list of revoked/impacted intermediate CA public
/// key fingerprints, matched by SPKI fingerprint during TLS handshake
/// validation; a match rejects the connection.
/// </summary>
public static class CertificatePolicy
{
    // 快照日期 2026-10-23。按 SPKI 匹配，涵盖交叉签名与重新签发的证书。
    // https://emudhra.we-have-a-problem.com/impacted-intermediates.json
    static readonly Dictionary<string, string> DeniedKeys = new(StringComparer.Ordinal)
    {
        ["EBED6475C2C2D80FCB199F3FE8DD6E6B3CE60B77EB15D4E42C3DEC0C6F5B5105"] = "EM DV TLS CA - G3B",
        ["43BFFA19D6EF651451F6841E019931E96F6F2EAEFF28AB4B6F1CE4576DE2717B"] = "EM OV TLS CA - G3B",
        ["E0254C7FCDC265E2F0F8A428DABB75AB4AE039B4872D62F5EE57F0877D5A8A41"] = "EM EV TLS CA - G3B",
        ["49DD353DC2B919A3770645117D0E60C16115E7D1BC259EEFE734B00EA434FE5F"] = "EM DV TLS CA - G3C",
        ["63ECEFEE431D49523BC1136C4E72D0206A477086CAF606CD5CF025686C109CF8"] = "EM OV TLS CA - G3C",
        ["5C0660A2B164910D8FF589C18E14552E9E0EC237DCEFE2CB736D41A4811F81A0"] = "EM EV TLS CA - G3C",
        ["EC4FFA1AD0AC88081314B7AAFFEF6A91F97CD57291BB5BA686C5415F5EB4F6B6"] = "EM OV CS CA - G3B",
        ["92C063D67E8F14DB71D288E11266FFDAF69CBF115F7BAB14F3BC2F68D25E0E30"] = "EM OV CS CA - G3C",
    };

    /// <summary>
    /// 按公钥匹配，证书重新签发或交叉签名后仍能识别同一把密钥。
    /// </summary>
    /// <summary>
    /// Matches by public key, so the same key is still recognized after
    /// certificate re-issuance or cross-signing.
    /// </summary>
    /// <param name="certificate">要检查的证书。/ The certificate to check.</param>
    /// <returns>若命中拒绝列表则返回 CA 名称，否则返回 null。/ Returns the CA name if the deny-list is hit, otherwise null.</returns>
    public static string? BlockedAuthority(X509Certificate2 certificate)
    {
        var fingerprint = Convert.ToHexString(
            SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo())
        );
        return DeniedKeys.GetValueOrDefault(fingerprint);
    }

    /// <summary>
    /// 验证 TLS 证书链：先检查拒绝列表（优先于用户的 SSL 错误忽略选项），
    /// 再根据链完整性与忽略选项决定是否放行。
    /// </summary>
    /// <summary>
    /// Validates the TLS certificate chain: first checks the deny-list
    /// (which takes priority over the user's SSL error ignore option),
    /// then decides whether to allow based on chain integrity and the
    /// ignore option.
    /// </summary>
    /// <param name="certificate">叶子证书。/ The leaf certificate.</param>
    /// <param name="chain">证书链。/ The certificate chain.</param>
    /// <param name="errors">SSL 策略错误。/ SSL policy errors.</param>
    /// <param name="ignoreSslErrors">是否忽略 SSL 错误。/ Whether to ignore SSL errors.</param>
    /// <param name="blocked">命中拒绝列表时的回调。/ Callback when the deny-list is hit.</param>
    /// <returns>是否通过验证。/ Whether validation passed.</returns>
    public static bool Validate(
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors errors,
        bool ignoreSslErrors,
        Action<string>? blocked = null
    )
    {
        // 没有证书实体必然拒绝——即便是忽略模式也无法评估拒绝列表。
        if (certificate == null)
            return false;
        try
        {
            using var leaf = new X509Certificate2(certificate);
            var authority = BlockedAuthority(leaf);
            var hasChain = chain is { ChainElements.Count: > 0 };
            // 空链/缺失链时无法遍历中间证书，但只要叶子不在拒绝列表、且用户显式
            // 忽略 TLS 错误，就放行——兼容 Watt Toolkit 等本地代理注入的未信任链。
            // 关闭忽略或存在链但报告无错误时，分别按既有规则处理。
            if (hasChain)
                foreach (var element in chain.ChainElements)
                    authority ??= BlockedAuthority(element.Certificate);
            // 拒绝列表优先于用户的 SSL 错误忽略选项。
            if (authority != null)
            {
                blocked?.Invoke(authority);
                return false;
            }
            // 空链只能靠显式“忽略 SSL 错误”放行，避免以“无错误”名义绕过校验。
            if (!hasChain)
                return ignoreSslErrors;
            return ignoreSslErrors || errors == SslPolicyErrors.None;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
