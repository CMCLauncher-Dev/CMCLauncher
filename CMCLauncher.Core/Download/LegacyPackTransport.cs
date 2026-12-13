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

    internal static bool Supports(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && uri.IdnHost is "cdn.modrinth.com" or "edge.forgecdn.net" or "mediafilez.forgecdn.net"
            or "media.forgecdn.net";

    public async Task<HttpResponseMessage> SendAsync(HttpMessageInvoker primary, HttpRequestMessage request,
        CancellationToken ct)
    {
        var uri = request.RequestUri!;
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
