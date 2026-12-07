// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Windows 平台 cmclauncher:// 协议支持：注册/刷新 URL 协议处理器（注册表
// 当前用户项），利用协议进程短暂获得的前台权限将目标窗口置前，必要时
// 闪烁任务栏提示；并区分本地构建与已安装启动器的处理器注册。
//
// Windows platform support for the cmclauncher:// protocol: registers/
// refreshes the URL protocol handler (registry current-user keys), uses the
// brief foreground access granted to the protocol process to bring the
// target window to the front, flashes the taskbar when necessary, and
// distinguishes local-build handler registration from an installed launcher.
// ============================================================================

using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace CMCLauncher;

/// <summary>
/// Windows 平台 cmclauncher:// 协议支持：注册表协议处理器注册、
/// 窗口置前与任务栏闪烁、本地构建与已安装启动器的区分。
/// Windows platform support for the cmclauncher:// protocol: registry protocol
/// handler registration, window foregrounding and taskbar flashing, and
/// distinguishing local builds from installed launchers.
/// </summary>
public static class WindowsLauncherProtocol
{
    /// <summary>获取命名管道服务端的进程 Id / Gets the process Id of the named pipe server.</summary>
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    /// <summary>允许指定进程设置前台窗口 / Allows the specified process to set the foreground window.</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    /// <summary>
    /// 利用协议进程短暂获得的前台权限，将管道服务端（主实例）窗口置前。
    /// Shell 可能已授予短生命周期的协议进程前台访问权限，趁其仍可用时
    /// 将可见目标窗口恢复并置前。
    /// Uses the brief foreground access granted to the protocol process to bring
    /// the pipe server (primary instance) window to the front. The Shell may have
    /// granted the short-lived protocol process foreground access; use it while
    /// it is still available to restore and foreground a visible target window.
    /// </summary>
    public static void AllowServerForeground(SafePipeHandle pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe, out var processId))
            return;
        _ = AllowSetForegroundWindow(processId);
        // The Shell may have granted the short-lived protocol process foreground access.
        // Use it while it is still available for a visible target.
        try
        {
            using var process = Process.GetProcessById((int)processId);
            var window = process.MainWindowHandle;
            if (window != IntPtr.Zero)
            {
                // 若窗口最小化则先恢复（SW_RESTORE = 9）
                // Restore the window first if it is minimized (SW_RESTORE = 9)
                if (IsIconic(window))
                    _ = ShowWindowAsync(window, 9); // SW_RESTORE
                _ = SetForegroundWindow(window);
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 接收方可能仍在处理激活或已关闭
            // The receiver still handles activation or may have shut down.
        }
    }

    /// <summary>将指定窗口设为前台窗口 / Sets the specified window as the foreground window.</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    /// <summary>获取当前前台窗口句柄 / Gets the handle of the current foreground window.</summary>
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    /// <summary>判断窗口是否处于最小化状态 / Determines whether the window is minimized.</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    /// <summary>异步显示/恢复窗口 / Asynchronously shows/restores the window.</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(nint window, int command);

    /// <summary>FlashWindowEx API 参数结构体 / Parameter structure for the FlashWindowEx API.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags, Count, Timeout;
    }

    /// <summary>闪烁任务栏图标以提示用户 / Flashes the taskbar icon to alert the user.</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    /// <summary>
    /// 请求将窗口置前：若窗口无效、已是前台或可直接置前则直接返回，
    /// 否则闪烁任务栏图标 3 次提示用户。
    /// Requests bringing the window to the front: returns immediately if the window
    /// is invalid, already foreground, or can be set directly; otherwise flashes
    /// the taskbar icon 3 times to alert the user.
    /// </summary>
    public static void RequestWindowForeground(nint window)
    {
        if (window == 0 || GetForegroundWindow() == window || SetForegroundWindow(window))
            return;

        // FLASHW_TIMERNOAGGRESSIVE = 2：闪烁任务栏图标
        // FLASHW_TIMERNOAGGRESSIVE = 2: flash the taskbar icon
        const uint flashTaskbar = 2;
        var info = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(),
            Window = window,
            Flags = flashTaskbar,
            Count = 3,
        };
        _ = FlashWindowEx(ref info);
    }

    /// <summary>
    /// 注册本地构建的协议处理器：仅当现有处理器为空或指向同一本地构建目录时
    /// 才刷新，避免覆盖已安装的启动器。
    /// Registers the local build's protocol handler: only refreshes when the existing
    /// handler is empty or points to the same local build directory, avoiding
    /// overwriting an installed launcher.
    /// </summary>
    public static void RegisterLocalBuild(string executable)
    {
        // Refresh our temporary build's handler without replacing an installed launcher.
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\cmclauncher\shell\open\command");
        var existing = key?.GetValue("") as string;
        if (string.IsNullOrWhiteSpace(existing))
        {
            Register(executable);
            return;
        }

        // 本地构建目录为可执行文件所在目录的父目录
        // The local build directory is the parent of the executable's directory
        var localRuns = Directory.GetParent(Path.GetDirectoryName(executable)!)?.FullName;
        var end = existing.StartsWith('"') ? existing.IndexOf('"', 1) : -1;
        if (localRuns is not null && end > 1 &&
            existing[1..end].StartsWith(localRuns + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            Register(executable);
    }

    /// <summary>
    /// 在注册表当前用户项下注册 cmclauncher:// URL 协议处理器。
    /// 写入协议描述、URL Protocol 标记及打开命令（带 %1 参数）。
    /// Registers the cmclauncher:// URL protocol handler under the current-user
    /// registry keys. Writes the protocol description, URL Protocol marker, and
    /// the open command (with the %1 argument).
    /// </summary>
    public static void Register(string executable)
    {
        if (!File.Exists(executable))
            return;
        using var protocol = Registry.CurrentUser.CreateSubKey(@"Software\Classes\cmclauncher");
        protocol.SetValue("", "URL:CMCLauncher Protocol");
        protocol.SetValue("URL Protocol", "");
        using var command = protocol.CreateSubKey(@"shell\open\command");
        command.SetValue("", $"\"{executable}\" \"%1\"");
    }
}
