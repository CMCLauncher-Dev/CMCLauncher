// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Avalonia 前端（Linux/macOS）的入口程序：处理启动参数（桌面更新安装器、
// 游戏退出看门狗、平台运行时校验）、平台初始化（Windows 内存优化 worker、
// Linux OpenSSL 依赖检查）、启动失败诊断日志，以及 Avalonia App 构建。
//
// Entry point for the Avalonia frontend (Linux/macOS): handles startup
// arguments (desktop update installer, game exit watchdog, platform runtime
// verification), platform initialization (Windows memory optimization worker,
// Linux OpenSSL dependency checks), startup failure diagnostics, and the
// Avalonia App builder.
// ============================================================================

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using CMCLauncher.Avalonia.Views;
#if WINDOWS81
using Avalonia.Themes.Fluent;
#else
using FluentAvalonia.Styling;
#endif

namespace CMCLauncher.Avalonia;

internal static class Program
{
    internal const string LinuxDesktopId = "cmclauncher";

    public static string[] Arguments { get; private set; } = [];
    internal static LauncherLinkActivation? LinkActivation { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        if (args is [LauncherMcpServer.Command])
        {
            Environment.ExitCode = LauncherMcpServer.Run();
            return;
        }
        try
        {
#if WINDOWS
            if (WindowsLauncherPlatform.TryRunMemoryOptimizationWorker(args, out var exitCode))
            {
                Environment.ExitCode = exitCode;
                return;
            }
#endif
            Run(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            try
            {
                var directory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CMCLauncher.Native",
                    "logs"
                );
                Directory.CreateDirectory(directory);
                var file = Path.Combine(directory, "startup-error.log");
                File.AppendAllText(
                    file,
                    DateTimeOffset.Now.ToString("O")
                        + Environment.NewLine
                        + ex
                        + Environment.NewLine
                );
                Console.Error.WriteLine("Startup diagnostics: " + file);
            }
            catch (Exception loggingError)
            {
                Console.Error.WriteLine(
                    "Cannot write startup diagnostics: " + loggingError.Message
                );
            }
            Environment.ExitCode = 1;
        }
    }

    static void Run(string[] args)
    {
#if WINDOWS
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 3))
            throw new PlatformNotSupportedException("This build requires Windows 8.1 or later.");
        WindowsLauncherPlatform.Initialize();
#else
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException(
                "On Windows, run CMCLauncher.WinUI. Avalonia is the Linux/macOS frontend."
            );
#endif
        if (DesktopUpdateInstaller.Handle(args))
            return;
        if (CMCLauncher.Platform.GameExitWatchdog.Handle(args))
            return;
        Arguments = args;
#if !WINDOWS
        if (OperatingSystem.IsMacOS())
            MacOSLauncherPlatform.Initialize();
        else if (OperatingSystem.IsLinux())
        {
            // Check before the first HTTPS call: the runtime otherwise aborts without a managed exception.
            foreach (var library in new[] { "libcrypto.so.3", "libssl.so.3" })
            {
                if (!NativeLibrary.TryLoad(library, out var handle))
                    throw new PlatformNotSupportedException(
                        "Cannot load "
                            + library
                            + ". Install OpenSSL 3 libraries (Fedora: openssl3-libs; Debian/Ubuntu: libssl3 or libssl3t64)."
                    );
                NativeLibrary.Free(handle);
            }
            LinuxLauncherPlatform.Initialize();
        }
#endif
        // CI can activate the published self-contained host without opening an AppKit window.
        if (args.Length == 2 && args[0] == "--verify-platform-runtime")
        {
            if (!string.Equals(args[1], DesktopUpdateInstaller.Rid, StringComparison.Ordinal))
                throw new PlatformNotSupportedException(
                    "The published runtime does not match the expected RID."
                );
            Console.WriteLine("Desktop runtime activated: " + DesktopUpdateInstaller.Rid);
            return;
        }
        var url = args.Length == 1 && LauncherLink.TryParse(args[0], out _) ? args[0] : null;
        var desktopLaunch = args.Length == 0 || (OperatingSystem.IsMacOS() &&
            args.Length == 1 && args[0].StartsWith("-psn_", StringComparison.Ordinal));
        using var activation = desktopLaunch || url is not null
            ? new LauncherLinkActivation(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))
            : null;
        if (activation is { IsPrimary: false })
        {
            var request = url ?? LauncherLink.Scheme + "://";
#if WINDOWS
            var forwarded = activation.TryForward(request, WindowsLauncherProtocol.AllowServerForeground);
#else
            var forwarded = activation.TryForward(request);
#endif
            if (!forwarded)
                Environment.ExitCode = 1;
            return;
        }
        if (url is not null)
            activation!.Enqueue(url);
        LinkActivation = activation;
#if WINDOWS
        if (args.Length == 0)
        {
            try
            {
                WindowsLauncherProtocol.Register(Path.Combine(AppContext.BaseDirectory, "CMCLauncher.Avalonia.exe"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Console.Error.WriteLine("Could not register the launcher URL protocol.");
            }
        }
#endif
        BuildApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
        if (OperatingSystem.IsLinux())
            builder.With(new X11PlatformOptions { WmClass = LinuxDesktopId });
        return builder;
    }
}

public sealed class App : Application
{
    public override void Initialize()
    {
#if WINDOWS81
        Styles.Add(new FluentTheme());
        Styles.Add(
            new global::Avalonia.Markup.Xaml.Styling.StyleInclude(
                new Uri("avares://CMCLauncher.Avalonia/")
            )
            {
                Source = new Uri(
                    "avares://Avalonia.Controls.ColorPicker/Themes/Fluent/Fluent.xaml"
                ),
            }
        );
#else
        Styles.Add(new FluentAvaloniaTheme());
#endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, args) =>
            {
                if (args is ProtocolActivatedEventArgs protocol)
                    Program.LinkActivation?.Enqueue(protocol.Uri.OriginalString);
                else if (args.Kind == ActivationKind.Reopen)
                    Program.LinkActivation?.Enqueue(LauncherLink.Scheme + "://");
            };
        }
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
