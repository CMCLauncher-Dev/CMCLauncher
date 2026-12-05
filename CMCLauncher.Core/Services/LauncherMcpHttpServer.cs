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
