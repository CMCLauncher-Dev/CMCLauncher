// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 实例传输：通过局域网（TLS + 配对码）在设备之间发送/接收 Minecraft 实例。
// 支持单实例与批量传输、UDP 广播发现、热点模式、导入回执与进度回调。
//
// Instance transfer: sends/receives Minecraft instances between devices over
// the local network (TLS + pairing code). Supports single-instance and batch
// transfer, UDP broadcast discovery, hotspot mode, import receipts, and
// progress callbacks.
// ============================================================================

using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CMCLauncher;

/// <summary>
/// 实例传输：通过局域网在设备之间发送/接收 Minecraft 实例。
/// </summary>
/// <summary>
/// Instance transfer: sends/receives Minecraft instances between devices
/// over the local network.
/// </summary>
public static class InstanceTransfer
{
    // 传输空闲超时：30 秒无数据则判定连接断开。
    // Transfer idle timeout: a connection is considered broken if no data
    // is received for 30 seconds.
    static readonly TimeSpan TransferIdleTimeout = TimeSpan.FromSeconds(30);
    // UDP 广播发现端口。
    // UDP broadcast discovery port.
    const int DiscoveryPort = 45837;
    // 传输归档最大 64GB。
    // Maximum transfer archive size: 64GB.
    const long MaxArchiveBytes = 64L * 1024 * 1024 * 1024;
    // UDP 发现请求/响应魔数。
    // UDP discovery request/response magic numbers.
    static readonly byte[] DiscoveryRequest = "CMCLauncher.InstanceTransfer.1?"u8.ToArray();
    // 旧版连接请求魔数（无回执支持）。
    // Legacy connection request magic (no receipt support).
    static readonly byte[] LegacyConnectionRequest = "CMC.PairRequest1"u8.ToArray();
    // 新版连接请求魔数（支持回执）。
    // New connection request magic (supports receipts).
    static readonly byte[] ConnectionRequest = "CMC.PairRequest2"u8.ToArray();
    // 传输运行时目录名（归档内）。
    // Transfer runtime directory name (inside the archive).
    internal const string RuntimeFolder = ".cmc-transfer-runtime";
    // 单实例/批量清单文件名。
    // Single-instance / batch manifest file names.
    const string Manifest = "instance.json";
    const string BatchManifest = "instances.json";
    // 清单最大 1MB。
    // Maximum manifest size: 1MB.
    const int MaxManifestBytes = 1024 * 1024;

    /// <summary>
    /// 传输选择：实例 + 要传输的内容路径列表。
    /// </summary>
    /// <summary>
    /// Transfer selection: instance + list of content paths to transfer.
    /// </summary>
    public sealed record Selection(Instance Instance, IReadOnlyCollection<string> Paths);

    /// <summary>
    /// 可传输的内容类别及其对应的游戏目录路径。
    /// </summary>
    /// <summary>
    /// Transferable content categories and their corresponding game
    /// directory paths.
    /// </summary>
    public static IReadOnlyList<(string Label, string[] Paths)> Content { get; } =
    [
        ("Worlds", ["saves"]),
        ("Mods and mod configuration", ["mods", "config", "defaultconfigs", "scripts", "kubejs"]),
        ("Resource packs and shaders", ["resourcepacks", "shaderpacks"]),
        (
            "Game settings and multiplayer servers",
            ["options.txt", "optionsof.txt", "optionsshaders.txt", "servers.dat"]
        ),
        ("Screenshots and schematics", ["screenshots", "schematics"]),
    ];

    // 实例档案：传输时携带的元数据。
    // Instance profile: metadata carried during transfer.
    sealed record Profile(
        string Name,
        string Description,
        string GameVersion,
        string Loader,
        string? LoaderVersion,
        bool HasRuntime = false
    );

    /// <summary>
    /// 发送实例：打包为 ZIP 归档，通过 TLS TCP 监听等待接收方连接。
    /// 支持 UDP 广播发现、热点模式、配对码验证与导入回执。
    /// </summary>
    /// <summary>
    /// Sends instances: packs them into a ZIP archive and listens over TLS
    /// TCP for the receiver to connect. Supports UDP broadcast discovery,
    /// hotspot mode, pairing code verification, and import receipts.
    /// </summary>
    /// <param name="store">存储实例。/ Store instance.</param>
    /// <param name="selections">要传输的实例选择列表。/ List of instance selections to transfer.</param>
    /// <param name="discoverable">是否通过 UDP 广播可被发现。/ Whether to be discoverable via UDP broadcast.</param>
    /// <param name="ready">就绪回调（地址列表 + 配对码）。/ Ready callback (address list + pairing code).</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <param name="confirm">连接确认回调（可选）。/ Connection confirmation callback (optional).</param>
    /// <param name="progress">进度回调（已传输/总字节）。/ Progress callback (transferred/total bytes).</param>
    /// <param name="fullRuntime">完整运行时（可选，包含游戏运行时文件）。/ Full runtime (optional, includes game runtime files).</param>
    /// <param name="startHotspot">启动热点回调（可选）。/ Start hotspot callback (optional).</param>
    public static async Task Send(
        Store store,
        IReadOnlyList<Selection> selections,
        bool discoverable,
        Action<string, string> ready,
        CancellationToken ct,
        Func<string, string, CancellationToken, Task<bool>>? confirm = null,
        Action<long, long>? progress = null,
        LauncherCore? fullRuntime = null,
        Func<CancellationToken, Task<TransferHotspot>>? startHotspot = null
    )
    {
        if (selections.Count == 0)
            throw new ArgumentException("Select at least one instance.", nameof(selections));
        // 为每个选中的实例创建档案，校验名称合法性。
        // Creates a profile for each selected instance, validating name
        // legality.
        var profiles = selections
            .Select(selection =>
            {
                var profile = CreateProfile(selection.Instance) with { HasRuntime = fullRuntime != null };
                if (SelectionError(selection.Instance) is { } error)
                    throw new InvalidDataException(profile.Name + ": " + error);
                return profile;
            })
            .ToArray();
        var batch = profiles.Length > 1;
        // 序列化清单（单实例用 instance.json，批量用 instances.json）。
        // Serializes the manifest (instance.json for single, instances.json
        // for batch).
        var manifestBytes = batch
            ? JsonSerializer.SerializeToUtf8Bytes(profiles)
            : JsonSerializer.SerializeToUtf8Bytes(profiles[0]);
        if (manifestBytes.Length > (batch ? MaxManifestBytes : 64 * 1024))
            throw new InvalidDataException("Instance metadata is too large.");
        // 允许传输的内容路径白名单。
        // Whitelist of allowed transfer content paths.
        var allowed = Content.SelectMany(x => x.Paths).ToHashSet(StringComparer.Ordinal);
        var file = Path.GetTempFileName();
        try
        {
            // 创建 ZIP 归档：先写入清单，再逐个打包选中的内容。
            // Creates the ZIP archive: writes the manifest first, then packs
            // each selected content item.
            using var payload = File.Open(
                file,
                FileMode.Truncate,
                FileAccess.ReadWrite,
                FileShare.None
            );
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var entry = zip.CreateEntry(batch ? BatchManifest : Manifest).Open())
                    await entry.WriteAsync(manifestBytes, ct);
                long remaining = MaxArchiveBytes;
                for (var index = 0; index < selections.Count; index++)
                {
                    var selection = selections[index];
                    var root = store.GameDirectory(selection.Instance);
                    // 批量传输时每个实例有独立前缀目录。
                    // In batch transfer, each instance has its own prefix
                    // directory.
                    var prefix = batch ? EntryPrefix(index) : "";
                    // 包含完整运行时文件（versions/assets/libraries）。
                    // Includes full runtime files (versions/assets/libraries).
                    if (fullRuntime != null)
                    {
                        var runtime = await fullRuntime.PrepareTransferRuntime(selection.Instance, ct);
                        var runtimePrefix = prefix + RuntimeFolder + "/";
                        var profileBytes = JsonSerializer.SerializeToUtf8Bytes(runtime.Profile);
                        remaining -= profileBytes.Length;
                        if (remaining < 0)
                            throw new IOException("Transfer archive is too large.");
                        using (var entry = zip.CreateEntry(runtimePrefix + "profile.json").Open())
                            await entry.WriteAsync(profileBytes, ct);
                        foreach (var path in runtime.Files)
                            remaining = await Pack(zip, runtime.Root, runtimePrefix, path, remaining, ct, required: true);
                    }
                    // 打包用户选择的内容路径。
                    // Packs the user-selected content paths.
                    foreach (var path in selection.Paths.Distinct(StringComparer.Ordinal))
                    {
                        if (!allowed.Contains(path))
                            throw new InvalidDataException("Invalid transfer content.");
                        remaining = await Pack(zip, root, prefix, path, remaining, ct);
                    }
                }
            }
            if (payload.Length > MaxArchiveBytes)
                throw new IOException("Transfer archive is too large.");

            // 热点模式：记录启动前的网络地址，启动后检测新增地址。
            // Hotspot mode: records network addresses before startup, then
            // detects new addresses after startup.
            var previousAddresses = startHotspot == null
                ? null
                : Addresses().Select(x => x.Address).ToHashSet();
            await using var hotspot = startHotspot == null ? null : await startHotspot(ct);
            var hotspotAddresses = Array.Empty<IPAddress>();
            if (previousAddresses != null)
            {
                // 最多等待 5 秒（20 次 × 250ms）检测热点新地址。
                // Waits up to 5 seconds (20 × 250ms) to detect the hotspot's
                // new address.
                for (var attempt = 0; attempt < 20; attempt++)
                {
                    hotspotAddresses = Addresses().Select(x => x.Address)
                        .Where(address => !previousAddresses.Contains(address)).ToArray();
                    if (hotspotAddresses.Length > 0)
                        break;
                    await Task.Delay(250, ct);
                }
            }
            ct.ThrowIfCancellationRequested();
            // 生成自签名 TLS 证书（有效期 1 小时）与 16 字节配对密钥。
            // Generates a self-signed TLS certificate (1-hour validity) and a
            // 16-byte pairing secret.
            using var key = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=CMCLauncher Instance Transfer",
                key,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1
            );
            using var generated = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddMinutes(-5),
                DateTimeOffset.UtcNow.AddHours(1)
            );
            using var windowsCertificate = OperatingSystem.IsWindows()
                ? ImportServerCertificate(generated)
                : null;
            var certificate = windowsCertificate ?? generated;
            var secret = RandomNumberGenerator.GetBytes(16);
            // 配对码 = 证书哈希前 16 字节 + 密钥（共 64 个十六进制字符）。
            // Pairing code = first 16 bytes of certificate hash + secret
            // (64 hex characters total).
            var code =
                Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256).AsSpan(0, 16))
                + "-"
                + Convert.ToHexString(secret);
            var listener = new TcpListener(IPAddress.Any, 0);
            listener.Start();
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task discovery = Task.CompletedTask;
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                // 启用 UDP 广播发现（如果请求了可发现或热点模式）。
                // Enables UDP broadcast discovery (if discoverable or hotspot
                // mode was requested).
                if (discoverable || hotspot != null)
                    discovery = Advertise(port, lifetime.Token);
                // 通知 UI 就绪：显示监听地址与配对码。
                // Notifies the UI that it is ready: displays the listening
                // address and pairing code.
                ready(
                    string.Join(
                        "  ",
                        (hotspotAddresses.Length > 0 ? hotspotAddresses : Addresses().Select(x => x.Address))
                            .DefaultIfEmpty(IPAddress.Loopback)
                            .Select(x => new IPEndPoint(x, port))
                    ),
                    code
                );
                // 主循环：接受连接 → TLS 握手 → 配对验证 → 传输归档 → 等待回执。
                // Main loop: accept connection → TLS handshake → pairing
                // verification → transfer archive → wait for receipt.
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync().WaitAsync(ct);
                    using var stream = new SslStream(client.GetStream());
                    var awaitingReceipt = false;
                    try
                    {
                        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        handshake.CancelAfter(TimeSpan.FromSeconds(5));
                        await stream.AuthenticateAsServerAsync(
                            new SslServerAuthenticationOptions { ServerCertificate = certificate },
                            handshake.Token
                        );
                        // 读取接收方发送的配对数据（密钥或连接请求）。
                        // Reads the pairing data sent by the receiver (secret
                        // or connection request).
                        var supplied = new byte[secret.Length];
                        await ReadExactly(stream, supplied, handshake.Token);
                        var supportsReceipt = supplied.AsSpan().SequenceEqual(ConnectionRequest);
                        // 新版协议：接收方发送连接请求 + 随机数，发送方确认。
                        // New protocol: receiver sends connection request +
                        // nonce, sender confirms.
                        if (
                            confirm != null
                            && (
                                supportsReceipt
                                || supplied.AsSpan().SequenceEqual(LegacyConnectionRequest)
                            )
                        )
                        {
                            var nonce = new byte[32];
                            await ReadExactly(stream, nonce, handshake.Token);
                            using var approval = CancellationTokenSource.CreateLinkedTokenSource(
                                ct
                            );
                            approval.CancelAfter(TimeSpan.FromSeconds(60));
                            // 计算连接验证值（证书哈希 + 随机数的 SHA256 前 6 字节）。
                            // Computes the connection verification value
                            // (SHA256 of certificate hash + nonce, first 6
                            // bytes).
                            var verification = ConnectionVerification(
                                certificate.GetCertHash(HashAlgorithmName.SHA256),
                                nonce
                            );
                            var approved = await confirm(
                                    client.Client.RemoteEndPoint!.ToString()!,
                                    verification,
                                    approval.Token
                                )
                                .WaitAsync(approval.Token);
                            await stream.WriteAsync(
                                new byte[] { approved ? (byte)1 : (byte)0 },
                                approval.Token
                            );
                            if (!approved)
                                continue;
                        }
                        // 旧版协议：直接比较配对密钥。
                        // Legacy protocol: directly compares the pairing
                        // secret.
                        else if (!CryptographicOperations.FixedTimeEquals(supplied, secret))
                            continue;
                        // 发送归档大小（8 字节大端），然后流式传输归档内容。
                        // Sends the archive size (8 bytes big-endian), then
                        // streams the archive content.
                        var size = new byte[sizeof(long)];
                        BinaryPrimitives.WriteInt64BigEndian(size, payload.Length);
                        await stream.WriteAsync(size, ct);
                        payload.Position = 0;
                        await CopyExactly(
                            payload,
                            stream,
                            payload.Length,
                            ct,
                            progress,
                            TransferIdleTimeout
                        );
                        // 新版协议：等待接收方导入回执（成功/失败）。
                        // New protocol: waits for the receiver's import
                        // receipt (success/failure).
                        if (supportsReceipt)
                        {
                            awaitingReceipt = true;
                            using var receiptTimeout =
                                CancellationTokenSource.CreateLinkedTokenSource(ct);
                            receiptTimeout.CancelAfter(TimeSpan.FromMinutes(30));
                            var receipt = new byte[1];
                            try
                            {
                                await ReadExactly(stream, receipt, receiptTimeout.Token);
                            }
                            catch (Exception ex)
                                when (!ct.IsCancellationRequested
                                    && ex is IOException or OperationCanceledException
                                )
                            {
                                throw new IOException(
                                    "The receiving device did not confirm the import.",
                                    ex
                                );
                            }
                            if (receipt[0] != 1)
                                throw new IOException(
                                    "The receiving device could not import the archive."
                                );
                        }
                        return;
                    }
                    catch (Exception ex)
                        when (!ct.IsCancellationRequested
                            && !awaitingReceipt
                            && ex
                                is IOException
                                    or System.Security.Authentication.AuthenticationException
                                    or OperationCanceledException
                        )
                    {
                        // 连接失败不影响后续连接（继续监听）。
                        // A failed connection does not affect subsequent
                        // connections (keeps listening).
                    }
                }
            }
            finally
            {
                lifetime.Cancel();
                listener.Stop();
                await discovery;
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    // Windows Schannel 需要用户密钥库中的密钥，导入的证书拥有其生命周期。
    // Windows Schannel requires a key in the user key store; the imported
    // certificate owns its lifetime.
    static X509Certificate2 ImportServerCertificate(X509Certificate2 source)
    {
        var pfx = source.Export(X509ContentType.Pfx);
        try
        {
            return new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.UserKeySet);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    // 枚举所有活动的 IPv4 单播地址（排除回环）。
    // Enumerates all active IPv4 unicast addresses (excluding loopback).
    static IEnumerable<UnicastIPAddressInformation> Addresses() =>
        NetworkInterface
            .GetAllNetworkInterfaces()
            .Where(x =>
                x.OperationalStatus == OperationalStatus.Up
                && x.NetworkInterfaceType != NetworkInterfaceType.Loopback
            )
            .SelectMany(x => x.GetIPProperties().UnicastAddresses)
            .Where(x => x.Address.AddressFamily == AddressFamily.InterNetwork);

    // UDP 广播广告：循环接收发现请求并响应监听端口。
    // UDP broadcast advertisement: loops receiving discovery requests and
    // responds with the listening port.
    static async Task Advertise(int port, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(DiscoveryPort);
            var response = new byte[DiscoveryRequest.Length + sizeof(ushort)];
            DiscoveryRequest.CopyTo(response, 0);
            BinaryPrimitives.WriteUInt16BigEndian(
                response.AsSpan(DiscoveryRequest.Length),
                (ushort)port
            );
            while (true)
            {
                var message = await udp.ReceiveAsync(ct);
                if (message.Buffer.AsSpan().SequenceEqual(DiscoveryRequest))
                    await udp.SendAsync(response, message.RemoteEndPoint, ct);
            }
        }
        catch (SocketException)
        {
            // UDP 广播不可用时，直接连接仍然可用。
            // When UDP broadcast is unavailable, direct connection remains
            // available.
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>
    /// 发现局域网中的发送方：向所有子网广播发现请求，收集响应地址。
    /// </summary>
    /// <summary>
    /// Discovers senders on the local network: broadcasts discovery
    /// requests to all subnets and collects responding addresses.
    /// </summary>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <returns>发现的发送方地址列表（IP:Port 格式）。/ List of discovered sender addresses (IP:Port format).</returns>
    public static async Task<string[]> Discover(CancellationToken ct)
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        // 收集所有子网广播地址。
        // Collects all subnet broadcast addresses.
        var addresses = new HashSet<IPAddress> { IPAddress.Broadcast };
        foreach (var network in Addresses())
        {
            var ip = network.Address.GetAddressBytes();
            var mask = network.IPv4Mask.GetAddressBytes();
            for (var i = 0; i < ip.Length; i++)
                ip[i] |= (byte)~mask[i];
            addresses.Add(new IPAddress(ip));
        }
        // 向所有广播地址发送发现请求。
        // Sends discovery requests to all broadcast addresses.
        foreach (var address in addresses)
        {
            try
            {
                await udp.SendAsync(DiscoveryRequest, new IPEndPoint(address, DiscoveryPort), ct);
            }
            catch (SocketException) { }
        }
        // 收集响应（3 秒超时）。
        // Collects responses (3-second timeout).
        var devices = new HashSet<string>();
        try
        {
            while (true)
            {
                var message = await udp.ReceiveAsync(timeout.Token);
                if (
                    message.Buffer.Length != DiscoveryRequest.Length + sizeof(ushort)
                    || !message
                        .Buffer.AsSpan(0, DiscoveryRequest.Length)
                        .SequenceEqual(DiscoveryRequest)
                )
                    continue;
                var port = BinaryPrimitives.ReadUInt16BigEndian(
                    message.Buffer.AsSpan(DiscoveryRequest.Length)
                );
                if (port != 0)
                    devices.Add(new IPEndPoint(message.RemoteEndPoint.Address, port).ToString());
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        return devices.OrderBy(x => x).ToArray();
    }

    // 解析 IPv4 端点地址（必须包含端口）。
    // Parses an IPv4 endpoint address (must include a port).
    static bool TryParseEndpoint(string address, out IPEndPoint? endpoint) =>
        IPEndPoint.TryParse(address, out endpoint)
        && endpoint.AddressFamily == AddressFamily.InterNetwork
        && endpoint.Port != 0
        && address.Contains(':');

    /// <summary>
    /// 规范化配对码：去除空白与零宽字符，处理各种 Unicode 连字符变体。
    /// </summary>
    /// <summary>
    /// Normalizes the pairing code: removes whitespace and zero-width
    /// characters, handles various Unicode hyphen variants.
    /// </summary>
    /// <param name="code">原始配对码。/ Original pairing code.</param>
    /// <param name="normalized">规范化后的配对码（64 个十六进制字符）。/ Normalized pairing code (64 hex characters).</param>
    /// <returns>是否有效。/ Whether it is valid.</returns>
    public static bool TryNormalizePairingCode(string? code, out string normalized)
    {
        normalized = string.Concat(
            (code ?? "").Where(c => !char.IsWhiteSpace(c) && c != '\u200B' && c != '\uFEFF')
        );
        // 处理 65 字符（含连字符）的情况：去除第 33 位的连字符。
        // Handles the 65-character (with hyphen) case: removes the hyphen at
        // position 33.
        if (
            normalized.Length == 65
            && normalized[32]
                is '-'
                    or '\u2010'
                    or '\u2011'
                    or '\u2012'
                    or '\u2013'
                    or '\u2014'
                    or '\u2212'
                    or '\uFF0D'
        )
            normalized = normalized.Remove(32, 1);
        return normalized.Length == 64 && normalized.All(Uri.IsHexDigit);
    }

    /// <summary>
    /// 接收实例（配对码模式）：连接发送方，验证配对码，下载并导入归档。
    /// </summary>
    /// <summary>
    /// Receives instances (pairing code mode): connects to the sender,
    /// verifies the pairing code, downloads and imports the archive.
    /// </summary>
    /// <param name="store">存储实例。/ Store instance.</param>
    /// <param name="address">发送方地址（IP:Port）。/ Sender address (IP:Port).</param>
    /// <param name="code">配对码。/ Pairing code.</param>
    /// <param name="installing">安装回调。/ Installing callback.</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <returns>导入的实例列表。/ List of imported instances.</returns>
    public static Task<IReadOnlyList<Instance>> Receive(
        Store store,
        string address,
        string code,
        Action installing,
        CancellationToken ct
    ) => ReceiveCore(store, address, code, null, installing, ct, null);

    /// <summary>
    /// 请求接收实例（审批模式）：连接发送方，发送连接请求，等待审批后下载。
    /// </summary>
    /// <summary>
    /// Requests to receive instances (approval mode): connects to the
    /// sender, sends a connection request, waits for approval, then
    /// downloads.
    /// </summary>
    /// <param name="store">存储实例。/ Store instance.</param>
    /// <param name="address">发送方地址（IP:Port）。/ Sender address (IP:Port).</param>
    /// <param name="awaitingApproval">等待审批回调（显示验证值）。/ Awaiting approval callback (displays verification value).</param>
    /// <param name="installing">安装回调。/ Installing callback.</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <param name="progress">进度回调（可选）。/ Progress callback (optional).</param>
    /// <returns>导入的实例列表。/ List of imported instances.</returns>
    public static Task<IReadOnlyList<Instance>> RequestReceive(
        Store store,
        string address,
        Action<string> awaitingApproval,
        Action installing,
        CancellationToken ct,
        Action<long, long>? progress = null
    ) => ReceiveCore(store, address, null, awaitingApproval, installing, ct, progress);

    // 接收核心逻辑：连接 → TLS 握手 → 配对/审批 → 下载归档 → 解包导入。
    // Receive core logic: connect → TLS handshake → pairing/approval →
    // download archive → unpack and import.
    static async Task<IReadOnlyList<Instance>> ReceiveCore(
        Store store,
        string address,
        string? code,
        Action<string>? awaitingApproval,
        Action installing,
        CancellationToken ct,
        Action<long, long>? progress
    )
    {
        if (!TryParseEndpoint(address.Trim(), out var endpoint))
            throw new FormatException("Enter an IPv4 address and port.");
        byte[]? fingerprint = null;
        byte[]? secret = null;
        // 配对码模式：解析配对码为证书指纹 + 密钥。
        // Pairing code mode: parses the pairing code into certificate
        // fingerprint + secret.
        if (awaitingApproval == null)
        {
            if (!TryNormalizePairingCode(code, out var normalized))
                throw new FormatException(
                    "Copy the full pairing code from the sending device and try again."
                );
            fingerprint = Convert.FromHexString(normalized[..32]);
            secret = Convert.FromHexString(normalized[32..]);
        }
        using var client = new TcpClient();
        using var stream = await Connect(client, endpoint!, fingerprint, ct);
        var size = new byte[sizeof(long)];
        using (var pairing = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            // 配对超时：配对码模式 10 秒，审批模式 65 秒。
            // Pairing timeout: 10 seconds for pairing code mode, 65 seconds
            // for approval mode.
            pairing.CancelAfter(TimeSpan.FromSeconds(awaitingApproval == null ? 10 : 65));
            try
            {
                // 审批模式：发送连接请求 + 随机数，等待发送方审批。
                // Approval mode: sends connection request + nonce, waits for
                // sender approval.
                if (awaitingApproval != null)
                {
                    var nonce = RandomNumberGenerator.GetBytes(32);
                    var certificateHash = stream.RemoteCertificate!.GetCertHash(
                        HashAlgorithmName.SHA256
                    );
                    await stream.WriteAsync(ConnectionRequest, pairing.Token);
                    await stream.WriteAsync(nonce, pairing.Token);
                    // 显示验证值供用户与发送方核对。
                    // Displays the verification value for the user to check
                    // against the sender.
                    awaitingApproval(ConnectionVerification(certificateHash, nonce));
                    var decision = new byte[1];
                    await ReadExactly(stream, decision, pairing.Token);
                    if (decision[0] != 1)
                        throw new IOException(
                            "The sending device declined the connection request."
                        );
                }
                // 配对码模式：直接发送密钥。
                // Pairing code mode: directly sends the secret.
                else
                    await stream.WriteAsync(secret!, pairing.Token);
                await ReadExactly(stream, size, pairing.Token);
            }
            catch (EndOfStreamException ex)
            {
                throw new IOException(
                    "The sender rejected pairing or disconnected. Make sure both devices use the same launcher version.",
                    ex
                );
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw new IOException(
                    "The sender did not respond to pairing. Keep the sending page open and try again.",
                    ex
                );
            }
        }
        var length = BinaryPrimitives.ReadInt64BigEndian(size);
        if (length <= 0 || length > MaxArchiveBytes)
            throw new InvalidDataException("Invalid transfer archive size.");

        var archiveReceived = false;
        var file = Path.GetTempFileName();
        try
        {
            // 下载归档到临时文件。
            // Downloads the archive to a temp file.
            using var payload = File.Open(
                file,
                FileMode.Truncate,
                FileAccess.ReadWrite,
                FileShare.None
            );
            try
            {
                await CopyExactly(stream, payload, length, ct, progress, TransferIdleTimeout);
            }
            catch (IOException ex) when (!ct.IsCancellationRequested)
            {
                throw new IOException(
                    "Could not receive the complete archive. Check the connection and free disk space, then retry.",
                    ex
                );
            }
            archiveReceived = true;
            payload.Position = 0;
            // 解析归档：读取清单，验证内容，按实例分组。
            // Parses the archive: reads the manifest, validates content,
            // groups by instance.
            using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
            var batch = zip.GetEntry(BatchManifest);
            var manifest = batch ?? zip.GetEntry(Manifest);
            if (
                manifest == null
                || manifest.Length > (batch == null ? 64 * 1024 : MaxManifestBytes)
            )
                throw new InvalidDataException("Invalid instance metadata.");
            Profile[] profiles;
            using (var metadata = manifest.Open())
            {
                profiles =
                    batch == null
                        ?
                        [
                            await JsonSerializer.DeserializeAsync<Profile>(
                                metadata,
                                cancellationToken: ct
                            ) ?? throw new InvalidDataException("Missing instance metadata."),
                        ]
                        : await JsonSerializer.DeserializeAsync<Profile[]>(
                            metadata,
                            cancellationToken: ct
                        ) ?? throw new InvalidDataException("Missing instance metadata.");
            }
            if (profiles.Length == 0)
                throw new InvalidDataException("Missing instance metadata.");
            foreach (var profile in profiles)
                Validate(profile);

            // 按前缀分组归档条目（批量传输时每个实例有独立前缀）。
            // Groups archive entries by prefix (each instance has its own
            // prefix in batch transfer).
            var entries = new Dictionary<string, List<ZipArchiveEntry>>(StringComparer.Ordinal);
            for (var index = 0; index < profiles.Length; index++)
                entries.Add(batch == null ? "" : EntryPrefix(index), []);
            long remaining = MaxArchiveBytes;
            foreach (var entry in zip.Entries)
            {
                if (entry == manifest)
                    continue;
                var prefix =
                    batch == null ? "" : entry.FullName[..(entry.FullName.IndexOf('/') + 1)];
                if (!entries.TryGetValue(prefix, out var files) || entry.Length > remaining)
                    throw new InvalidDataException("Invalid transfer content.");
                remaining -= entry.Length;
                files.Add(entry);
            }

            // 逐个导入实例；失败时回滚已导入的实例。
            // Imports instances one by one; rolls back imported instances on
            // failure.
            var imported = new List<Instance>();
            var batchNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                for (var index = 0; index < profiles.Length; index++)
                {
                    var prefix = batch == null ? "" : EntryPrefix(index);
                    imported.Add(
                        await Import(
                            store,
                            profiles[index],
                            batchNames,
                            entries[prefix],
                            prefix,
                            installing,
                            ct
                        )
                    );
                }
                ct.ThrowIfCancellationRequested();
                store.Config.Instances.AddRange(imported);
                await store.Save();
            }
            catch
            {
                // 回滚：移除已导入的实例并删除其目录。
                // Rollback: removes imported instances and deletes their
                // directories.
                foreach (var instance in imported)
                {
                    store.Config.Instances.Remove(instance);
                    Directory.Delete(store.GameDirectory(instance), recursive: true);
                }
                throw;
            }
            // 审批模式：发送导入回执。
            // Approval mode: sends the import receipt.
            if (awaitingApproval != null)
                await SendImportReceipt(stream, true);
            return imported;
        }
        catch
        {
            // 归档已接收但导入失败：发送失败回执。
            // Archive received but import failed: sends a failure receipt.
            if (archiveReceived && awaitingApproval != null)
                await SendImportReceipt(stream, false);
            throw;
        }
        finally
        {
            File.Delete(file);
        }
    }

    // 发送导入回执（成功/失败）；回执丢失不影响接收方的导入结果。
    // Sends the import receipt (success/failure); a lost receipt does not
    // affect the receiver's import outcome.
    static async Task SendImportReceipt(SslStream stream, bool imported)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await stream.WriteAsync(new byte[] { imported ? (byte)1 : (byte)0 }, timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // 回执丢失不影响接收方的导入结果。
            // A lost receipt cannot change the receiver's import outcome.
        }
    }

    // 批量传输时每个实例的归档前缀（索引 + "/"）。
    // Archive prefix for each instance in batch transfer (index + "/").
    static string EntryPrefix(int index) =>
        index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/";

    // 导入单个实例：解包到暂存目录 → 确保名称唯一 → 移动到最终位置。
    // Imports a single instance: unpacks to a staging directory → ensures
    // unique name → moves to the final location.
    static async Task<Instance> Import(
        Store store,
        Profile profile,
        HashSet<string> batchNames,
        IReadOnlyList<ZipArchiveEntry> entries,
        string prefix,
        Action installing,
        CancellationToken ct
    )
    {
        var instance = new Instance
        {
            Name = profile.Name,
            Description = profile.Description,
            GameVersion = profile.GameVersion,
            Loader = profile.Loader,
            LoaderVersion = profile.LoaderVersion,
            // 无运行时文件的 Forge/NeoForge 实例需要后续设置加载器。
            // Forge/NeoForge instances without runtime files need subsequent
            // loader setup.
            PendingTransferredLoaderSetup = !profile.HasRuntime && profile.Loader is "forge" or "neoforge",
            HasTransferredRuntime = profile.HasRuntime,
            TransferredFromDevice = true,
            StorageRoot = store.MinecraftRoot,
        };
        var versions = Store.SafePath(instance.StorageRoot, "versions");
        var stage = Store.SafePath(versions, ".transfer-" + instance.Id);
        Directory.CreateDirectory(stage);
        try
        {
            installing();
            await Unpack(entries, prefix, stage, profile.HasRuntime, ct);
            if (profile.HasRuntime && !File.Exists(Store.SafePath(stage, RuntimeFolder + "/profile.json")))
                throw new InvalidDataException("The transfer is missing its game profile.");
            // 确保实例名称唯一（批量传输时避免重名）。
            // Ensures the instance name is unique (avoids duplicates in
            // batch transfer).
            for (var suffix = 2; ; suffix++)
            {
                try
                {
                    if (!batchNames.Contains(instance.Name))
                    {
                        store.EnsureUniqueInstanceName(instance);
                        break;
                    }
                    instance.Name = $"{profile.Name} ({suffix})";
                }
                catch
                    when (Directory.Exists(Store.SafePath(versions, instance.Name))
                        || store.Config.Instances.Any(x =>
                            x.Name.Trim().Equals(instance.Name, StringComparison.OrdinalIgnoreCase)
                        )
                    )
                {
                    instance.Name = $"{profile.Name} ({suffix})";
                }
            }
            instance.Directory = Store.SafePath(versions, instance.Id);
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage, store.GameDirectory(instance));
            batchNames.Add(instance.Name);
            return instance;
        }
        finally
        {
            if (Directory.Exists(stage))
                Directory.Delete(stage, recursive: true);
        }
    }

    // 连接验证值：证书哈希 + 随机数的 SHA256 前 6 字节（12 个十六进制字符）。
    // 发送方和接收方各自计算并比对，确保双方连接的是同一设备。
    // Connection verification value: SHA256 of certificate hash + nonce,
    // first 6 bytes (12 hex characters). Both sender and receiver compute
    // and compare it to ensure they are connecting to the same device.
    static string ConnectionVerification(byte[] certificateHash, byte[] nonce)
    {
        var input = new byte[certificateHash.Length + nonce.Length];
        certificateHash.CopyTo(input, 0);
        nonce.CopyTo(input, certificateHash.Length);
        return Convert.ToHexString(SHA256.HashData(input).AsSpan(0, 6));
    }

    // 建立 TLS 连接：TCP 连接 → TLS 握手（可选证书指纹验证）。
    // Establishes a TLS connection: TCP connect → TLS handshake (optional
    // certificate fingerprint verification).
    static async Task<SslStream> Connect(
        TcpClient client,
        IPEndPoint endpoint,
        byte[]? fingerprint,
        CancellationToken ct
    )
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await client.ConnectAsync(endpoint.Address, endpoint.Port, timeout.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new IOException(
                "Connection to the sender timed out. Check the address and network.",
                ex
            );
        }
        catch (SocketException ex)
        {
            throw new IOException(
                "Cannot connect to the sender. Check the address, network, and firewall.",
                ex
            );
        }
        // TLS 客户端：可选验证服务器证书指纹（配对码模式）。
        // TLS client: optionally verifies the server certificate fingerprint
        // (pairing code mode).
        var fingerprintMismatch = false;
        var stream = new SslStream(
            client.GetStream(),
            false,
            (_, cert, _, _) =>
            {
                if (cert == null)
                    return false;
                fingerprintMismatch =
                    fingerprint != null
                    && !CryptographicOperations.FixedTimeEquals(
                        fingerprint,
                        cert.GetCertHash(HashAlgorithmName.SHA256).AsSpan(0, fingerprint.Length)
                    );
                return !fingerprintMismatch;
            }
        );
        try
        {
            await stream.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions { TargetHost = endpoint.Address.ToString() },
                timeout.Token
            );
            return stream;
        }
        catch (System.Security.Authentication.AuthenticationException ex) when (fingerprintMismatch)
        {
            stream.Dispose();
            throw new IOException(
                "The pairing code does not match this sender. Copy its current pairing code.",
                ex
            );
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            stream.Dispose();
            throw new IOException(
                "Connection to the sender timed out. Check the address and network.",
                ex
            );
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    // 递归打包文件/目录到 ZIP 归档，跟踪剩余空间。
    // Recursively packs files/directories into the ZIP archive, tracking
    // remaining space.
    static async Task<long> Pack(
        ZipArchive zip,
        string root,
        string prefix,
        string relative,
        long remaining,
        CancellationToken ct,
        bool required = false
    )
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(root, relative);
        // 跳过不存在的文件和符号链接。
        // Skips non-existent files and symbolic links.
        if ((!File.Exists(path) && !Directory.Exists(path))
            || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            if (required)
                throw new IOException("The required transfer file is missing or linked: " + relative);
            return remaining;
        }
        Store.SafePath(root, relative);
        if (Directory.Exists(path))
        {
            foreach (var child in Directory.EnumerateFileSystemEntries(path))
                remaining = await Pack(zip, root, prefix, relative + "/" + Path.GetFileName(child), remaining, ct);
            return remaining;
        }
        using var source = File.OpenRead(path);
        var length = source.Length;
        if (length > remaining)
            throw new IOException("Transfer archive is too large.");
        using var destination = zip.CreateEntry(prefix + relative, CompressionLevel.Fastest).Open();
        await CopyExactly(source, destination, length, ct);
        return remaining - length;
    }

    // 解包 ZIP 归档条目到暂存目录，验证路径安全性。
    // Unpacks ZIP archive entries to the staging directory, validating path
    // safety.
    static async Task Unpack(
        IReadOnlyList<ZipArchiveEntry> entries,
        string prefix,
        string stage,
        bool hasRuntime,
        CancellationToken ct
    )
    {
        var allowed = Content.SelectMany(x => x.Paths).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var relative = entry.FullName[prefix.Length..];
            var parts = relative.Split('/');
            // 运行时目录（.cmc-transfer-runtime）允许 versions/assets/libraries 子路径。
            // The runtime directory (.cmc-transfer-runtime) allows
            // versions/assets/libraries sub-paths.
            var runtime = hasRuntime && parts[0] == RuntimeFolder
                && (parts is [_, "profile.json"] || (parts.Length > 2
                    && parts[1] is "versions" or "assets" or "libraries"));
            // 拒绝包含反斜杠的路径和不在白名单中的顶层目录。
            // Rejects paths containing backslashes and top-level directories
            // not in the whitelist.
            if (relative.Contains('\\') || (!runtime && !allowed.Contains(parts[0])))
                throw new InvalidDataException("Invalid transfer content.");
            var target = Store.SafePath(stage, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var destination = new FileStream(
                target,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None
            );
            using var source = entry.Open();
            await CopyExactly(source, destination, entry.Length, ct);
            // 验证条目大小：解包后不应有剩余数据。
            // Validates entry size: no remaining data should exist after
            // unpacking.
            if (source.ReadByte() != -1)
                throw new InvalidDataException("Invalid archive entry size.");
        }
    }

    // 从实例创建传输档案。
    // Creates a transfer profile from an instance.
    static Profile CreateProfile(Instance instance) =>
        new(
            instance.Name?.Trim() ?? "",
            instance.Description,
            instance.GameVersion?.Trim() ?? "",
            instance.Loader,
            string.IsNullOrWhiteSpace(instance.LoaderVersion) || instance.Loader == "vanilla"
                ? null
                : instance.LoaderVersion.Trim()
        );

    /// <summary>
    /// 检查实例是否可传输：验证档案合法性，检查导入版本文件是否存在。
    /// </summary>
    /// <summary>
    /// Checks whether an instance is transferable: validates profile
    /// legality and checks if the imported version file exists.
    /// </summary>
    /// <param name="instance">实例。/ Instance.</param>
    /// <returns>错误信息，可传输时为 null。/ Error message, null if transferable.</returns>
    public static string? SelectionError(Instance instance)
    {
        var error = ProfileError(CreateProfile(instance));
        if (error != null && instance.ImportRoot is { } root && instance.VersionId is { } id)
        {
            try
            {
                if (!File.Exists(Store.SafePath(root, $"versions/{id}/{id}.json")))
                    return "The imported version file is missing. Repair or reimport this instance.";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return "The imported version file cannot be accessed. Repair or reimport this instance.";
            }
        }
        return error;
    }

    // 验证档案合法性（名称、版本、加载器）。
    // Validates profile legality (name, version, loader).
    static void Validate(Profile profile)
    {
        if (ProfileError(profile) is { } error)
            throw new InvalidDataException(error);
    }

    // 档案错误检查：名称合法性、Minecraft 版本、加载器类型与版本。
    // Profile error checks: name legality, Minecraft version, loader type
    // and version.
    static string? ProfileError(Profile profile)
    {
        // 名称检查：非空、长度 ≤ 150、无首尾空格、无非法字符、非保留名。
        // Name checks: non-empty, length ≤ 150, no leading/trailing spaces,
        // no illegal characters, not a reserved name.
        if (
            string.IsNullOrWhiteSpace(profile.Name)
            || profile.Name.Length > 150
            || profile.Name != profile.Name.Trim()
            || profile.Name.IndexOfAny("/\\:*?\"<>|".ToCharArray()) >= 0
            || profile.Name.EndsWith('.')
            || profile.Name.Any(char.IsControl)
            || Regex.IsMatch(
                profile.Name,
                @"\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|\z)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
            )
        )
            return "The instance name cannot be used on the receiving device.";
        if (!IsVersion(profile.GameVersion))
            return "This instance has no valid Minecraft version. Repair or reimport it.";
        if (profile.Loader is not ("vanilla" or "fabric" or "forge" or "neoforge" or "optifine"))
            return "This instance uses a loader that instance transfer does not support.";
        if (
            (profile.LoaderVersion != null && !IsVersion(profile.LoaderVersion))
            || (profile.Loader is "forge" or "neoforge" or "optifine" && profile.LoaderVersion == null)
        )
            return "This instance has no valid loader version. Repair or reimport it.";
        return null;
    }

    // 版本字符串合法性：1-100 字符，字母数字开头，允许 . _ + -。
    // Version string legality: 1-100 characters, starts with alphanumeric,
    // allows . _ + -.
    static bool IsVersion(string? version) =>
        version is { Length: > 0 and <= 100 }
        && Regex.IsMatch(version, @"\A[A-Za-z0-9][A-Za-z0-9._+-]*\z");

    // 精确读取指定字节数（不足则抛出 EndOfStreamException）。
    // Reads exactly the specified number of bytes (throws
    // EndOfStreamException if insufficient).
    static async Task ReadExactly(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        while (!buffer.IsEmpty)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0)
                throw new EndOfStreamException();
            buffer = buffer[read..];
        }
    }

    // 精确复制指定字节数，支持进度回调与空闲超时。
    // Copies exactly the specified number of bytes, supporting progress
    // callbacks and idle timeout.
    static async Task CopyExactly(
        Stream source,
        Stream destination,
        long length,
        CancellationToken ct,
        Action<long, long>? progress = null,
        TimeSpan? idleTimeout = null
    )
    {
        using var idle = idleTimeout.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(ct)
            : null;
        var transferToken = idle?.Token ?? ct;
        try
        {
            var buffer = new byte[81920];
            long transferred = 0;
            var update = progress == null ? null : System.Diagnostics.Stopwatch.StartNew();
            progress?.Invoke(0, length);
            while (transferred < length)
            {
                // 每次读取前重置空闲超时。
                // Resets the idle timeout before each read.
                if (idleTimeout is { } timeout)
                    idle!.CancelAfter(timeout);
                var read = await source.ReadAsync(
                    buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - transferred)),
                    transferToken
                );
                if (read == 0)
                    throw new EndOfStreamException();
                await destination.WriteAsync(buffer.AsMemory(0, read), transferToken);
                transferred += read;
                // 进度更新频率限制：每 150ms 或传输完成时更新。
                // Progress update frequency limit: every 150ms or on
                // completion.
                if (update != null && (transferred == length || update.ElapsedMilliseconds >= 150))
                {
                    progress!(transferred, length);
                    update.Restart();
                }
            }
        }
        catch (OperationCanceledException ex)
            when (idle?.IsCancellationRequested == true && !ct.IsCancellationRequested)
        {
            throw new TimeoutException(
                "No transfer progress for 30 seconds. Check the connection and retry.",
                ex
            );
        }
    }
}
