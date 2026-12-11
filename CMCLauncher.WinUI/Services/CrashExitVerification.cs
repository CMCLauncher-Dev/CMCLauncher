// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：崩溃退出的  UI  验证部分。
//
// Main  window  (partial):  UI  verification  for  crash  exit.
// ============================================================================

using System.Diagnostics;
using Microsoft.UI.Xaml;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    async Task VerifyCrashExit(Action<bool, string> check, string directory)
    {
        var previousShow = showCrashReportWindow;
        var previousBehavior = launcherExitBehavior;
        var dialogs = 0;
        var instance = new Instance
        {
            Name = "Crash exit fixture",
            Directory = Path.Combine(directory, "crash-exit-game"),
        };
        showCrashReportWindow = async window =>
        {
            dialogs++;
            check(AppWindow.IsVisible, "crash report restores its hidden launcher owner");
            check(window.AppWindow.Id != AppWindow.Id, "crash report has its own native window");
            var showing = ShowCrashReportWindow(window, () => CrashWindowAction.Close);
            check(window.AppWindow.IsVisible, "the native crash window becomes visible");
            window.Close();
            return await showing;
        };
        try
        {
            foreach (var code in new[] { 0, 7 })
            {
                var started = DateTimeOffset.UtcNow;
                var shell = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "WindowsPowerShell",
                    "v1.0",
                    "powershell.exe"
                );
                var start = new ProcessStartInfo(shell)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                foreach (
                    var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", "exit " + code }
                )
                    start.ArgumentList.Add(arg);
                using var process = Process.Start(start)!;
                await process.WaitForExitAsync();
                AppWindow.Hide();
                launcherExitBehavior = "reopen";
                await HandleGameExit(instance, process, started);
                check(
                    dialogs == (code == 0 ? 0 : 1),
                    code == 0
                        ? "clean game exit does not open a crash dialog"
                        : "nonzero game exit opens the crash report automatically"
                );
            }
        }
        finally
        {
            AppWindow.Show();
            launcherExitBehavior = previousBehavior;
            showCrashReportWindow = previousShow;
        }
    }
}
