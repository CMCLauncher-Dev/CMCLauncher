// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 为旧版 Windows 上特定的整合包下载握手故障提供备用传输路径。
// Provide a fallback for specific TLS handshake failures during pack downloads on older Windows systems.
// ============================================================================
#if NET6_0
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using Org.BouncyCastle.X509;

namespace CMCLauncher;

// Windows 8.1 的 Schannel 可能在收到整合包 CDN 的证书前握手失败。
// 仅对公开文件的直连 GET 请求启用兼容路径，不转发 Cookie 或凭据。
// Windows 8.1 Schannel can fail before receiving a certificate from a pack CDN.
// Only direct, public download GETs use this fallback. Never forward cookies or credentials.
internal sealed class LegacyPackTransport(Action<string> blocked) : IDisposable
{
    readonly ConcurrentDictionary<string, bool> incompatible = new(StringComparer.OrdinalIgnoreCase);
    readonly HttpMessageInvoker transport = new(new SocketsHttpHandler
    {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        MaxConnectionsPerServer = 4,
        ConnectCallback = (context, ct) => Connect(context.DnsEndPoint.Host, blocked, ct),
    });

    // 初始地址和每次重定向都必须满足同一套 HTTPS 地址限制。
    // Apply the same HTTPS restrictions to the original URL and every redirect.
    internal static bool Supports(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && uri.IdnHost is "cdn.modrinth.com" or "edge.forgecdn.net" or "mediafilez.forgecdn.net"
            or "media.forgecdn.net";

    public async Task<HttpResponseMessage> SendAsync(HttpMessageInvoker primary, HttpRequestMessage request,
        CancellationToken ct)
    {
        var uri = request.RequestUri!;
        // 仅缓存出现指定握手错误的主机，其他 TLS 错误继续上抛。
        // Remember only hosts that return the specific handshake error. Propagate other TLS failures.
        if (!incompatible.ContainsKey(uri.IdnHost))
        {
            try { return await primary.SendAsync(request, ct); }
            catch (HttpRequestException ex) when (ex.InnerException is AuthenticationException
                { InnerException: Win32Exception { NativeErrorCode: unchecked((int)0x80090326) } })
            {
                incompatible.TryAdd(uri.IdnHost, true);
            }
        }

        for (int redirects = 0; redirects <= 5 && Supports(uri); redirects++)
        {
            // 这里的 HTTP 仅用于报文封装。ConnectCallback 在 443 端口完成 TLS 认证后才会返回流。
            // 禁用自动重定向，所有请求都通过加密连接发送。
            // HTTP framing only: ConnectCallback always negotiates authenticated TLS on 443
            // before returning a stream. No automatic redirects or plaintext connections.
            using var copy = new HttpRequestMessage(HttpMethod.Get,
                new UriBuilder(uri) { Scheme = "http", Port = -1 }.Uri);
            foreach (var agent in request.Headers.UserAgent) copy.Headers.UserAgent.Add(agent);
            copy.Headers.Range = request.Headers.Range;
            copy.Headers.IfRange = request.Headers.IfRange;
            copy.Headers.AcceptEncoding.ParseAdd("identity");
            var response = await transport.SendAsync(copy, ct);
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                || response.Headers.Location is not { } location)
            {
                response.RequestMessage = request;
                return response;
            }
            response.Dispose();
            uri = new Uri(uri, location);
        }
        throw new HttpRequestException("Unsupported pack CDN redirect.");
    }

    static async ValueTask<Stream> Connect(string host, Action<string> blocked, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { ReceiveTimeout = 30000, SendTimeout = 30000 };
        try
        {
            await socket.ConnectAsync(host, 443, ct);
            // 握手是同步操作，取消时关闭套接字以中断阻塞的读写。
            // Close the socket on cancellation to interrupt blocking I/O during the synchronous handshake.
            using var registration = ct.Register(socket.Dispose);
            var protocol = new TlsClientProtocol(new NetworkStream(socket, ownsSocket: true));
            await Task.Run(() => protocol.Connect(new Client(host, blocked)), ct);
            return protocol.Stream;
        }
        catch
        {
            socket.Dispose();
            ct.ThrowIfCancellationRequested();
            throw;
        }
    }

    sealed class Client(string host, Action<string> blocked) : DefaultTlsClient(new BcTlsCrypto())
    {
        protected override ProtocolVersion[] GetSupportedVersions() =>
            [ProtocolVersion.TLSv13, ProtocolVersion.TLSv12];
        protected override IList<ServerName> GetSniServerNames() =>
            [new ServerName(NameType.host_name, Encoding.ASCII.GetBytes(host))];
        public override TlsAuthentication GetAuthentication() => new Authentication(host, blocked);
    }

    sealed class Authentication(string host, Action<string> blocked) : ServerOnlyTlsAuthentication
    {
        public override void NotifyServerCertificate(TlsServerCertificate server)
        {
            var certs = server.Certificate.GetCertificateList();
            if (certs.Length == 0)
                throw new TlsFatalAlert(AlertDescription.bad_certificate);
            using var leaf = new X509Certificate2(certs[0].GetEncoded());
            using var chain = new X509Chain();
            // 证书链必须受系统信任并可用于服务器认证，同时执行启动器的 CA 拒绝策略。
            // Require a system-trusted chain valid for server authentication and enforce the launcher’s CA denylist.
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.DisableCertificateDownloads = true;
            try
            {
                foreach (var cert in certs.Skip(1))
                    chain.ChainPolicy.ExtraStore.Add(new X509Certificate2(cert.GetEncoded()));
                if (!MatchesDnsName(leaf, host) || !chain.Build(leaf)
                    || !CertificatePolicy.Validate(leaf, chain, SslPolicyErrors.None, false, blocked))
                    throw new TlsFatalAlert(AlertDescription.bad_certificate);
            }
            finally
            {
                foreach (var cert in chain.ChainPolicy.ExtraStore)
                    cert.Dispose();
            }
        }
    }

    // 只匹配证书备用名称中的 DNS 项，通配符只能覆盖最左侧的一个标签。
    // Match only DNS subject alternative names. A wildcard covers exactly one leftmost label.
    internal static bool MatchesDnsName(X509Certificate2 leaf, string host)
    {
        var names = new X509CertificateParser().ReadCertificate(leaf.RawData).GetSubjectAlternativeNames();
        var wildcard = "*" + host[host.IndexOf('.')..];
        return names != null && names.Any(entry => entry[0] is 2 && entry[1] is string dns
            && (dns.Equals(host, StringComparison.OrdinalIgnoreCase)
                || dns.Equals(wildcard, StringComparison.OrdinalIgnoreCase)));
    }

    public void Dispose() => transport.Dispose();
}
#endif
