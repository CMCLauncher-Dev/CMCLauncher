// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：桌面更新部分，处理启动器桌面版本的更新检查与安装。
//
// Main  window  (partial):  the  desktop  updates  part,  handling  launcher 
// desktop  version  update  checking  and  installation.
// ============================================================================

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    bool checkingUpdate;
    bool installingDesktopUpdate;

    async Task CheckDesktopUpdates(bool interactive)
    {
        if (checkingUpdate || Verifying)
            return;
        checkingUpdate = true;
        try
        {
            using var http = LauncherUpdates.CreateClient(session.Store.Config.Settings);
            var updates = new LauncherUpdates(http);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var release = await updates.Check(
                LauncherUpdates.CurrentVersion,
                session.Store.Config.Settings.ReceiveBetaUpdates,
                false,
                timeout.Token,
                DesktopUpdateInstaller.Rid
            );
            if (release == null)
            {
                if (interactive)
                    ShowToast(Ui("No updates available."));
                return;
            }
            var installable = release.Asset != null && !DesktopUpdateInstaller.PackageManaged
                && string.Equals(Path.GetFileName(Environment.ProcessPath), DesktopUpdateInstaller.ExecutableName,
                    StringComparison.OrdinalIgnoreCase);
            var detail = installable
                ? Ui("The update downloads in the background. Running games can stay open. You will be asked before any unfinished tasks are interrupted.")
                : Ui("This release requires a manual download. Open its release notes.");
            if (!await Confirm("Update available", release.Version + "\n" + detail + "\n" + release.Notes))
                return;
            if (!installable || release.Asset is not { } asset)
            {
                Open(release.Page.ToString());
                return;
            }
            var directory = Path.Combine(
                Path.GetTempPath(),
                "cmcl-desktop-update-" + Guid.NewGuid().ToString("N")
            );
            Directory.CreateDirectory(directory);
            installingDesktopUpdate = true;
            var ready = false;
            var handoff = false;
            try
            {
                var stage = Path.Combine(directory, "stage");
                await session.Run(
                    "Install launcher update",
                    async ct =>
                    {
                        var package = Path.Combine(directory, asset.Name);
                        await updates.Download(
                            asset,
                            package,
                            null,
                            ct,
                            session.Store.Config.Settings.DownloadMirror
                        );
                        await DesktopUpdateInstaller.Stage(package, stage, ct);
                        ready = true;
                    },
                    backgroundKey: "launcher-update"
                );
                if (!ready)
                    return;
                if (session.HasWorkToInterrupt && !await Dialog(
                    "Restart launcher to update?",
                    T("Unfinished tasks and game launches will be interrupted. Games already running will stay open."),
                    true, confirmLabel: "Interrupt tasks and update"))
                    return;

                await session.StopTasksForLauncherUpdate();
                await session.Save();
                DesktopUpdateInstaller.Start(stage, AppContext.BaseDirectory);
                handoff = true;
                Close();
            }
            finally
            {
                if (!handoff)
                {
                    installingDesktopUpdate = false;
                    session.AllowTasksAfterFailedLauncherUpdate();
                    if (Directory.Exists(directory))
                        Directory.Delete(directory, true);
                }
            }
        }
        catch (Exception ex)
        {
            session.Log("WARN", "Desktop update check: " + ex.Message);
            if (interactive)
                await Error(ex);
        }
        finally
        {
            checkingUpdate = false;
        }
    }
}