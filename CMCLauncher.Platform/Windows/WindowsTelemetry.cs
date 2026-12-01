using System.Diagnostics;
using System.Runtime.InteropServices;
using CMCLauncher.Platform;

namespace CMCLauncher;

/// <summary>
/// Windows 平台启动器实现（遥测部分）。
/// 提供 Windows 特有的 CPU 使用率和 GPU 适配器信息获取功能。
/// 本类为 partial，与 WindowsLauncherPlatform 的其他部分（凭据存储、回收站等）组合。
/// </summary>
public sealed partial class WindowsLauncherPlatform
{
    /// <summary>
    /// CPU 时间结构体，对应 Windows API 的 FILETIME 格式。
    /// 由低 32 位和高 32 位组成一个 64 位 tick 计数。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct CpuTime
    {
        /// <summary>tick 计数的低 32 位。</summary>
        public uint Low;
        /// <summary>tick 计数的高 32 位。</summary>
        public uint High;
        /// <summary>合并高低位得到的完整 64 位 tick 值。</summary>
        public ulong Ticks => ((ulong)High << 32) | Low;
    }

    /// <summary>
    /// Windows API：获取系统 CPU 时间。
    /// 返回三个 FILETIME 值：空闲时间、内核时间（含用户时间）、用户时间。
    /// 注意：kernel 时间已包含 user 时间，因此总活跃时间 = kernel + user 是不正确的，
    /// 但此处使用 kernel.Ticks + user.Ticks 作为"总时间"的近似（实际应为 kernel 单独值），
    /// 由于公式中分子分母使用相同的 total，比例关系仍然正确。
    /// </summary>
    [DllImport("kernel32.dll")]
    static extern bool GetSystemTimes(out CpuTime idle, out CpuTime kernel, out CpuTime user);

    /// <summary>上次采样时的系统空闲 tick 值。</summary>
    ulong previousIdle,
        /// <summary>上次采样时的系统总活跃 tick 值。</summary>
        previousTotal;

    /// <inheritdoc />
    /// <summary>
    /// 获取系统 CPU 使用率（0~100 百分比）。
    /// 原理：通过两次采样 GetSystemTimes 的空闲时间和总时间差值计算：
    /// CPU 使用率 = 1 - (空闲时间差 / 总时间差)
    /// 首次调用仅记录基线，返回 null。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>CPU 使用率（0~100），首次调用或 API 失败时返回 null。</returns>
    public override Task<double?> CpuUsage(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // 调用 Windows API 获取当前系统 CPU 时间
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return Task.FromResult<double?>(null);

        // 总活跃时间 = 内核时间 + 用户时间
        var total = kernel.Ticks + user.Ticks;

        // 计算 CPU 使用率：
        // - 首次采样（previousTotal == 0）或计数器回绕（total <= previousTotal）时返回 null
        // - 否则：使用率 = 100 × (1 - 空闲差 / 总差)，并限制在 0~100 范围内
        double? value =
            previousTotal == 0 || total <= previousTotal
                ? null
                : Math.Clamp(
                    100.0 * (1 - (double)(idle.Ticks - previousIdle) / (total - previousTotal)),
                    0,
                    100
                );

        // 更新基线为当前采样值，供下次计算使用
        previousIdle = idle.Ticks;
        previousTotal = total;
        return Task.FromResult(value);
    }

    /// <inheritdoc />
    /// <summary>
    /// 获取 Windows 上所有 GPU 适配器的使用率。
    /// 通过启动一个 PowerShell 子进程执行内嵌脚本，利用 Windows 性能计数器
    /// （\GPU Engine(*)\Utilization Percentage）获取各 GPU 引擎的使用率，
    /// 再通过 DirectX 注册表中的 AdapterLuid 将引擎映射到具体的显卡设备。
    /// 结果通过 JSON 序列化返回。
    /// </summary>
    /// <param name="cachePath">
    /// GPU 适配器信息的缓存文件路径。
    /// 显卡名称和注册表 Luid 信息变化不频繁，缓存 24 小时或跨重启后重新查询，
    /// 避免每次调用都执行耗时的 WMI/注册表查询。
    /// </param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>
    /// GPU 使用率列表。每个条目包含显卡名称和使用率（0~100 百分比），
    /// 无法获取使用率时值为 -1。
    /// </returns>
    /// <exception cref="IOException">PowerShell 脚本执行失败（退出码非零）时抛出。</exception>
    /// <exception cref="OperationCanceledException">超时（8 秒）或外部取消时抛出。</exception>
    public override async Task<IReadOnlyList<GraphicsUsage>> Graphics(
        string cachePath,
        CancellationToken ct
    )
    {
        // PowerShell 脚本：查询 GPU 适配器名称、注册表 Luid 映射和实时使用率
        //
        // 脚本逻辑分三个阶段：
        // 1. 缓存检查：若缓存文件存在且未过期（24 小时内）且同一启动会话，则复用缓存
        // 2. 缓存刷新：通过 WMI 查询显卡名称，通过 DirectX 注册表查询 AdapterLuid 映射
        // 3. 使用率采样：通过 Get-Counter 读取 GPU 引擎性能计数器，按 Luid 聚合到设备级别
        const string script = """
            # 设置控制台输出编码为 UTF-8（无 BOM），确保中文显卡名称正确传输
            [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
            # 任何错误都终止脚本执行
            $ErrorActionPreference='Stop'
            $cache=$null
            # 尝试读取已有的缓存文件
            try { $cache=Get-Content -LiteralPath $env:CMC_GPU_CACHE -Raw -Encoding UTF8 | ConvertFrom-Json } catch { }
            # 缓存失效条件：文件不存在、启动会话变更（重启）、或超过 24 小时
            if($null -eq $cache -or $cache.Boot -ne $env:CMC_GPU_BOOT -or $cache.Created -lt [DateTime]::UtcNow.AddHours(-24).ToString('o')) {
                # 通过 WMI 查询所有 PCI 显卡的名称
                $names=@(Get-CimInstance Win32_VideoController | Where-Object { $_.PNPDeviceID -like 'PCI\*' } | Select-Object -ExpandProperty Name)
                # 从 DirectX 注册表读取每个适配器的 Description 和 AdapterLuid
                # AdapterLuid 是 GPU 引擎计数器与物理设备之间的关联键
                $registry=@(Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\DirectX' -ErrorAction SilentlyContinue | ForEach-Object { Get-ItemProperty $_.PSPath | Select-Object Description,AdapterLuid })
                # 构建缓存对象
                $cache=@{Names=$names;Registry=$registry;Boot=$env:CMC_GPU_BOOT;Created=[DateTime]::UtcNow.ToString('o')}
                if($names.Count -gt 0) {
                    try {
                        # 原子写入缓存：先写临时文件再移动，防止写入中断导致缓存损坏
                        $directory=[IO.Path]::GetDirectoryName($env:CMC_GPU_CACHE)
                        [IO.Directory]::CreateDirectory($directory) | Out-Null
                        $temporary=$env:CMC_GPU_CACHE+'.'+[Guid]::NewGuid().ToString('N')+'.tmp'
                        $cache | ConvertTo-Json -Depth 4 -Compress | Set-Content -LiteralPath $temporary -Encoding UTF8
                        Move-Item -LiteralPath $temporary -Destination $env:CMC_GPU_CACHE -Force
                    } catch { }
                }
            }
            # 从缓存中取出显卡名称和注册表映射
            $names=@($cache.Names)
            $registry=@($cache.Registry)
            $usage=@{}
            try {
                # 读取所有 GPU 引擎的性能计数器
                # 每个 GPU 有多个引擎（3D、Copy、VideoDecode 等），每个引擎有独立的利用率
                $samples=(Get-Counter '\GPU Engine(*)\Utilization Percentage').CounterSamples
                # 按引擎分组（去除实例名中的 pid_ 前缀，将同一引擎的不同进程采样合并）
                foreach($engine in ($samples | Group-Object { $_.InstanceName -replace '^pid_[0-9]+_','' })) {
                    # 引擎实例名格式：luid_0x{高32位}_0x{低32位}
                    # 提取 Luid 用于匹配注册表中的物理设备
                    if($engine.Name -match 'luid_0x([0-9a-f]+)_0x([0-9a-f]+)') {
                        # 将两段十六进制合并为 64 位 Luid 值
                        $id=([uint64][Convert]::ToUInt32($Matches[1],16)*4294967296)+[Convert]::ToUInt32($Matches[2],16)
                        foreach($device in $registry) {
                            # 通过 Luid 匹配到具体的物理显卡设备
                            if($null -ne $device.AdapterLuid -and [uint64]$device.AdapterLuid -eq $id) {
                                # 同一设备可能有多个引擎，取所有引擎使用率的总和（上限 100）
                                $load=[Math]::Min(100,[Math]::Max(0,($engine.Group | Measure-Object CookedValue -Sum).Sum))
                                $key=[string]$device.Description
                                # 同一设备名可能对应多个 Luid（如多实例），取最大值
                                if(!$usage.ContainsKey($key) -or $load -gt $usage[$key]) { $usage[$key]=$load }
                            }
                        }
                    }
                }
            } catch { }
            # 构建最终结果：每个唯一显卡名称对应一个使用率值
            # 无法匹配到使用率的显卡标记为 -1
            $result=@($names | Select-Object -Unique | ForEach-Object {
                $value=-1; if($usage.ContainsKey($_)) { $value=$usage[$_] }
                @{Name=$_;Usage=$value}
            })
            # 以压缩 JSON 格式输出，供 C# 端反序列化
            ConvertTo-Json -InputObject $result -Compress
            """;

        // 启动 PowerShell 子进程执行脚本
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                // 使用系统目录下的 Windows PowerShell（非 PowerShell 7），
                // 因为 Get-Counter 的 GPU 引擎计数器在 Windows PowerShell 中更可靠
                FileName = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "WindowsPowerShell",
                    "v1.0",
                    "powershell.exe"
                ),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            },
        };

        // 以无配置文件、非交互模式运行，直接执行内嵌脚本
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", script })
            process.StartInfo.ArgumentList.Add(argument);

        // 通过环境变量传递缓存路径和启动会话标识
        process.StartInfo.Environment["CMC_GPU_CACHE"] = cachePath;
        // 启动会话标识 = 当前 UTC 时间 - 系统运行时长 ≈ 系统启动时间（精确到小时）
        // 用于检测系统重启：重启后此值变化，缓存失效
        process.StartInfo.Environment["CMC_GPU_BOOT"] = (
            DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64)
        ).ToString("yyyyMMddHH");

        process.Start();

        // 创建链接取消源：外部取消或 8 秒超时都会触发
        // 8 秒超时防止 PowerShell 启动缓慢或 Get-Counter 卡死导致无限等待
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));

        try
        {
            // 异步读取标准输出和标准错误
            // NET6_0 使用 WaitAsync 扩展，其他版本使用带 CancellationToken 的重载
#if NET6_0
            var output = process.StandardOutput.ReadToEndAsync().WaitAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync().WaitAsync(timeout.Token);
#else
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
#endif
            // 等待进程退出
            await process.WaitForExitAsync(timeout.Token);
            var json = await output;
            await error;

            // 退出码非零表示脚本执行失败
            if (process.ExitCode != 0)
                throw new IOException("GPU adapter query failed.");

            // 使用源生成器加速的 JSON 反序列化
            return System.Text.Json.JsonSerializer.Deserialize(
                    json,
                    WindowsTelemetryJson.Default.GraphicsUsageArray
                )
                ?? [];
        }
        catch (OperationCanceledException)
        {
            // 超时或取消时，强制终止 PowerShell 进程树（包括其子进程）
            if (!process.HasExited)
                process.Kill(true);
            throw;
        }
    }
}

/// <summary>
/// System.Text.Json 源生成器上下文。
/// 为 <see cref="GraphicsUsage"/> 数组提供编译时生成的序列化/反序列化代码，
/// 避免运行时反射，提升 JSON 解析性能。
/// partial 类的另一半由源生成器在编译时自动生成。
/// </summary>
[System.Text.Json.Serialization.JsonSerializable(typeof(GraphicsUsage[]))]
internal partial class WindowsTelemetryJson
    : System.Text.Json.Serialization.JsonSerializerContext { }
