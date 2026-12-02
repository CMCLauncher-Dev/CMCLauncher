// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 平台环境抽象：定义  GPU/网络使用情况记录与平台环境查询接口。
//
// Platform  environment  abstraction:  defines  GPU/network  usage  records 
// and  the  platform  environment  query  interface.
// ============================================================================

using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace CMCLauncher.Platform;

/// <summary>
/// 单个图形适配器（GPU）的使用情况。
/// Usage of a single graphics adapter (GPU).
/// </summary>
/// <param name="Name">适配器名称（如 "NVIDIA GeForce RTX 4090"）。</param>
/// <param name="Name">Adapter name (e.g. "NVIDIA GeForce RTX 4090").</param>
/// <param name="Usage">GPU 使用率（0.0 ~ 1.0 或百分比，取决于平台实现）。</param>
/// <param name="Usage">GPU usage (0.0–1.0 or a percentage, depending on the platform implementation).</param>
public sealed record GraphicsUsage(string Name, double Usage);

/// <summary>
/// 网络带宽使用情况（以字节/秒为单位）。
/// 值为 null 表示无法计算（如首次采样或计数器回绕）。
/// Network bandwidth usage (in bytes per second).
/// A null value means it cannot be computed (e.g. the first sample or a counter wrap-around).
/// </summary>
/// <param name="DownloadBytesPerSecond">下载速率（字节/秒），null 表示不可用。</param>
/// <param name="DownloadBytesPerSecond">Download rate (bytes/second); null means unavailable.</param>
/// <param name="UploadBytesPerSecond">上传速率（字节/秒），null 表示不可用。</param>
/// <param name="UploadBytesPerSecond">Upload rate (bytes/second); null means unavailable.</param>
public sealed record NetworkUsage(double? DownloadBytesPerSecond, double? UploadBytesPerSecond);

/// <summary>
/// 平台环境抽象接口。
/// 定义启动器与操作系统交互所需的全部能力，
/// 包括系统信息、凭据保护、硬件监控（CPU/GPU/内存/网络）、
/// Java 运行时发现和回收站操作。
/// 各平台（Windows、macOS、Linux）提供各自的实现。
/// Platform environment abstraction interface.
/// Defines all the capabilities the launcher needs to interact with the operating system,
/// including system information, credential protection, hardware monitoring (CPU/GPU/memory/network),
/// Java runtime discovery, and recycle-bin operations.
/// Each platform (Windows, macOS, Linux) provides its own implementation.
/// </summary>
public interface IPlatformEnvironment
{
    /// <summary>Minecraft 使用的操作系统名称（"windows"、"osx"、"linux"）。</summary>
    /// <summary>Operating system name used by Minecraft ("windows", "osx", "linux").</summary>
    string MinecraftOsName { get; }

    /// <summary>当前进程架构（"x86_64"、"x86"、"aarch64"、"arm"）。</summary>
    /// <summary>Current process architecture ("x86_64", "x86", "aarch64", "arm").</summary>
    string Architecture { get; }

    /// <summary>
    /// 对凭据数据进行加密或解密。
    /// Encrypts or decrypts credential data.
    /// </summary>
    /// <param name="data">原始凭据数据。</param>
    /// <param name="data">The raw credential data.</param>
    /// <param name="protect">true 为加密（存储），false 为解密（读取）。</param>
    /// <param name="protect">true for encryption (storing), false for decryption (reading).</param>
    /// <returns>转换后的数据。</returns>
    /// <returns>The transformed data.</returns>
    byte[] TransformCredential(byte[] data, bool protect);

    /// <summary>获取物理内存信息（总量和可用量，单位 MB），不支持时返回 null。</summary>
    /// <summary>Gets physical memory information (total and available, in MB); returns null when unsupported.</summary>
    (long TotalMb, long AvailableMb)? PhysicalMemory();

    /// <summary>地理位置 ID（用于选择最近的下载源），-1 表示未知。</summary>
    /// <summary>Geographic location ID (used to select the nearest download source); -1 means unknown.</summary>
    int GeoId { get; }

    /// <summary>发现系统中已安装的 Java 运行时主目录列表。</summary>
    /// <summary>Discovers the list of installed Java runtime home directories on the system.</summary>
    IEnumerable<string> JavaHomes();

    /// <summary>将文件/目录移动到回收站（而非直接删除）。</summary>
    /// <summary>Moves a file/directory to the recycle bin (rather than deleting it directly).</summary>
    /// <param name="path">要移动的目标路径。</param>
    /// <param name="path">The target path to move.</param>
    Task MoveToTrash(string path);

    /// <summary>获取当前 CPU 使用率（0.0 ~ 1.0），不支持时返回 null。</summary>
    /// <summary>Gets the current CPU usage (0.0–1.0); returns null when unsupported.</summary>
    Task<double?> CpuUsage(CancellationToken ct);

    /// <summary>获取所有图形适配器的使用率列表。</summary>
    /// <summary>Gets the usage list for all graphics adapters.</summary>
    /// <param name="cachePath">GPU 监控工具的缓存/工作目录。</param>
    /// <param name="cachePath">Cache/working directory for the GPU monitoring tool.</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<GraphicsUsage>> Graphics(string cachePath, CancellationToken ct);

    /// <summary>获取当前网络带宽使用情况，首次调用或不可用时返回 null。</summary>
    /// <summary>Gets the current network bandwidth usage; returns null on the first call or when unavailable.</summary>
    NetworkUsage? NetworkUsage();
}

/// <summary>
/// 平台环境的可移植默认实现。
/// 提供跨平台通用的基础功能（系统信息、网络采样），
/// 平台特定功能（凭据存储、回收站、Java 发现等）默认抛出
/// <see cref="PlatformNotSupportedException"/>，由各平台子类覆写。
/// Portable default implementation of the platform environment.
/// Provides cross-platform base functionality (system information, network sampling);
/// platform-specific features (credential store, recycle bin, Java discovery, etc.) throw
/// <see cref="PlatformNotSupportedException"/> by default and are overridden by platform subclasses.
/// </summary>
/// <remarks>
/// 凭据存储必须由平台实现显式提供，默认实现不支持在线凭据保护。
/// A credential store must be explicitly provided by the platform implementation;
/// the default implementation does not support online credential protection.
/// </remarks>
public class PlatformEnvironment : IPlatformEnvironment
{
    /// <inheritdoc />
    /// <summary>根据当前操作系统返回 Minecraft 使用的系统名称。</summary>
    /// <summary>Returns the system name used by Minecraft based on the current operating system.</summary>
    public virtual string MinecraftOsName =>
        OperatingSystem.IsWindows() ? "windows"
        : OperatingSystem.IsMacOS() ? "osx"
        : OperatingSystem.IsLinux() ? "linux"
        : throw new PlatformNotSupportedException();

    /// <inheritdoc />
    /// <summary>根据当前进程架构返回对应的架构标识字符串。</summary>
    /// <summary>Returns the corresponding architecture identifier string based on the current process architecture.</summary>
    public virtual string Architecture =>
        RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => "x86_64",
            System.Runtime.InteropServices.Architecture.X86 => "x86",
            System.Runtime.InteropServices.Architecture.Arm64 => "aarch64",
            System.Runtime.InteropServices.Architecture.Arm => "arm",
            _ => throw new PlatformNotSupportedException(),
        };

    /// <inheritdoc />
    /// <summary>
    /// 默认不支持凭据保护。
    /// 各平台必须覆写此方法以提供安全的凭据存储（如 DPAPI、Keychain、libsecret）。
    /// Credential protection is not supported by default.
    /// Each platform must override this method to provide a secure credential store
    /// (e.g. DPAPI, Keychain, libsecret).
    /// </summary>
    public virtual byte[] TransformCredential(byte[] data, bool protect) =>
        throw new PlatformNotSupportedException(
            "This host has not configured a secure credential store."
        );

    /// <inheritdoc />
    /// <summary>默认不报告物理内存信息，由平台子类覆写。</summary>
    /// <summary>Does not report physical memory information by default; overridden by platform subclasses.</summary>
    public virtual (long TotalMb, long AvailableMb)? PhysicalMemory() => null;

    /// <inheritdoc />
    /// <summary>默认地理位置未知（-1），由平台子类覆写。</summary>
    /// <summary>Geographic location is unknown (-1) by default; overridden by platform subclasses.</summary>
    public virtual int GeoId => -1;

    /// <inheritdoc />
    /// <summary>默认不报告 CPU 使用率，由平台子类覆写。</summary>
    /// <summary>Does not report CPU usage by default; overridden by platform subclasses.</summary>
    public virtual Task<double?> CpuUsage(CancellationToken ct) => Task.FromResult<double?>(null);

    /// <inheritdoc />
    /// <summary>默认不报告 GPU 使用率，由平台子类覆写。</summary>
    /// <summary>Does not report GPU usage by default; overridden by platform subclasses.</summary>
    public virtual Task<IReadOnlyList<GraphicsUsage>> Graphics(
        string cachePath,
        CancellationToken ct
    ) => Task.FromResult<IReadOnlyList<GraphicsUsage>>([]);

    // ===== 跨平台网络采样 =====
    // 原理：累计所有活跃网络接口的收发字节总数，
    // 两次采样之间的差值除以时间间隔即为平均速率。
    // ===== Cross-platform network sampling =====
    // Principle: accumulate the total received/sent bytes across all active network interfaces;
    // the difference between two samples divided by the time interval gives the average rate.

    /// <summary>上次采样时的累计接收字节数。</summary>
    /// <summary>Cumulative received bytes at the last sample.</summary>
    long lastNetworkBytesReceived,
        /// <summary>上次采样时的累计发送字节数。</summary>
        /// <summary>Cumulative sent bytes at the last sample.</summary>
        lastNetworkBytesSent;
    /// <summary>上次采样的时间戳（Environment.TickCount64，单位毫秒）。</summary>
    /// <summary>Timestamp of the last sample (Environment.TickCount64, in milliseconds).</summary>
    long lastNetworkTicks;

    /// <inheritdoc />
    /// <summary>
    /// 跨平台网络带宽采样。
    /// 遍历所有活跃的网络接口（以太网、Wi-Fi、千兆以太网、隧道），
    /// 累计 IPv4 统计中的收发字节数，通过两次采样的差值计算速率。
    /// 首次调用仅记录基线，返回 null。
    /// Cross-platform network bandwidth sampling.
    /// Iterates over all active network interfaces (Ethernet, Wi-Fi, Gigabit Ethernet, tunnel),
    /// accumulates the received/sent bytes from the IPv4 statistics, and computes the rate
    /// from the difference between two samples.
    /// The first call only records the baseline and returns null.
    /// </summary>
    /// <returns>网络使用情况，首次调用或无法计算时返回 null。</returns>
    /// <returns>Network usage; returns null on the first call or when it cannot be computed.</returns>
    public virtual NetworkUsage? NetworkUsage()
    {
        long received = 0,
            sent = 0;
        try
        {
            // 遍历系统中所有网络接口
            // Iterates over all network interfaces on the system.
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                // 仅统计实际使用的接口类型，且必须处于"已连接"状态
                // 排除：回环接口、虚拟接口、未连接的接口等
                // Only counts actually used interface types, and they must be in the "Up" state.
                // Excludes: loopback interfaces, virtual interfaces, disconnected interfaces, etc.
                if (
                    adapter.NetworkInterfaceType
                        is not (
                            NetworkInterfaceType.Ethernet
                            or NetworkInterfaceType.Wireless80211
                            or NetworkInterfaceType.GigabitEthernet
                            or NetworkInterfaceType.Tunnel
                        )
                        || adapter.OperationalStatus != OperationalStatus.Up
                )
                    continue;
                // 获取 IPv4 统计并累加收发字节数
                // Gets the IPv4 statistics and accumulates the received/sent bytes.
                var statistics = adapter.GetIPv4Statistics();
                received += statistics.BytesReceived;
                sent += statistics.BytesSent;
            }
        }
        catch (PlatformNotSupportedException) { }
        catch (NetworkInformationException) { }

        var ticks = Environment.TickCount64;

        // 首次采样：仅记录基线数据，无法计算速率
        // First sample: only records the baseline data; the rate cannot be computed.
        if (lastNetworkTicks == 0)
        {
            lastNetworkBytesReceived = received;
            lastNetworkBytesSent = sent;
            lastNetworkTicks = ticks;
            return null;
        }

        // 计算两次采样之间的时间间隔（秒）
        // Computes the time interval (in seconds) between the two samples.
        var elapsed = (double)(ticks - lastNetworkTicks) / 1000.0;

        // 计算下载速率：字节差值 / 时间间隔
        // 若计数器回绕（received < last），则无法计算，返回 null
        // Computes the download rate: byte difference / time interval.
        // If the counter wrapped around (received < last), it cannot be computed, so null is returned.
        double? download =
            received >= lastNetworkBytesReceived
                ? (received - lastNetworkBytesReceived) / elapsed
                : null;
        // 计算上传速率
        // Computes the upload rate.
        double? upload =
            sent >= lastNetworkBytesSent ? (sent - lastNetworkBytesSent) / elapsed : null;

        // 更新基线为当前采样值，供下次采样使用
        // Updates the baseline to the current sample values for the next sample.
        lastNetworkBytesReceived = received;
        lastNetworkBytesSent = sent;
        lastNetworkTicks = ticks;

        // 时间间隔为 0 时无法计算速率（如两次调用在同一毫秒内）
        // The rate cannot be computed when the time interval is 0 (e.g. two calls within the same millisecond).
        return new NetworkUsage(elapsed <= 0 ? null : download, elapsed <= 0 ? null : upload);
    }

    /// <inheritdoc />
    /// <summary>默认不发现 Java 运行时，由平台子类覆写。</summary>
    /// <summary>Does not discover Java runtimes by default; overridden by platform subclasses.</summary>
    public virtual IEnumerable<string> JavaHomes() => [];

    /// <inheritdoc />
    /// <summary>
    /// 默认不支持回收站操作。
    /// 各平台必须覆写此方法（如 Windows Shell、macOS Finder、Linux gio）。
    /// Recycle-bin operations are not supported by default.
    /// Each platform must override this method (e.g. Windows Shell, macOS Finder, Linux gio).
    /// </summary>
    public virtual Task MoveToTrash(string path) =>
        throw new PlatformNotSupportedException("This host does not provide a recycle bin.");
}