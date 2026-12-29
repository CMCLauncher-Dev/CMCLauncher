// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Java 运行时管理：发现、匹配、注册、下载
// 候选路径来源：PATH 环境变量 → JAVA_HOME → 注册表 → 预置扫描目录 → 用户注册列表
//
// Java runtime management: discovery, matching, registration, and download.
// Candidate path sources: PATH environment variable → JAVA_HOME → registry →
// preset scan directories → user-registered list.
// ============================================================================

using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace CMCLauncher;

/// <summary>
/// Java 运行时管理：发现、匹配、注册、下载
/// 候选路径来源：PATH 环境变量 → JAVA_HOME → 注册表 → 预置扫描目录 → 用户注册列表
/// </summary>
/// <summary>
/// Java runtime management: discovery, matching, registration, and download.
/// Candidate path sources: PATH environment variable → JAVA_HOME → registry →
/// preset scan directories → user-registered list.
/// </summary>
public static partial class JavaManager
{
    /// <summary>
    /// Java 可执行文件名（Windows 为 java.exe，其他为 java）。
    /// </summary>
    /// <summary>
    /// The Java executable file name (java.exe on Windows, java otherwise).
    /// </summary>
    public static string JavaExecutable =>
        MinecraftPlatform.OsName == "windows" ? "java.exe" : "java";

    /// <summary>
    /// 路径比较器（Windows 不区分大小写，其他区分）。
    /// </summary>
    /// <summary>
    /// Path comparer (case-insensitive on Windows, case-sensitive otherwise).
    /// </summary>
    internal static StringComparer PathComparer =>
        MinecraftPlatform.OsName == "windows"
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    /// <summary>
    /// 路径比较选项（Windows 不区分大小写，其他区分）。
    /// </summary>
    /// <summary>
    /// Path comparison option (case-insensitive on Windows, case-sensitive
    /// otherwise).
    /// </summary>
    static StringComparison PathComparison =>
        MinecraftPlatform.OsName == "windows"
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>
    /// 判断是否为 macOS 系统自带的 Java 占位符（stub），它只是安装器入口而非真实 JDK。
    /// </summary>
    /// <summary>
    /// Determines whether the path is the macOS system Java placeholder (stub),
    /// which is only an installer entry point rather than a real JDK.
    /// </summary>
    /// <param name="path">Java 路径。/ The Java path.</param>
    /// <returns>是否为 macOS 系统占位符。/ Whether it is the macOS system stub.</returns>
    internal static bool IsMacSystemStub(string path) =>
        MinecraftPlatform.OsName == "osx"
        && (
            path is "/usr/bin/java" or "/bin/java"
            || path.StartsWith(
                "/System/Library/Frameworks/JavaVM.framework/",
                StringComparison.Ordinal
            )
        );

    /// <summary>
    /// 判断候选 Java 的 CPU 架构是否与当前进程架构兼容。
    /// </summary>
    /// <summary>
    /// Determines whether the candidate Java's CPU architecture is compatible
    /// with the current process architecture.
    /// </summary>
    /// <param name="architecture">Java 架构标识。/ The Java architecture identifier.</param>
    /// <returns>是否兼容。/ Whether it is compatible.</returns>
    internal static bool CompatibleArchitecture(string architecture) =>
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => architecture is "amd64" or "x86_64",
            System.Runtime.InteropServices.Architecture.Arm64 => architecture
                is "aarch64"
                    or "arm64",
            System.Runtime.InteropServices.Architecture.X86 => architecture is "x86" or "i386",
            _ => false,
        };

    // CVE-2026-114938 (Java4Shell)：OpenJDK Base64 解码器远程代码执行漏洞。
    // 仅影响 x86-64 上启用 AVX-512 VBMI 加速的 17/21/25/27 版本线（Java 8/11 不受影响）。
    // 官方建议的临时缓解参数，跨架构通用：禁用硬件加速的 Base64 编解码 intrinsic。
    //
    // CVE-2026-114938 (Java4Shell): OpenJDK Base64 decoder remote code
    // execution vulnerability.
    // Only affects the 17/21/25/27 version lines with AVX-512 VBMI
    // acceleration enabled on x86-64 (Java 8/11 are not affected).
    // The officially recommended temporary mitigation argument, universal
    // across architectures: disables the hardware-accelerated Base64
    // encode/decode intrinsics.
    public const string Java4ShellMitigationArgument = "-XX:-UseBASE64Intrinsics";

    /// <summary>
    /// 是否受 Java4Shell 影响：仅 x86-64 且版本线在 17/21/25/27 且落后于官方修复版本。
    /// </summary>
    /// <summary>
    /// Whether it is affected by Java4Shell: only x86-64 with version line in
    /// 17/21/25/27 and behind the official fixed version.
    /// </summary>
    /// <param name="java">Java 安装信息。/ The Java installation information.</param>
    /// <returns>是否受影响。/ Whether it is affected.</returns>
    public static bool AffectedByJava4Shell(JavaInstallation java)
    {
        if (java.Architecture is not ("amd64" or "x86_64"))
            return false;
        if (!TryJavaVersion(java.Version, out var current))
            return false;
        // Java 17 的受影响代码路径自 17.0.6 起引入；21/25/27 从首个发布即受影响。
        // The affected code path in Java 17 was introduced from 17.0.6;
        // 21/25/27 are affected from the first release.
        var affectedFrom = current.Major switch
        {
            17 => new Version(17, 0, 6),
            21 => new Version(21, 0, 0),
            25 => new Version(25, 0, 0),
            27 => new Version(27, 0, 0),
            _ => null,
        };
        var fixedVersion = current.Major switch
        {
            17 => new Version(17, 0, 21, 1),
            21 => new Version(21, 0, 13, 1),
            25 => new Version(25, 0, 5, 1),
            27 => new Version(27, 0, 1, 1),
            _ => null,
        };
        return affectedFrom != null && fixedVersion != null && current >= affectedFrom && current < fixedVersion;
    }

    /// <summary>
    /// 从属性字符串中解析版本；丢弃 '+build'、'-ea' 与旧版 '_' 后缀。
    /// </summary>
    /// <summary>
    /// Parses a version from a property string; discards '+build', '-ea', and
    /// legacy '_' suffixes.
    /// </summary>
    /// <param name="text">版本字符串。/ The version string.</param>
    /// <param name="version">解析出的版本。/ The parsed version.</param>
    /// <returns>是否解析成功。/ Whether parsing succeeded.</returns>
    static bool TryJavaVersion(string text, out Version version)
    {
        var end = text.IndexOfAny(new[] { '+', '-', '_' });
        if (end >= 0)
            text = text[..end];
        return Version.TryParse(text, out version!);
    }

    /// <summary>
    /// 根据游戏版本推断所需 Java 大版本号
    /// </summary>
    /// <summary>
    /// Infers the required Java major version from the game version.
    /// </summary>
    /// <param name="gameVersion">游戏版本号。/ The game version number.</param>
    /// <param name="declared">声明的 Java 大版本号（0 表示未声明）。/ The declared Java major version (0 means undeclared).</param>
    /// <returns>所需 Java 大版本号。/ The required Java major version.</returns>
    public static int RequiredMajor(string gameVersion, int declared = 0)
    {
        if (declared > 0)
            return declared;
        if (Version.TryParse(gameVersion, out var version))
            return version >= new Version(1, 20, 5) ? 21
                : version >= new Version(1, 18) ? 17
                : version >= new Version(1, 17) ? 16
                : 8;
        return 8;
    }

    /// <summary>
    /// 从候选列表中匹配第一个符合版本和架构要求的 Java
    /// </summary>
    /// <summary>
    /// Matches the first Java from the candidate list that meets the version
    /// and architecture requirements.
    /// </summary>
    /// <param name="store">存储实例。/ The store instance.</param>
    /// <param name="required">所需 Java 大版本号。/ The required Java major version.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>匹配的 Java 路径。/ The matched Java path.</returns>
    public static async Task<string> Match(Store store, int required, CancellationToken ct)
    {
        async IAsyncEnumerable<string> LaunchCandidates()
        {
            foreach (var registered in store.Config.Settings.JavaInstallations.ToArray())
                yield return registered.Path;
            // 已注册的运行时若已匹配则避免重复扫描文件系统。
            // If a registered runtime already matches, avoid re-scanning the
            // file system.
            foreach (
                var discovered in await Task.Run(() => Candidates(store, null, ct).ToList(), ct)
            )
                yield return discovered;
        }
        // 优先精确匹配所需大版本；没有时接受更高的兼容大版本（Java 向后兼容）。
        // Prefers an exact match of the required major version; when none is
        // found, accepts a higher compatible major version (Java is
        // backward-compatible).
        var seen = new HashSet<string>(PathComparer);
        string? newer = null;
        var newerMajor = int.MaxValue;
        await foreach (var path in LaunchCandidates())
        {
            ct.ThrowIfCancellationRequested();
            if (!seen.Add(path))
                continue;
            if (store.Config.Settings.IgnoredJavaPaths.Contains(path, PathComparer))
                continue;
            try
            {
                var java = await InspectForLaunch(path, ct);
                if (!CompatibleArchitecture(java.Architecture))
                    continue;
                if (java.Major == required)
                    return java.Path;
                if (java.Major > required && java.Major < newerMajor)
                {
                    newerMajor = java.Major;
                    newer = java.Path;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch { }
        }
        if (newer != null)
            return newer;
        throw new FileNotFoundException(
            $"此游戏需要 Java {required} 或更高版本，未找到匹配环境。请到设置 → Java 管理导入、扫描或下载 Java {required}。"
        );
    }

    /// <summary>
    /// 标准化 Java 路径 — 展开环境变量、处理目录/javaw 等变体
    /// </summary>
    /// <summary>
    /// Normalizes a Java path — expands environment variables and handles
    /// directory/javaw variants.
    /// </summary>
    /// <param name="path">原始 Java 路径。/ The original Java path.</param>
    /// <returns>标准化后的 Java 路径。/ The normalized Java path.</returns>
    public static string Normalize(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (
            MinecraftPlatform.OsName == "osx"
            && File.Exists(Path.Combine(path, "Contents", "Home", "bin", "java"))
        )
            path = Path.Combine(path, "Contents", "Home");
        if (Directory.Exists(path))
            path = Path.Combine(
                path,
                Directory.Exists(Path.Combine(path, "bin"))
                    ? "bin/" + JavaExecutable
                    : JavaExecutable
            );
        if (Path.GetFileName(path).Equals("javaw.exe", StringComparison.OrdinalIgnoreCase))
            path = Path.Combine(Path.GetDirectoryName(path)!, "java.exe");
        return Path.GetFullPath(path);
    }

    /// <summary>
    /// 从 java -XshowSettings 输出中解析版本、架构、供应商等属性
    /// </summary>
    /// <summary>
    /// Parses version, architecture, vendor, and other properties from the
    /// java -XshowSettings output.
    /// </summary>
    /// <param name="path">Java 路径。/ The Java path.</param>
    /// <param name="output">java -XshowSettings 输出。/ The java -XshowSettings output.</param>
    /// <returns>Java 安装信息。/ The Java installation information.</returns>
    public static JavaInstallation Parse(string path, string output)
    {
        string Property(string key) =>
            Regex
                .Match(output, @"(?m)^\s*" + Regex.Escape(key) + @"\s*=\s*(.+)$")
                .Groups[1]
                .Value.Trim();
        var version = Property("java.version");
        if (version.Length == 0)
            version = Regex.Match(output, "version\\s+\"([^\"]+)\"").Groups[1].Value;
        var major = Regex.Match(version, @"^(?:1\.)?(\d+)");
        if (!major.Success)
            throw new Exception("无法识别 Java 版本：" + path);
        return new JavaInstallation
        {
            Path = path,
            Version = version,
            Major = int.Parse(major.Groups[1].Value),
            Vendor = Property("java.vendor") is { Length: > 0 } vendor ? vendor : "未知提供商",
            Architecture = Property("os.arch"),
        };
    }

    // 启动时的 Java 检测结果仅在运行时文件未变时有效。手动检测始终重新运行 Java。
    // Launch checks are valid only while runtime files remain unchanged. Manual checks always run Java.
    readonly record struct FileStamp(long Size, long Modified)
    {
        public static FileStamp Read(string path) =>
            new FileInfo(path) is { Exists: true } file
                ? new(file.Length, file.LastWriteTimeUtc.Ticks)
                : default;
    }

    sealed record LaunchProbe(
        FileStamp Executable,
        FileStamp Release,
        FileStamp Vm,
        long Time,
        string Version,
        int Major,
        string Vendor,
        string Architecture
    );

    static readonly Dictionary<string, LaunchProbe> LaunchProbes = new(PathComparer);

    internal static async Task<JavaInstallation> InspectForLaunch(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        path = Normalize(path);
        var bin = Path.GetDirectoryName(path)!;
        var home = Path.GetDirectoryName(bin) ?? bin;
        var executable = FileStamp.Read(path);
        var release = FileStamp.Read(Path.Combine(home, "release"));
        var vm = FileStamp.Read(
            OperatingSystem.IsWindows()
                ? Path.Combine(bin, "server", "jvm.dll")
                : Path.Combine(
                    home,
                    "lib",
                    "server",
                    OperatingSystem.IsMacOS() ? "libjvm.dylib" : "libjvm.so"
                )
        );
        LaunchProbe? cached;
        lock (LaunchProbes)
            LaunchProbes.TryGetValue(path, out cached);
        if (
            cached != null
            && executable.Size > 0
            && cached.Executable == executable
            && cached.Release == release
            && cached.Vm == vm
            && Environment.TickCount64 - cached.Time < 600_000
        )
            return new JavaInstallation
            {
                Path = path,
                Version = cached.Version,
                Major = cached.Major,
                Vendor = cached.Vendor,
                Architecture = cached.Architecture,
            };

        var result = await Inspect(path, ct);
        lock (LaunchProbes)
        {
            if (LaunchProbes.Count >= 32)
                LaunchProbes.Clear();
            LaunchProbes[path] = new(
                executable,
                release,
                vm,
                Environment.TickCount64,
                result.Version,
                result.Major,
                result.Vendor,
                result.Architecture
            );
        }
        return result;
    }

    /// <summary>
    /// 启动 java -XshowSettings 并解析输出，返回完整 Java 安装信息
    /// </summary>
    /// <summary>
    /// Launches java -XshowSettings and parses the output, returning complete
    /// Java installation information.
    /// </summary>
    /// <param name="path">Java 路径。/ The Java path.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>Java 安装信息。/ The Java installation information.</returns>
    public static async Task<JavaInstallation> Inspect(string path, CancellationToken ct)
    {
        await new BackgroundWork(ct);
        path = Normalize(path);
        if (IsMacSystemStub(path))
            throw new IOException(
                "Select a JDK's Contents/Home/bin/java, not the macOS system Java placeholder."
            );
        if (!File.Exists(path))
            throw new FileNotFoundException("找不到 Java 可执行文件", path);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var process =
            Process.Start(
                CMCLauncher.Platform.PlatformCommand.SystemEnvironment(
                    new ProcessStartInfo(path, "-XshowSettings:properties -version")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true,
                    }
                )
            ) ?? throw new Exception("无法启动 Java");
        // 同时读取两个管道，避免其中一个写满后让 Java 等不到退出。
        // Reads both pipes concurrently to avoid Java waiting for exit after
        // one of them fills up.
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0)
                throw new Exception("Java 检查失败");
            return Parse(path, await stderr + await stdout);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(true);
        }
    }

    /// <summary>
    /// 将 Java 安装信息注册到设置中（去重、从忽略列表移除）
    /// </summary>
    /// <summary>
    /// Registers Java installation information into settings (deduplicates
    /// and removes from the ignore list).
    /// </summary>
    /// <param name="settings">启动器设置。/ Launcher settings.</param>
    /// <param name="java">Java 安装信息。/ The Java installation information.</param>
    public static void Register(Settings settings, JavaInstallation java)
    {
        var previous = settings.JavaInstallations.FirstOrDefault(j => PathComparer.Equals(j.Path, java.Path));
        if (previous != null && java.ManagedRoot.Length == 0)
        {
            java.ManagedRoot = previous.ManagedRoot;
            java.ManagedHash = previous.ManagedHash;
        }
        settings.IgnoredJavaPaths.RemoveAll(p => string.Equals(p, java.Path, PathComparison));
        settings.JavaInstallations.RemoveAll(j => string.Equals(j.Path, java.Path, PathComparison));
        settings.JavaInstallations.Add(java);
    }

    /// <summary>
    /// 从注册列表移除 Java，加入忽略列表避免重新扫描回来
    /// </summary>
    /// <summary>
    /// Removes Java from the registered list and adds it to the ignore list
    /// to prevent it from being re-discovered by scanning.
    /// </summary>
    /// <param name="settings">启动器设置。/ Launcher settings.</param>
    /// <param name="java">Java 安装信息。/ The Java installation information.</param>
    public static void Remove(Settings settings, JavaInstallation java)
    {
        settings.JavaInstallations.RemoveAll(j => string.Equals(j.Path, java.Path, PathComparison));
        if (!settings.IgnoredJavaPaths.Contains(java.Path, PathComparer))
            settings.IgnoredJavaPaths.Add(java.Path);
        if (string.Equals(settings.JavaPath, java.Path, PathComparison))
            settings.JavaPath = "";
    }

    /// <summary>
    /// 扫描本机所有可能存在的 Java 路径：PATH → JAVA_HOME → 注册表 → 预置目录
    /// </summary>
    /// <summary>
    /// Scans all possible Java paths on the machine: PATH → JAVA_HOME →
    /// registry → preset directories.
    /// </summary>
    /// <param name="store">存储实例。/ The store instance.</param>
    /// <param name="folder">指定扫描的目录（null 表示扫描所有预置目录）。/ The directory to scan (null means scan all preset directories).</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <returns>候选 Java 路径集合。/ The set of candidate Java paths.</returns>
    public static IEnumerable<string> Candidates(Store store, string? folder, CancellationToken ct)
    {
        var found = new HashSet<string>(PathComparer);
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            try
            {
                var full = Normalize(path);
                if (!IsMacSystemStub(full) && File.Exists(full))
                    found.Add(full);
            }
            catch { }
        }
        foreach (
            var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(
                Path.PathSeparator
            )
        )
            if (!string.IsNullOrWhiteSpace(entry))
                Add(Path.Combine(entry.Trim().Trim('"'), JavaExecutable));
        Add(Environment.GetEnvironmentVariable("JAVA_HOME"));
        Add(store.Config.Settings.JavaPath);
        foreach (var java in store.Config.Settings.JavaInstallations.ToArray())
            Add(java.Path);
        foreach (var path in LauncherPlatform.Current.JavaHomes())
            Add(path);
        var roots = new List<string>();
        if (folder != null)
            roots.Add(folder);
        else
        {
            roots.Add(Path.Combine(store.Root, "runtimes"));
            roots.Add(
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".jdks"
                )
            );
            var data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            roots.Add(
                MinecraftPlatform.OsName switch
                {
                    "osx" => Path.Combine(data, "minecraft", "runtime"),
                    "windows" => Path.Combine(data, ".minecraft", "runtime"),
                    _ => Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        ".minecraft",
                        "runtime"
                    ),
                }
            );
            if (MinecraftPlatform.OsName == "windows")
            {
                var programFiles = Environment.GetFolderPath(
                    Environment.SpecialFolder.ProgramFiles
                );
                foreach (var vendor in new[] { "Java", "Eclipse Adoptium", "Microsoft", "Zulu" })
                    if (!string.IsNullOrWhiteSpace(programFiles))
                        roots.Add(Path.Combine(programFiles, vendor));
            }
        }
        foreach (var root in roots)
        {
            // 限制深度和访问数量，也跳过联接，避免扫描目录无限扩散。
            // Limits depth and visit count, and also skips junctions, to avoid
            // the scan directory expanding infinitely.
            var queue = new Queue<(string Path, int Depth)>();
            queue.Enqueue((root, 0));
            int visited = 0;
            while (queue.Count > 0 && visited++ < 20000)
            {
                ct.ThrowIfCancellationRequested();
                var (path, depth) = queue.Dequeue();
                try
                {
                    if (
                        !Directory.Exists(path)
                        || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
                    )
                        continue;
                    Add(path);
                    if (depth < 7)
                        foreach (var child in Directory.EnumerateDirectories(path))
                            queue.Enqueue((child, depth + 1));
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
        }
        return found;
    }

    /// <summary>
    /// Java 8 JDK 归档同时包含 bin/java 与 jre/bin/java，优先选择外层 JDK，
    /// 它还提供加载器安装所需的编译器与工具。
    /// </summary>
    /// <summary>
    /// Java 8 JDK archives contain both bin/java and jre/bin/java; prefers
    /// the outer JDK, which also provides the compiler and tools needed for
    /// loader installation.
    /// </summary>
    /// <param name="root">归档解压根目录。/ The archive extraction root directory.</param>
    /// <returns>Java 可执行文件路径（未找到返回 null）。/ The Java executable path (null if not found).</returns>
    internal static string? DownloadedJavaExecutable(string root) =>
        Directory
            .EnumerateFiles(root, JavaExecutable, SearchOption.AllDirectories)
            .Where(path => Path.GetFileName(Path.GetDirectoryName(path)) == "bin")
            .OrderBy(path =>
                Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).Length
            )
            .ThenBy(path => path, PathComparer)
            .FirstOrDefault();

    /// <summary>
    /// 剥离仅归档用的包装目录，同时保留 JDK 布局与 macOS 捆绑结构。
    /// </summary>
    /// <summary>
    /// Strips archive-only wrappers while preserving the JDK layout and
    /// macOS bundles.
    /// </summary>
    /// <param name="root">归档解压根目录。/ The archive extraction root directory.</param>
    /// <param name="executable">Java 可执行文件路径。/ The Java executable path.</param>
    /// <returns>实际的 JDK 根目录。/ The actual JDK root directory.</returns>
    static string DownloadedJavaRoot(string root, string executable)
    {
        while (true)
        {
            var entries = Directory.EnumerateFileSystemEntries(root).Take(2).ToArray();
            if (entries.Length != 1)
                return root;

            var child = entries[0];
            if (!executable.StartsWith(child + Path.DirectorySeparatorChar, PathComparison)
                || Path.GetFileName(child).Equals("bin", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(child).Equals(".jdk", StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(child).Equals("Contents", StringComparison.OrdinalIgnoreCase)
                || File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint))
                return root;

            root = child;
        }
    }

    /// <summary>
    /// 从 Adoptium API 下载指定大版本的 Temurin JDK 并安装到 runtimes 目录
    /// </summary>
    /// <summary>
    /// Downloads the specified major version of Temurin JDK from the Adoptium
    /// API and installs it into the runtimes directory.
    /// </summary>
    /// <param name="core">启动器核心实例。/ The launcher core instance.</param>
    /// <param name="store">存储实例。/ The store instance.</param>
    /// <param name="major">Java 大版本号。/ The Java major version number.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <param name="stage">阶段回调。/ The stage callback.</param>
    /// <param name="brand">发行版品牌（默认 temurin）。/ The distribution brand (default temurin).</param>
    /// <param name="installParent">安装父目录（null 表示使用 runtimes 目录）。/ The install parent directory (null means use the runtimes directory).</param>
    /// <returns>Java 安装信息。/ The Java installation information.</returns>
    public static Task<JavaInstallation> Download(
        LauncherCore core,
        Store store,
        int major,
        CancellationToken ct,
        Action<string> stage,
        string brand = "temurin",
        string? installParent = null
    ) => Install(core, store, major, ct, stage, brand, installParent, null);

    // 按目标目录选择固定数量的锁之一。同一运行时的存在检查和部署必须连续完成。
    // Use a bounded set of gates keyed by destination. Keep the existence check and deployment under the same gate.
    static readonly AsyncGate[] runtimeInstalls = Enumerable.Range(0, 64).Select(_ => new AsyncGate()).ToArray();

    static async Task<JavaInstallation> Install(
        LauncherCore core,
        Store store,
        int major,
        CancellationToken ct,
        Action<string> stage,
        string brand,
        string? installParent,
        JavaInstallation? current
    )
    {
        var os = MinecraftPlatform.OsName == "osx" ? "mac" : MinecraftPlatform.OsName;
        var arch = MinecraftPlatform.Architecture switch
        {
            "x86_64" => "x64",
            "aarch64" => "aarch64",
            _ => throw new PlatformNotSupportedException("Unsupported Java architecture."),
        };
        var gzip = os != "windows";
        stage($"Java {major} · {brand}");
        string hash;
        string url;
        var algorithm = "sha256";
        if (brand == "corretto" && os == "windows" && arch == "x64")
        {
            var file = $"amazon-corretto-{major}-x64-windows-jdk.zip";
            url = $"https://corretto.aws/downloads/latest/{file}";
            hash = (await core.Http.GetStringAsync(
                $"https://corretto.aws/downloads/latest_sha256/{file}", ct
            )).Trim();
        }
        else if (brand == "temurin")
        {
            var assets = await core.Json(
                $"https://api.adoptium.net/v3/assets/latest/{major}/hotspot?architecture={arch}&image_type=jdk&os={os}&vendor=eclipse",
                ct
            );
            var package = assets.Items().FirstOrDefault()?["binary"]?["package"]
                ?? throw new IOException("没有适用的 Java 下载包");
            hash = package.S("checksum");
            url = package.S("link");
        }
        else
            (url, hash, _, algorithm) = await ResolveAdditionalJava(core, major, brand, ct);
        if (!Regex.IsMatch(hash, algorithm == "sha1" ? "^[a-fA-F0-9]{40}$" : "^[a-fA-F0-9]{64}$")
            || !Uri.TryCreate(url, UriKind.Absolute, out var downloadUri)
            || downloadUri.Scheme != Uri.UriSchemeHttps)
            throw new Exception("Java 下载包缺少有效校验值");
        hash = hash.ToLowerInvariant();
        var original = current == null ? null : ManagedLocation(store, current)?.Directory
            ?? throw new InvalidOperationException("This Java installation is not managed by CMCLauncher.");
        if (current != null && (PathComparer.Equals(current.ManagedHash, hash)
            || (current.ManagedHash.Length == 0
                && PathComparer.Equals(Path.GetFileName(original), $"{brand}-{major}-{hash[..12]}")))
            && PathComparer.Equals(DownloadedJavaRoot(original!, current.Path), original))
            return current;
        var root = original == null
            ? Path.GetFullPath(installParent ?? Path.Combine(store.Root, "runtimes"))
            : Path.GetDirectoryName(original)!;
        Directory.CreateDirectory(root);
        var destination = original ?? Path.Combine(root, $"{brand}-{major}-{hash[..12]}");
        using var runtimeLease = await runtimeInstalls[PathComparer.GetHashCode(destination) & 63].EnterAsync(ct);
        if (original == null && Directory.Exists(destination))
        {
            if (installParent != null)
                throw new IOException("Java installation folder already exists: " + destination);
            var existing = DownloadedJavaExecutable(destination);
            if (existing != null)
            {
                var detected = await Inspect(existing, ct);
                detected.ManagedRoot = destination;
                detected.ManagedHash = hash;
                return detected;
            }
            throw new Exception("Java 目标目录已存在但不完整，请检查：" + destination);
        }
        // 解压和版本检查都在临时目录完成，通过后才改名为正式安装目录。
        // Extraction and version checking are both completed in a temporary
        // directory; only after passing is it renamed to the official install
        // directory.
        var archive = Path.Combine(root, Guid.NewGuid() + (gzip ? ".tar.gz" : ".zip"));
        var staging = Path.Combine(root, ".install-" + Guid.NewGuid());
        try
        {
            stage($"下载 Java {major} · {brand}");
            await core.Download(
                url,
                archive,
                hash,
                algorithm,
                ct: ct
            );
            stage("解压并检查 Java");
            await RuntimeArchive.Extract(archive, staging, gzip, 2L * 1024 * 1024 * 1024, ct);
            var executable =
                DownloadedJavaExecutable(staging)
                ?? throw new IOException(
                    "The Java archive does not contain a Java executable."
                );
            var inspected = await Inspect(executable, ct);
            if (inspected.Major != major || !CompatibleArchitecture(inspected.Architecture))
                throw new Exception("下载的 Java 版本不匹配");
            if (current != null)
            {
                var previous = ReleaseVersion(current.Version);
                var next = ReleaseVersion(inspected.Version);
                if (previous == null || next == null || next < previous)
                    return current;
            }
            var extractedRoot = DownloadedJavaRoot(staging, executable);
            var relativeExecutable = Path.GetRelativePath(extractedRoot, executable);
            ct.ThrowIfCancellationRequested();
            if (original == null)
                Directory.Move(extractedRoot, destination);
            else
            {
                var backup = Path.Combine(root, ".java-backup-" + Guid.NewGuid());
                Directory.Move(destination, backup);
                try
                {
                    Directory.Move(extractedRoot, destination);
                }
                catch
                {
                    Directory.Move(backup, destination);
                    throw;
                }
                try
                {
                    Directory.Delete(backup, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    stage("旧 Java 文件未能清理：" + backup);
                }
            }
            inspected.Path = Path.Combine(destination, relativeExecutable);
            inspected.ManagedRoot = destination;
            inspected.ManagedHash = hash;
            return inspected;
        }
        finally
        {
            if (File.Exists(archive))
                File.Delete(archive);
            if (Directory.Exists(staging))
                Directory.Delete(staging, true);
        }
    }

    /// <summary>
    /// 返回由 CMCLauncher 管理的 Java 的品牌（temurin/corretto 等），非托管安装返回 null。
    /// </summary>
    /// <summary>
    /// Returns the brand (temurin/corretto, etc.) of the Java managed by
    /// CMCLauncher; returns null for unmanaged installations.
    /// </summary>
    /// <param name="store">存储实例。/ The store instance.</param>
    /// <param name="java">Java 安装信息。/ The Java installation information.</param>
    /// <returns>品牌标识（非托管返回 null）。/ The brand identifier (null if unmanaged).</returns>
    public static string? ManagedBrand(Store store, JavaInstallation java) =>
        ManagedLocation(store, java)?.Brand;

    /// <summary>
    /// 解析托管安装目录：路径必须位于 runtimes 下、目录名符合 brand-major-hash12 格式、
    /// 且品牌受支持，否则视为非托管安装。
    /// </summary>
    /// <summary>
    /// Resolves the managed install directory: the path must be under
    /// runtimes, the directory name must match the brand-major-hash12 format,
    /// and the brand must be supported; otherwise it is treated as an
    /// unmanaged installation.
    /// </summary>
    /// <param name="store">存储实例。/ The store instance.</param>
    /// <param name="java">Java 安装信息。/ The Java installation information.</param>
    /// <returns>品牌与目录（非托管返回 null）。/ The brand and directory (null if unmanaged).</returns>
    static (string Brand, string Directory)? ManagedLocation(Store store, JavaInstallation java)
    {
        if (!Path.IsPathFullyQualified(java.Path))
            return null;
        var root = Path.GetFullPath(Path.Combine(store.Root, "runtimes"));
        var relative = Path.GetRelativePath(root, java.Path);
        var destination = Path.IsPathFullyQualified(java.ManagedRoot)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(java.ManagedRoot))
            : Path.Combine(root, relative.Split(Path.DirectorySeparatorChar)[0]);
        var folder = Path.GetFileName(destination);
        var match = Regex.Match(folder, @"^([a-z]+)-([0-9]+)-[0-9a-fA-F]{12}$");
        return match.Success
            && Path.GetFullPath(java.Path).StartsWith(destination + Path.DirectorySeparatorChar, PathComparison)
            && Directory.Exists(destination)
            && !File.GetAttributes(destination).HasFlag(FileAttributes.ReparsePoint)
            && match.Groups[2].Value == java.Major.ToString()
            && DownloadBrands(java.Major).Any(brand => brand.Id == match.Groups[1].Value)
            ? (match.Groups[1].Value, destination) : null;
    }

    /// <summary>
    /// 将发行版版本字符串（如 17.0.12_8）解析为可比较的 Version。
    /// </summary>
    /// <summary>
    /// Parses a distribution version string (e.g. 17.0.12_8) into a
    /// comparable Version.
    /// </summary>
    /// <param name="value">版本字符串。/ The version string.</param>
    /// <returns>解析出的 Version（失败返回 null）。/ The parsed Version (null on failure).</returns>
    static Version? ReleaseVersion(string value) =>
        TryJavaVersion(value.Replace('_', '.'), out var parsed) ? parsed : null;

    /// <summary>
    /// 根据供应商名称推断可自动更新的下载品牌；不支持的品牌返回 null。
    /// </summary>
    /// <summary>
    /// Infers the downloadable brand that supports automatic updates from the
    /// vendor name; returns null for unsupported brands.
    /// </summary>
    /// <param name="store">存储实例。/ The store instance.</param>
    /// <param name="java">Java 安装信息。/ The Java installation information.</param>
    /// <returns>可自动更新的品牌标识（不支持返回 null）。/ The auto-updatable brand identifier (null if unsupported).</returns>
    public static string? UpdateBrand(Store store, JavaInstallation java)
    {
        if (ManagedBrand(store, java) is { } managed)
            return managed;
        if (!CompatibleArchitecture(java.Architecture))
            return null;
        var brand = java.Vendor.Trim().ToLowerInvariant() switch
        {
            "eclipse adoptium" or "adoptopenjdk" => "temurin",
            "amazon.com inc." or "amazon.com, inc." => "corretto",
            "microsoft" or "microsoft corporation" => "microsoft",
            "azul systems, inc." or "azul systems inc." or "azul systems" => "zulu",
            "bellsoft" or "bellsoft ltd." => "liberica",
            "sap se" or "sap" => "sapmachine",
            _ => null,
        };
        return DownloadBrands(java.Major).Any(option => option.Id == brand) ? brand : null;
    }

    /// <summary>
    /// 将现有 Java 安装更新到同大版本的最新发行版：
    /// 下载并校验新版本，仅当版本确实更新时才替换安装并更新设置。
    /// </summary>
    /// <summary>
    /// Updates an existing Java installation to the latest distribution of
    /// the same major version:
    /// downloads and verifies the new version, and only replaces the
    /// installation and updates settings when the version is actually newer.
    /// </summary>
    /// <param name="core">启动器核心实例。/ The launcher core instance.</param>
    /// <param name="store">存储实例。/ The store instance.</param>
    /// <param name="current">当前 Java 安装信息。/ The current Java installation information.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <param name="stage">阶段回调。/ The stage callback.</param>
    /// <returns>是否成功更新。/ Whether the update succeeded.</returns>
    public static async Task<bool> UpdateJava(
        LauncherCore core, Store store, JavaInstallation current, CancellationToken ct,
        Action<string> stage
    )
    {
        var managed = ManagedBrand(store, current) != null;
        var brand = UpdateBrand(store, current)
            ?? throw new InvalidOperationException("This Java distribution does not support automatic updates.");
        var latest = await Install(core, store, current.Major, ct, stage, brand, null, managed ? current : null);
        if (ReferenceEquals(current, latest))
            return false;
        if (!managed)
        {
            var previous = ReleaseVersion(current.Version);
            var next = ReleaseVersion(latest.Version);
            if (previous == null || next == null || next <= previous)
                return false;
            ct.ThrowIfCancellationRequested();
        }
        var settings = store.Config.Settings;
        var wasSelected = PathComparer.Equals(settings.JavaPath, current.Path);
        if (!PathComparer.Equals(current.Path, latest.Path))
            Remove(settings, current);
        Register(settings, latest);
        if (wasSelected)
            settings.JavaPath = latest.Path;
        await store.Save();
        return true;
    }
}
