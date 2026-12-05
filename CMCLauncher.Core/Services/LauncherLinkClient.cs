// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 启动器链接客户端：根据数据配置档（profile）计算稳定的命名管道名称
// （SHA-256 派生），并将 URL 转发给已运行的主实例；写入后等待单字节
// 确认（ack），失败时静默返回 false。
//
// Launcher link client: derives a stable named pipe name (SHA-256 based)
// from the data profile, and forwards a URL to the already-running primary
// instance; waits for a single-byte acknowledgment after writing, and
// silently returns false on failure.
// ============================================================================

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
