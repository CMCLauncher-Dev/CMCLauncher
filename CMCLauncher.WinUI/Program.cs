// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// WinUI（Windows  App  SDK）前端的入口程序：负责应用初始化与  CMCApp  构建。
//
// Entry  point  program  for  the  WinUI  (Windows  App  SDK)  frontend: 
// responsible  for  application  initialization  and  CMCApp  construction.
// ============================================================================

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

// Program entry point — handles MUI language resource deployment, COM initialization, and window startup.
// 程序入口 — 负责 MUI 语言资源部署、COM 初始化、窗口启动
internal static class Program
{
    // 单文件版从外层 EXE 路径确定插件目录，便携版使用应用程序基目录。
    // For single-file builds, locate plugins beside the outer EXE. Portable builds use the application base directory.
    internal static string PluginBaseDirectory =>
        Environment.GetEnvironmentVariable("CMCLAUNCHER_UPDATE_EXECUTABLE") is { Length: > 0 } executable
            ? Path.GetDirectoryName(Path.GetFullPath(executable)) ?? AppContext.BaseDirectory
            : AppContext.BaseDirectory;

    internal static string UserDirectory =>
        Environment.GetEnvironmentVariable("CMCLAUNCHER_PROGRAM_DIRECTORY")
            is { Length: > 0 } directory
            ? Path.GetFullPath(directory)
            : AppContext.BaseDirectory;

    // Portable installs keep their data beside the executable. Protected installations use
    // a per-user directory; never require elevation just to write logs or FRP configurations.
    static readonly Lazy<string> WritableRoot = new(() => ResolveWritableDirectory(UserDirectory));
    internal static string WritableDirectory => WritableRoot.Value;
    internal static string LocalTestProfile => Path.Combine(AppContext.BaseDirectory, "test-data");

    internal static string ResolveWritableDirectory(string preferred) =>
        PortableDataDirectory.Resolve(
            preferred,
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CMCLauncher"
            )
        );

    const uint MuiLanguageName = 0x8;

    // List of MUI languages loaded in the current session (e.g. zh-CN, en-us).
    // 当前会话已加载的 MUI 语言列表（如 zh-CN、en-us）
    internal static IReadOnlyList<string> LoadedMuiLanguages { get; private set; } = [];

    // COM initialization / cleanup.
    // COM 初始化/清理
    [DllImport("ole32.dll")]
    static extern int OleInitialize(IntPtr reserved);

    [DllImport("ole32.dll")]
    static extern void OleUninitialize();

    // Retrieves the user's preferred UI language list (Windows multilingual settings).
    // 获取用户首选 UI 语言列表（Windows 多语言设置）
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetUserPreferredUILanguages(
        uint flags,
        ref uint count,
        [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder? languages,
        ref uint length
    );

    [STAThread]
    static int Main(string[] args)
    {
        if (args is [LauncherMcpServer.Command] or [LauncherMcpServer.Command, "--local-test"])
            return LauncherMcpServer.Run(args.Length == 2 ? LocalTestProfile : null);
        if (WindowsLauncherPlatform.TryRunMemoryOptimizationWorker(args, out var exitCode))
            return exitCode;
        var url = args.Length == 1 && LauncherLink.TryParse(args[0], out _) ? args[0] : null;
        var localRun = args is ["--local-run"];
        var localTest = args is ["--local-test"];
        var profile = localTest ? LocalTestProfile : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        using var activation = localRun ? AcquireLocalRun(profile) :
            localTest || args.Length == 0 || url is not null ? new LauncherLinkActivation(profile) : null;
        if (localRun && activation is null)
            return 3;
        if (localRun)
            RegisterLauncherProtocol(localBuild: true);
        if (activation is { IsPrimary: false })
        {
            return activation.TryForward(url ?? LauncherLink.Scheme + "://",
                WindowsLauncherProtocol.AllowServerForeground) ? 0 : 1;
        }
        if (url is not null)
            activation!.Enqueue(url);
        WindowsLauncherPlatform.Initialize();
#if SINGLE_FILE
        ExtractCompanionFiles();
#endif
        if (args.Length >= 2 && args[0] == "--cleanup-mui")
            return 0; // Older launchers may still invoke this command; native resources are now persistent.
        if (args.Length == 0)
            RegisterLauncherProtocol(localBuild: false);
        PrepareMuiResources();
        // Loads the optional external mod name translation map (mod_names.json); falls back to built-in mappings when absent.
        // 加载可选的外部模组名称翻译映射表（mod_names.json），未提供时仅用内置映射。
        RemoteModNameTranslator.LoadExternal(
            Path.Combine(WritableDirectory, "mod_names.json")
        );
        if (args.Length == 2 && args[0] == "--verify-singlefile-runtime")
        {
            var result = OleInitialize(IntPtr.Zero);
            if (result < 0)
                Marshal.ThrowExceptionForHR(result);
            try
            {
                WinRT.ComWrappersSupport.InitializeComWrappers();
                _ = Application.Current;
                File.WriteAllLines(
                    args[1],
                    new[]
                    {
                        "activation=success",
                        "runtime=" + AppContext.BaseDirectory,
                        "program=" + UserDirectory,
                    }
                );
                return 0;
            }
            finally
            {
                OleUninitialize();
            }
        }
        WinRT.ComWrappersSupport.InitializeComWrappers();
        // File drag-and-drop relies on OLE; initialize on the STA main thread and clean up in pairs after the message loop exits.
        // 文件拖放依赖 OLE，在 STA 主线程初始化，并在消息循环退出后成对清理。
        var oleResult = OleInitialize(IntPtr.Zero);
        if (oleResult < 0)
            Marshal.ThrowExceptionForHR(oleResult);
        try
        {
            Application.Start(callback =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread())
                );
                _ = new CMCApp(args, activation);
            });
        }
        finally
        {
            OleUninitialize();
        }
        return Environment.ExitCode;
    }

    private static void RegisterLauncherProtocol(bool localBuild)
    {
        try
        {
            var executable = Environment.GetEnvironmentVariable("CMCLAUNCHER_UPDATE_EXECUTABLE") ??
                Path.Combine(AppContext.BaseDirectory, "CMCLauncher.exe");
            if (localBuild)
                WindowsLauncherProtocol.RegisterLocalBuild(executable);
            else
                WindowsLauncherProtocol.Register(executable);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            RuntimeLog.Write("WARN", "Could not register the launcher URL protocol.");
        }
    }

    private static LauncherLinkActivation? AcquireLocalRun(string profile)
    {
        var previous = new LauncherLinkActivation(profile, allowLocalReplacement: true);
        if (previous.IsPrimary)
            return previous;
        using (previous)
        {
            if (!previous.RequestLocalReplacement())
                return null;
        }

        var deadline = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            var activation = new LauncherLinkActivation(profile, allowLocalReplacement: true);
            if (activation.IsPrimary)
                return activation;
            activation.Dispose();
            Thread.Sleep(100);
        } while (deadline.Elapsed < TimeSpan.FromSeconds(6));
        return null;
    }

    // Deploys MUI language resources — copies .mui files for the user's preferred languages from the languages directory next to the exe.
    // 部署 MUI 语言资源 — 将用户首选语言的 .mui 文件从 languages 目录复制到 exe 同级
    static void PrepareMuiResources()
    {
        try
        {
            PrepareMuiResourcesCore();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RuntimeLog.Write("WARN", "Native language resources are unavailable: " + ex.Message);
        }
    }

    static void PrepareMuiResourcesCore()
    {
        var root = AppContext.BaseDirectory;
        var languageRoot = Path.Combine(root, "languages");
        if (!Directory.Exists(languageRoot))
            return;
        var sources = Directory
            .GetDirectories(languageRoot)
            .Where(path => Path.GetFileName(path).Contains('-'))
            .ToDictionary(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);

        var preferred = new List<string>();
        uint count = 0,
            length = 0;
        GetUserPreferredUILanguages(MuiLanguageName, ref count, null, ref length);
        if (length > 0 && length < 32768)
        {
            var buffer = new StringBuilder((int)length);
            if (GetUserPreferredUILanguages(MuiLanguageName, ref count, buffer, ref length))
                preferred.AddRange(
                    buffer.ToString().Split('\0', StringSplitOptions.RemoveEmptyEntries)
                );
        }
        preferred.Add(CultureInfo.CurrentUICulture.Name);
        preferred.Add("en-us");
        preferred.Add("zh-CN");

        var loaded = new List<string>();
        foreach (var language in preferred.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!sources.TryGetValue(language, out var source))
                continue;
            var destination = Path.Combine(root, Path.GetFileName(source));
            try
            {
                if (NativeLanguageResources.Stage(source, destination))
                    loaded.Add(Path.GetFileName(source));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A protected installation may not stage optional native translations.
                // The published en-US resources remain available without writing to the install directory.
                RuntimeLog.Write(
                    "WARN",
                    "Cannot stage native language " + language + ": " + ex.Message
                );
            }
        }
        LoadedMuiLanguages = loaded;
    }

#if SINGLE_FILE
    // In single-file publish mode, extracts the embedded companion files to the directory containing the exe.
    // 单文件发布模式下，将嵌入的伴生文件解压到 exe 所在目录
    static void ExtractCompanionFiles()
    {
        var executableDirectory =
            Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var exeDir = ResolveWritableDirectory(executableDirectory);
        if (!string.Equals(exeDir, executableDirectory, StringComparison.OrdinalIgnoreCase))
            Environment.SetEnvironmentVariable("CMCLAUNCHER_PROGRAM_DIRECTORY", exeDir);
        var marker = Path.Combine(exeDir, ".companion-extracted");
        if (
            File.Exists(marker)
            && File.ReadAllText(marker).Trim() == CompanionData.CompanionVersion
        )
            return;
        foreach (var (relativePath, data) in CompanionData.Files)
        {
            var destination = Path.Combine(exeDir, relativePath);
            var directory = Path.GetDirectoryName(destination);
            if (directory is not null)
                Directory.CreateDirectory(directory);
            File.WriteAllBytes(destination, data);
        }
        // The version marker is only updated after all companion files are written, so an interrupted extraction re-extracts on next launch.
        // 所有伴生文件写完才更新版本标记，中断后下次启动仍会重新解包。
        File.WriteAllText(marker, CompanionData.CompanionVersion);
    }
#endif
}

// WinUI 3 Application subclass — handles unhandled exceptions, command-line arguments, and window creation.
// WinUI 3 Application 子类 — 处理未捕获异常、命令行参数、窗口创建
public sealed partial class CMCApp : Application
{
    readonly string[] args;
    readonly LauncherLinkActivation? activation;
    MainWindow? window;

    public CMCApp(string[] arguments, LauncherLinkActivation? activation = null)
    {
        args = arguments;
        this.activation = activation;
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            try
            {
                File.AppendAllText(
                    Path.Combine(Path.GetTempPath(), "CMCLauncher.WinUI-error.log"),
                    DateTime.Now + " " + e.Exception + Environment.NewLine
                );
            }
            catch { }
        };
    }

    // Verification mode also launches a real window; failure details are written to the specified directory before the app exits.
    // 验证模式也启动真实窗口，失败信息写入指定目录后退出应用。
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new MainWindow(this.args, activation);
        if (!window.Verifying)
        {
            window.Activate();
            return;
        }
        var directory = Path.GetFullPath(this.args[1]);
        Directory.CreateDirectory(directory);
        try
        {
            window.ShowVerificationWindow();
            await Task.Delay(600);
            if (this.args[0] == "--verify-datapack-ui")
                await window.VerifyDataPackUi(directory);
            else if (this.args[0] == "--verify-cms-ui")
                await window.VerifyCmsUi(directory);
            else
                await window.VerifyUi(directory);
            File.WriteAllText(Path.Combine(directory, "completed.txt"), "Verification completed.");
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "failure.txt"), ex.ToString());
            Environment.ExitCode = 1;
        }
        // Unload the verification tree and let queued XAML work drain before closing its HWND.
        await DrainVerificationQueue();
        window.Content = null;
        await DrainVerificationQueue();
        // 全量验证反复替换页面，在 UI 调度器仍可用时释放已卸载页面的原生引用。
        // Release detached pages while the UI dispatcher can still process native cleanup.
        GC.Collect();
        await Task.Run(GC.WaitForPendingFinalizers);
        await DrainVerificationQueue();
        window.Close();

        Task DrainVerificationQueue()
        {
            var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!window.DispatcherQueue.TryEnqueue(
                DispatcherQueuePriority.Low, () => drained.TrySetResult()))
                drained.TrySetResult();
            return drained.Task;
        }
    }
}
