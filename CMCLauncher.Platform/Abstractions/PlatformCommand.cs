using System.Diagnostics;

namespace CMCLauncher.Platform;

/// <summary>
/// 平台命令执行工具类。
/// 用于调用系统级外部命令（如凭据存储、桌面工具等），
/// 提供安全的环境变量清理、标准输入传递、超时控制和错误诊断。
/// </summary>
/// <remarks>
/// 安全原则：密码等敏感数据通过标准输入（stdin）传递，
/// 绝不放入命令行参数或诊断输出中，防止被进程列表或日志泄露。
/// </remarks>
public static class PlatformCommand
{
    /// <summary>
    /// 清理子进程的环境变量，使其以普通系统进程身份运行。
    /// 主要处理两种情况：
    /// 1. 恢复原始的 LD_LIBRARY_PATH（AppImage 会修改此变量指向其私有库）
    /// 2. 移除 AppImage 运行时状态变量，避免子进程（如 Java）误用启动器的私有库
    /// </summary>
    /// <param name="info">要清理的进程启动信息。</param>
    /// <returns>清理后的进程启动信息（同一引用）。</returns>
    public static ProcessStartInfo SystemEnvironment(ProcessStartInfo info)
    {
        // 如果保存了原始的 LD_LIBRARY_PATH，则恢复它
        // （AppImage 启动时会修改此变量，子进程不应继承修改后的值）
        if (info.Environment.TryGetValue("CMCLAUNCHER_ORIGINAL_LD_LIBRARY_PATH", out var original))
        {
            if (string.IsNullOrEmpty(original))
                // 原始值为空，直接移除 LD_LIBRARY_PATH
                info.Environment.Remove("LD_LIBRARY_PATH");
            else
                // 恢复为原始值
                info.Environment["LD_LIBRARY_PATH"] = original;
            // 移除临时保存用的键
            info.Environment.Remove("CMCLAUNCHER_ORIGINAL_LD_LIBRARY_PATH");

            // AppImage 运行时状态属于启动器包装器，
            // 子进程（Java、桌面工具）必须以普通系统进程身份启动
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
    /// </summary>
    /// <param name="executable">要执行的可执行文件路径。</param>
    /// <param name="arguments">命令行参数列表。</param>
    /// <param name="input">
    /// 可选的标准输入数据（如密码）。
    /// 非 null 时会重定向 stdin 并写入此数据。
    /// </param>
    /// <param name="describeFailure">
    /// 可选的失败描述函数，接收 stderr 输出并返回用户友好的错误信息。
    /// 为 null 时使用默认错误消息。
    /// </param>
    /// <returns>命令的标准输出（已去除尾部换行符）。</returns>
    /// <exception cref="IOException">命令启动失败、执行失败或 stdin 写入失败时抛出。</exception>
    /// <exception cref="TimeoutException">命令执行超过 30 秒时抛出。</exception>
    public static string Execute(
        string executable,
        IEnumerable<string> arguments,
        string? input = null,
        Func<string, string>? describeFailure = null
    )
    {
        // 配置进程启动参数：不使用 Shell、不创建窗口、重定向所有标准流
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = input != null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // 使用 ArgumentList 而非 Arguments 字符串，避免参数转义问题
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        // 强制使用 C locale，确保输出格式一致（不受系统区域设置影响）
        info.Environment["LC_ALL"] = "C";

        // 启动进程（经过环境变量清理）
        using var process =
            Process.Start(SystemEnvironment(info))
            ?? throw new IOException("Could not start platform service.");

        // 异步读取 stdout 和 stderr，避免管道缓冲区满导致死锁
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        // 如果有 stdin 数据需要写入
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
                inputError = ex;
            }
        }

        // 等待进程退出，最多 30 秒
        if (!process.WaitForExit(30000))
        {
            // 超时：强制终止进程（包括其子进程树）
            process.Kill(true);
            throw new TimeoutException("Platform service timed out.");
        }

        // 获取 stderr 输出用于诊断
        var diagnostic = error.GetAwaiter().GetResult();

        // 退出码非零表示命令执行失败
        if (process.ExitCode != 0)
            throw new IOException(
                // 优先使用自定义的失败描述，否则使用默认提示
                describeFailure?.Invoke(diagnostic)
                    ?? "Platform service failed. Check that the system credential store is installed and unlocked."
            );

        // stdin 写入失败（命令提前关闭了管道）
        if (inputError != null)
            throw new IOException("Could not send data to the platform service.", inputError);

        // 返回标准输出，去除尾部换行符
        return output.GetAwaiter().GetResult().TrimEnd('\r', '\n');
    }
}
