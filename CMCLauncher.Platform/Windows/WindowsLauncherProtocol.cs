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

public static class WindowsLauncherProtocol
{
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);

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
                if (IsIconic(window))
                    _ = ShowWindowAsync(window, 9); // SW_RESTORE
                _ = SetForegroundWindow(window);
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The receiver still handles activation or may have shut down.
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(nint window, int command);

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags, Count, Timeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    public static void RequestWindowForeground(nint window)
    {
        if (window == 0 || GetForegroundWindow() == window || SetForegroundWindow(window))
            return;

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

        var localRuns = Directory.GetParent(Path.GetDirectoryName(executable)!)?.FullName;
        var end = existing.StartsWith('"') ? existing.IndexOf('"', 1) : -1;
        if (localRuns is not null && end > 1 &&
            existing[1..end].StartsWith(localRuns + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            Register(executable);
    }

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
