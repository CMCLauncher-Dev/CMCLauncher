// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// MCP 本地 Streamable HTTP 端点：在 127.0.0.1 的随机端口上托管启动器的 MCP
// 工具，路径为随机生成的 16 字节十六进制令牌（/mcp/<token>），仅接受来自本机
// 的 POST application/json 请求（拒绝携带 Origin 头、主机名不匹配、方法/内容
// 类型不符或超过 32KB 的请求），并复用 LauncherMcpServer.ProcessMessage 处理
// JSON-RPC 消息，将工具调用转发给运行中的启动器。
//
// MCP local Streamable HTTP endpoint: hosts the launcher's MCP tools on a
// random port on 127.0.0.1, under a path of a randomly generated 16-byte hex
// token (/mcp/<token>). Accepts only local POST application/json requests
// (rejecting requests with an Origin header, mismatched host name, wrong
// method/content type, or exceeding 32KB), and reuses
// LauncherMcpServer.ProcessMessage to handle JSON-RPC messages, forwarding tool
// calls to the running launcher.
// ============================================================================

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace CMCLauncher;

/// <summary>Hosts the launcher's MCP tools on a local Streamable HTTP endpoint.</summary>
internal sealed class LauncherMcpHttpServer : IDisposable
{
    private const int MaximumRequestSize = 32 * 1024;
    private readonly HttpListener listener = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly string path = "/mcp/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public LauncherMcpHttpServer(Func<string, bool> forward)
    {
        try
        {
            var port = ReservePort();
            var address = $"http://127.0.0.1:{port}";
            listener.Prefixes.Add(address + "/");
            listener.Start();
            Endpoint = new Uri(address + path);
            _ = ListenAsync(forward, lifetime.Token);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public Uri Endpoint { get; }

    private static int ReservePort()
    {
        var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        try { return ((IPEndPoint)socket.LocalEndpoint).Port; }
        finally { socket.Stop(); }
    }

    private async Task ListenAsync(Func<string, bool> forward, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception error) when (error is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            try { await RespondAsync(context, forward, token).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or HttpListenerException or OperationCanceledException or ObjectDisposedException)
            {
                context.Response.Abort();
            }
        }
    }

    private async Task RespondAsync(HttpListenerContext context, Func<string, bool> forward, CancellationToken token)
    {
        var request = context.Request;
        using var response = context.Response;
        response.KeepAlive = false;
        if (request.Headers["Origin"] is not null ||
            !string.Equals(request.UserHostName, Endpoint.Authority, StringComparison.Ordinal))
        {
            response.StatusCode = 403;
            return;
        }
        if (request.RawUrl != path)
        {
            response.StatusCode = 404;
            return;
        }
        if (request.HttpMethod != "POST")
        {
            response.StatusCode = 405;
            response.Headers["Allow"] = "POST";
            return;
        }
        if (!string.Equals(request.ContentType?.Split(';', 2)[0].Trim(), "application/json",
            StringComparison.OrdinalIgnoreCase))
        {
            response.StatusCode = 415;
            return;
        }
        if (request.ContentLength64 > MaximumRequestSize)
        {
            response.StatusCode = 413;
            return;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
        var buffer = new char[MaximumRequestSize + 1];
        var length = await reader.ReadBlockAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false);
        if (length == buffer.Length)
        {
            response.StatusCode = 413;
            return;
        }

        token.ThrowIfCancellationRequested();
        var result = LauncherMcpServer.ProcessMessage(new string(buffer, 0, length),
            url => !token.IsCancellationRequested && forward(url));
        if (result is null)
        {
            response.StatusCode = 202;
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(result);
        response.ContentType = "application/json";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes.AsMemory(), deadline.Token).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lifetime.Cancel();
        listener.Abort();
        lifetime.Dispose();
    }
}
