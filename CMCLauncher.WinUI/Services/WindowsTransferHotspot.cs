// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Windows  平台下的实例传输热点实现：基于  Wi-Fi  Direct  技术创建一个临时的  Wi-Fi 
// 热点，供其他设备连接以完成实例（Instance）的无线传输。
//
// Windows  platform  instance  transfer  hotspot  implementation:  creates  a 
// temporary  Wi-Fi  hotspot  based  on  Wi-Fi  Direct  technology  for  other 
// devices  to  connect  and  complete  wireless  instance  transfer.
// ============================================================================

using Windows.Devices.WiFiDirect;

namespace CMCLauncher.WinUI;

/// <summary>
/// Windows 平台下的实例传输热点实现。
/// 基于 Wi-Fi Direct 技术创建一个临时的 Wi-Fi 热点，
/// 供其他设备连接以完成实例（Instance）的无线传输。
/// </summary>
static class WindowsTransferHotspot
{
    /// <summary>
    /// 启动 Wi-Fi Direct 热点并返回一个 <see cref="TransferHotspot"/> 对象。
    /// 该对象包含热点的 SSID、密码以及用于停止热点的回调。
    /// </summary>
    /// <param name="ct">用于取消启动过程的取消令牌。</param>
    /// <returns>包含热点凭据和停止回调的 <see cref="TransferHotspot"/> 实例。</returns>
    /// <exception cref="IOException">当 Wi-Fi Direct 热点创建失败时抛出。</exception>
    public static async Task<TransferHotspot> Start(CancellationToken ct)
    {
        // 生成随机的热点名称（SSID）和密码
        var (name, password) = TransferHotspot.CreateCredentials();

        // publisher：负责广播 Wi-Fi Direct 广告（即创建热点）
        var publisher = new WiFiDirectAdvertisementPublisher();
        // listener：负责监听并处理来自其他设备的连接请求
        var listener = new WiFiDirectConnectionListener();
        // 记录当前已连接的设备，便于停止时统一释放
        var clients = new List<WiFiDirectDevice>();
        // 标记是否正在停止，用于拒绝新的连接
        var stopping = false;
        // 用于等待热点启动完成（或失败）的任务完成源
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // 启用自主组所有者（Group Owner）模式，使本设备作为热点发起方
        publisher.Advertisement.IsAutonomousGroupOwnerEnabled = true;

        // 配置热点的 SSID 和密码
        var settings = publisher.Advertisement.LegacySettings;
        settings.IsEnabled = true;
        settings.Ssid = name;
        settings.Passphrase.Password = password;

        // 注册事件：设备请求连接时处理，热点状态变化时通知等待方
        listener.ConnectionRequested += OnConnectionRequested;
        publisher.StatusChanged += OnStatusChanged;

        try
        {
            ct.ThrowIfCancellationRequested();
            // 启动热点广播
            publisher.Start();
            // 等待热点启动完成，最多等待 15 秒
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            // 热点就绪，返回包含凭据和停止回调的对象
            return new TransferHotspot(name, password, Stop);
        }
        catch
        {
            // 启动失败时清理资源后重新抛出异常
            await Stop();
            throw;
        }
        finally
        {
            // 无论成功与否，都移除状态变化事件订阅，避免内存泄漏
            publisher.StatusChanged -= OnStatusChanged;
        }

        /// <summary>
        /// 停止热点：断开所有已连接设备并停止广播。
        /// 作为 <see cref="TransferHotspot"/> 的停止回调被调用。
        /// </summary>
        Task Stop()
        {
            // 移除连接请求事件订阅
            listener.ConnectionRequested -= OnConnectionRequested;

            // 标记为停止中，并释放所有已连接的设备
            lock (clients)
            {
                stopping = true;
                foreach (var client in clients)
                    client.Dispose();
                clients.Clear();
            }

            // 仅在热点处于已启动或已创建状态时才调用 Stop，避免重复停止
            if (publisher.Status is WiFiDirectAdvertisementPublisherStatus.Started
                or WiFiDirectAdvertisementPublisherStatus.Created)
                publisher.Stop();

            return Task.CompletedTask;
        }

        /// <summary>
        /// 处理其他设备请求连接热点的事件。
        /// 将连接成功的设备加入列表；若热点正在停止则直接释放该设备。
        /// </summary>
        async void OnConnectionRequested(WiFiDirectConnectionListener sender,
            WiFiDirectConnectionRequestedEventArgs args)
        {
            try
            {
                // 获取连接请求（using 确保请求对象被正确释放）
                using var request = args.GetConnectionRequest();
                // 根据设备 ID 获取 Wi-Fi Direct 设备实例
                var device = await WiFiDirectDevice.FromIdAsync(request.DeviceInformation.Id);
                if (device == null)
                    return;

                lock (clients)
                {
                    if (stopping)
                        // 热点正在停止，直接释放该设备
                        device.Dispose();
                    else
                        // 正常加入已连接设备列表
                        clients.Add(device);
                }
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException
                or UnauthorizedAccessException or OperationCanceledException)
            {
                // 设备可能在 Windows 完成关联之前就已断开，
                // 或权限不足 / 操作被取消，这些情况可安全忽略。
            }
        }

        /// <summary>
        /// 处理热点状态变化事件。
        /// 启动成功时完成等待任务；启动中止或停止时以异常完成等待任务。
        /// </summary>
        void OnStatusChanged(WiFiDirectAdvertisementPublisher sender,
            WiFiDirectAdvertisementPublisherStatusChangedEventArgs args)
        {
            if (args.Status == WiFiDirectAdvertisementPublisherStatus.Started)
                // 热点已成功启动，通知等待方
                ready.TrySetResult();
            else if (args.Status is WiFiDirectAdvertisementPublisherStatus.Aborted
                or WiFiDirectAdvertisementPublisherStatus.Stopped)
                // 热点启动失败或被中止，抛出异常通知等待方
                ready.TrySetException(new IOException(
                    "Could not create a Wi-Fi hotspot. Check Windows Wi-Fi Direct support and close any active hotspot."));
        }
    }
}