using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace CMCLauncher.Platform;

/// <summary>
/// 单个图形适配器（GPU）的使用情况。
/// </summary>
/// <param name="Name">适配器名称（如 "NVIDIA GeForce RTX 4090"）。</param>
/// <param name="Usage">GPU 使用率（0.0 ~ 1.0 或百分比，取决于平台实现）。</param>
public sealed record GraphicsUsage(string Name, double Usage);

/// <summary>
/// 网络带宽使用情况（以字节/秒为单位）。
/// 值为 null 表示无法计算（如首次采样或计数器回绕）。
/// </summary>
/// <param name="DownloadBytesPerSecond">下载速率（字节/秒），null 表示不可用。</param>
/// <param name="UploadBytesPerSecond">上传速率（字节/秒），null 表示不可用。</param>
public sealed record NetworkUsage(double? DownloadBytesPerSecond, double? UploadBytesPerSecond);

/// <summary>
/// 平台环境抽象接口。
/// 定义启动器与操作系统交互所需的全部能力，
/// 包括系统信息、凭据保护、硬件监控（CPU/GPU/内存/网络）、
/// Java 运行时发现和回收站操作。
/// 各平台（Windows、macOS、Linux）提供各自的实现。
/// </summary>
public interface IPlatformEnvironment
{
    /// <summary>Minecraft 使用的操作系统名称（"windows"、"osx"、"linux"）。</summary>
    string MinecraftOsName { get; }

    /// <summary>当前进程架构（"x86_64"、"x86"、"aarch64"、"arm"）。</summary>
    string Architecture { get; }

    /// <summary>
    /// 对凭据数据进行加密或解密。
    /// </summary>
    /// <param name="data">原始凭据数据。</param>
    /// <param name="protect">true 为加密（存储），false 为解密（读取）。</param>
    /// <returns>转换后的数据。</returns>
    byte[] TransformCredential(byte[] data, bool protect);

    /// <summary>获取物理内存信息（总量和可用量，单位 MB），不支持时返回 null。</summary>
    (long TotalMb, long AvailableMb)? PhysicalMemory();

    /// <summary>地理位置 ID（用于选择最近的下载源），-1 表示未知。</summary>
    int GeoId { get; }

    /// <summary>发现系统中已安装的 Java 运行时主目录列表。</summary>
    IEnumerable<string> JavaHomes();

    /// <summary>将文件/目录移动到回收站（而非直接删除）。</summary>
    /// <param name="path">要移动的目标路径。</param>
    Task MoveToTrash(string path);

    /// <summary>获取当前 CPU 使用率（0.0 ~ 1.0），不支持时返回 null。</summary>
    Task<double?> CpuUsage(CancellationToken ct);

    /// <summary>获取所有图形适配器的使用率列表。</summary>
    /// <param name="cachePath">GPU 监控工具的缓存/工作目录。</param>
    /// <param name="ct">取消令牌。</param>
    Task<IReadOnlyList<GraphicsUsage>> Graphics(string cachePath, CancellationToken ct);

    /// <summary>获取当前网络带宽使用情况，首次调用或不可用时返回 null。</summary>
    NetworkUsage? NetworkUsage();
}

/// <summary>
/// 平台环境的可移植默认实现。
/// 提供跨平台通用的基础功能（系统信息、网络采样），
/// 平台特定功能（凭据存储、回收站、Java 发现等）默认抛出
/// <see cref="PlatformNotSupportedException"/>，由各平台子类覆写。
/// </summary>
/// <remarks>
/// 凭据存储必须由平台实现显式提供，默认实现不支持在线凭据保护。
/// </remarks>
public class PlatformEnvironment : IPlatformEnvironment
{
    /// <inheritdoc />
    /// <summary>根据当前操作系统返回 Minecraft 使用的系统名称。</summary>
    public virtual string MinecraftOsName =>
        OperatingSystem.IsWindows() ? "windows"
        : OperatingSystem.IsMacOS() ? "osx"
        : OperatingSystem.IsLinux() ? "linux"
        : throw new PlatformNotSupportedException();

    /// <inheritdoc />
    /// <summary>根据当前进程架构返回对应的架构标识字符串。</summary>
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
    /// </summary>
    public virtual byte[] TransformCredential(byte[] data, bool protect) =>
        throw new PlatformNotSupportedException(
            "This host has not configured a secure credential store."
        );

    /// <inheritdoc />
    /// <summary>默认不报告物理内存信息，由平台子类覆写。</summary>
    public virtual (long TotalMb, long AvailableMb)? PhysicalMemory() => null;

    /// <inheritdoc />
    /// <summary>默认地理位置未知（-1），由平台子类覆写。</summary>
    public virtual int GeoId => -1;

    /// <inheritdoc />
    /// <summary>默认不报告 CPU 使用率，由平台子类覆写。</summary>
    public virtual Task<double?> CpuUsage(CancellationToken ct) => Task.FromResult<double?>(null);

    /// <inheritdoc />
    /// <summary>默认不报告 GPU 使用率，由平台子类覆写。</summary>
    public virtual Task<IReadOnlyList<GraphicsUsage>> Graphics(
        string cachePath,
        CancellationToken ct
    ) => Task.FromResult<IReadOnlyList<GraphicsUsage>>([]);

    // ===== 跨平台网络采样 =====
    // 原理：累计所有活跃网络接口的收发字节总数，
    // 两次采样之间的差值除以时间间隔即为平均速率。

    /// <summary>上次采样时的累计接收字节数。</summary>
    long lastNetworkBytesReceived,
        /// <summary>上次采样时的累计发送字节数。</summary>
        lastNetworkBytesSent;
    /// <summary>上次采样的时间戳（Environment.TickCount64，单位毫秒）。</summary>
    long lastNetworkTicks;

    /// <inheritdoc />
    /// <summary>
    /// 跨平台网络带宽采样。
    /// 遍历所有活跃的网络接口（以太网、Wi-Fi、千兆以太网、隧道），
    /// 累计 IPv4 统计中的收发字节数，通过两次采样的差值计算速率。
    /// 首次调用仅记录基线，返回 null。
    /// </summary>
    /// <returns>网络使用情况，首次调用或无法计算时返回 null。</returns>
    public virtual NetworkUsage? NetworkUsage()
    {
        long received = 0,
            sent = 0;
        try
        {
            // 遍历系统中所有网络接口
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                // 仅统计实际使用的接口类型，且必须处于"已连接"状态
                // 排除：回环接口、虚拟接口、未连接的接口等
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
                var statistics = adapter.GetIPv4Statistics();
                received += statistics.BytesReceived;
                sent += statistics.BytesSent;
            }
        }
        catch (PlatformNotSupportedException) { }
        catch (NetworkInformationException) { }

        var ticks = Environment.TickCount64;

        // 首次采样：仅记录基线数据，无法计算速率
        if (lastNetworkTicks == 0)
        {
            lastNetworkBytesReceived = received;
            lastNetworkBytesSent = sent;
            lastNetworkTicks = ticks;
            return null;
        }

        // 计算两次采样之间的时间间隔（秒）
        var elapsed = (double)(ticks - lastNetworkTicks) / 1000.0;

        // 计算下载速率：字节差值 / 时间间隔
        // 若计数器回绕（received < last），则无法计算，返回 null
        double? download =
            received >= lastNetworkBytesReceived
                ? (received - lastNetworkBytesReceived) / elapsed
                : null;
        // 计算上传速率
        double? upload =
            sent >= lastNetworkBytesSent ? (sent - lastNetworkBytesSent) / elapsed : null;

        // 更新基线为当前采样值，供下次采样使用
        lastNetworkBytesReceived = received;
        lastNetworkBytesSent = sent;
        lastNetworkTicks = ticks;

        // 时间间隔为 0 时无法计算速率（如两次调用在同一毫秒内）
        return new NetworkUsage(elapsed <= 0 ? null : download, elapsed <= 0 ? null : upload);
    }

    /// <inheritdoc />
    /// <summary>默认不发现 Java 运行时，由平台子类覆写。</summary>
    public virtual IEnumerable<string> JavaHomes() => [];

    /// <inheritdoc />
    /// <summary>
    /// 默认不支持回收站操作。
    /// 各平台必须覆写此方法（如 Windows Shell、macOS Finder、Linux gio）。
    /// </summary>
    public virtual Task MoveToTrash(string path) =>
        throw new PlatformNotSupportedException("This host does not provide a recycle bin.");
}
