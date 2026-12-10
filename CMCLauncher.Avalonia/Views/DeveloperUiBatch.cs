using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    async Task ExportAllUiPages()
    {
        if (exportingUi || !session.Store.Config.Settings.DeveloperMode)
            return;
        exportingUi = true;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Ui("Choose export folder"),
                AllowMultiple = false,
            });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } destination)
                return;
            using var cancellation = new CancellationTokenSource();
            uiBatchCancellation = cancellation;
            var instance = session.Selected;
            var schematics = instance != null && await Task.Run(() => SchematicManager.EnsureDirectory(session.Store, instance) != null);
            var routes = UiAssetBatch.Routes(false, Market.Tools.Select(plugin => plugin.Manifest.Id), instance != null, schematics).ToArray();
            var result = await CaptureUiBatch(destination, routes, cancellation.Token);
            ShowToast($"{Ui(result.Cancelled ? "Export stopped" : "Export completed")} · {result.Completed}/{routes.Length} · {result.Directory}");
        }
        catch (Exception ex)
        {
            session.Log("ERROR", ex.ToString());
            ShowToast($"{Ui("Export failed")} · {ex.Message}");
        }
        finally
        {
            uiBatchCancellation = null;
            exportingUi = false;
        }
    }

    async Task<UiExportBatchResult> CaptureUiBatch(string destination, IReadOnlyList<string> routes, CancellationToken token)
    {
        var origin = route;
        var originalGroup = expandedNavigation;
        var originalGroups = new HashSet<string>(expandedGroups);
        var originalOffset = uiExportScroll.Offset;
        var expected = route;
        var revision = generation;
        var scroll = uiExportScroll;
        bool OwnsPage() => expected == route && revision == generation;
        void Validate()
        {
            token.ThrowIfCancellationRequested();
            if (!OwnsPage())
                throw new OperationCanceledException();
        }

        async Task OpenRoute(string target)
        {
            expected = target;
            revision = generation + 1;
            await Navigate(target);
            Validate();
        }

        try
        {
            return await UiAssetBatch.WriteAsync(destination, routes, async target =>
            {
                Validate();
                scroll = uiExportScroll;
                if (target.StartsWith("instance-settings:", StringComparison.Ordinal) && session.Selected is { } instance)
                {
                    await OpenRoute("instances");
                    var section = target["instance-settings:".Length..];
                    if (section == "overview")
                        await InstanceSettings();
                    else if (section == "worlds")
                        await WorldsPage(instance);
                    else if (section == "schematics")
                        await SchematicsPage(instance);
                    else
                        await ContentPage(instance, section);
                    expected = "instance-settings";
                }
                else if (target == "tasks")
                {
                    await OpenRoute("home");
                    await Navigate("tasks");
                    expected = "home";
                }
                else
                {
                    await OpenRoute(target);
                }
                Validate();
                await Task.Delay(DesktopMotion.PageCrossFade, token);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                if (target == "tasks" && drawer.Pane is Control pane)
                    scroll = pane.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() ?? uiExportScroll;
                Validate();
            }, () => scroll.Offset.Y, () => Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height),
                () => scroll.Viewport.Height, async y =>
                {
                    Validate();
                    scroll.Offset = new Vector(scroll.Offset.X, y);
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                }, (folder, id) => WriteUiExport(folder, DescribeUi(), null, false, id, Validate), token);
        }
        finally
        {
            if (OwnsPage())
            {
                await Navigate(origin);
                expandedNavigation = originalGroup;
                expandedGroups.Clear();
                foreach (var group in originalGroups)
                    expandedGroups.Add(group);
                SyncNavigation(false);
                await Dispatcher.UIThread.InvokeAsync(() => uiExportScroll.Offset = originalOffset, DispatcherPriority.Loaded);
            }
        }
    }
}
