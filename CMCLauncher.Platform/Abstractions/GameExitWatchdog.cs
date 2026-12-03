// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 游戏退出看门狗：启动一个独立的监视进程来跟踪游戏进程的生命周期。当游戏退出时，看门狗检测启动器（UI）是否仍然存活：若  UI 
// 已关闭或用户确认退出（通过确认文件），则静默退出；若  UI  仍存活（可能因游戏崩溃而挂起），则终止  UI  并重启启动器。这样即使  UI 
// 在游戏运行期间挂起或被关闭，游戏退出仍能被正确观测和处理。
//
// Game  Exit  Watchdog:  spawns  an  independent  monitor  process  to  track 
// the  game  process's  lifecycle.  When  the  game  exits,  the  watchdog 
// checks  whether  the  launcher  (UI)  is  still  alive:  if  the  UI  has 
// closed  or  the  user  confirmed  the  exit  (via  an  acknowledgment 
// file),  it  exits  silently;  if  the  UI  is  still  alive  (possibly  hung 
// due  to  a  game  crash),  it  terminates  the  UI  and  restarts  the 
// launcher.  This  ensures  the  game  exit  is  correctly  observed  and 
// handled  even  if  the  UI  hangs  or  is  closed  while  the  game  is 
// running.
// ============================================================================

using System.Diagnostics;
using System.Globalization;

namespace CMCLauncher.Platform;

/// <summary>
/// 游戏退出看门狗（Game Exit Watchdog）。
/// 启动一个独立的监视进程来跟踪游戏进程的生命周期。
/// 当游戏退出时，看门狗会检测启动器（UI）是否仍然存活：
/// - 若 UI 已关闭或用户确认退出（通过确认文件），则静默退出；
/// - 若 UI 仍存活（可能因游戏崩溃而挂起），则终止 UI 并重启启动器。
/// 这样即使 UI 在游戏运行期间挂起或被关闭，游戏退出仍能被正确观测和处理。
/// Game Exit Watchdog.
/// Spawns an independent monitor process to track the game process's lifecycle.
/// When the game exits, the watchdog checks whether the launcher (UI) is still alive:
/// - If the UI has closed or the user confirmed the exit (via an acknowledgment file), it exits silently;
/// - If the UI is still alive (possibly hung due to a game crash), it terminates the UI and restarts the launcher.
/// This ensures the game exit is correctly observed and handled even if the UI hangs or is closed
/// while the game is running.
/// </summary>
public static class GameExitWatchdog
{
    /// <summary>命令行开关，用于标识当前进程运行在看门狗模式下。</summary>
    /// <summary>Command-line switch used to identify that the current process is running in watchdog mode.</summary>
    const string Switch = "--watch-game-exit";

    /// <summary>
    /// 启动游戏退出看门狗监视进程。
    /// 以独立子进程方式运行本启动器（带 --watch-game-exit 参数），
    /// 该子进程将持续监视游戏进程，直到游戏退出。
    /// Starts the game-exit watchdog monitor process.
    /// Runs this launcher as an independent child process (with the --watch-game-exit argument);
    /// the child process continuously monitors the game process until the game exits.
    /// </summary>
    /// <param name="game">正在运行的游戏进程。</param>
    /// <param name="game">The running game process.</param>
    /// <param name="executable">启动器可执行文件路径（用于启动看门狗子进程）。</param>
    /// <param name="executable">Launcher executable path (used to start the watchdog child process).</param>
    /// <param name="assembly">可选的 .NET 程序集路径（单文件部署时可能为 null）。</param>
    /// <param name="assembly">Optional .NET assembly path (may be null for single-file deployments).</param>
    /// <returns>
    /// 一个取消确认回调（Action）。
    /// 调用方在用户主动退出游戏或关闭启动器时调用此回调，
    /// 创建确认文件以通知看门狗"这是正常退出，不要重启"。
    /// 若看门狗无法启动（如无法获取进程身份），则返回空操作。
    /// A cancellation-acknowledgment callback (Action).
    /// The caller invokes this callback when the user actively exits the game or closes the launcher,
    /// creating an acknowledgment file to notify the watchdog that "this is a normal exit, do not restart".
    /// If the watchdog cannot be started (e.g. the process identity cannot be obtained), a no-op is returned.
    /// </returns>
    public static Action Start(Process game, string executable, string? assembly = null)
    {
        // 获取当前进程（启动器 UI）的身份标识
        // Obtains the identity of the current process (the launcher UI).
        using var owner = Process.GetCurrentProcess();
        var ownerStart = StartIdentity(owner);
        // 获取游戏进程的身份标识
        // Obtains the identity of the game process.
        var gameStart = StartIdentity(game);

        // 若无法获取任一进程的身份（如进程已退出），则无法建立可靠的监视，返回空操作
        // If either process's identity cannot be obtained (e.g. the process has exited),
        // a reliable watch cannot be established, so a no-op is returned.
        if (ownerStart == null || gameStart == null)
            return static () => { };

        // 确认文件路径：看门狗通过检测此文件是否存在来判断是否为"正常退出"
        // Acknowledgment file path: the watchdog checks for this file's existence to determine whether it is a "normal exit".
        var acknowledgment = Path.Combine(Path.GetTempPath(), $"cmcl-game-exit-{Guid.NewGuid():N}.ack");

        // 配置看门狗子进程的启动参数
        // Configures the start parameters for the watchdog child process.
        var info = new ProcessStartInfo(Environment.ProcessPath ?? executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        // 单文件部署时需要指定程序集路径
        // For single-file deployments, the assembly path must be specified.
        if (assembly != null)
            info.ArgumentList.Add(assembly);

        // 传递看门狗所需的全部参数：
        // [0] 开关标识  [1] 启动器 PID  [2] 启动器启动标识
        // [3] 游戏 PID  [4] 游戏启动标识  [5] 可执行文件路径
        // [6] 程序集路径  [7] 工作目录  [8] 确认文件路径
        // Passes all the arguments the watchdog needs:
        // [0] switch identifier  [1] launcher PID  [2] launcher start identity
        // [3] game PID  [4] game start identity  [5] executable path
        // [6] assembly path  [7] working directory  [8] acknowledgment file path
        foreach (
            var value in new[]
            {
                Switch,
                owner.Id.ToString(CultureInfo.InvariantCulture),
                ownerStart.Value.ToString(CultureInfo.InvariantCulture),
                game.Id.ToString(CultureInfo.InvariantCulture),
                gameStart.Value.ToString(CultureInfo.InvariantCulture),
                executable,
                assembly ?? "",
                AppContext.BaseDirectory,
                acknowledgment,
            }
        )
            info.ArgumentList.Add(value);

        // 启动看门狗子进程
        // Starts the watchdog child process.
        using var watcher =
            Process.Start(info) ?? throw new IOException("Could not start the game-exit monitor.");

        // 返回取消确认回调：创建确认文件，通知看门狗这是正常退出
        // Returns the cancellation-acknowledgment callback: creates the acknowledgment file,
        // notifying the watchdog that this is a normal exit.
        return () => File.WriteAllText(acknowledgment, "");
    }

    /// <summary>
    /// 看门狗主逻辑（在独立子进程中运行）。
    /// 由启动器以 --watch-game-exit 参数启动时调用。
    /// 持续监视游戏进程，游戏退出后判断是否需要重启启动器。
    /// Watchdog main logic (runs in an independent child process).
    /// Called when the launcher is started with the --watch-game-exit argument.
    /// Continuously monitors the game process and, after the game exits, decides whether the launcher needs to be restarted.
    /// </summary>
    /// <param name="args">命令行参数（共 9 个，见 Start 方法中的说明）。</param>
    /// <param name="args">Command-line arguments (9 in total; see the Start method for details).</param>
    /// <returns>
    /// true 表示参数匹配看门狗模式（无论是否实际执行了监视），
    /// false 表示参数不匹配（非看门狗模式，由调用方继续正常启动流程）。
    /// true if the arguments match watchdog mode (regardless of whether monitoring was actually performed);
    /// false if they do not match (non-watchdog mode; the caller continues the normal startup flow).
    /// </returns>
    public static bool Handle(string[] args)
    {
        // 非看门狗模式，直接返回
        // Not in watchdog mode; returns immediately.
        if (args.Length == 0 || args[0] != Switch)
            return false;
        // 参数数量必须严格为 9
        // The argument count must be exactly 9.
        if (args.Length != 9)
            throw new ArgumentException("Invalid game watchdog arguments.");

        // 解析启动器和游戏的 PID 及启动标识
        // Parses the launcher's and game's PIDs and start identities.
        var ownerId = int.Parse(args[1], CultureInfo.InvariantCulture);
        var ownerStart = long.Parse(args[2], CultureInfo.InvariantCulture);
        var gameId = int.Parse(args[3], CultureInfo.InvariantCulture);
        var gameStart = long.Parse(args[4], CultureInfo.InvariantCulture);

        // 启动时验证两个进程的身份是否仍然有效。
        // 若无法同时确认两者身份，则无法区分"旧 PID 被复用"和"新启动的游戏"，
        // 此时放弃监视，避免误杀无关进程。
        // Validates at startup that both processes' identities are still valid.
        // If both identities cannot be confirmed simultaneously, "an old PID being reused" cannot be
        // distinguished from "a newly started game", so monitoring is abandoned to avoid killing an unrelated process.
        if (!Matches(gameId, gameStart) || !Matches(ownerId, ownerStart))
            return true;

        // 阶段一：等待游戏进程退出（每 250ms 轮询一次）
        // Phase 1: waits for the game process to exit (polls every 250 ms).
        while (Matches(gameId, gameStart))
            Thread.Sleep(250);

        // 阶段二：游戏已退出，在 10 秒窗口内等待 UI 的确认信号。
        // 若 UI 调用了取消回调（创建确认文件），说明是正常退出，静默结束。
        // 若 UI 已自行退出（身份不匹配），也静默结束。
        // Phase 2: the game has exited; waits for the UI's acknowledgment signal within a 10-second window.
        // If the UI invoked the cancellation callback (creating the acknowledgment file), it is a normal exit, so it ends silently.
        // If the UI has already exited on its own (identity mismatch), it also ends silently.
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            // 确认文件存在 → 用户主动退出，清理并返回
            // Acknowledgment file exists → the user exited voluntarily; cleans up and returns.
            if (File.Exists(args[8]))
            {
                File.Delete(args[8]);
                return true;
            }
            // UI 进程已不存在 → 用户已关闭启动器，无需重启
            // The UI process no longer exists → the user closed the launcher; no restart is needed.
            if (!Matches(ownerId, ownerStart))
                break;
            Thread.Sleep(250);
        }

        // 最终检查：确认文件可能在最后一次轮询后刚被创建
        // Final check: the acknowledgment file may have been created just after the last poll.
        if (File.Exists(args[8]))
        {
            File.Delete(args[8]);
            return true;
        }

        // 阶段三：UI 仍存活且未确认 → 游戏异常退出（如崩溃），需要重启启动器
        // Phase 3: the UI is still alive and has not acknowledged → the game exited abnormally (e.g. crashed); the launcher needs to be restarted.
        if (Matches(ownerId, ownerStart))
        {
            using var owner = Process.GetProcessById(ownerId);
            // 仅终止 UI 进程本身，不杀进程树：
            // frpc 或用户创建的其他子进程可能是独立的，不应被连带终止
            // Terminates only the UI process itself, not the process tree:
            // frpc or other child processes created by the user may be independent and should not be terminated along with it.
            owner.Kill();
            owner.WaitForExit(5000);
        }

        // 重新启动启动器
        // Restarts the launcher.
        var restart = new ProcessStartInfo(args[5])
        {
            UseShellExecute = false,
            WorkingDirectory = args[7],
        };
        // 单文件部署时传递程序集路径
        // For single-file deployments, passes the assembly path.
        if (args[6].Length != 0)
            restart.ArgumentList.Add(args[6]);
        Process.Start(restart)?.Dispose();
        return true;
    }

    /// <summary>
    /// 获取进程的唯一身份标识（启动时间戳）。
    /// 用于区分"同一 PID 但不同启动时间"的进程（PID 复用场景）。
    /// Obtains a process's unique identity (its start timestamp).
    /// Used to distinguish processes with "the same PID but different start times" (PID reuse scenarios).
    /// </summary>
    /// <param name="process">目标进程。</param>
    /// <param name="process">The target process.</param>
    /// <returns>
    /// 进程启动时间的 Ticks 值（作为唯一标识），
    /// 若进程已退出或无法获取则返回 null。
    /// The Ticks value of the process's start time (used as the unique identity);
    /// returns null if the process has exited or the value cannot be obtained.
    /// </returns>
    static long? StartIdentity(Process process)
    {
        if (process.HasExited)
            return null;

        // 非 Linux 平台：直接使用 .NET 提供的启动时间（UTC Ticks）
        // Non-Linux platforms: directly uses the start time provided by .NET (UTC Ticks).
        if (!OperatingSystem.IsLinux())
            return process.StartTime.ToUniversalTime().Ticks;

        // Linux 平台：/proc 暴露的是相同的启动 tick 值，
        // 但转换为墙钟时间时可能因各进程使用不同的开机时间估算而产生偏差，
        // 因此直接读取 /proc/{pid}/stat 中的原始 starttime 字段。
        // Linux platforms: /proc exposes the same start tick value,
        // but converting it to wall-clock time may introduce drift because different processes use different
        // boot-time estimates, so the raw starttime field in /proc/{pid}/stat is read directly.
        try
        {
            var stat = File.ReadAllText($"/proc/{process.Id}/stat");
            // 命令名被括号包裹，且可能包含空格或 ')' 字符，
            // 因此使用最后一个 ')' 来定位命令名的结束位置
            // The command name is wrapped in parentheses and may contain spaces or ')' characters,
            // so the last ')' is used to locate the end of the command name.
            var endOfName = stat.LastIndexOf(')');
            if (endOfName < 0)
                return null;
            // 括号后的字段从第 3 个（state）开始，第 22 个是 starttime
            // The fields after the parentheses start with the 3rd (state); the 22nd is starttime.
            var fields = stat[(endOfName + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // 字段不足或进程处于僵尸/终止状态时无法获取有效标识
            // If there are too few fields or the process is in a zombie/terminated state, a valid identity cannot be obtained.
            if (fields.Length <= 19 || fields[0] is "Z" or "X" or "x")
                return null;
            // fields[19] 对应 stat 中的第 22 个字段（starttime）
            // fields[19] corresponds to the 22nd field in stat (starttime).
            if (long.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks))
                return ticks;
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }

        return null;
    }

    /// <summary>
    /// 检查指定 PID 的进程是否仍然存在且启动标识匹配。
    /// 用于防止 PID 复用导致的误判。
    /// Checks whether the process with the given PID still exists and its start identity matches.
    /// Used to prevent misjudgments caused by PID reuse.
    /// </summary>
    /// <param name="id">进程 ID。</param>
    /// <param name="id">Process ID.</param>
    /// <param name="started">预期的启动标识（Ticks 值）。</param>
    /// <param name="started">Expected start identity (Ticks value).</param>
    /// <returns>进程存在且身份匹配返回 true，否则返回 false。</returns>
    /// <returns>true if the process exists and its identity matches; false otherwise.</returns>
    static bool Matches(int id, long started)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return StartIdentity(process) == started;
        }
        catch (ArgumentException)
        {
            // 进程不存在（已退出）
            // The process does not exist (has exited).
            return false;
        }
        catch (InvalidOperationException)
        {
            // 进程已退出或无法访问
            // The process has exited or is inaccessible.
            return false;
        }
    }
}