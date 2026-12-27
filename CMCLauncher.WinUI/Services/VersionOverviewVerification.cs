// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 版本概览页的布局、管理操作和编辑对话框验证。
// Layout, management actions and editor checks for the version overview.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    /// <summary>
    /// 在 740 和 1280 像素宽度下检查四张卡片的布局及操作顺序。
    /// 验证名称和描述可独立编辑，取消图标编辑后保留原有数据。
    /// Check the four cards and action order at widths of 740 and 1280 pixels.
    /// Verify that name and description edits are independent and canceling the icon editor preserves both.
    /// </summary>
    /// <param name="check">记录断言结果及说明。 Records the assertion result and its description.</param>
    /// <param name="directory">截图输出目录。 Output directory for screenshots.</param>
    async Task VerifyVersionOverview(Action<bool, string> check, string directory)
    {
        var savedPage = page;
        var savedKind = kind;
        var savedSelected = selected;
        var savedSelectedId = store.Config.SelectedInstanceId;
        var savedSize = AppWindow.Size;
        try
        {
            // 两种窗口宽度共用同一原版实例，确保可用操作一致。
            // Use the same vanilla instance at both widths so the available actions stay consistent.
            selected = new Instance
            {
                Name = "Overview layout fixture",
                GameVersion = "1.21.1",
                Loader = "vanilla",
                Description = "Version information and file management",
            };
            page = "version-settings";
            kind = "overview";
            foreach (var width in new[] { 740, 1280 })
            {
                AppWindow.Resize(new Windows.Graphics.SizeInt32(width, 820));
                await RenderAsync();
                // 等待页面内容挂载，最多轮询 40 次，每次间隔 50 毫秒。
                // Wait for the page content to mount, polling up to 40 times at 50 ms intervals.
                for (
                    var attempt = 0;
                    attempt < 40
                        && !(
                            PageFrame.Content is LauncherContentPage current
                            && ReferenceEquals(current.Content, PageBody)
                        );
                    attempt++
                )
                    await Task.Delay(50);
                await Task.Delay(500);
                ((FrameworkElement)Content).UpdateLayout();
                check(
                    new[]
                    {
                        "instance-overview",
                        "instance-directory",
                        "instance-management",
                        "instance-screenshots",
                    }.All(tag =>
                        Descendants(PageFrame)
                            .OfType<Border>()
                            .Any(card => card.Tag?.ToString() == tag && card.ActualWidth > 0)
                    ),
                    "general version settings displays separate identity, directory, management and screenshot cards: "
                        + width
                );
                // 布局取整可能产生 1 像素的误差。
                // Allow one pixel for layout rounding.
                check(
                    PageBody
                        .Children.OfType<Border>()
                        .All(card =>
                            card.ActualWidth > 0 && card.ActualWidth <= PageViewport.ActualWidth + 1
                        ),
                    "general version settings cards fit the available width: " + width
                );
                var overview = PageBody
                    .Children.OfType<Border>()
                    .Single(card => card.Tag?.ToString() == "instance-overview");
                check(
                    Descendants(overview)
                        .OfType<Button>()
                        .Select(button => button.Content?.ToString())
                        .SequenceEqual(
                            new[] { Ui("Edit name"), Ui("Edit description"), Ui("Edit icon") }
                        ),
                    "overview provides three separate editing actions: " + width
                );
                // 只统计操作栏的直接子按钮，排除下拉框等控件模板中的按钮。
                // Count only direct action buttons to exclude buttons inside control templates.
                var management = PageBody
                    .Children.OfType<Border>()
                    .Single(card => card.Tag?.ToString() == "instance-management");
                var actions = Descendants(management).OfType<FlowPanel>().Single();
                var labels = actions.Children.OfType<Button>().Select(button => button.Content?.ToString()).ToArray();
                check(
                    labels.SequenceEqual(new[]
                    {
                        Ui("Edit instance"),
                        Ui("Incremental modpack update"),
                        Ui("Export modpack"),
                        Ui("Delete version"),
                    }),
                    $"version management actions at {width}px: {string.Join(", ", labels)}"
                );
                await Capture(
                    Path.Combine(directory, "version-general-" + width + ".png"),
                    PageBody
                );
            }
            var instance = selected!;
            var originalDescription = instance.Description;
            // 模拟确认名称和描述编辑，分别检查另一个字段是否保持不变。
            // Confirm each edit separately and verify that the other field is unchanged.
            showInstanceEditDialog = dialog =>
            {
                var input = ((StackPanel)dialog.Content).Children.OfType<TextBox>().Single();
                check(
                    dialog.Title?.ToString() == Ui("Edit name")
                        && input.Header?.ToString() == Ui("Version name"),
                    "name editor contains only its own input"
                );
                input.Text = "Renamed fixture";
                return Task.FromResult(ContentDialogResult.Primary);
            };
            await EditInstance("name");
            check(
                instance.Name == "Renamed fixture" && instance.Description == originalDescription,
                "editing the name leaves the description unchanged"
            );
            showInstanceEditDialog = dialog =>
            {
                var input = ((StackPanel)dialog.Content).Children.OfType<TextBox>().Single();
                check(
                    dialog.Title?.ToString() == Ui("Edit description") && input.AcceptsReturn,
                    "description editor has its own multiline input"
                );
                input.Text = "Updated description";
                return Task.FromResult(ContentDialogResult.Primary);
            };
            await EditInstance("description");
            check(
                instance.Name == "Renamed fixture" && instance.Description == "Updated description",
                "editing the description leaves the name unchanged"
            );
            // 取消图标编辑后，前两次确认的修改应当保留。
            // Canceling the icon edit must preserve both previously confirmed changes.
            showInstanceEditDialog = dialog =>
            {
                var panel = (StackPanel)dialog.Content;
                check(
                    dialog.Title?.ToString() == Ui("Edit icon")
                        && !panel.Children.OfType<TextBox>().Any()
                        && Descendants(panel)
                            .OfType<Button>()
                            .Any(button =>
                                button.Content?.ToString() == Ui("Restore default icon")
                            ),
                    "icon editor contains image actions without unrelated text inputs"
                );
                return Task.FromResult(ContentDialogResult.None);
            };
            await EditInstance("icon");
            check(
                instance.IconPath == null
                    && instance.Name == "Renamed fixture"
                    && instance.Description == "Updated description",
                "canceling the icon editor preserves existing instance details"
            );
        }
        finally
        {
            // 即使断言失败，也要恢复对话框、实例选择、页面和窗口尺寸。
            // Restore the dialog, selection, page and window size even if a check fails.
            showInstanceEditDialog = async dialog => await dialog.ShowAsync();
            selected = savedSelected;
            store.Config.SelectedInstanceId = savedSelectedId;
            kind = savedKind;
            page = savedPage;
            AppWindow.Resize(savedSize);
            await store.Save();
            await RenderAsync();
        }
    }
}
