// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 依次打开可用页面并滚动截图，导出结束后按需恢复导航位置。
// Navigate and capture scrollable pages in sequence, restoring the original view when appropriate.
// ============================================================================
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    internal async Task ExportAllUiPages()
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
        var originalGroups = expandedGroups.ToArray();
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
            // 仅在导出仍控制当前页面时恢复原位置，避免覆盖用户主动进行的导航。
            // Restore the original position only if the export still owns the page, preserving manual navigation.
            if (OwnsPage())
            {
                page = origin;
                kind = originalKind;
                expandedGroups.Clear();
                expandedGroups.UnionWith(originalGroups);
                await RenderAsync();
                await WaitForUiExportLayout();
                PageViewport.ChangeView(offsetX, offsetY, null, true);
            }
        }
    }
}
