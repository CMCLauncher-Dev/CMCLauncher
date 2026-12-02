// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 系统状态监视器：周期性采样  CPU、内存、GPU、网络和磁盘使用情况，供  UI  状态面板/趋势图显示。采样在后台线程执行（每秒一次），结果通过 
// dispatch  调度到  UI  线程更新。所有采样均为可选——任何采样失败都不会中断启动器主流程。
//
// System  status  monitor:  periodically  samples  CPU,  memory,  GPU, 
// network,  and  disk  usage  for  display  in  the  UI  status  panel  / 
// trend  charts.  Sampling  runs  on  a  background  thread  (once  per 
// second);  results  are  dispatched  to  the  UI  thread.  All  sampling  is 
// optional  —  any  failure  will  not  interrupt  the  launcher's  main 
// flow.
// ============================================================================

using CMCLauncher.Platform;

namespace CMCLauncher.Avalonia.ViewModels;

/// <summary>
/// 系统状态监视器：周期性采样 CPU、内存、GPU、网络和磁盘使用情况，
/// 供 UI 状态面板/趋势图显示。
/// 采样在后台线程执行（每秒一次），结果通过 <c>dispatch</c> 调度到 UI 线程更新。
/// 所有采样均为可选的——任何采样失败都不会中断启动器主流程。
/// System status monitor: periodically samples CPU, memory, GPU, network, and disk usage
/// for display in the UI status panel / trend charts.
/// Sampling runs on a background thread (once per second); results are dispatched to the UI
/// thread via <c>dispatch</c> for updates.
/// All sampling is optional — any sampling failure will not interrupt the launcher's main flow.
/// </summary>
/// <remarks>
/// 生命周期：调用 <see cref="Start"/> 开始采样，调用 <see cref="Stop"/> 或 <see cref="Dispose"/> 停止。
/// 重复调用 <see cref="Start"/> 不会启动第二个采样循环。
/// Lifecycle: call <see cref="Start"/> to begin sampling; call <see cref="Stop"/> or <see cref="Dispose"/> to stop.
/// Repeatedly calling <see cref="Start"/> will not start a second sampling loop.
/// </remarks>
public sealed class SystemStatusState(bool detailed = true) : IDisposable
{
    /// <summary>采样循环的取消源（null 表示未启动）。</summary>
    /// <summary>Cancellation source for the sampling loop (null means not started).</summary>
    CancellationTokenSource? lifetime;

    /// <summary>当前 CPU 使用率百分比（0~100，null 表示采样不可用）。</summary>
    /// <summary>Current CPU usage percentage (0–100; null means sampling is unavailable).</summary>
    public double? Cpu { get; private set; }

    /// <summary>当前内存使用文本（如"12345 / 16384 MiB"，不可用时为"Unavailable"）。</summary>
    /// <summary>Current memory usage text (e.g. "12345 / 16384 MiB"; "Unavailable" when not available).</summary>
    public string Memory { get; private set; } = "";

    /// <summary>内存使用率历史队列（最近 60 个采样点，用于趋势图）。</summary>
    /// <summary>Memory usage history queue (last 60 sample points, used for the trend chart).</summary>
    public Queue<double> MemoryHistory { get; } = new();

    /// <summary>当前 GPU 使用信息列表（可能为空，取决于平台支持）。</summary>
    /// <summary>Current GPU usage information list (may be empty, depending on platform support).</summary>
    public IReadOnlyList<GraphicsUsage> Graphics { get; private set; } = [];

    /// <summary>CPU 使用率历史队列（最近 60 个采样点，用于趋势图）。</summary>
    /// <summary>CPU usage history queue (last 60 sample points, used for the trend chart).</summary>
    public Queue<double> History { get; } = new();

    /// <summary>磁盘使用率历史队列（最近 60 个采样点，用于趋势图）。</summary>
    /// <summary>Disk usage history queue (last 60 sample points, used for the trend chart).</summary>
    public Queue<double> DiskHistory { get; } = new();

    /// <summary>当前网络使用情况（上传/下载速率，null 表示采样不可用）。</summary>
    /// <summary>Current network usage (upload/download rates; null means sampling is unavailable).</summary>
    public NetworkUsage? Network { get; private set; }

    /// <summary>采样数据更新事件（每次采样完成后触发，UI 订阅以刷新显示）。</summary>
    /// <summary>Sampling data updated event (fired after each sampling completes; the UI subscribes to refresh its display).</summary>
    public event Action? Updated;

    public (long TotalMb, long AvailableMb)? PhysicalMemory { get; private set; }

    /// <summary>
    /// 启动系统状态采样循环（每秒采样一次）。
    /// 重复调用不会启动第二个循环（幂等）。
    /// Starts the system status sampling loop (samples once per second).
    /// Repeated calls will not start a second loop (idempotent).
    /// </summary>
    /// <param name="dispatch">UI 线程调度器（将采样结果调度到 UI 线程更新）。</param>
    /// <param name="dispatch">UI thread dispatcher (schedules sampling results to the UI thread for updates).</param>
    /// <param name="cachePath">缓存路径（GPU 采样可能需要）。</param>
    /// <param name="cachePath">Cache path (may be required for GPU sampling).</param>
    /// <param name="verification">是否为验证模式（验证模式下跳过 GPU 采样以减少干扰）。</param>
    /// <param name="verification">Whether in verification mode (GPU sampling is skipped in verification mode to reduce interference).</param>
    public void Start(Action<Action> dispatch, string cachePath, bool verification)
    {
        // 已在运行时不重复启动
        // Does not restart if already running.
        if (lifetime != null)
            return;
        var cancellation = new CancellationTokenSource();
        lifetime = cancellation;
        // 启动后台采样循环（不等待完成）
        // Starts the background sampling loop (does not wait for completion).
        _ = Sample(dispatch, cachePath, verification, cancellation.Token);
    }

    /// <summary>
    /// 后台采样循环：每秒采样一次 CPU、内存、GPU、网络和磁盘使用情况。
    /// 采样在后台线程执行，结果通过 <c>dispatch</c> 调度到 UI 线程更新。
    /// 任何采样异常都不会中断循环（遥测是可选功能，绝不能影响启动器主流程）。
    /// Background sampling loop: samples CPU, memory, GPU, network, and disk usage once per second.
    /// Sampling runs on a background thread; results are dispatched to the UI thread via <c>dispatch</c>.
    /// Any sampling exception will not interrupt the loop (telemetry is an optional feature
    /// and must never affect the launcher's main flow).
    /// </summary>
    /// <param name="dispatch">UI 线程调度器。</param>
    /// <param name="dispatch">UI thread dispatcher.</param>
    /// <param name="cachePath">缓存路径（GPU 采样可能需要）。</param>
    /// <param name="cachePath">Cache path (may be required for GPU sampling).</param>
    /// <param name="verification">是否为验证模式（验证模式下跳过 GPU 采样）。</param>
    /// <param name="verification">Whether in verification mode (GPU sampling is skipped in verification mode).</param>
    /// <param name="ct">取消令牌（调用 <see cref="Stop"/> 时触发取消）。</param>
    /// <param name="ct">Cancellation token (cancellation is triggered when <see cref="Stop"/> is called).</param>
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
            // A periodic timer that fires once per second.
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                // 采样 CPU 使用率（异步，平台相关实现）
                // Samples CPU usage (async, platform-specific implementation).
                var cpu = await LauncherPlatform.Current.CpuUsage(ct);
                // 采样物理内存（在后台线程执行，避免阻塞）
                // Samples physical memory (runs on a background thread to avoid blocking).
                var memory = await Task.Run(() => LauncherPlatform.Current.PhysicalMemory(), ct);
                // GPU 采样（验证模式下跳过，减少干扰）
                // GPU sampling (skipped in verification mode to reduce interference).
                IReadOnlyList<GraphicsUsage>? graphics = null;
                // 首页只需要 CPU 和内存，完整统计页才查询 GPU。
                // The home card needs CPU and memory only. GPU probing belongs to the full dashboard.
                if (detailed && !verification)
                    try
                    {
                        graphics = await LauncherPlatform.Current.Graphics(cachePath, ct);
                    }
                    catch (Exception) when (!ct.IsCancellationRequested) { }
                // 将采样结果调度到 UI 线程更新
                // Dispatches the sampling results to the UI thread for updates.
                dispatch(() =>
                {
                    // 已取消时不再更新
                    // No longer updates when cancelled.
                    if (ct.IsCancellationRequested)
                        return;
                    // 更新 CPU 使用率并记录历史（最多保留 60 个采样点）
                    // Updates CPU usage and records history (retains at most 60 sample points).
                    Cpu = cpu;
                    PhysicalMemory = memory;
                    if (!detailed)
                    {
                        Updated?.Invoke();
                        return;
                    }
                    if (cpu.HasValue)
                        History.Enqueue(cpu.Value);
                    while (History.Count > 60)
                        History.Dequeue();
                    // 更新内存使用文本（格式："已用 / 总量 MiB"）
                    // Updates the memory usage text (format: "used / total MiB").
                    Memory = memory is { } pair
                        ? $"{pair.TotalMb - pair.AvailableMb:N0} / {pair.TotalMb:N0} MiB"
                        : "Unavailable";
                    // 记录内存使用率历史（百分比，最多 60 个采样点）
                    // Records memory usage history (percentage, at most 60 sample points).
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
                    // Samples network usage.
                    Network = LauncherPlatform.Current.NetworkUsage();
                    // 采样磁盘使用情况
                    // Samples disk usage.
                    TrySampleDisk();
                    // 更新 GPU 使用信息（仅在采样成功时更新）
                    // Updates GPU usage information (only when sampling succeeds).
                    if (graphics != null)
                        Graphics = graphics;
                    // 通知 UI 刷新
                    // Notifies the UI to refresh.
                    Updated?.Invoke();
                });
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch
        { /* 遥测是可选功能，任何异常都不应中断启动器主流程 */
          /* Telemetry is an optional feature; no exception should interrupt the launcher's main flow. */
        }
    }

    /// <summary>
    /// 采样磁盘使用情况：找到 Minecraft 主盘所在的物理磁盘，
    /// 记录其占用率百分比到历史队列（最多 60 个采样点），供趋势图使用。
    /// 磁盘采样失败时静默忽略（可选功能）。
    /// Samples disk usage: finds the physical disk where the Minecraft primary drive resides,
    /// records its usage percentage into the history queue (at most 60 sample points) for the trend chart.
    /// Disk sampling failures are silently ignored (optional feature).
    /// </summary>
    void TrySampleDisk()
    {
        try
        {
            // 找到路径最长的就绪磁盘（通常是 Minecraft 数据所在的盘）
            // Finds the ready drive with the longest path (typically the drive where Minecraft data resides).
            var drive = DriveInfo
                .GetDrives()
                .Where(d => d.IsReady)
                .OrderByDescending(d => d.RootDirectory.FullName.Length)
                .FirstOrDefault();
            if (drive is { TotalSize: > 0 })
            {
                // 计算磁盘占用率百分比并记录到历史队列
                // Calculates the disk usage percentage and records it into the history queue.
                DiskHistory.Enqueue(
                    Math.Clamp(
                        100.0 * (drive.TotalSize - drive.AvailableFreeSpace) / drive.TotalSize,
                        0,
                        100
                    )
                );
                // 限制历史队列最多 60 个采样点
                // Limits the history queue to at most 60 sample points.
                while (DiskHistory.Count > 60)
                    DiskHistory.Dequeue();
            }
        }
        catch
        { /* 磁盘采样是可选功能，失败时静默忽略 */
          /* Disk sampling is an optional feature; failures are silently ignored. */
        }
    }

    /// <summary>
    /// 停止采样循环：取消并释放取消源。
    /// 调用后可再次调用 <see cref="Start"/> 重新启动。
    /// Stops the sampling loop: cancels and disposes the cancellation source.
    /// After calling this, <see cref="Start"/> can be called again to restart.
    /// </summary>
    public void Stop()
    {
        lifetime?.Cancel();
        lifetime?.Dispose();
        lifetime = null;
    }

    /// <summary>释放资源（等同于调用 <see cref="Stop"/>）。</summary>
    /// <summary>Disposes resources (equivalent to calling <see cref="Stop"/>).</summary>
    public void Dispose() => Stop();
}