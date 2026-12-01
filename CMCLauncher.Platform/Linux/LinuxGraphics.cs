using System.Globalization;
using System.Text.RegularExpressions;
using CMCLauncher.Platform;

namespace CMCLauncher;

/// <summary>
/// Linux 平台 GPU 信息读取工具。
/// 通过读取 /sys/class/drm 下的 DRM（Direct Rendering Manager）接口，
/// 枚举所有显卡适配器并获取其 GPU 使用率。
/// </summary>
internal static class LinuxGraphics
{
    /// <summary>
    /// 从 DRM sysfs 接口读取所有 GPU 适配器的信息。
    /// 遍历 /sys/class/drm/card* 目录，读取每个卡片的 PCI vendor/device ID
    /// 和 gpu_busy_percent 计数器，构建 GPU 使用率列表。
    /// </summary>
    /// <param name="root">DRM sysfs 根目录（通常为 /sys/class/drm）。</param>
    /// <param name="includeNvidia">
    /// 是否包含 NVIDIA GPU。
    /// 为 false 时跳过 NVIDIA 设备（vendor 0x10de），
    /// 因为 NVIDIA 专有驱动通常不暴露 gpu_busy_percent，
    /// 需通过 nvidia-smi 等专用工具获取。
    /// </param>
    /// <param name="ct">取消令牌，用于在枚举过程中响应取消请求。</param>
    /// <returns>
    /// GPU 使用率列表。每个条目包含适配器名称（品牌 + 设备 ID + 卡片名）
    /// 和使用率（0~100 百分比）。无法读取使用率时值为 -1。
    /// 若 root 目录不存在则返回空列表。
    /// </returns>
    internal static IReadOnlyList<GraphicsUsage> ReadDrm(
        string root,
        bool includeNvidia,
        CancellationToken ct
    )
    {
        var result = new List<GraphicsUsage>();

        // DRM 目录不存在（如容器环境或未加载 DRM 驱动），直接返回空列表
        if (!Directory.Exists(root))
            return result;

        // 枚举所有 card* 目录，限制最多 128 个防止异常情况下无限遍历
        foreach (var card in Directory.EnumerateDirectories(root, "card*").Take(128))
        {
            // 每次迭代检查取消请求
            ct.ThrowIfCancellationRequested();

            // 仅匹配 card0、card1 等纯数字命名的目录，
            // 排除 card0-VGA-1 等输出连接器目录
            if (!Regex.IsMatch(Path.GetFileName(card), "^card[0-9]+$"))
                continue;

            try
            {
                // 每个 card 目录下有 device 子目录，包含 PCI 设备信息
                var device = Path.Combine(card, "device");

                // 辅助方法：读取 device 目录下的 sysfs 属性文件并去除首尾空白
                string Read(string name) => File.ReadAllText(Path.Combine(device, name)).Trim();

                // 读取 PCI vendor ID 和 device ID（格式如 "0x1002"）
                var vendor = Read("vendor").ToLowerInvariant();
                var id = Read("device").ToLowerInvariant();

                // 验证 vendor 和 device ID 格式必须为 0x + 4 位十六进制
                // 不符合格式说明该卡片不是有效的 PCI GPU 设备
                if (
                    !Regex.IsMatch(vendor, "^0x[0-9a-f]{4}$")
                    || !Regex.IsMatch(id, "^0x[0-9a-f]{4}$")
                )
                    continue;

                // NVIDIA 设备（vendor 0x10de）：
                // 专有驱动不暴露 gpu_busy_percent，仅在用户明确要求时包含
                if (vendor == "0x10de" && !includeNvidia)
                    continue;

                // 根据 PCI vendor ID 映射为品牌名称
                var brand = vendor switch
                {
                    "0x1002" => "AMD",
                    "0x8086" => "Intel",
                    "0x10de" => "NVIDIA",
                    _ => vendor, // 未知厂商直接显示 vendor ID
                };

                // 构建显示名称：品牌 + 设备 ID + 卡片目录名
                // 例如："AMD GPU · 0x73bf · card0"
                var name = brand + " GPU · " + id + " · " + Path.GetFileName(card);

                // 读取 GPU 使用率（百分比），默认 -1 表示不可用
                double usage = -1;
                var busy = Path.Combine(device, "gpu_busy_percent");

                // gpu_busy_percent 文件并非所有驱动都提供：
                // - AMD (amdgpu) 和 Intel (i915) 通常提供
                // - NVIDIA 专有驱动不提供
                // 读取时验证：文件存在、可解析为有限浮点数、值在 0~100 范围内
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
            }
        }
        return result;
    }
}
