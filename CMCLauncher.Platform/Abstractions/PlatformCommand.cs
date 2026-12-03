// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 平台命令执行工具类：用于调用系统级外部命令（如凭据存储、桌面工具等），提供安全的环境变量清理、标准输入传递、超时控制和错误诊断。
//
// Platform  command  execution  utility  class:  used  to  invoke 
// system-level  external  commands  (e.g.  credential  stores,  desktop 
// tools),  providing  safe  environment  variable  cleanup,  standard  input 
// passing,  timeout  control,  and  error  diagnostics.
// ============================================================================

using System.Diagnostics;

namespace CMCLauncher.Platform;

/// <summary>
/// 平台命令执行工具类。
/// 用于调用系统级外部命令（如凭据存储、桌面工具等），
/// 提供安全的环境变量清理、标准输入传递、超时控制和错误诊断。
/// Platform command execution utility class.
/// Used to invoke system-level external commands (e.g. credential stores, desktop tools),
/// providing safe environment variable cleanup, standard input passing, timeout control, and error diagnostics.
/// </summary>
/// <remarks>
/// 安全原则：密码等敏感数据通过标准输入（stdin）传递，
/// 绝不放入命令行参数或诊断输出中，防止被进程列表或日志泄露。
/// Security principle: sensitive data such as passwords is passed via standard input (stdin)
/// and is never placed in command-line arguments or diagnostic output, preventing leakage
/// through the process list or logs.
/// </remarks>
public static class PlatformCommand
{
    /// <summary>
    /// 清理子进程的环境变量，使其以普通系统进程身份运行。
    /// 主要处理两种情况：
    /// 1. 恢复原始的 LD_LIBRARY_PATH（AppImage 会修改此变量指向其私有库）
    /// 2. 移除 AppImage 运行时状态变量，避免子进程（如 Java）误用启动器的私有库
    /// Cleanses the child process's environment variables so it runs as a plain system process.
    /// Mainly handles two cases:
    /// 1. Restores the original LD_LIBRARY_PATH (AppImage modifies this variable to point at its private libraries).
    /// 2. Removes AppImage runtime state variables, preventing child processes (e.g. Java) from
    ///    mistakenly using the launcher's private libraries.
    /// </summary>
    /// <param name="info">要清理的进程启动信息。</param>
    /// <param name="info">The process start info to cleanse.</param>
    /// <returns>清理后的进程启动信息（同一引用）。</returns>
    /// <returns>The cleansed process start info (the same reference).</returns>
    public static ProcessStartInfo SystemEnvironment(ProcessStartInfo info)
    {
        // 如果保存了原始的 LD_LIBRARY_PATH，则恢复它
        // （AppImage 启动时会修改此变量，子进程不应继承修改后的值）
        // If the original LD_LIBRARY_PATH was saved, restore it
        // (AppImage modifies this variable on startup; child processes should not inherit the modified value).
        if (info.Environment.TryGetValue("CMCLAUNCHER_ORIGINAL_LD_LIBRARY_PATH", out var original))
        {
            if (string.IsNullOrEmpty(original))
                // 原始值为空，直接移除 LD_LIBRARY_PATH
                // The original value is empty, so remove LD_LIBRARY_PATH outright.
                info.Environment.Remove("LD_LIBRARY_PATH");
            else
                // 恢复为原始值
                // Restore it to the original value.
                info.Environment["LD_LIBRARY_PATH"] = original;
            // 移除临时保存用的键
            // Removes the temporary key used to hold the saved value.
            info.Environment.Remove("CMCLAUNCHER_ORIGINAL_LD_LIBRARY_PATH");

            // AppImage 运行时状态属于启动器包装器，
            // 子进程（Java、桌面工具）必须以普通系统进程身份启动
            // AppImage runtime state belongs to the launcher wrapper;
            // child processes (Java, desktop tools) must start as plain system processes.
            if (info.Environment.ContainsKey("APPIMAGE"))
                foreach (var key in new[] { "APPIMAGE", "APPDIR", "ARGV0", "OWD", "APPIMAGE_EXTRACT_AND_RUN" })
                    info.Environment.Remove(key);
        }
        return info;
    }

    /// <summary>
    /// 执行平台外部命令并返回其标准输出。
    /// 支持通过标准输入传递数据（如密码），
    /// 具有 30 秒超时控制和详细的错误诊断。
    /// Executes a platform external command and returns its standard output.
    /// Supports passing data via standard input (e.g. passwords),
    /// with a 30-second timeout and detailed error diagnostics.
    /// </summary>
    /// <param name="executable">要执行的可执行文件路径。</param>
    /// <param name="executable">Path to the executable to run.</param>
    /// <param name="arguments">命令行参数列表。</param>
    /// <param name="arguments">List of command-line arguments.</param>
    /// <param name="input">
    /// 可选的标准输入数据（如密码）。
    /// 非 null 时会重定向 stdin 并写入此数据。
    /// Optional standard input data (e.g. a password).
    /// When non-null, stdin is redirected and this data is written to it.
    /// </param>
    /// <param name="describeFailure">
    /// 可选的失败描述函数，接收 stderr 输出并返回用户友好的错误信息。
    /// 为 null 时使用默认错误消息。
    /// Optional failure-description function that receives the stderr output and returns a
    /// user-friendly error message. When null, a default error message is used.
    /// </param>
    /// <returns>命令的标准输出（已去除尾部换行符）。</returns>
    /// <returns>The command's standard output (trailing newlines removed).</returns>
    /// <exception cref="IOException">命令启动失败、执行失败或 stdin 写入失败时抛出。</exception>
    /// <exception cref="IOException">Thrown when the command fails to start, fails to execute, or the stdin write fails.</exception>
    /// <exception cref="TimeoutException">命令执行超过 30 秒时抛出。</exception>
    /// <exception cref="TimeoutException">Thrown when the command runs for more than 30 seconds.</exception>
    public static string Execute(
        string executable,
        IEnumerable<string> arguments,
        string? input = null,
        Func<string, string>? describeFailure = null
    )
    {
        // 配置进程启动参数：不使用 Shell、不创建窗口、重定向所有标准流
        // Configures the process start parameters: no shell, no window, all standard streams redirected.
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = input != null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // 使用 ArgumentList 而非 Arguments 字符串，避免参数转义问题
        // Uses ArgumentList rather than the Arguments string to avoid argument-escaping issues.
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        // 强制使用 C locale，确保输出格式一致（不受系统区域设置影响）
        // Forces the C locale to ensure consistent output formatting (unaffected by the system locale).
        info.Environment["LC_ALL"] = "C";

        // 启动进程（经过环境变量清理）
        // Starts the process (after environment variable cleanup).
        using var process =
            Process.Start(SystemEnvironment(info))
            ?? throw new IOException("Could not start platform service.");

        // 异步读取 stdout 和 stderr，避免管道缓冲区满导致死锁
        // Reads stdout and stderr asynchronously to avoid a deadlock from a full pipe buffer.
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        // 如果有 stdin 数据需要写入
        // If there is stdin data to write.
        IOException? inputError = null;
        if (input != null)
        {
            try
            {
                process.StandardInput.Write(input);
                process.StandardInput.Close();
            }
            catch (IOException ex)
            {
                // 命令可能拒绝操作并在读取 stdin 之前就关闭了管道
                // The command may have rejected the operation and closed the pipe before reading stdin.
                inputError = ex;
            }
        }

        // 等待进程退出，最多 30 秒
        // Waits for the process to exit, up to 30 seconds.
        if (!process.WaitForExit(30000))
        {
            // 超时：强制终止进程（包括其子进程树）
            // Timed out: forcibly terminates the process (including its child process tree).
            process.Kill(true);
            throw new TimeoutException("Platform service timed out.");
        }

        // 获取 stderr 输出用于诊断
        // Retrieves the stderr output for diagnostics.
        var diagnostic = error.GetAwaiter().GetResult();

        // 退出码非零表示命令执行失败
        // A non-zero exit code indicates the command failed.
        if (process.ExitCode != 0)
            throw new IOException(
                // 优先使用自定义的失败描述，否则使用默认提示
                // Prefers the custom failure description, otherwise uses the default message.
                describeFailure?.Invoke(diagnostic)
                    ?? "Platform service failed. Check that the system credential store is installed and unlocked."
            );

        // stdin 写入失败（命令提前关闭了管道）
        // The stdin write failed (the command closed the pipe early).
        if (inputError != null)
            throw new IOException("Could not send data to the platform service.", inputError);

        // 返回标准输出，去除尾部换行符
        // Returns the standard output with trailing newlines removed.
        return output.GetAwaiter().GetResult().TrimEnd('\r', '\n');
    }
}