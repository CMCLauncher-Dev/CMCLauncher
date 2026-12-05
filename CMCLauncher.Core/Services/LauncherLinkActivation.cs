// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 启动器链接激活器：通过命名管道接收浏览器/外部程序触发的 cmclauncher://
// 链接。首个实例（主实例）监听管道并将链接写入有界通道供 UI 消费；
// 支持本地构建之间的窗口替换请求（replace-local-window）。
//
// Launcher link activator: receives cmclauncher:// links triggered by
// browsers/external programs via a named pipe. The first instance (primary)
// listens on the pipe and writes links into a bounded channel for the UI to
// consume; supports window replacement requests between local builds
// (replace-local-window).
// ============================================================================

using System.IO.Pipes;
using System.Text;
using System.Threading.Channels;

namespace CMCLauncher;

/// <summary>Routes browser activations to an existing launcher for this data profile.</summary>
public sealed class LauncherLinkActivation : IDisposable
{
    private const string ReplaceLocalWindow = "replace-local-window";
    private readonly Mutex owner;
    private readonly bool allowLocalReplacement;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Channel<LauncherLink> links = Channel.CreateBounded<LauncherLink>(16);
    private readonly string pipeName;
    private Func<bool>? isAiAgentControlAllowed;
    private LauncherMcpHttpServer? mcpServer;
    private int disposed;

    public LauncherLinkActivation(string profile, bool allowLocalReplacement = false)
    {
        this.allowLocalReplacement = allowLocalReplacement;
        pipeName = LauncherLinkClient.PipeName(profile);
        owner = new Mutex(false, pipeName, out var first);
        IsPrimary = first;
        if (first)
            _ = ListenAsync(lifetime.Token);
    }

    public bool IsPrimary { get; }

    public void SetAiAgentPermission(Func<bool> isAllowed) =>
        Volatile.Write(ref isAiAgentControlAllowed, isAllowed);

    public Uri? SetMcpEnabled(bool enabled)
    {
        if (!enabled)
        {
            mcpServer?.Dispose();
            mcpServer = null;
        }
        else if (IsPrimary && Volatile.Read(ref disposed) == 0)
        {
            try { mcpServer ??= new LauncherMcpHttpServer(EnqueueAiAgent); }
            catch (Exception error) when (error is System.Net.HttpListenerException or System.Net.Sockets.SocketException)
            {
                return null;
            }
        }
        return mcpServer?.Endpoint;
    }

    public Uri? McpEndpoint => mcpServer?.Endpoint;

    public bool Enqueue(string url) =>
        LauncherLink.TryParse(url, out var link) && links.Writer.TryWrite(link!);

    public IAsyncEnumerable<LauncherLink> ReadAllAsync() => links.Reader.ReadAllAsync(lifetime.Token);

    public bool TryForward(string url, Action<Microsoft.Win32.SafeHandles.SafePipeHandle>? beforeSend = null) =>
        !IsPrimary && LauncherLinkClient.TryForward(url, pipeName, 1500, beforeSend);

    public bool RequestLocalReplacement() => TryForward(ReplaceLocalWindow);

    private bool Accept(string message)
    {
        if (message == LauncherLinkClient.McpPermissionCheck)
            return Volatile.Read(ref isAiAgentControlAllowed)?.Invoke() == true;
        if (message.StartsWith(LauncherLinkClient.AiAgentPrefix, StringComparison.Ordinal))
            return EnqueueAiAgent(message[LauncherLinkClient.AiAgentPrefix.Length..]);
        return message == ReplaceLocalWindow
            ? allowLocalReplacement && links.Writer.TryWrite(new(LauncherLinkAction.ReplaceLocalWindow, ""))
            : Enqueue(message);
    }

    private bool EnqueueAiAgent(string url) =>
        Volatile.Read(ref isAiAgentControlAllowed)?.Invoke() == true &&
        LauncherLink.TryParseAiAgentLink(url, out var link) &&
        links.Writer.TryWrite(link! with { FromAiAgent = true });

    private async Task ListenAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                request.CancelAfter(TimeSpan.FromSeconds(2));
                var bytes = new byte[LauncherLink.MaximumLength * 4 + LauncherLinkClient.AiAgentPrefix.Length + 1];
                var count = 0;
                while (count < bytes.Length)
                {
                    var read = await server.ReadAsync(bytes.AsMemory(count), request.Token).ConfigureAwait(false);
                    if (read == 0)
                        break;
                    var newline = Array.IndexOf(bytes, (byte)'\n', count, read);
                    count += read;
                    if (newline < 0)
                        continue;
                    var accepted = newline == count - 1 && Accept(Encoding.UTF8.GetString(bytes, 0, newline));
                    await server.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, request.Token).ConfigureAwait(false);
                    break;
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException)
            {
                if (token.IsCancellationRequested)
                    break;
                try { await Task.Delay(200, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            catch (UnauthorizedAccessException) { break; }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        SetMcpEnabled(false);
        lifetime.Cancel();
        links.Writer.TryComplete();
        owner.Dispose();
        lifetime.Dispose();
    }
}
