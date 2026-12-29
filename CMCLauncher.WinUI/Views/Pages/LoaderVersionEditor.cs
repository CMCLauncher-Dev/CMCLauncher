// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 联动游戏版本、加载器和构建版本选择器，确认后应用实例配置。
// Keep game, loader and build choices in sync and apply the confirmed instance settings.
// ============================================================================
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    async Task EditInstanceRuntime(Instance instance)
    {
        EnsureGameFilesIdle();
        if (selected != instance || page != "version-settings" || kind != "overview" || dialogOpen)
            return;

        var games = cachedVersions.Select(version => version.Id).Prepend(instance.GameVersion).Distinct().ToArray();
        string[] loaders = ["vanilla", "fabric", "forge", "neoforge"];
        var gamePicker = new ComboBox { Header = "Minecraft", ItemsSource = games, SelectedIndex = 0 };
        var loaderPicker = new ComboBox { Header = Ui("Loader"), ItemsSource = new[] { Ui("Vanilla"), "Fabric", "Forge", "NeoForge" },
            SelectedIndex = Array.IndexOf(loaders, instance.Loader) };
        var buildPicker = new ComboBox { Header = Ui("Loader version") };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var gameStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var hint = Text("Mods and saves are preserved. Check their compatibility before launching with the new configuration.", 12);
        hint.TextWrapping = TextWrapping.Wrap;
        foreach (var picker in new[] { gamePicker, loaderPicker, buildPicker })
        {
            picker.HorizontalAlignment = HorizontalAlignment.Stretch;
            picker.MaxDropDownHeight = 320;
        }
        var fields = new Grid { ColumnSpacing = 10 };
        foreach (var picker in new[] { gamePicker, loaderPicker, buildPicker })
        {
            Grid.SetColumn(picker, fields.Children.Count);
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fields.Children.Add(picker);
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = lightTheme ? ElementTheme.Light : ElementTheme.Dark,
            Title = Ui("Edit instance"),
            Content = new StackPanel { Spacing = 10, Children = { fields, gameStatus, status, hint } },
            PrimaryButtonText = Ui("Start modification"),
            CloseButtonText = Ui("Cancel"),
            IsPrimaryButtonEnabled = false,
        };
        string[] builds = [];
        using var editorLifetime = new CancellationTokenSource();
        CancellationTokenSource? lookup = null;
        var refreshingGames = false;
        buildPicker.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = buildPicker.SelectedIndex >= 0;
        gamePicker.SelectionChanged += async (_, _) =>
        {
            if (!refreshingGames)
                await RefreshBuilds();
        };
        loaderPicker.SelectionChanged += async (_, _) => await RefreshBuilds();
        dialogOpen = true;
        try
        {
            var result = dialog.ShowAsync();
            if (cachedVersions.Count == 0)
                _ = LoadGames();
            _ = RefreshBuilds();
            if (await result != ContentDialogResult.Primary || buildPicker.SelectedIndex < 0)
                return;
        }
        finally
        {
            editorLifetime.Cancel();
            dialogOpen = false;
        }

        var game = games[gamePicker.SelectedIndex];
        var loader = loaders[loaderPicker.SelectedIndex];
        var build = builds[buildPicker.SelectedIndex];
        if (game == instance.GameVersion && loader == instance.Loader
            && LauncherCore.LoaderBuildLabel(game, loader, build) == LauncherCore.LoaderBuildLabel(game, loader, instance.LoaderVersion ?? ""))
            return;
        EnsureGameFilesIdle();
        var applied = false;
        TaskDrawer.IsPaneOpen = true;
        await Run(async ct =>
        {
            await Task.Run(async () =>
            {
                Report(Ui("Preparing instance changes…"));
                await core.ChangeInstanceRuntime(instance, game, loader, build, ct);
            }, ct);
            applied = true;
        }, Ui("Edit instance"), targets: WorkTargets.Runtime(store.GameDirectory(instance)));
        if (applied && selected == instance && page == "version-settings" && kind == "overview")
            await RenderAsync();

        static void SetStatus(TextBlock label, string message)
        {
            label.Text = message;
            label.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        async Task LoadGames()
        {
            var ct = editorLifetime.Token;
            SetStatus(gameStatus, Ui("Find Minecraft versions"));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                var versions = await Task.Run(() => fetchVersions(timeout.Token), timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                cachedVersions = versions;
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
            dialog.IsPrimaryButtonEnabled = false;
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
                string[] available = loader == "vanilla" ? [""] : (await Task.Run(() => core.LoaderBuilds(game, loader, request.Token), request.Token))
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
