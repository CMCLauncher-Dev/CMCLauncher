// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Terracotta 测试：验证 TerracottaManager 的完整生命周期，覆盖以下场景：
//   1. 资产名称映射：不同平台/架构的发布包命名规则；
//   2. 路径穿越防护：拒绝包含 "../" 的版本号；
//   3. 房间状态判定：pending / completed / idle / failed 状态的进度显示逻辑；
//   4. 显式下载与安装：不自动下载、手动安装、校验和验证；
//   5. 回滚机制：校验失败或下载取消时保留旧版本并清理暂存文件；
//   6. 元数据篡改防护：拒绝被篡改的下载 URL 和不安全的安装元数据；
//   7. 取消令牌：已取消的令牌导致安装失败；
//   8. 回环房间协议：通过本地 TCP 服务器验证握手、状态刷新、
//      成员更新、房间加入/创建/离开、URL 转义、版本兼容性检查；
//   9. 组件移除：仅删除受管组件，保留无关文件。
//
// Terracotta tests: verify the full lifecycle of TerracottaManager,
// covering the following scenarios:
//   1. Asset name mapping: release package naming rules per platform/arch;
//   2. Path traversal protection: reject version strings containing "../";
//   3. Room state determination: progress display logic for pending /
//      completed / idle / failed states;
//   4. Explicit download & install: no automatic download, manual install,
//      checksum verification;
//   5. Rollback mechanism: preserve the previous version and clean up
//      staging files when verification fails or the download is cancelled;
//   6. Metadata tamper protection: reject tampered download URLs and
//      unsafe installation metadata;
//   7. Cancellation token: an already-cancelled token causes install failure;
//   8. Loopback room protocol: verify handshake, state refresh, member
//      updates, room join/create/leave, URL escaping, and version
//      compatibility via a local TCP server;
//   9. Component removal: delete only the managed component, preserve
//      unrelated files.
// ============================================================================

using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CMCLauncher;

// Terracotta 测试类：提供 Run 入口方法，依次执行上述全部测试场景。
// Terracotta test class: provides the Run entry method that executes
// all of the test scenarios above in sequence.
static class TerracottaTests
{
    // 断言辅助方法：若 value 为 false 则抛出带指定消息的异常。
    // Assertion helper: throws an exception with the given message if
    // value is false.
    static void Check(bool value, string message)
    {
        if (!value)
            throw new Exception(message);
    }

    // 断言给定的异步操作被拒绝（抛出任意异常，但 OutOfMemoryException 除外）。
    // 若操作正常完成，则测试失败。
    // Asserts that the given async operation is rejected (throws any
    // exception except OutOfMemoryException). If the operation completes
    // normally, the test fails.
    static async Task Rejected(Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 抛出非 OOM 异常：视为预期拒绝行为。
            // Threw a non-OOM exception: treated as expected rejection.
            return;
        }
        throw new Exception("An invalid Terracotta operation succeeded.");
    }

    // 测试入口：在指定根目录下依次执行全部 Terracotta 测试场景。
    // 全部场景通过后打印 PASS 信息；任一场景失败则抛出异常。
    // Test entry point: executes all Terracotta test scenarios in sequence
    // under the given root directory. Prints a PASS message when all
    // scenarios succeed; throws an exception if any scenario fails.
    public static async Task Run(string root)
    {
        // ── 场景 1：资产名称映射 ──────────────────────────────────────────
        // Scenario 1: Asset name mapping ──────────────────────────────────
        // 验证 macOS (osx/aarch64) 的发布包命名规则。
        // Verify the release package naming rule for macOS (osx/aarch64).
        Check(
            TerracottaManager.AssetName("0.4.2", "osx", "aarch64")
                == "terracotta-0.4.2-macos-arm64-pkg.tar.gz",
            "macOS release mapping"
        );
        // 验证 Linux (linux/x86_64) 的发布包命名规则。
        // Verify the release package naming rule for Linux (linux/x86_64).
        Check(
            TerracottaManager.AssetName("0.4.2", "linux", "x86_64")
                == "terracotta-0.4.2-linux-x86_64-pkg.tar.gz",
            "Linux release mapping"
        );

        // ── 场景 2：路径穿越防护 ──────────────────────────────────────────
        // Scenario 2: Path traversal protection ───────────────────────────
        // 版本号包含 "../" 时应被拒绝（防止路径穿越攻击）。
        // A version string containing "../" should be rejected
        // (prevents path traversal attacks).
        await Rejected(() =>
            Task.FromResult(TerracottaManager.AssetName("../escape", "windows", "x86_64"))
        );

        // ── 场景 3：房间状态判定 ──────────────────────────────────────────
        // Scenario 3: Room state determination ────────────────────────────
        // pending 状态（host-scanning、host-starting、guest-connecting、
        // guest-starting）应使用不确定进度指示器。
        // Pending states (host-scanning, host-starting, guest-connecting,
        // guest-starting) should use an indeterminate progress indicator.
        Check(
            new[] { "host-scanning", "host-starting", "guest-connecting", "guest-starting" }.All(
                TerracottaStatus.IsPending
            ),
            "pending room states use indeterminate progress"
        );
        // 已完成 (host-ok)、异常 (exception)、空闲 (waiting) 状态不应显示
        // 等待进度；guest-ok 应被视为有效房间状态。
        // Completed (host-ok), exception, and idle (waiting) states should
        // not show waiting progress; guest-ok should be a valid room state.
        Check(
            !TerracottaStatus.IsPending("host-ok")
                && !TerracottaStatus.IsPending("exception")
                && !TerracottaStatus.HasRoom("waiting")
                && TerracottaStatus.HasRoom("guest-ok"),
            "completed, idle and failed room states do not show waiting progress"
        );

        // ── 场景 4：显式下载与安装 ────────────────────────────────────────
        // Scenario 4: Explicit download & install ─────────────────────────
        // 获取当前平台的资产名称。
        // Get the asset name for the current platform.
        var name = TerracottaManager.AssetName(
            "0.4.2",
            MinecraftPlatform.OsName,
            MinecraftPlatform.Architecture
        );
        // 在内存中构建一个 TAR.GZ 归档，包含一个可执行文件条目
        // （Windows 下扩展名为 .exe，其他平台无扩展名），内容为 "fixture"。
        // Build an in-memory TAR.GZ archive containing one executable file
        // entry (.exe extension on Windows, none on other platforms) with
        // contents "fixture".
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, true))
        using (var tar = new TarWriter(gzip, leaveOpen: true))
        {
            var executable = name.Replace("-pkg.tar.gz", OperatingSystem.IsWindows() ? ".exe" : "");
            tar.WriteEntry(
                new PaxTarEntry(TarEntryType.RegularFile, executable)
                {
                    DataStream = new MemoryStream("fixture"u8.ToArray()),
                }
            );
        }
        // 创建模拟 HTTP 处理器（返回上述归档）和存储目录。
        // Create a mock HTTP handler (returns the archive above) and a
        // storage directory.
        var transport = new ReleaseHandler(name, buffer.ToArray());
        var store = new Store(Path.Combine(root, "terracotta"));
        using var core = new LauncherCore(store, transport);
        using var manager = new TerracottaManager(store, core);
        // 验证：未安装、未连接、未触发任何下载（不自动下载）。
        // Verify: not installed, not connected, no downloads triggered
        // (no automatic download).
        Check(
            manager.Installed == null && !manager.Connected && transport.Count == 0,
            "no Terracotta automatic download"
        );
        // 未安装时启动应被拒绝。
        // Starting when not installed should be rejected.
        await Rejected(() => manager.Start());
        // 启动不存在的组件不应触发下载。
        // Starting an absent component must not trigger a download.
        Check(transport.Count == 0, "starting an absent component must not download it");
        // 手动安装：下载、校验、解压。
        // Manual install: download, verify, extract.
        await manager.Install(default);
        var installed = manager.Installed ?? throw new Exception("Terracotta did not install.");
        // 验证安装结果：版本号和文件数量正确。
        // Verify install result: version and file count are correct.
        Check(
            installed.Version == "0.4.2" && installed.Files.Count == 1,
            "verified archive installation"
        );

        // ── 场景 5：回滚机制 ──────────────────────────────────────────────
        // Scenario 5: Rollback mechanism ──────────────────────────────────
        // 设置校验和为无效值，安装应失败。
        // Set the checksum to an invalid value; install should fail.
        transport.BadHash = true;
        await Rejected(() => manager.Install(default));
        // 验证：旧版本保留，暂存文件 (install-*) 已清理。
        // Verify: the previous version is preserved and staging files
        // (install-*) are cleaned up.
        Check(
            manager.Installed?.Executable == installed.Executable
                && !Directory.EnumerateDirectories(manager.Root, "install-*").Any(),
            "failed update preserves previous component and removes staging files"
        );
        // 恢复校验和，设置下载取消标志，安装应失败。
        // Restore the checksum, set the download cancellation flag;
        // install should fail.
        transport.BadHash = false;
        transport.DownloadCancelled = true;
        await Rejected(() => manager.Install(default));
        // 验证：组件保留，暂存文件已清理。
        // Verify: the component is preserved and staging files are cleaned
        // up.
        Check(
            manager.Installed?.Executable == installed.Executable
                && !Directory.EnumerateDirectories(manager.Root, "install-*").Any(),
            "cancelled download preserves component and removes staging files"
        );

        // ── 场景 6：元数据篡改防护 ────────────────────────────────────────
        // Scenario 6: Metadata tamper protection ──────────────────────────
        // 篡改元数据中的下载 URL，解析应被拒绝。
        // Tamper with the download URL in the metadata; parsing should be
        // rejected.
        var manifest = transport.Metadata();
        manifest["assets"]![0]!["browser_download_url"] = "https://example.org/terracotta.tar.gz";
        await Rejected(() =>
            Task.FromResult(
                TerracottaManager.ParseRelease(
                    manifest,
                    MinecraftPlatform.OsName,
                    MinecraftPlatform.Architecture
                )
            )
        );
        // 修改已安装的可执行文件内容，启动应被拒绝（完整性校验失败）。
        // Modify the installed executable's contents; starting should be
        // rejected (integrity check failure).
        await File.WriteAllTextAsync(
            Store.SafePath(manager.Root, installed.Executable),
            "modified"
        );
        await Rejected(() => manager.Start());
        // 验证：未连接（被篡改的组件不会被执行）。
        // Verify: not connected (the tampered component is not executed).
        Check(!manager.Connected, "modified component is not executed");
        // 写入不安全的安装元数据（可执行文件路径包含 "../"），
        // 应被忽略（Installed 为 null）。
        // Write unsafe installation metadata (executable path contains
        // "../"); it should be ignored (Installed is null).
        await File.WriteAllTextAsync(
            Path.Combine(manager.Root, "current.json"),
            "{\"Version\":\"0.4.2\",\"Executable\":\"../escape\",\"Files\":{\"../escape\":\"invalid\"}}"
        );
        Check(manager.Installed == null, "unsafe installation metadata is ignored");

        // ── 场景 7：取消令牌 ──────────────────────────────────────────────
        // Scenario 7: Cancellation token ──────────────────────────────────
        // 使用已取消的令牌安装，应被拒绝。
        // Install with an already-cancelled token; should be rejected.
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            await Rejected(() => manager.Install(cancelled.Token));
        }

        // ── 场景 8：回环房间协议 ──────────────────────────────────────────
        // Scenario 8: Loopback room protocol ──────────────────────────────
        // 启动本地 TCP 服务器模拟 Terracotta 上游。
        // Start a local TCP server to simulate the Terracotta upstream.
        await using var server = new LocalServer();
        using var client = new TerracottaManager(store, core);
        // 握手连接：使用实际上游版本语法 "0.4.2"。
        // Handshake connection: use the actual upstream version syntax
        // "0.4.2".
        await client.Connect(server.Port, "0.4.2", default);
        Check(
            client.Connected && client.State?["state"]?.ToString() == "waiting",
            "loopback handshake accepts actual upstream version syntax"
        );
        // 刷新状态：服务器返回 host-ok 状态（含房间和配置文件信息）。
        // Refresh state: the server returns host-ok state (with room and
        // profile information).
        server.State =
            "{\"state\":\"host-ok\",\"index\":2,\"profile_index\":1,\"room\":\"U/fixture\",\"profiles\":[{\"name\":\"Host\"}]}";
        await client.Refresh();
        // 服务器状态回退为 waiting（index 更小），客户端不应用旧状态
        // 覆盖当前房间。
        // The server state regresses to waiting (lower index); the client
        // should not overwrite the current room with the stale state.
        server.State = "{\"state\":\"waiting\",\"index\":1}";
        await client.Refresh();
        Check(
            client.State?["state"]?.ToString() == "host-ok",
            "stale state does not replace current room"
        );
        // 服务器返回相同 index 但不同 profile_index 的 host-ok 状态，
        // 成员列表应更新为 2 人。
        // The server returns host-ok with the same index but a different
        // profile_index; the member list should update to 2.
        server.State =
            "{\"state\":\"host-ok\",\"index\":2,\"profile_index\":2,\"profiles\":[{\"name\":\"Host\"},{\"name\":\"Guest\"}]}";
        await client.Refresh();
        Check(
            TerracottaStatus.Members(client.State).Length == 2,
            "member updates with unchanged state index are displayed"
        );
        // 尝试加入一个不同的房间（U/other），应被拒绝（已有活跃房间）。
        // Try to join a different room (U/other); should be rejected
        // (an active room already exists).
        await Rejected(() => client.JoinRoom("U/other", "Player"));
        Check(
            !server.Paths.Any(p => p.StartsWith("/state/guesting")),
            "cannot replace an active room"
        );
        // 离开当前房间，加入含特殊字符的房间名 "U/a+b&c"，
        // 验证 URL 参数正确转义。
        // Leave the current room, join a room with special characters
        // "U/a+b&c"; verify URL parameters are properly escaped.
        await client.Leave();
        await client.JoinRoom("U/a+b&c", "A & B");
        Check(
            server.Paths.Any(p => p.Contains("room=U%2Fa%2Bb%26c&player=A%20%26%20B")),
            "invitation and player parameters are escaped"
        );
        // 离开房间，创建新房间（作为主机）。
        // Leave the room, create a new room (as host).
        await client.Leave();
        await client.CreateRoom("Player");
        // 主机在扫描 LAN 世界时不应被移除。
        // The host should not be removed while scanning for a LAN world.
        await Rejected(() => client.Remove());
        Check(
            client.State?["state"]?.ToString() == "host-scanning",
            "create waits for Minecraft LAN world"
        );
        // 停止客户端：空控制响应是有效的，停止后状态应清空。
        // Stop the client: empty control responses are valid, and the
        // state should be cleared after stopping.
        await client.Stop();
        Check(
            !client.Connected && client.State == null,
            "empty control responses are valid and stopping clears state"
        );
        // 使用不兼容的版本号 (99.0.0) 连接，应被拒绝。
        // Connect with an incompatible version (99.0.0); should be
        // rejected.
        await Rejected(() => client.Connect(server.Port, "99.0.0", default));
        Check(!client.Connected, "incompatible singleton is not controlled");

        // ── 场景 9：组件移除 ──────────────────────────────────────────────
        // Scenario 9: Component removal ───────────────────────────────────
        // 在存储目录中创建一个无关文件，验证移除时不会被删除。
        // Create an unrelated file in the storage directory; verify it is
        // not deleted during removal.
        var unrelated = Path.Combine(store.Root, "keep.txt");
        await File.WriteAllTextAsync(unrelated, "keep");
        // 移除 Terracotta 组件。
        // Remove the Terracotta component.
        await manager.Remove();
        // 验证：组件目录已删除、Installed 为 null、无关文件保留。
        // Verify: the component directory is deleted, Installed is null,
        // and the unrelated file is preserved.
        Check(
            !Directory.Exists(manager.Root) && manager.Installed == null && File.Exists(unrelated),
            "removal deletes only the managed component and restores the download state"
        );
        // 验证：本地房间操作未触发任何公共下载（共 6 次请求均为
        // 元数据/状态查询，非下载）。
        // Verify: local room operations did not trigger any public
        // downloads (all 6 requests were metadata/state queries, not
        // downloads).
        Check(transport.Count == 6, "local room operations do not request public downloads");
        // 全部场景通过，打印 PASS 信息。
        // All scenarios passed; print the PASS message.
        Console.WriteLine(
            "PASS Terracotta explicit download, integrity, rollback, cancellation and loopback room protocol"
        );
    }

    // 模拟 HTTP 消息处理器：模拟 GitHub Releases API 的元数据查询和
    // 归档文件下载。
    // Mock HTTP message handler: simulates GitHub Releases API metadata
    // queries and archive file downloads.
    // asset: 资产名称（用于匹配元数据）；archive: 归档文件字节。
    // asset: asset name (used to match metadata); archive: archive file
    // bytes.
    sealed class ReleaseHandler(string asset, byte[] archive) : HttpMessageHandler
    {
        // 请求计数（用于验证下载行为）。
        // Request count (used to verify download behavior).
        public int Count;
        // 设为 true 时返回无效的 SHA256 校验和（全零），用于测试回滚。
        // When set to true, returns an invalid SHA256 checksum (all zeros)
        // to test rollback.
        public bool BadHash;
        // 设为 true 时下载请求抛出 OperationCanceledException，
        // 用于测试取消回滚。
        // When set to true, download requests throw
        // OperationCanceledException to test cancellation rollback.
        public bool DownloadCancelled;

        // 构建 GitHub Releases API 格式的元数据 JSON。
        // 包含 tag_name 和 assets 数组（含名称、大小、SHA256 校验和、
        // 下载 URL）。
        // Builds GitHub Releases API format metadata JSON.
        // Contains tag_name and an assets array (with name, size, SHA256
        // checksum, and download URL).
        public JsonNode Metadata() =>
            new JsonObject
            {
                ["tag_name"] = "v0.4.2",
                ["assets"] = new JsonArray(
                    new JsonObject
                    {
                        ["name"] = asset,
                        ["size"] = archive.Length,
                        ["digest"] =
                            "sha256:"
                            + (
                                BadHash
                                    ? new string('0', 64)
                                    : Convert.ToHexString(SHA256.HashData(archive))
                            ),
                        ["browser_download_url"] =
                            TerracottaManager.SourceUrl + "/releases/download/v0.4.2/" + asset,
                    }
                ),
            };

        // 处理 HTTP 请求：
        //   - 请求 api.github.com 时返回元数据 JSON；
        //   - 其他请求返回归档文件字节；
        //   - 若 DownloadCancelled 为 true 且非元数据请求，
        //     抛出 OperationCanceledException。
        // Handles HTTP requests:
        //   - Returns metadata JSON for api.github.com requests;
        //   - Returns archive file bytes for other requests;
        //   - Throws OperationCanceledException if DownloadCancelled is
        //     true and the request is not a metadata query.
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Count++;
            // 判断是否为元数据请求（目标主机为 api.github.com）。
            // Determine whether this is a metadata request (target host is
            // api.github.com).
            var metadata = request.RequestUri!.Host == "api.github.com";
            if (!metadata && DownloadCancelled)
                throw new OperationCanceledException();
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = metadata
                        ? new StringContent(Metadata().ToJsonString())
                        : new ByteArrayContent(archive),
                }
            );
        }
    }

    // 本地 TCP 服务器：模拟 Terracotta 上游的房间协议端点。
    // 监听回环地址上的随机端口，处理以下路径：
    //   - /meta：返回版本信息 {"version":"0.4.2"}；
    //   - /state：返回当前房间状态 JSON；
    //   - /state/*：根据子路径返回不同状态（ide→waiting、
    //     scanning→host-scanning、其他→guest-connecting），
    //     并递增状态索引。
    // Local TCP server: simulates the Terracotta upstream room protocol
    // endpoints. Listens on a random port on the loopback address and
    // handles the following paths:
    //   - /meta: returns version info {"version":"0.4.2"};
    //   - /state: returns the current room state JSON;
    //   - /state/*: returns different states based on the sub-path
    //     (ide→waiting, scanning→host-scanning, others→guest-connecting),
    //     and increments the state index.
    sealed class LocalServer : IAsyncDisposable
    {
        // TCP 监听器：绑定回环地址，端口 0 表示由系统分配随机端口。
        // TCP listener: bound to the loopback address; port 0 means the
        // system assigns a random port.
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        // 生命周期取消令牌源：用于停止服务器。
        // Lifetime cancellation token source: used to stop the server.
        readonly CancellationTokenSource lifetime = new();
        // 服务循环任务：持续接受连接并处理请求。
        // Serve loop task: continuously accepts connections and handles
        // requests.
        readonly Task loop;
        // 状态索引：每次 /state/* 请求时递增，用于模拟状态变化。
        // State index: incremented on each /state/* request to simulate
        // state changes.
        long index = 3;
        // 当前房间状态 JSON（可由测试代码修改）。
        // Current room state JSON (modifiable by test code).
        public string State = "{\"state\":\"waiting\",\"index\":0}";
        // 记录所有收到的请求路径（用于验证 URL 转义等）。
        // Records all received request paths (used to verify URL escaping,
        // etc.).
        public ConcurrentQueue<string> Paths = new();
        // 获取监听端口号。
        // Gets the listening port number.
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        // 构造函数：启动监听器并启动服务循环。
        // Constructor: starts the listener and the serve loop.
        public LocalServer()
        {
            listener.Start();
            loop = Serve();
        }

        // 服务循环：持续接受 TCP 连接，解析 HTTP 请求行和头部，
        // 根据路径返回对应的响应体。
        // Serve loop: continuously accepts TCP connections, parses the
        // HTTP request line and headers, and returns the corresponding
        // response body based on the path.
        async Task Serve()
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    // 接受新的 TCP 连接。
                    // Accept a new TCP connection.
                    using var socket = await listener.AcceptTcpClientAsync(lifetime.Token);
                    using var stream = socket.GetStream();
                    // 创建 ASCII 编码的流读取器（1KB 缓冲区）。
                    // Create an ASCII-encoded stream reader (1KB buffer).
                    using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                    // 读取请求行（如 "GET /state HTTP/1.1"），提取路径。
                    // Read the request line (e.g. "GET /state HTTP/1.1")
                    // and extract the path.
                    var line = await reader.ReadLineAsync(lifetime.Token);
                    var path = line!.Split(' ')[1];
                    Paths.Enqueue(path);
                    // 读取并丢弃请求头部（直到空行）。
                    // Read and discard request headers (until an empty
                    // line).
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(lifetime.Token))) { }
                    // 根据路径确定响应体。
                    // Determine the response body based on the path.
                    var body = "";
                    if (path == "/meta")
                        // /meta：返回版本信息。
                        // /meta: return version info.
                        body = "{\"version\":\"0.4.2\"}";
                    else if (path == "/state")
                        // /state：返回当前房间状态。
                        // /state: return the current room state.
                        body = State;
                    else if (path.StartsWith("/state/"))
                    {
                        // /state/*：根据子路径返回不同状态，
                        // 并更新 State 为新的 JSON（含递增的 index）。
                        // /state/*: return different states based on the
                        // sub-path, and update State to new JSON with an
                        // incremented index.
                        var state =
                            path.StartsWith("/state/ide") ? "waiting"
                            : path.StartsWith("/state/scanning") ? "host-scanning"
                            : "guest-connecting";
                        State = new JsonObject
                        {
                            ["state"] = state,
                            ["index"] = index++,
                        }.ToJsonString();
                    }
                    // 写入 HTTP 响应头（200 OK、Content-Length、
                    // Connection: close）。
                    // Write the HTTP response headers (200 OK,
                    // Content-Length, Connection: close).
                    var bytes = Encoding.UTF8.GetBytes(body);
                    await stream.WriteAsync(
                        Encoding.ASCII.GetBytes(
                            $"HTTP/1.1 200 OK\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"
                        ),
                        lifetime.Token
                    );
                    // 写入响应体。
                    // Write the response body.
                    await stream.WriteAsync(bytes, lifetime.Token);
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }

        // 异步释放：取消生命周期令牌、停止监听器、等待服务循环结束、
        // 释放令牌源。
        // Async dispose: cancel the lifetime token, stop the listener,
        // wait for the serve loop to finish, and dispose the token source.
        public async ValueTask DisposeAsync()
        {
            lifetime.Cancel();
            listener.Stop();
            await loop;
            lifetime.Dispose();
        }
    }
}
