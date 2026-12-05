using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace CMCLauncher;

/// <summary>Allows protocol entry points to forward a URL before starting the launcher UI.</summary>
public static class LauncherLinkClient
{
    internal const string AiAgentPrefix = "ai-agent ";
    internal const string McpPermissionCheck = "ai-agent mcp-permission";

    public static string PipeName(string profile)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
        if (OperatingSystem.IsWindows())
            path = path.ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "\n" + path)));
        return "cmcl-url-" + key[..24];
    }

    public static bool TryForward(string url, string pipeName, int connectionTimeout,
        Action<Microsoft.Win32.SafeHandles.SafePipeHandle>? beforeSend = null)
    {
        var prefixLength = url.StartsWith(AiAgentPrefix, StringComparison.Ordinal) ? AiAgentPrefix.Length : 0;
        if (url.Length - prefixLength > 4096 || url.Contains('\n') || url.Contains('\r'))
            return false;
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.Connect(connectionTimeout);
            beforeSend?.Invoke(client.SafePipeHandle);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var bytes = Encoding.UTF8.GetBytes(url + "\n");
            client.WriteAsync(bytes.AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult();
            var ack = new byte[1];
            return client.ReadAsync(ack.AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult() == 1 && ack[0] == 1;
        }
        catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
