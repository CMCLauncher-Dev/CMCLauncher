// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// macOS  启动器平台实现：提供  macOS  特有的平台能力。
//
// macOS  launcher  platform  implementation:  provides  macOS-specific 
// platform  capabilities.
// ============================================================================

using System.Runtime.InteropServices;
using System.Text;
using CMCLauncher.Platform;

namespace CMCLauncher;

public sealed class MacOSLauncherPlatform : LauncherPlatform, ISeedMapNative
{
    // 初始化 macOS 平台实例，将其设置为全局 Current 单例。
    // Initializes the macOS platform instance and sets it as the global Current singleton.
    public static void Initialize() => Current = new MacOSLauncherPlatform();

    // 本类自身即种子地图原生渲染实现，直接返回 this。
    // This class itself is the seed map native rendering implementation, so it returns this.
    public override ISeedMapNative? SeedMapNative => this;

    // P/Invoke 声明：调用原生库 cmc_seed_map 的 cmc_seed_render 入口，
    // 渲染种子地图的像素、生物群系与结构位置。
    // P/Invoke declaration: calls the cmc_seed_render entry point of the native
    // library cmc_seed_map to render seed map pixels, biomes and structure positions.
    [DllImport(
        "cmc_seed_map",
        EntryPoint = "cmc_seed_render",
        CallingConvention = CallingConvention.Cdecl
    )]
    static extern int NativeRender(
        int version,
        ulong seed,
        int x,
        int z,
        int scale,
        int width,
        int height,
        int dimension,
        int structureType,
        [Out] byte[] pixels,
        [Out] byte[] biomes,
        [Out] SeedMapStructure[] positions,
        int capacity
    );

    // P/Invoke 声明：调用原生库 cmc_seed_map 的 cmc_seed_biome_name 入口，
    // 返回指定生物群系编号对应的名称字符串指针。
    // P/Invoke declaration: calls the cmc_seed_biome_name entry point of the native
    // library cmc_seed_map, returning a pointer to the name string for the given biome id.
    [DllImport(
        "cmc_seed_map",
        EntryPoint = "cmc_seed_biome_name",
        CallingConvention = CallingConvention.Cdecl
    )]
    static extern IntPtr NativeBiomeName(int version, int biome);

    // 显式实现 ISeedMapNative.Render：直接转发到原生 NativeRender 调用。
    // Explicit implementation of ISeedMapNative.Render: forwards directly to the native NativeRender call.
    int ISeedMapNative.Render(
        int version,
        ulong seed,
        int x,
        int z,
        int scale,
        int width,
        int height,
        int dimension,
        int structureType,
        byte[] pixels,
        byte[] biomes,
        SeedMapStructure[] positions,
        int capacity
    ) => NativeRender(version, seed, x, z, scale, width, height, dimension, structureType, pixels, biomes, positions, capacity);

    // 显式实现 ISeedMapNative.BiomeName：将原生返回的字符串指针转为托管字符串，
    // 若为空则回退为 "Unknown biome"。
    // Explicit implementation of ISeedMapNative.BiomeName: converts the native string
    // pointer to a managed string, falling back to "Unknown biome" when null.
    string ISeedMapNative.BiomeName(int version, int biome) =>
        Marshal.PtrToStringAnsi(NativeBiomeName(version, biome)) ?? "Unknown biome";

    // Minecraft 在 macOS 上使用的操作系统名称标识。
    // The operating system name identifier that Minecraft uses on macOS.
    public override string MinecraftOsName => "osx";

    // 防止系统因空闲而进入睡眠：启动 caffeinate -i 进程阻止空闲睡眠，
    // 返回一个用于终止该进程的 Action；若启动失败则返回 null。
    // Prevents the system from sleeping due to idle: starts a caffeinate -i process to
    // block idle sleep and returns an Action to terminate it; returns null on failure.
    public override Task<Action?> PreventIdleSleep(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/caffeinate", "-i")
            {
                UseShellExecute = false,
            });
            return Task.FromResult<Action?>(process == null ? null : () =>
            {
                using (process)
                {
                    try { process.Kill(); }
                    catch (InvalidOperationException) { }
                }
            });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return Task.FromResult<Action?>(null);
        }
    }

    // 获取当前 CPU 使用率：执行 top -l 1 -n 0 读取空闲百分比，
    // 用 100 减去空闲值得到使用率并限制在 0-100 范围内；解析失败返回 null。
    // Gets the current CPU usage: runs top -l 1 -n 0 to read the idle percentage,
    // subtracts it from 100 to get usage clamped to 0-100; returns null on parse failure.
    public override Task<double?> CpuUsage(CancellationToken ct) =>
        Task.Run<double?>(
            () =>
            {
                ct.ThrowIfCancellationRequested();
                var output = PlatformCommand.Execute("/usr/bin/top", ["-l", "1", "-n", "0"]);
                var idle = System.Text.RegularExpressions.Regex.Match(output, @"([\d.]+)% idle");
                return idle.Success
                    ? Math.Clamp(
                        100
                            - double.Parse(
                                idle.Groups[1].Value,
                                System.Globalization.CultureInfo.InvariantCulture
                            ),
                        0,
                        100
                    )
                    : null;
            },
            ct
        );

    // 凭据加密/解密：protect 为 true 时将凭据存入 macOS 系统钥匙串（security add-generic-password），
    // 返回 "keychain:<id>" 形式的引用；为 false 时校验引用格式后从钥匙串取回原始凭据。
    // Credential encryption/decryption: when protect is true, stores the credential in the
    // macOS system keychain (security add-generic-password) and returns a "keychain:<id>"
    // reference; when false, validates the reference format and retrieves the original
    // credential from the keychain.
    public override byte[] TransformCredential(byte[] data, bool protect)
    {
        if (protect)
        {
            var id = Guid.NewGuid().ToString("N");
            PlatformCommand.Execute(
                "/usr/bin/security",
                ["-i"],
                "add-generic-password -a "
                    + id
                    + " -s com.cmclauncher.credentials -w "
                    + Convert.ToBase64String(data)
                    + "\nquit\n"
            );
            var stored = PlatformCommand.Execute(
                "/usr/bin/security",
                ["find-generic-password", "-a", id, "-s", "com.cmclauncher.credentials", "-w"]
            );
            if (stored != Convert.ToBase64String(data))
                throw new IOException("The system keychain did not save the credential.");
            return Encoding.UTF8.GetBytes("keychain:" + id);
        }
        var value = Encoding.UTF8.GetString(data);
        if (!value.StartsWith("keychain:") || !Guid.TryParseExact(value[9..], "N", out _))
            throw new IOException("These credentials belong to another platform. Sign in again.");
        return Convert.FromBase64String(
            PlatformCommand.Execute(
                "/usr/bin/security",
                [
                    "find-generic-password",
                    "-a",
                    value[9..],
                    "-s",
                    "com.cmclauncher.credentials",
                    "-w",
                ]
            )
        );
    }

    // 获取物理内存信息：通过 sysctl hw.memsize 读取总内存，
    // 通过 vm_stat 统计空闲/非活动/推测页并换算为可用内存（MB）；失败返回 null。
    // Gets physical memory info: reads total memory via sysctl hw.memsize and computes
    // available memory (MB) from free/inactive/speculative pages via vm_stat; returns null on failure.
    public override (long TotalMb, long AvailableMb)? PhysicalMemory()
    {
        try
        {
            var total =
                long.Parse(PlatformCommand.Execute("/usr/sbin/sysctl", ["-n", "hw.memsize"]))
                / 1048576;
            var stats = PlatformCommand.Execute("/usr/bin/vm_stat", []);
            var pageSize = System.Text.RegularExpressions.Regex.Match(
                stats,
                @"page size of (\d+) bytes"
            );
            if (!pageSize.Success)
                return null;
            long pages = 0;
            foreach (var name in new[] { "Pages free", "Pages inactive", "Pages speculative" })
            {
                var match = System.Text.RegularExpressions.Regex.Match(
                    stats,
                    System.Text.RegularExpressions.Regex.Escape(name) + @":\s*(\d+)"
                );
                if (match.Success)
                    pages += long.Parse(match.Groups[1].Value);
            }
            return (total, Math.Min(total, pages * long.Parse(pageSize.Groups[1].Value) / 1048576));
        }
        catch
        {
            return null;
        }
    }

    // 发现 macOS 上的 Java 安装目录：扫描系统级与用户级 JavaVirtualMachines 目录，
    // 以及 Homebrew（Apple Silicon 与 Intel）的 openjdk 安装位置。
    // Discovers Java installation directories on macOS: scans system-level and user-level
    // JavaVirtualMachines directories, as well as Homebrew (Apple Silicon and Intel) openjdk locations.
    public override IEnumerable<string> JavaHomes() =>
        DiscoverJavaHomes(
            [
                "/Library/Java/JavaVirtualMachines",
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library/Java/JavaVirtualMachines"
                ),
            ],
            ["/opt/homebrew/opt", "/usr/local/opt"]
        );

    // 在给定的一组 bundle 根目录与 Homebrew 根目录中查找有效的 Java Home 目录：
    // 对每个 JDK 目录校验 bin/java 是否存在，Homebrew 布局需额外拼接 libexec/openjdk.jdk/Contents/Home。
    // Finds valid Java Home directories among the given bundle roots and Homebrew roots:
    // for each JDK directory it verifies bin/java exists; Homebrew layouts require the
    // extra libexec/openjdk.jdk/Contents/Home path segment.
    internal static IEnumerable<string> DiscoverJavaHomes(
        IEnumerable<string> bundleRoots,
        IEnumerable<string> brewRoots
    )
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        void Add(string home)
        {
            if (File.Exists(Path.Combine(home, "bin", "java")))
                found.Add(home);
        }
        foreach (
            var (root, brew) in bundleRoots
                .Select(p => (p, false))
                .Concat(brewRoots.Select(p => (p, true)))
        )
        {
            try
            {
                if (!Directory.Exists(root))
                    continue;
                foreach (var jdk in Directory.EnumerateDirectories(root, brew ? "openjdk*" : "*"))
                    Add(
                        brew
                            ? Path.Combine(jdk, "libexec", "openjdk.jdk", "Contents", "Home")
                            : Path.Combine(jdk, "Contents", "Home")
                    );
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return found;
    }

    // 将文件/目录移入 macOS 废纸篓：通过 osascript 调用 Finder 的 delete 命令实现。
    // Moves a file/directory to the macOS Trash: invokes the Finder delete command via osascript.
    public override Task MoveToTrash(string path) =>
        Task.Run(() =>
            PlatformCommand.Execute(
                "/usr/bin/osascript",
                [
                    "-e",
                    "on run argv\n tell application \"Finder\" to delete POSIX file (item 1 of argv)\nend run",
                    Path.GetFullPath(path),
                ]
            )
        );
}
