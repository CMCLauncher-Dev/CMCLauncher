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
        var instance = matches[0];
        if (await Confirm("Launch Minecraft", $"{instance.Name} · {instance.GameVersion}") &&
            (!link.FromAiAgent || session.Store.Config.Settings.AllowAiAgentControl) &&
            session.Store.Config.Instances.Contains(instance))
            await session.LaunchInstance(instance);
    }
}
