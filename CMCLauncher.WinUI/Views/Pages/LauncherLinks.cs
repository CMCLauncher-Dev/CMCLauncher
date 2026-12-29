// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// WinUI 主窗口扩展：处理启动器链接（cmclauncher:// 协议）的接收与响应，
// 包括本地构建窗口替换、聚焦窗口、下载指定版本、解析并启动目标实例，
// 以及 OAuth 回调占位。
//
// WinUI main window extension: handles receiving and responding to launcher
// links (cmclauncher:// protocol), including local-build window replacement,
// focusing the window, downloading a specified version, resolving and
// launching a target instance, and an OAuth callback placeholder.
// ============================================================================

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    private readonly TaskCompletionSource launcherLinkStartupReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal LauncherLinkActivation? LinkActivation { get; private set; }

    internal async Task ReceiveLauncherLinksAsync(LauncherLinkActivation activation)
    {
        activation.SetAiAgentPermission(() => store.Config.Settings.AllowAiAgentControl);
        LinkActivation = activation;
        activation.SetMcpEnabled(store.Config.Settings.AllowAiAgentControl);
        try
        {
            await foreach (var link in activation.ReadAllAsync())
            {
                if (link.FromAiAgent && !store.Config.Settings.AllowAiAgentControl)
                    continue;
                try { await OpenLauncherLinkAsync(link); }
                catch (OperationCanceledException) when (updateLifetime.IsCancellationRequested) { return; }
                catch (Exception error) { await Error(error); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private bool CanReplaceLocalWindow() =>
        !dialogOpen && task is null && backgroundWork.Count == 0 && !AnyGameLaunching &&
        !runningGames.Active.Any() && !updatingModpack && ActiveFrpc?.Running != true && !terracotta.Connected;

    private async Task OpenLauncherLinkAsync(LauncherLink link)
    {
        if (link.Action == LauncherLinkAction.ReplaceLocalWindow)
        {
            if (!CanReplaceLocalWindow())
                return;

            CaptureWindowPlacement();
            await store.Save();
            if (CanReplaceLocalWindow())
                Close();
            return;
        }

        // OAuth providers can consume this typed callback once they implement state validation.
        if (link.Action == LauncherLinkAction.OAuthCallback)
            return;

        if (launcherExitBehavior == "reopen")
            launcherExitBehavior = null;
        AppWindow.Show(true);
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
            presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
            presenter.Restore();
        Activate();
        WindowsLauncherProtocol.RequestWindowForeground(WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (link.Action == LauncherLinkAction.Focus)
            return;
        await launcherLinkStartupReady.Task.WaitAsync(updateLifetime.Token);
        if (link.FromAiAgent && !store.Config.Settings.AllowAiAgentControl)
            return;
        bool ControlAllowed() => store.Config.Settings.AllowAiAgentControl;
        if (link.Action is LauncherLinkAction.OpenPage or LauncherLinkAction.ShowLogs)
        {
            if (!link.FromAiAgent)
                return;
            var logs = link.Action == LauncherLinkAction.ShowLogs;
            if (logs && !await link.ConfirmAsync(ControlAllowed,
                () => ConfirmLinkAsync(Ui("Runtime logs"), "MCP · " + Ui("Runtime logs"), true)))
                return;
            if (!store.Config.Settings.AllowAiAgentControl)
                return;
            page = logs ? "logs" : LauncherMcpServer.PageRoute(link.Target, winUI: true);
            await RenderAsync();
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
            page = "downloads";
            await RenderAsync(requestedGameVersion: link.Target);
            return;
        }

        await importedMetadataLoad;
        if (link.FromAiAgent && !store.Config.Settings.AllowAiAgentControl)
            return;
        var matches = LauncherLink.ResolveInstances(store.Config.Instances, link.Target);
        if (matches.Length != 1)
        {
            Report(Ui(matches.Length == 0 ? "Minecraft instance not found" : "Multiple Minecraft instances match") +
                ": " + link.Target);
            return;
        }
        if (link.Action is not (LauncherLinkAction.Launch or LauncherLinkAction.SelectInstance))
            return;
        var instance = matches[0];
        var select = link.Action == LauncherLinkAction.SelectInstance;
        var title = select ? "Switch selected instance" : "Launch Minecraft";
        var message = (link.FromAiAgent ? "MCP · " : "") + $"{instance.Name} · {instance.GameVersion}";
        if (!await link.ConfirmAsync(ControlAllowed, () => ConfirmLinkAsync(Ui(title), message, link.FromAiAgent)) ||
            !store.Config.Instances.Contains(instance))
            return;
        if (select)
        {
            if (AnyGameLaunching)
                return;
            await SelectInstance(instance);
            page = "home";
            await RenderAsync();
        }
        else
            await Launch(instance);
    }

    private async Task<bool> ConfirmLinkAsync(string title, string message, bool fromAgent)
    {
        while (dialogOpen)
            await Task.Delay(150, updateLifetime.Token);
        if (fromAgent && !store.Config.Settings.AllowAiAgentControl)
            return false;
        dialogOpen = true;
        try { return await ConfirmPluginAsync(title, message, default); }
        finally { dialogOpen = false; }
    }
}
