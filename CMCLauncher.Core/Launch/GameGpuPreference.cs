// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 游戏 GPU 偏好设置：在启动参数中维护 GpuPreference 项，
// 并把实际的 GPU 偏好应用/还原操作委托给平台层（如 Windows 的 GPU 调度设置）。
//
// Game GPU preference: maintains the GpuPreference entry in the launch
// arguments and delegates the actual GPU preference apply/restore operations
// to the platform layer (e.g. Windows GPU scheduling settings).
// ============================================================================

namespace CMCLauncher;

/// <summary>
/// 游戏 GPU 偏好设置：在启动参数中维护 GpuPreference 项，
/// 并把实际的 GPU 偏好应用/还原操作委托给平台层（如 Windows 的 GPU 调度设置）。
/// </summary>
/// <summary>
/// Game GPU preference: maintains the GpuPreference entry in the launch
/// arguments and delegates the actual GPU preference apply/restore operations
/// to the platform layer (e.g. Windows GPU scheduling settings).
/// </summary>
public static class GameGpuPreference
{
    /// <summary>
    /// 在分号分隔的启动参数字符串中替换或追加 GpuPreference 项。
    /// preference 为 null 时仅移除已有的 GpuPreference 项；结果保持以 ';' 结尾的格式。
    /// </summary>
    /// <summary>
    /// Replaces or appends the GpuPreference entry in a semicolon-separated
    /// launch argument string. When preference is null, only the existing
    /// GpuPreference entry is removed; the result keeps the trailing ';'
    /// format.
    /// </summary>
    /// <param name="value">现有启动参数字符串。/ The existing launch argument string.</param>
    /// <param name="preference">GPU 偏好值（null 表示移除）。/ The GPU preference value (null to remove).</param>
    /// <returns>更新后的启动参数字符串。/ The updated launch argument string.</returns>
    public static string WithPreference(string value, string? preference)
    {
        var parts = value
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Where(p =>
                !p.TrimStart().StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase)
            )
            .ToList();
        if (preference != null)
            parts.Add("GpuPreference=" + preference);
        return parts.Count == 0 ? "" : string.Join(';', parts) + ";";
    }

    /// <summary>
    /// 对指定游戏可执行文件应用 GPU 偏好（委托平台层实现）。
    /// </summary>
    /// <summary>
    /// Applies the GPU preference to the specified game executable
    /// (delegated to the platform layer implementation).
    /// </summary>
    /// <param name="store">存储实例。/ The store instance.</param>
    /// <param name="executable">游戏可执行文件路径。/ The game executable path.</param>
    public static Task Apply(Store store, string executable) =>
        LauncherPlatform.Current.ApplyGpuPreference(store, executable);

    /// <summary>
    /// 还原启动器之前修改过的所有 GPU 偏好设置（委托平台层实现）。
    /// </summary>
    /// <summary>
    /// Restores all GPU preference settings previously modified by the
    /// launcher (delegated to the platform layer implementation).
    /// </summary>
    /// <param name="store">存储实例。/ The store instance.</param>
    public static Task Restore(Store store) =>
        LauncherPlatform.Current.RestoreGpuPreferences(store);
}
