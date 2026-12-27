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
    // 关于页面和更新检查共用发布标记，未标记的开发版不请求更新。
    // Share the release marker between About and the updater. Unmarked development builds skip network checks.
    static readonly bool IsLauncherRelease = typeof(MainWindow).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>()
        .Any(metadata => metadata.Key == "LauncherIsRelease" && metadata.Value == "true");

    bool checkingUpdate;

    async Task CheckDesktopUpdates(bool interactive)
    {
        if (!IsLauncherRelease || checkingUpdate || Verifying)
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
            if (!await Confirm("Update available", release.Version + "\n" + release.Notes))
                return;
            session.EnsureFilesIdle();
            if (
                release.Asset == null
                || DesktopUpdateInstaller.PackageManaged
                || !string.Equals(
                    Path.GetFileName(Environment.ProcessPath),
                    DesktopUpdateInstaller.ExecutableName,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                Open(release.Page.ToString());
                return;
            }
            var directory = Path.Combine(
                Path.GetTempPath(),
                "cmcl-desktop-update-" + Guid.NewGuid().ToString("N")
            );
            Directory.CreateDirectory(directory);
            var ready = false;
            try
            {
                var stage = Path.Combine(directory, "stage");
                await session.Run(
                    "Install launcher update",
                    async ct =>
                    {
                        var package = Path.Combine(directory, release.Asset.Name);
                        await updates.Download(
                            release.Asset,
                            package,
                            null,
                            ct,
                            session.Store.Config.Settings.DownloadMirror
                        );
                        await DesktopUpdateInstaller.Stage(package, stage, ct);
                        ready = true;
                    }
                );
                if (ready)
                {
                    DesktopUpdateInstaller.Start(stage, AppContext.BaseDirectory);
                    Close();
                }
            }
            finally
            {
                if (!ready && Directory.Exists(directory))
                    Directory.Delete(directory, true);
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