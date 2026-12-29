// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 联动游戏版本、加载器和构建版本选择器，确认后应用实例配置。
// Keep game, loader and build choices in sync and apply the confirmed instance settings.
// ============================================================================
using Avalonia.Controls;
using Avalonia.Media;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    async Task EditInstanceRuntime(Instance instance)
    {
        session.EnsureFilesIdle();
        var revision = instanceViewRevision;
        var games = (gameCatalog ?? []).Select(version => version.Id).Prepend(instance.GameVersion).Distinct().ToArray();
        string[] loaders = ["vanilla", "fabric", "forge", "neoforge"];
        var gamePicker = new ComboBox { ItemsSource = games, SelectedIndex = 0 };
        var loaderPicker = new ComboBox { ItemsSource = new[] { Ui("Vanilla"), "Fabric", "Forge", "NeoForge" },
            SelectedIndex = Array.IndexOf(loaders, instance.Loader) };
        var buildPicker = new ComboBox();
        var status = new TextBlock { IsVisible = false };
        var gameStatus = new TextBlock { IsVisible = false };
        var hint = T("Mods and saves are preserved. Check their compatibility before launching with the new configuration.");
        gameStatus.TextWrapping = status.TextWrapping = hint.TextWrapping = TextWrapping.Wrap;
        string[] builds = [];
        using var editorLifetime = new CancellationTokenSource();
        CancellationTokenSource? lookup = null;
        var refreshingGames = false;
        gamePicker.SelectionChanged += async (_, _) =>
        {
            if (!refreshingGames)
                await RefreshBuilds();
        };
        loaderPicker.SelectionChanged += async (_, _) => await RefreshBuilds();
        try
        {
            var result = Dialog("Edit instance", Stack(Field("Minecraft", gamePicker), Field("Loader", loaderPicker),
                Field("Loader version", buildPicker), gameStatus, status, hint), true, confirmLabel: "Start modification", requiredSelection: buildPicker);
            if (gameCatalog == null)
                _ = LoadGames();
            _ = RefreshBuilds();
            if (!await result || buildPicker.SelectedIndex < 0)
                return;
        }
        finally { editorLifetime.Cancel(); }

        var game = games[gamePicker.SelectedIndex];
        var loader = loaders[loaderPicker.SelectedIndex];
        var build = builds[buildPicker.SelectedIndex];
        if (game == instance.GameVersion && loader == instance.Loader
            && LauncherCore.LoaderBuildLabel(game, loader, build) == LauncherCore.LoaderBuildLabel(game, loader, instance.LoaderVersion ?? ""))
            return;
        session.EnsureFilesIdle();
        await Navigate("tasks");
        if (await session.Run("Edit instance", ct =>
            {
                session.ReportStatus(Ui("Preparing instance changes…"));
                return Task.Run(() => session.Core.ChangeInstanceRuntime(instance, game, loader, build, ct), ct);
            }, targets: WorkTargets.Runtime(session.Store.GameDirectory(instance)))
            && session.Selected == instance && route == "instance-settings" && revision == instanceViewRevision)
            await InstanceSettings();

        static void SetStatus(TextBlock label, string message)
        {
            label.Text = message;
            label.IsVisible = message.Length != 0;
        }

        async Task LoadGames()
        {
            var ct = editorLifetime.Token;
            SetStatus(gameStatus, Ui("Find Minecraft versions"));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                var versions = await Task.Run(() => session.Core.VersionCatalog(timeout.Token), timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                gameCatalog = versions.ToArray();
                var previousGame = gamePicker.SelectedItem as string ?? instance.GameVersion;
                games = versions.Select(version => version.Id).Prepend(instance.GameVersion).Distinct().ToArray();
                refreshingGames = true;
                try
                {
                    gamePicker.ItemsSource = games;
                    gamePicker.SelectedItem = previousGame;
                }
                finally { refreshingGames = false; }
                SetStatus(gameStatus, "");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    SetStatus(gameStatus, ex is OperationCanceledException
                        ? Ui("Minecraft version lookup timed out. Reopen the editor to retry.")
                        : ex.Message);
            }
        }

        async Task RefreshBuilds()
        {
            if (editorLifetime.IsCancellationRequested)
                return;
            // 切换版本后取消上次查询，避免迟到的响应覆盖当前列表。
            // Cancel the previous lookup so a late response cannot replace the current build list.
            lookup?.Cancel();
            using var request = CancellationTokenSource.CreateLinkedTokenSource(editorLifetime.Token);
            lookup = request;
            request.CancelAfter(TimeSpan.FromSeconds(20));
            buildPicker.ItemsSource = null;
            if (gamePicker.SelectedIndex < 0 || loaderPicker.SelectedIndex < 0)
            {
                lookup = null;
                return;
            }
            var game = games[gamePicker.SelectedIndex];
            var loader = loaders[loaderPicker.SelectedIndex];
            buildPicker.IsEnabled = loader != "vanilla";
            SetStatus(status, loader == "vanilla" ? "" : Ui("Find loader versions"));
            try
            {
                string[] available = loader == "vanilla" ? [""] : (await Task.Run(() => session.Core.LoaderBuilds(game, loader, request.Token), request.Token))
                    .ToArray();
                request.Token.ThrowIfCancellationRequested();
                builds = available;
                buildPicker.ItemsSource = loader == "vanilla" ? new[] { Ui("Vanilla") }
                    : builds.Select(build => LauncherCore.LoaderBuildLabel(game, loader, build)).ToArray();
                var current = game == instance.GameVersion && loader == instance.Loader
                    ? Array.FindIndex(builds, build => LauncherCore.LoaderBuildLabel(game, loader, build) == instance.LoaderVersion)
                    : -1;
                buildPicker.SelectedIndex = current >= 0 ? current : builds.Length > 0 ? 0 : -1;
                SetStatus(status, builds.Length == 0 ? Ui("No compatible loader versions are available.") : "");
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                if (ReferenceEquals(request, lookup) && !editorLifetime.IsCancellationRequested)
                    SetStatus(status, Ui("Loader lookup timed out. Select the loader again to retry."));
            }
            catch (Exception ex)
            {
                if (!request.IsCancellationRequested)
                    SetStatus(status, ex.Message);
            }
            finally
            {
                if (ReferenceEquals(request, lookup))
                    lookup = null;
            }
        }
    }
}
