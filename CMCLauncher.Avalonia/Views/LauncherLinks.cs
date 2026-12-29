// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Avalonia 主窗口扩展：处理启动器链接（cmclauncher:// 协议）的接收与响应，
// 包括聚焦窗口、下载指定版本、解析并启动目标实例，以及 OAuth 回调占位。
//
// Avalonia main window extension: handles receiving and responding to launcher
// links (cmclauncher:// protocol), including focusing the window, downloading
// a specified version, resolving and launching a target instance, and an
// OAuth callback placeholder.
// ============================================================================

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    private async Task ReceiveLauncherLinksAsync(LauncherLinkActivation activation)
    {
        activation.SetAiAgentPermission(() => session.Store.Config.Settings.AllowAiAgentControl);
        activation.SetMcpEnabled(session.Store.Config.Settings.AllowAiAgentControl);
        try
        {
            await foreach (var link in activation.ReadAllAsync())
            {
                if (closing)
                    return;
                if (link.FromAiAgent && !session.Store.Config.Settings.AllowAiAgentControl)
                    continue;
                try { await OpenLauncherLinkAsync(link); }
                catch (Exception error) { await Error(error); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task OpenLauncherLinkAsync(LauncherLink link)
    {
        // OAuth providers can consume this typed callback once they implement state validation.
        if (link.Action == LauncherLinkAction.OAuthCallback)
            return;

        Show();
        if (WindowState == global::Avalonia.Controls.WindowState.Minimized)
            WindowState = global::Avalonia.Controls.WindowState.Normal;
        Activate();
#if WINDOWS
        if (TryGetPlatformHandle() is { } handle)
            WindowsLauncherProtocol.RequestWindowForeground(handle.Handle);
#endif
        if (link.Action == LauncherLinkAction.Focus)
            return;
        bool ControlAllowed() => session.Store.Config.Settings.AllowAiAgentControl;
        if (link.Action is LauncherLinkAction.OpenPage or LauncherLinkAction.ShowLogs)
        {
            if (!link.FromAiAgent)
                return;
            var logs = link.Action == LauncherLinkAction.ShowLogs;
            if (logs && !await link.ConfirmAsync(ControlAllowed,
                () => Confirm("Runtime logs", "MCP · " + Ui("Runtime logs"))))
                return;
            if (session.Store.Config.Settings.AllowAiAgentControl)
                await Navigate(logs ? "logs" : LauncherMcpServer.PageRoute(link.Target, winUI: false));
            return;
        }
        // 将安装请求交给市场处理，避免把插件 ID 误当成游戏实例名。
        // Dispatch installation to the market before resolving a game instance by name.
        if (link.Action == LauncherLinkAction.InstallPlugin)
        {
            await InstallPluginLinkAsync(link.Target);
            return;
        }
        if (link.Action == LauncherLinkAction.Download)
        {
            var revision = generation + 1;
            await Navigate("downloads");
            if (generation != revision)
                return;
            if (gameCatalog?.Any(version => version.Id == link.Target) == true)
                await GameInstallOptions(link.Target);
            else if (gameCatalog is not null)
                ShowToast(Ui("Minecraft version not found") + ": " + link.Target);
            return;
        }

        var matches = LauncherLink.ResolveInstances(session.Store.Config.Instances, link.Target);
        if (matches.Length != 1)
        {
            ShowToast(Ui(matches.Length == 0 ? "Minecraft instance not found" : "Multiple Minecraft instances match") +
                ": " + link.Target);
            return;
        }
        if (link.Action is not (LauncherLinkAction.Launch or LauncherLinkAction.SelectInstance))
            return;
        var instance = matches[0];
        var select = link.Action == LauncherLinkAction.SelectInstance;
        var title = select ? "Switch selected instance" : "Launch Minecraft";
        var message = (link.FromAiAgent ? "MCP · " : "") + $"{instance.Name} · {instance.GameVersion}";
        if (!await link.ConfirmAsync(ControlAllowed, () => Confirm(title, message)) ||
            !session.Store.Config.Instances.Contains(instance))
            return;
        if (select)
        {
            if (session.Launching)
                return;
            session.Selected = instance;
            await session.Save();
            await Navigate("home");
        }
        else
            await session.LaunchInstance(instance);
    }
}
