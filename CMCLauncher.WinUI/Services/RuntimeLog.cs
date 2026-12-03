// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 运行时日志：记录启动器运行时的日志信息。
//
// Runtime  log:  records  launcher  runtime  log  information.
// ============================================================================

using System.Text;

namespace CMCLauncher.WinUI;

// Prefer portable logs; protected installations use the per-user writable directory.
static class RuntimeLog
{
    static readonly object Gate = new();
    public static bool DebugEnabled { get; set; }
    public static event Action<string>? Written;

    public static void Debug(string message)
    {
        if (DebugEnabled)
            Write("DEBUG", message);
    }

    static readonly Lazy<string> LogDirectory = new(() =>
        PortableDataDirectory.Resolve(
            Path.Combine(Program.WritableDirectory, "logs"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CMCLauncher",
                "logs"
            )
        )
    );
    internal static string DirectoryPath => LogDirectory.Value;
    internal static string FilePath => Path.Combine(DirectoryPath, $"launcher-{DateTime.Now:yyyyMMdd}.log");

    // 脱敏后再落盘，把消息中的换行转义，保持一条事件对应一行。
    public static void Write(string level, string message)
    {
        var clean = Redact(message).Replace("\r", " ").Replace("\n", "\\n");
        var line = $"[{DateTimeOffset.Now:O}] [{level}] {clean}{Environment.NewLine}";
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath, line, Encoding.UTF8);
            }
        }
        catch
        { /* Logging must never prevent launcher operation. */
        }
        try
        {
            Written?.Invoke(line.TrimEnd());
        }
        catch
        { /* A closed UI must not interrupt logging. */
        }
    }

    public static string ReadTail(int maxCharacters = 250_000)
    {
        try
        {
            if (!File.Exists(FilePath))
                return "(launcher log not found)";
            return LogTail.Read(FilePath, maxCharacters);
        }
        catch (Exception ex)
        {
            return "(cannot read launcher log: " + ex.Message + ")";
        }
    }

    // 过滤常见凭据字段；调用方输出游戏命令时仍需自行隐藏令牌参数。
    internal static string Redact(string value) => LogRedactor.Redact(value);
}