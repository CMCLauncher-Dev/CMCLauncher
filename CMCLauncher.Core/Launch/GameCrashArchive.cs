using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace CMCLauncher;

public static class GameCrashArchive
{
    sealed record LaunchDetails(string Script, string Token);
    static readonly ConditionalWeakTable<Process, LaunchDetails> launches = new();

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

    public static string FileName() =>
        $"CMCLauncher-error-report-{DateTime.Now:yyyyMMdd-HHmmss}.zip";

    public static async Task Export(string destination, Process process, string gameDirectory,
        string launcherLog, string? summary = null, DateTimeOffset? launchStarted = null)
    {
        launches.TryGetValue(process, out var launch);
        string Redact(string value) => LogRedactor.Redact(launch is { Token.Length: > 8 }
            ? value.Replace(launch.Token, "[REDACTED]", StringComparison.Ordinal) : value);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var archive = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                async Task Write(string name, string content)
                {
                    await using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
                    await writer.WriteAsync(content);
                }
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
