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
    /// <summary>本地窗口替换消息标识 / Local window replacement message identifier.</summary>
    private const string ReplaceLocalWindow = "replace-local-window";
    /// <summary>命名管道互斥锁，用于判定主实例 / Named pipe mutex used to determine the primary instance.</summary>
    private readonly Mutex owner;
    /// <summary>是否允许本地构建窗口替换 / Whether local build window replacement is allowed.</summary>
    private readonly bool allowLocalReplacement;
    /// <summary>生命周期取消源 / Lifetime cancellation source.</summary>
    private readonly CancellationTokenSource lifetime = new();
    /// <summary>有界链接通道，供 UI 消费 / Bounded link channel for the UI to consume.</summary>
    private readonly Channel<LauncherLink> links = Channel.CreateBounded<LauncherLink>(16);
    // 安装入口节流：URI 不提供可信的网站来源，同一配置下所有插件 ID 共用
    // 节流状态。基础冷却 3 秒；关闭窗口内每次被拒尝试都使该窗口按指数退避
    // 从当下延伸（×2，至多 6 次移位，最长约 3 分钟），从而压制浏览器等外部
    // 来源的高频自动触发；一旦攻击暂停超过静默阈值，退避计数减半回落，避免
    // 合法用户长期被残留的高位窗口拖累。普通链接（启动/下载等）始终不影响。
    // Install entry throttling: activations have no trusted web origin, so all
    // plugin IDs under a profile share the throttling state. The base cooldown
    // is 3 seconds; each rejected attempt inside the closed window extends it
    // exponentially from now (doubling, up to 6 shifts, ~3 minutes), suppressing
    // high-frequency auto-triggers from browsers and other external sources.
    // Once the attack pauses longer than the quiet-decay threshold the backoff
    // counter is halved, so legitimate users are not held hostage by a stale
    // elevated window. Normal links (launch/download etc.) are never affected.
    private readonly object installGate = new();
    /// <summary>基础冷却时长（毫秒）/ Base cooldown in milliseconds.</summary>
    private const int InstallCooldownMs = 3000;
    /// <summary>退避最大移位次数 / Maximum backoff shift count.</summary>
    private const int MaxInstallBackoffShifts = 6;
    /// <summary>静默衰减阈值（毫秒）/ Quiet-decay threshold in milliseconds.</summary>
    private const int InstallQuietDecayMs = 30000;
    private readonly int installCooldownMs;
    private readonly int maxInstallBackoffShifts;
    private readonly int installQuietDecayMs;
    private bool installPending;
    private long nextInstallAt;
    private int installStrikes;
    private long lastRejectAt;
    /// <summary>命名管道名称 / Named pipe name.</summary>
    private readonly string pipeName;
    /// <summary>AI 代理控制权限检查函数 / AI agent control permission check function.</summary>
    private Func<bool>? isAiAgentControlAllowed;
    /// <summary>MCP HTTP 服务端实例 / MCP HTTP server instance.</summary>
    private LauncherMcpHttpServer? mcpServer;
    /// <summary>释放状态标记 / Disposal state flag.</summary>
    private int disposed;

    /// <summary>
    /// 创建链接激活器。首个实例（主实例）开始监听命名管道。
    /// Creates a link activator. The first instance (primary) starts listening on the named pipe.
    /// </summary>
    public LauncherLinkActivation(string profile, bool allowLocalReplacement = false)
    {
        this.allowLocalReplacement = allowLocalReplacement;
        installCooldownMs = InstallCooldownMs;
        maxInstallBackoffShifts = MaxInstallBackoffShifts;
        installQuietDecayMs = InstallQuietDecayMs;
        pipeName = LauncherLinkClient.PipeName(profile);
        owner = new Mutex(false, pipeName, out var first);
        IsPrimary = first;
        if (first)
            _ = ListenAsync(lifetime.Token);
    }

    /// <summary>
    /// 测试专用构造：允许用短冷却/静默参数验证节流、退避与衰减行为，
    /// 生产代码只走公开构造。
    /// Test-only constructor: accepts short cooldown/quiet parameters to
    /// exercise the throttle, backoff and decay behavior; production code
    /// always uses the public one.
    /// </summary>
    internal LauncherLinkActivation(
        string profile,
        bool allowLocalReplacement,
        int installCooldownMs,
        int maxInstallBackoffShifts,
        int installQuietDecayMs)
        : this(profile, allowLocalReplacement)
    {
        this.installCooldownMs = installCooldownMs;
        this.maxInstallBackoffShifts = maxInstallBackoffShifts;
        this.installQuietDecayMs = installQuietDecayMs;
    }

    /// <summary>是否为主实例（首个启动的实例）/ Whether this is the primary (first-launched) instance.</summary>
    public bool IsPrimary { get; }

    /// <summary>
    /// 设置 AI 代理控制权限检查函数。
    /// Sets the AI agent control permission check function.
    /// </summary>
    public void SetAiAgentPermission(Func<bool> isAllowed) =>
        Volatile.Write(ref isAiAgentControlAllowed, isAllowed);

    /// <summary>
    /// 启用或禁用 MCP HTTP 服务端，返回端点 URI（若可用）。
    /// Enables or disables the MCP HTTP server, returning the endpoint URI (if available).
    /// </summary>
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

    /// <summary>MCP 服务端端点 / MCP server endpoint.</summary>
    public Uri? McpEndpoint => mcpServer?.Endpoint;

    /// <summary>
    /// 解析并入队一条链接 URL。
    /// Parses and enqueues a link URL.
    /// </summary>
    public bool Enqueue(string url)
    {
        if (!LauncherLink.TryParse(url, out var link))
            return false;
        if (link!.Action != LauncherLinkAction.InstallPlugin)
            return links.Writer.TryWrite(link);

        lock (installGate)
        {
            if (installPending || Environment.TickCount64 < nextInstallAt)
            {
                var now = Environment.TickCount64;
                // 被拒前先做静默衰减：若距上次被拒已超过静默阈值，说明攻击已经
                // 缓和，退避计数减半回落，避免合法用户被残留的高位窗口长期拖累。
                // Before striking, decay the counter: if the quiet period since the
                // last rejection exceeds the threshold the attack has receded, so
                // the backoff counter halves and legitimate users are not held up
                // by a stale elevated window.
                if (lastRejectAt != 0 && now - lastRejectAt >= installQuietDecayMs)
                    installStrikes >>= 1;
                // 窗口关闭内的每次被拒尝试都把冷却从当下按 2^strikes 延伸，
                // 高频重试者必须持续等待越来越长的被拒时间；达到最大移位后
                // 窗口依然随每次重试从当下滑动，静默期过后自动恢复。
                // Every rejected attempt inside a closed window re-arms it from
                // now for 2^strikes the base period, so sustained retries must
                // wait progressively longer; once the shift cap is reached the
                // window still slides with every retry and recovers after rest.
                if (installStrikes < maxInstallBackoffShifts)
                    installStrikes++;
                lastRejectAt = now;
                nextInstallAt = now + ((long)installCooldownMs << installStrikes);
                return false;
            }
            installPending = links.Writer.TryWrite(link);
            return installPending;
        }
    }

    /// <summary>
    /// 异步枚举所有入队的链接。
    /// Asynchronously enumerates all enqueued links.
    /// </summary>
    public IAsyncEnumerable<LauncherLink> ReadAllAsync() => ReadLinksAsync(lifetime.Token);

    private async IAsyncEnumerable<LauncherLink> ReadLinksAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        await foreach (var link in links.Reader.ReadAllAsync(token).ConfigureAwait(false))
        {
            // 等待界面处理完确认框再开始冷却，避免安装请求在后台积压。
            // Start the cooldown after the consumer finishes the prompt, even on early disposal.
            try
            {
                yield return link;
            }
            finally
            {
                if (link.Action == LauncherLinkAction.InstallPlugin)
                {
                    lock (installGate)
                    {
                        // 消费完成后回到基础冷却并清零退避计数：
                        // 用户已看到确认框又拒绝，说明提示重塑生效，无需继续惩罚。
                        // After the consumer finishes the prompt, fall back to the base
                        // cooldown and reset the backoff counters: the user actually saw
                        // the confirmation, so the throttling has served its purpose.
                        nextInstallAt = Environment.TickCount64 + installCooldownMs;
                        installPending = false;
                        installStrikes = 0;
                        lastRejectAt = 0;
                    }
                }
            }
        }
    }

    /// <summary>
    /// 将 URL 转发给主实例（仅非主实例可调用）。
    /// Forwards a URL to the primary instance (only non-primary instances can call this).
    /// </summary>
    public bool TryForward(string url, Action<Microsoft.Win32.SafeHandles.SafePipeHandle>? beforeSend = null) =>
        !IsPrimary && LauncherLinkClient.TryForward(url, pipeName, 1500, beforeSend);

    /// <summary>
    /// 请求主实例替换本地构建窗口。
    /// Requests the primary instance to replace the local build window.
    /// </summary>
    public bool RequestLocalReplacement() => TryForward(ReplaceLocalWindow);

    /// <summary>
    /// 处理从管道接收的消息：MCP 权限检查、AI 代理链接、窗口替换或普通链接。
    /// Handles a message received from the pipe: MCP permission check, AI agent link,
    /// window replacement, or a regular link.
    /// </summary>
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

    /// <summary>
    /// 入队 AI 代理链接（需权限允许且链接合法）。
    /// Enqueues an AI agent link (requires permission and a valid link).
    /// </summary>
    private bool EnqueueAiAgent(string url) =>
        Volatile.Read(ref isAiAgentControlAllowed)?.Invoke() == true &&
        LauncherLink.TryParseAiAgentLink(url, out var link) &&
        links.Writer.TryWrite(link! with { FromAiAgent = true });

    /// <summary>
    /// 监听命名管道，接收并应答客户端消息（单字节 ack）。
    /// Listens on the named pipe, receiving and acknowledging client messages (single-byte ack).
    /// </summary>
    private async Task ListenAsync(CancellationToken token)
    {
        var maxInstances = OperatingSystem.IsWindows() ? 1 : NamedPipeServerStream.MaxAllowedServerInstances;
        var bytes = new byte[LauncherLink.MaximumLength * 4 + LauncherLinkClient.AiAgentPrefix.Length + 1];
        var eof = new byte[1];
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, maxInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (UnauthorizedAccessException) { break; }
            using (server)
            {
                while (!token.IsCancellationRequested)
                {
                    // 复用同一个服务器实例连续接受连接：反复新建/销毁实例会在
                    // 客户端连续转发时留下监听器拆除的竞态窗口。
                    // Reuse a single server instance for every connection: recreating it
                    // per request leaves a teardown race when the client forwards rapidly.
                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                    try
                    {
                        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                        request.CancelAfter(TimeSpan.FromSeconds(2));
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
                            // 消息必须以换行符结尾，且通过 Accept 校验
                            // The message must end with a newline and pass Accept validation
                            var accepted = newline == count - 1 && Accept(Encoding.UTF8.GetString(bytes, 0, newline));
                            await server.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, request.Token).ConfigureAwait(false);
                            // 排空到 EOF，等待客户端在收到应答后关闭连接，
                            // 避免残留数据污染下一个连接的读取。
                            // Drain to EOF so the client closes after the reply and the
                            // next connection starts with a clean pipe.
                            while (await server.ReadAsync(eof.AsMemory(), request.Token).ConfigureAwait(false) > 0) { }
                            break;
                        }
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                    catch (IOException) when (!token.IsCancellationRequested) { }
                    finally
                    {
                        try { server.Disconnect(); }
                        catch (InvalidOperationException) { }
                    }
                }
            }
        }
    }

    /// <summary>
    /// 释放资源：停止 MCP 服务端、取消监听、完成通道并释放互斥锁。
    /// Disposes resources: stops the MCP server, cancels listening, completes the channel,
    /// and releases the mutex.
    /// </summary>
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