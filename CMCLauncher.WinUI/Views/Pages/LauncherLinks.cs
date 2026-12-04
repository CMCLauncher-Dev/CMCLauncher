namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    internal async Task ReceiveLauncherLinksAsync(LauncherLinkActivation activation)
    {
        try
        {
            await importedMetadataLoad;
            await foreach (var link in activation.ReadAllAsync())
            {
                try { await OpenLauncherLinkAsync(link); }
                catch (Exception error) { await Error(error); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private bool CanReplaceLocalWindow() =>
        !dialogOpen && task is null && backgroundWork.Count == 0 && !AnyGameLaunching &&
        !runningGames.Active.Any() && !updatingModpack && !frpc.Running && !terracotta.Connected;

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
        if (link.Action == LauncherLinkAction.Download)
        {
            page = "downloads";
            await RenderAsync(requestedGameVersion: link.Target);
            return;
        }

        var matches = LauncherLink.ResolveInstances(store.Config.Instances, link.Target);
        if (matches.Length != 1)
        {
            Report(Ui(matches.Length == 0 ? "Minecraft instance not found" : "Multiple Minecraft instances match") +
                ": " + link.Target);
            return;
        }
        while (dialogOpen)
            await Task.Delay(150);
        var instance = matches[0];
        bool confirmed;
        dialogOpen = true;
        try
        {
            confirmed = await ConfirmPluginAsync(Ui("Launch Minecraft"), $"{instance.Name} · {instance.GameVersion}", default);
        }
        finally { dialogOpen = false; }

        if (confirmed && store.Config.Instances.Contains(instance))
            await Launch(instance);
    }
}
