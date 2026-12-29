// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 游戏崩溃报告归档：记录每次启动的完整命令行（脱敏后），并在游戏崩溃时
// 将启动脚本、游戏日志与启动器日志打包为 zip 错误报告，供用户提交。
//
// Game crash report archiving: records each launch's full command line
// (redacted) and, when the game crashes, packages the launch script, game
// logs, and launcher logs into a zip error report for the user to submit.
// ============================================================================

using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace CMCLauncher;

/// <summary>
/// 游戏崩溃报告归档：记录每次启动的完整命令行（脱敏后），并在游戏崩溃时
/// 将启动脚本、游戏日志与启动器日志打包为 zip 错误报告，供用户提交。
/// </summary>
/// <summary>
/// Game crash report archiving: records each launch's full command line
/// (redacted) and, when the game crashes, packages the launch script, game
/// logs, and launcher logs into a zip error report for the user to submit.
/// </summary>
public static class GameCrashArchive
{
    /// <summary>
    /// 单次启动的详细信息：生成的启动脚本与用于脱敏的令牌。
    /// </summary>
    /// <summary>
    /// Details of a single launch: the generated launch script and the token
    /// used for redaction.
    /// </summary>
    sealed record LaunchDetails(string Script, string Token);

    // 进程到启动详情的弱引用映射（进程结束后自动释放）。
    // Weak-reference mapping from process to launch details (released
    // automatically after the process exits).
    static readonly ConditionalWeakTable<Process, LaunchDetails> launches = new();

    /// <summary>
    /// 记录一次启动：生成包含完整启动命令的批处理脚本（Base64 编码嵌入
    /// rem 行，避免命令行长度限制），并对敏感令牌脱敏。
    /// </summary>
    /// <summary>
    /// Records a launch: generates a batch script containing the full launch
    /// command (Base64-encoded and embedded in rem lines to avoid command
    /// line length limits), with sensitive tokens redacted.
    /// </summary>
    /// <param name="process">游戏进程。/ The game process.</param>
    /// <param name="java">Java 可执行文件路径。/ Path to the Java executable.</param>
    /// <param name="game">游戏工作目录。/ The game working directory.</param>
    /// <param name="arguments">启动参数列表。/ The list of launch arguments.</param>
    /// <param name="token">需要脱敏的敏感令牌。/ The sensitive token to redact.</param>
    internal static void Remember(Process process, string java, string game,
        IEnumerable<string> arguments, string token)
    {
        string Safe(string value) => LogRedactor.Redact(token.Length > 8
            ? value.Replace(token, "[REDACTED]", StringComparison.Ordinal) : value);
        static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
        static string Quote(string argument) => "\"" +
            Regex.Replace(argument, "(\\\\*)(\"|$)", match =>
                new string('\\', match.Groups[1].Length * 2 + (match.Groups[2].Length == 0 ? 0 : 1))
                + match.Groups[2].Value) + "\"";
        var args = string.Join(' ', arguments.Select(arg => Quote(Safe(arg))));
        var script = "$s = New-Object System.Diagnostics.ProcessStartInfo\n"
            + "$s.UseShellExecute = $false\n"
            + "$s.FileName = " + Literal(Safe(java)) + "\n"
            + "$s.WorkingDirectory = " + Literal(Safe(game)) + "\n"
            + "$s.Arguments = " + Literal(args) + "\n"
            + "$p = [System.Diagnostics.Process]::Start($s); $p.WaitForExit(); exit $p.ExitCode";
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
        var batch = new StringBuilder()
            .Append("@echo off\r\nsetlocal DisableDelayedExpansion\r\n")
            .Append("set \"CMC_CRASH_BAT=%~f0\"\r\n")
            .Append("powershell.exe -NoProfile -Command \"$p = ((Get-Content -LiteralPath $env:CMC_CRASH_BAT) -match '^rem CMD ') -replace '^rem CMD '; & ([scriptblock]::Create([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String(($p -join '')))))\"\r\n")
            .Append("exit /b %errorlevel%\r\n");
        for (var i = 0; i < payload.Length; i += 1000)
            batch.Append("rem CMD ").Append(payload, i, Math.Min(1000, payload.Length - i)).Append("\r\n");
        launches.Add(process, new LaunchDetails(batch.ToString(), token));
    }

    /// <summary>
    /// 生成错误报告文件名（含时间戳）。
    /// </summary>
    /// <summary>
    /// Generates the error report file name (with a timestamp).
    /// </summary>
    /// <returns>错误报告文件名。/ The error report file name.</returns>
    public static string FileName() =>
        $"CMCLauncher-error-report-{DateTime.Now:yyyyMMdd-HHmmss}.zip";

    public static string ReadForAnalysis(Process process, string gameDirectory,
        DateTimeOffset launchStarted, string summary)
    {
        launches.TryGetValue(process, out var launch);
        var result = new StringBuilder().AppendLine(summary);
        AppendNewestLog("Minecraft crash report", Path.Combine(gameDirectory, "crash-reports"), "*.txt", 9_000);
        AppendNewestLog("JVM fatal error log", gameDirectory, "hs_err_pid*.log", 6_000);
        AppendLog("latest.log (tail)", Path.Combine(gameDirectory, "logs", "latest.log"), 15_000);

        var text = result.ToString();
        if (launch is { Token.Length: > 8 })
            text = text.Replace(launch.Token, "[REDACTED]", StringComparison.Ordinal);
        return LogRedactor.Redact(text);

        void AppendNewestLog(string heading, string directory, string pattern, int maxCharacters)
        {
            try
            {
                var newest = new DirectoryInfo(directory).EnumerateFiles(pattern)
                    .Where(file => file.LastWriteTimeUtc >= launchStarted.UtcDateTime)
                    .MaxBy(file => file.LastWriteTimeUtc);
                if (newest is not null)
                    AppendLog(heading, newest.FullName, maxCharacters);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void AppendLog(string heading, string path, int maxCharacters)
        {
            try
            {
                if (File.GetLastWriteTimeUtc(path) < launchStarted.UtcDateTime)
                    return;
                var text = LogTail.Read(path, maxCharacters);
                result.AppendLine().AppendLine(heading).AppendLine(text);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// 导出崩溃错误报告 zip：包含启动脚本（launch.bat）、游戏日志
    /// （latest.log）、启动器日志（launcher.log）与可选的问题摘要（report.txt）。
    /// 所有日志内容均经过令牌脱敏；使用临时文件 + 原子移动保证完整性。
    /// </summary>
    /// <summary>
    /// Exports the crash error report zip: contains the launch script
    /// (launch.bat), game log (latest.log), launcher log (launcher.log), and
    /// an optional issue summary (report.txt). All log content is redacted
    /// for the token; a temp file + atomic move guarantees integrity.
    /// </summary>
    /// <param name="destination">目标 zip 文件路径。/ The destination zip file path.</param>
    /// <param name="process">游戏进程。/ The game process.</param>
    /// <param name="gameDirectory">游戏目录。/ The game directory.</param>
    /// <param name="launcherLog">启动器日志路径。/ The launcher log path.</param>
    /// <param name="summary">可选的问题摘要。/ Optional issue summary.</param>
    /// <param name="launchStarted">启动开始时间（用于判断日志是否属于本次启动）。/ Launch start time (used to determine if the log belongs to this launch).</param>
    public static async Task Export(string destination, Process process, string gameDirectory,
        string launcherLog, string? summary = null, DateTimeOffset? launchStarted = null)
    {
        await new BackgroundWork();
        launches.TryGetValue(process, out var launch);
        string Redact(string value) => LogRedactor.Redact(launch is { Token.Length: > 8 }
            ? value.Replace(launch.Token, "[REDACTED]", StringComparison.Ordinal) : value);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var archive = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                // 将字符串内容写入 zip 条目（无 BOM 的 UTF-8）。
                // Writes string content into a zip entry (UTF-8 without BOM).
                async Task Write(string name, string content)
                {
                    await using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
                    await writer.WriteAsync(content);
                }
                // 将日志文件逐行复制到 zip 条目（每行脱敏）；
                // 若日志早于本次启动时间则写入占位说明，读取失败时写入错误说明。
                //
                // Copies a log file line-by-line into a zip entry (each line
                // redacted); if the log predates this launch a placeholder is
                // written, and on read failure an error note is written.
                async Task CopyLog(string name, string path, DateTimeOffset? since)
                {
                    await using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
                    try
                    {
                        if (since.HasValue && File.GetLastWriteTimeUtc(path) < since.Value.UtcDateTime)
                        {
                            await writer.WriteLineAsync("(No log was written for this launch.)");
                            return;
                        }
                        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                            FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous);
                        using var reader = new StreamReader(stream);
                        var remaining = stream.Length;
                        while (remaining > 0 && await reader.ReadLineAsync() is { } line)
                        {
                            await writer.WriteLineAsync(Redact(line));
                            remaining -= reader.CurrentEncoding.GetByteCount(line) + 1;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        await writer.WriteLineAsync("(Log unavailable: " + ex.GetType().Name + ")");
                    }
                }
                await Write("launch.bat", launch?.Script ?? "@echo Launch command unavailable.\r\n");
                await CopyLog("latest.log", Path.Combine(gameDirectory, "logs", "latest.log"), launchStarted);
                await CopyLog("launcher.log", launcherLog, null);
                if (summary != null)
                    await Write("report.txt", Redact(summary));
            }
            File.Move(temp, destination, true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
