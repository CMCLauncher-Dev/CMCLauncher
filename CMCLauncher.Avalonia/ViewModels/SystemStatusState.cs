using CMCLauncher.Platform;

namespace CMCLauncher.Avalonia.ViewModels;

/// <summary>
/// 系统状态监视器：周期性采样 CPU、内存、GPU、网络和磁盘使用情况，
/// 供 UI 状态面板/趋势图显示。
/// 采样在后台线程执行（每秒一次），结果通过 <c>dispatch</c> 调度到 UI 线程更新。
/// 所有采样均为可选的——任何采样失败都不会中断启动器主流程。
/// </summary>
/// <remarks>
/// 生命周期：调用 <see cref="Start"/> 开始采样，调用 <see cref="Stop"/> 或 <see cref="Dispose"/> 停止。
/// 重复调用 <see cref="Start"/> 不会启动第二个采样循环。
/// </remarks>
public sealed class SystemStatusState : IDisposable
{
    /// <summary>采样循环的取消源（null 表示未启动）。</summary>
    CancellationTokenSource? lifetime;

    /// <summary>当前 CPU 使用率百分比（0~100，null 表示采样不可用）。</summary>
    public double? Cpu { get; private set; }

    /// <summary>当前内存使用文本（如"12345 / 16384 MiB"，不可用时为"Unavailable"）。</summary>
    public string Memory { get; private set; } = "";

    /// <summary>内存使用率历史队列（最近 60 个采样点，用于趋势图）。</summary>
    public Queue<double> MemoryHistory { get; } = new();

    /// <summary>当前 GPU 使用信息列表（可能为空，取决于平台支持）。</summary>
    public IReadOnlyList<GraphicsUsage> Graphics { get; private set; } = [];

    /// <summary>CPU 使用率历史队列（最近 60 个采样点，用于趋势图）。</summary>
    public Queue<double> History { get; } = new();

    /// <summary>磁盘使用率历史队列（最近 60 个采样点，用于趋势图）。</summary>
    public Queue<double> DiskHistory { get; } = new();

    /// <summary>当前网络使用情况（上传/下载速率，null 表示采样不可用）。</summary>
    public NetworkUsage? Network { get; private set; }

    /// <summary>采样数据更新事件（每次采样完成后触发，UI 订阅以刷新显示）。</summary>
    public event Action? Updated;

    /// <summary>
    /// 启动系统状态采样循环（每秒采样一次）。
    /// 重复调用不会启动第二个循环（幂等）。
    /// </summary>
    /// <param name="dispatch">UI 线程调度器（将采样结果调度到 UI 线程更新）。</param>
    /// <param name="cachePath">缓存路径（GPU 采样可能需要）。</param>
    /// <param name="verification">是否为验证模式（验证模式下跳过 GPU 采样以减少干扰）。</param>
    public void Start(Action<Action> dispatch, string cachePath, bool verification)
    {
        // 已在运行时不重复启动
        if (lifetime != null)
            return;
        var cancellation = new CancellationTokenSource();
        lifetime = cancellation;
        // 启动后台采样循环（不等待完成）
        _ = Sample(dispatch, cachePath, verification, cancellation.Token);
    }

    /// <summary>
    /// 后台采样循环：每秒采样一次 CPU、内存、GPU、网络和磁盘使用情况。
    /// 采样在后台线程执行，结果通过 <c>dispatch</c> 调度到 UI 线程更新。
    /// 任何采样异常都不会中断循环（遥测是可选功能，绝不能影响启动器主流程）。
    /// </summary>
    /// <param name="dispatch">UI 线程调度器。</param>
    /// <param name="cachePath">缓存路径（GPU 采样可能需要）。</param>
    /// <param name="verification">是否为验证模式（验证模式下跳过 GPU 采样）。</param>
    /// <param name="ct">取消令牌（调用 <see cref="Stop"/> 时触发取消）。</param>
    async Task Sample(
        Action<Action> dispatch,
        string cachePath,
        bool verification,
        CancellationToken ct
    )
    {
        try
        {
            // 每秒触发一次的周期性定时器
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                // 采样 CPU 使用率（异步，平台相关实现）
                var cpu = await LauncherPlatform.Current.CpuUsage(ct);
                // 采样物理内存（在后台线程执行，避免阻塞）
                var memory = await Task.Run(() => LauncherPlatform.Current.PhysicalMemory(), ct);
                // GPU 采样（验证模式下跳过，减少干扰）
                IReadOnlyList<GraphicsUsage>? graphics = null;
                if (!verification)
                    try
                    {
                        graphics = await LauncherPlatform.Current.Graphics(cachePath, ct);
                    }
                    catch (Exception) when (!ct.IsCancellationRequested) { }
                // 将采样结果调度到 UI 线程更新
                dispatch(() =>
                {
                    // 已取消时不再更新
                    if (ct.IsCancellationRequested)
                        return;
                    // 更新 CPU 使用率并记录历史（最多保留 60 个采样点）
                    Cpu = cpu;
                    if (cpu.HasValue)
                        History.Enqueue(cpu.Value);
                    while (History.Count > 60)
                        History.Dequeue();
                    // 更新内存使用文本（格式："已用 / 总量 MiB"）
                    Memory = memory is { } pair
                        ? $"{pair.TotalMb - pair.AvailableMb:N0} / {pair.TotalMb:N0} MiB"
                        : "Unavailable";
                    // 记录内存使用率历史（百分比，最多 60 个采样点）
                    if (memory is { TotalMb: > 0 } sample)
                    {
                        MemoryHistory.Enqueue(
                            Math.Clamp(
                                100.0 * (sample.TotalMb - sample.AvailableMb) / sample.TotalMb,
                                0,
                                100
                            )
                        );
                        while (MemoryHistory.Count > 60)
                            MemoryHistory.Dequeue();
                    }
                    // 采样网络使用情况
                    Network = LauncherPlatform.Current.NetworkUsage();
                    // 采样磁盘使用情况
                    TrySampleDisk();
                    // 更新 GPU 使用信息（仅在采样成功时更新）
                    if (graphics != null)
                        Graphics = graphics;
                    // 通知 UI 刷新
                    Updated?.Invoke();
                });
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch
        { /* 遥测是可选功能，任何异常都不应中断启动器主流程 */
        }
    }

    /// <summary>
    /// 采样磁盘使用情况：找到 Minecraft 主盘所在的物理磁盘，
    /// 记录其占用率百分比到历史队列（最多 60 个采样点），供趋势图使用。
    /// 磁盘采样失败时静默忽略（可选功能）。
    /// </summary>
    void TrySampleDisk()
    {
        try
        {
            // 找到路径最长的就绪磁盘（通常是 Minecraft 数据所在的盘）
            var drive = DriveInfo
                .GetDrives()
                .Where(d => d.IsReady)
                .OrderByDescending(d => d.RootDirectory.FullName.Length)
                .FirstOrDefault();
            if (drive is { TotalSize: > 0 })
            {
                // 计算磁盘占用率百分比并记录到历史队列
                DiskHistory.Enqueue(
                    Math.Clamp(
                        100.0 * (drive.TotalSize - drive.AvailableFreeSpace) / drive.TotalSize,
                        0,
                        100
                    )
                );
                // 限制历史队列最多 60 个采样点
                while (DiskHistory.Count > 60)
                    DiskHistory.Dequeue();
            }
        }
        catch
        { /* 磁盘采样是可选功能，失败时静默忽略 */
        }
    }

    /// <summary>
    /// 停止采样循环：取消并释放取消源。
    /// 调用后可再次调用 <see cref="Start"/> 重新启动。
    /// </summary>
    public void Stop()
    {
        lifetime?.Cancel();
        lifetime?.Dispose();
        lifetime = null;
    }

    /// <summary>释放资源（等同于调用 <see cref="Stop"/>）。</summary>
    public void Dispose() => Stop();
}
