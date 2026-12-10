using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    async Task ExportAllUiPages()
    {
        if (exportingUi || dialogOpen || !store.Config.Settings.DeveloperMode)
            return;
        exportingUi = true;
        try
        {
            if (FolderPickerNative.PickFolder(this) is not { Length: > 0 } destination)
                return;
            using var cancellation = new CancellationTokenSource();
            uiBatchCancellation = cancellation;
            var schematics = selected?.Loader is { Length: > 0 } loader && !loader.Equals("vanilla", StringComparison.OrdinalIgnoreCase);
            var routes = UiAssetBatch.Routes(true, Market.Tools.Select(plugin => plugin.Manifest.Id), selected != null, schematics).ToArray();
            var result = await CaptureUiBatch(destination, routes, cancellation.Token);
            ShowToast($"{Ui(result.Cancelled ? "Export stopped" : "Export completed")} · {result.Completed}/{routes.Length} · {result.Directory}",
                result.Failed == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("ERROR", ex.ToString());
            ShowToast($"{Ui("Export failed")} · {ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            uiBatchCancellation = null;
            exportingUi = false;
        }
    }

    async Task<UiExportBatchResult> CaptureUiBatch(string destination, IReadOnlyList<string> routes, CancellationToken token)
    {
        var origin = page;
        var originalKind = kind;
        var originalGroup = expandedNavigation;
        var originalGroups = new HashSet<string>(expandedGroups);
        var offsetX = PageViewport.HorizontalOffset;
        var offsetY = PageViewport.VerticalOffset;
        var expected = page;
        bool OwnsPage() => expected == page;
        void Validate()
        {
            token.ThrowIfCancellationRequested();
            if (!OwnsPage())
                throw new OperationCanceledException();
        }

        try
        {
            return await UiAssetBatch.WriteAsync(destination, routes, async target =>
            {
                Validate();
                if (target.StartsWith("instance-settings:", StringComparison.Ordinal))
                {
                    expected = "version-settings";
                    kind = target["instance-settings:".Length..];
                    if (kind == "worlds")
                        kind = "files";
                }
                else
                {
                    expected = target;
                    kind = originalKind;
                }
                page = expected;
                await RenderAsync();
                await WaitForUiExportLayout();
                Validate();
            }, () => PageViewport.VerticalOffset, () => PageViewport.ScrollableHeight, () => PageViewport.ViewportHeight,
                async y =>
                {
                    Validate();
                    if (Math.Abs(PageViewport.VerticalOffset - y) > .5)
                    {
                        PageViewport.ChangeView(0, y, null, true);
                        for (var attempt = 0; attempt < 20 && Math.Abs(PageViewport.VerticalOffset - y) > .5; attempt++)
                        {
                            await Task.Delay(16, token);
                            Validate();
                        }
                    }
                    ModpackDropRoot.UpdateLayout();
                }, (folder, id) => WriteUiExport(folder, DescribeUi(), null, false, id, Validate), token);
        }
        finally
        {
            if (OwnsPage())
            {
                page = origin;
                kind = originalKind;
                expandedNavigation = originalGroup;
                expandedGroups.Clear();
                foreach (var group in originalGroups)
                    expandedGroups.Add(group);
                await RenderAsync();
                await WaitForUiExportLayout();
                PageViewport.ChangeView(offsetX, offsetY, null, true);
            }
        }
    }
}
