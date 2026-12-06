// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 运行中游戏测试：验证运行中游戏跟踪逻辑。
//
// Running  game  tests:  verify  running  game  tracking  logic.
// ============================================================================

using System.Diagnostics;
using CMCLauncher;

// 运行中游戏测试：验证同一实例的多次启动可被区分、独立停止，
// 以及进程跟踪的隔离性。
// Running game tests: verifies that multiple launches of the same instance
// remain distinguishable and can be stopped independently, and that process
// tracking is properly isolated.
static class RunningGameTests
{
    /// <summary>
    /// 运行测试：启动两个空闲进程模拟游戏，验证运行中游戏跟踪逻辑。
    /// </summary>
    /// <summary>
    /// Runs the test: starts two idle processes to simulate games and
    /// verifies the running game tracking logic.
    /// </summary>
    /// <param name="root">测试根目录。/ The test root directory.</param>
    public static async Task Run(string root)
    {
        // 启动两个空闲进程模拟游戏进程。
        // Starts two idle processes to simulate game processes.
        using var firstProcess = StartIdleProcess();
        using var secondProcess = StartIdleProcess();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var running = new RunningGames();
        var first = new Instance { Name = "First game" };
        var second = new Instance { Name = "Second game" };
        var firstDirectory = Path.Combine(root, "first");
        var secondDirectory = Path.Combine(root, "second");
        // 将两个进程注册到同一实例目录，验证它们可被区分。
        // Registers both processes under the same instance directory to verify they are distinguishable.
        var firstGame = running.Add(first, firstDirectory, firstProcess);
        var secondGame = running.Add(first, firstDirectory, secondProcess);
        try
        {
            // 验证两个进程都被跟踪、目录匹配正确、标签不同。
            // Verifies both processes are tracked, directory matching is correct, and labels differ.
            if (running.Active.Count() != 2
                || !running.Contains(new Instance(), firstDirectory + Path.DirectorySeparatorChar)
                || running.Contains(second, secondDirectory)
                || firstGame.Label == secondGame.Label)
                throw new IOException("Game process tracking did not isolate the running instances.");
            // 停止第一个游戏并验证第二个仍在运行。
            // Stops the first game and verifies the second is still running.
            running.Stop(firstGame);
            await firstProcess.WaitForExitAsync(timeout.Token);
            running.Remove(firstGame);
            running.Stop(firstGame);
            if (!firstGame.StopRequested || secondProcess.HasExited || running.Active.Single() != secondGame
                || !running.Contains(first, firstDirectory))
                throw new IOException("Stopping one instance must leave the other instance running.");
            Console.WriteLine("PASS two launches of the same instance remain distinguishable and stop independently");
        }
        finally
        {
            // 清理：停止所有游戏进程并等待退出。
            // Cleanup: stops all game processes and waits for them to exit.
            running.Stop(firstGame);
            running.Stop(secondGame);
            await secondProcess.WaitForExitAsync(timeout.Token);
        }
    }

    /// <summary>
    /// 启动一个空闲进程作为游戏进程测试替身（Windows 用 ping，其他平台用 sleep）。
    /// </summary>
    /// <summary>
    /// Starts an idle process as a game process test fixture
    /// (ping on Windows, sleep on other platforms).
    /// </summary>
    /// <returns>启动的进程。/ The started process.</returns>
    static Process StartIdleProcess()
    {
        // 根据操作系统选择空闲命令：Windows 用 ping 60 秒，其他平台用 sleep 60 秒。
        // Selects the idle command based on OS: ping for 60 seconds on Windows, sleep for 60 seconds elsewhere.
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1")
            : new ProcessStartInfo("/bin/sleep", "60");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        return Process.Start(start) ?? throw new IOException("Could not start the game process fixture.");
    }
}
