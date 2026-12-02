// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Linux  平台  GPU  信息读取工具：通过读取  /sys/class/drm  下的  DRM（Direct  Rendering 
// Manager）接口，枚举所有显卡适配器并获取其  GPU  使用率。
//
// Linux  platform  GPU  information  reader:  reads  the  DRM  (Direct 
// Rendering  Manager)  interfaces  under  /sys/class/drm  to  enumerate  all 
// graphics  adapters  and  obtain  their  GPU  usage.
// ============================================================================

using System.Globalization;
using System.Text.RegularExpressions;
using CMCLauncher.Platform;

namespace CMCLauncher;

/// <summary>
/// Linux 平台 GPU 信息读取工具。
/// 通过读取 /sys/class/drm 下的 DRM（Direct Rendering Manager）接口，
/// 枚举所有显卡适配器并获取其 GPU 使用率。
/// Linux platform GPU information reader.
/// Reads the DRM (Direct Rendering Manager) interfaces under /sys/class/drm
/// to enumerate all graphics adapters and obtain their GPU usage.
/// </summary>
internal static class LinuxGraphics
{
    /// <summary>
    /// 从 DRM sysfs 接口读取所有 GPU 适配器的信息。
    /// 遍历 /sys/class/drm/card* 目录，读取每个卡片的 PCI vendor/device ID
    /// 和 gpu_busy_percent 计数器，构建 GPU 使用率列表。
    /// Reads all GPU adapter information from the DRM sysfs interface.
    /// Iterates over the /sys/class/drm/card* directories, reads each card's PCI vendor/device ID
    /// and gpu_busy_percent counter, and builds the GPU usage list.
    /// </summary>
    /// <param name="root">DRM sysfs 根目录（通常为 /sys/class/drm）。</param>
    /// <param name="root">DRM sysfs root directory (usually /sys/class/drm).</param>
    /// <param name="includeNvidia">
    /// 是否包含 NVIDIA GPU。
    /// 为 false 时跳过 NVIDIA 设备（vendor 0x10de），
    /// 因为 NVIDIA 专有驱动通常不暴露 gpu_busy_percent，
    /// 需通过 nvidia-smi 等专用工具获取。
    /// Whether to include NVIDIA GPUs.
    /// When false, NVIDIA devices (vendor 0x10de) are skipped,
    /// because the NVIDIA proprietary driver usually does not expose gpu_busy_percent;
    /// a dedicated tool such as nvidia-smi is required to obtain it.
    /// </param>
    /// <param name="ct">取消令牌，用于在枚举过程中响应取消请求。</param>
    /// <param name="ct">Cancellation token, used to respond to cancellation requests during enumeration.</param>
    /// <returns>
    /// GPU 使用率列表。每个条目包含适配器名称（品牌 + 设备 ID + 卡片名）
    /// 和使用率（0~100 百分比）。无法读取使用率时值为 -1。
    /// 若 root 目录不存在则返回空列表。
    /// The GPU usage list. Each entry contains the adapter name (brand + device ID + card name)
    /// and the usage (0–100 percentage). The value is -1 when the usage cannot be read.
    /// Returns an empty list if the root directory does not exist.
    /// </returns>
    internal static IReadOnlyList<GraphicsUsage> ReadDrm(
        string root,
        bool includeNvidia,
        CancellationToken ct
    )
    {
        var result = new List<GraphicsUsage>();

        // DRM 目录不存在（如容器环境或未加载 DRM 驱动），直接返回空列表
        // The DRM directory does not exist (e.g. a container environment or no DRM driver loaded);
        // returns an empty list directly.
        if (!Directory.Exists(root))
            return result;

        // 枚举所有 card* 目录，限制最多 128 个防止异常情况下无限遍历
        // Enumerates all card* directories, limited to at most 128 to prevent unbounded traversal
        // in abnormal situations.
        foreach (var card in Directory.EnumerateDirectories(root, "card*").Take(128))
        {
            // 每次迭代检查取消请求
            // Checks for a cancellation request on each iteration.
            ct.ThrowIfCancellationRequested();

            // 仅匹配 card0、card1 等纯数字命名的目录，
            // 排除 card0-VGA-1 等输出连接器目录
            // Only matches directories named with pure digits such as card0, card1,
            // excluding output connector directories such as card0-VGA-1.
            if (!Regex.IsMatch(Path.GetFileName(card), "^card[0-9]+$"))
                continue;

            try
            {
                // 每个 card 目录下有 device 子目录，包含 PCI 设备信息
                // Each card directory has a device subdirectory containing the PCI device information.
                var device = Path.Combine(card, "device");

                // 辅助方法：读取 device 目录下的 sysfs 属性文件并去除首尾空白
                // Helper: reads a sysfs attribute file under the device directory and trims whitespace.
                string Read(string name) => File.ReadAllText(Path.Combine(device, name)).Trim();

                // 读取 PCI vendor ID 和 device ID（格式如 "0x1002"）
                // Reads the PCI vendor ID and device ID (format such as "0x1002").
                var vendor = Read("vendor").ToLowerInvariant();
                var id = Read("device").ToLowerInvariant();

                // 验证 vendor 和 device ID 格式必须为 0x + 4 位十六进制
                // 不符合格式说明该卡片不是有效的 PCI GPU 设备
                // Validates that the vendor and device ID formats must be 0x + 4 hex digits;
                // a format mismatch means the card is not a valid PCI GPU device.
                if (
                    !Regex.IsMatch(vendor, "^0x[0-9a-f]{4}$")
                    || !Regex.IsMatch(id, "^0x[0-9a-f]{4}$")
                )
                    continue;

                // NVIDIA 设备（vendor 0x10de）：
                // 专有驱动不暴露 gpu_busy_percent，仅在用户明确要求时包含
                // NVIDIA devices (vendor 0x10de):
                // the proprietary driver does not expose gpu_busy_percent; they are included
                // only when the user explicitly requests it.
                if (vendor == "0x10de" && !includeNvidia)
                    continue;

                // 根据 PCI vendor ID 映射为品牌名称
                // Maps the PCI vendor ID to a brand name.
                var brand = vendor switch
                {
                    "0x1002" => "AMD",
                    "0x8086" => "Intel",
                    "0x10de" => "NVIDIA",
                    _ => vendor, // 未知厂商直接显示 vendor ID / Unknown vendor: display the vendor ID directly.
                };

                // 构建显示名称：品牌 + 设备 ID + 卡片目录名
                // 例如："AMD GPU · 0x73bf · card0"
                // Builds the display name: brand + device ID + card directory name.
                // Example: "AMD GPU · 0x73bf · card0".
                var name = brand + " GPU · " + id + " · " + Path.GetFileName(card);

                // 读取 GPU 使用率（百分比），默认 -1 表示不可用
                // Reads the GPU usage (percentage); the default of -1 means unavailable.
                double usage = -1;
                var busy = Path.Combine(device, "gpu_busy_percent");

                // gpu_busy_percent 文件并非所有驱动都提供：
                // - AMD (amdgpu) 和 Intel (i915) 通常提供
                // - NVIDIA 专有驱动不提供
                // 读取时验证：文件存在、可解析为有限浮点数、值在 0~100 范围内
                // The gpu_busy_percent file is not provided by all drivers:
                // - AMD (amdgpu) and Intel (i915) usually provide it
                // - The NVIDIA proprietary driver does not
                // When reading, validates: the file exists, can be parsed as a finite floating-point
                // number, and the value is within the 0–100 range.
                if (
                    File.Exists(busy)
                    && double.TryParse(
                        File.ReadAllText(busy).Trim(),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out var sample
                    )
                    && double.IsFinite(sample)
                    && sample is >= 0 and <= 100
                )
                    usage = sample;

                result.Add(new(name, usage));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 热插拔的适配器可能在中途消失（文件被删除），
                // 或驱动计数器无权限访问，这些情况均为可选信息，静默跳过
                // A hot-plugged adapter may disappear mid-way (its files are deleted),
                // or the driver counter may be inaccessible due to permissions; these are all
                // optional information, so they are silently skipped.
            }
        }
        return result;
    }
}