// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口扩展（partial）：提供版本概览页的自动化验证方法。本文件验证版本设置"概览"标签页在不同窗口宽度下的卡片布局，以及名称、描述、图标三个独立编
// 辑对话框的行为，确保各编辑操作互不干扰且取消操作不会修改实例数据。
//
// Main  window  (partial):  provides  automated  verification  methods  for 
// the  version  overview  page.  Verifies  the  card  layout  of  the  version 
// settings  "Overview"  tab  at  different  window  widths,  and  the 
// behavior  of  the  three  independent  edit  dialogs  (name,  description, 
// icon),  ensuring  edit  operations  don't  interfere  with  each  other  and 
// cancel  doesn't  modify  instance  data.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

/// <summary>
/// 主窗口扩展（partial）：提供版本概览页的自动化验证方法。
/// 本文件验证版本设置"概览"标签页在不同窗口宽度下的卡片布局，
/// 以及名称、描述、图标三个独立编辑对话框的行为，
/// 确保各编辑操作互不干扰且取消操作不会修改实例数据。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// 验证版本概览页的布局与编辑功能，覆盖以下场景：
    /// - 740px 和 1280px 宽度下均显示身份、目录、管理、截图四张卡片
    /// - 卡片宽度不超出视口
    /// - 概览卡片提供"编辑名称""编辑描述""编辑图标"三个独立操作
    /// - 本地原版实例提供编辑、增量更新、导出和删除操作
    /// - Local vanilla instances offer edit, incremental update, export and delete actions.
    /// - 编辑名称不影响描述，编辑描述不影响名称
    /// - 图标编辑器不包含无关文本输入，取消后保留原有数据
    /// </summary>
    /// <param name="check">断言回调，接收验证结果（是否通过）和描述信息。</param>
    /// <param name="directory">截图输出目录。</param>
    async Task VerifyVersionOverview(Action<bool, string> check, string directory)
    {
        // 保存当前页面状态，以便在 finally 中恢复
        var savedPage = page;
        var savedKind = kind;
        var savedSelected = selected;
        var savedSelectedId = store.Config.SelectedInstanceId;
        var savedSize = AppWindow.Size;
        try
        {
            // 创建一个用于布局测试的固定实例
            selected = new Instance
            {
                Name = "Overview layout fixture",
                GameVersion = "1.21.1",
                Loader = "vanilla",
                Description = "Version information and file management",
            };
            // 导航到版本设置的概览标签页
            page = "version-settings";
            kind = "overview";
            // 在两种窗口宽度下分别验证布局
            foreach (var width in new[] { 740, 1280 })
            {
                // 调整窗口宽度并重新渲染
                AppWindow.Resize(new Windows.Graphics.SizeInt32(width, 820));
                await RenderAsync();
                // 等待页面内容完成挂载（最多 40 次 × 50ms = 2 秒）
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
                // 等待原生布局稳定
                await Task.Delay(500);
                ((FrameworkElement)Content).UpdateLayout();
                // 验证四张卡片（身份、目录、管理、截图）均可见且宽度大于 0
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
                // 验证所有卡片宽度不超出视口（允许 1px 误差）
                check(
                    PageBody
                        .Children.OfType<Border>()
                        .All(card =>
                            card.ActualWidth > 0 && card.ActualWidth <= PageViewport.ActualWidth + 1
                        ),
                    "general version settings cards fit the available width: " + width
                );
                // 获取概览卡片，验证其包含三个编辑按钮且顺序正确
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
                // 仅检查操作栏的直接子按钮，避免把开关和下拉框模板中的控件计入操作。
                // Inspect only direct action buttons so switch and combo box templates cannot affect the result.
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
                // 截图保存当前宽度下的版本概览布局
                await Capture(
                    Path.Combine(directory, "version-general-" + width + ".png"),
                    PageBody
                );
            }
            // 获取当前选中的实例，保存原始描述用于后续断言
            var instance = selected!;
            var originalDescription = instance.Description;
            // 替换实例编辑对话框委托，验证名称编辑对话框
            showInstanceEditDialog = dialog =>
            {
                // 获取对话框中的文本输入框
                var input = ((StackPanel)dialog.Content).Children.OfType<TextBox>().Single();
                // 验证对话框标题为"编辑名称"且输入框标签为"版本名称"
                check(
                    dialog.Title?.ToString() == Ui("Edit name")
                        && input.Header?.ToString() == Ui("Version name"),
                    "name editor contains only its own input"
                );
                // 修改名称并确认
                input.Text = "Renamed fixture";
                return Task.FromResult(ContentDialogResult.Primary);
            };
            // 触发名称编辑
            await EditInstance("name");
            // 验证名称已更新且描述未被修改
            check(
                instance.Name == "Renamed fixture" && instance.Description == originalDescription,
                "editing the name leaves the description unchanged"
            );
            // 替换对话框委托，验证描述编辑对话框
            showInstanceEditDialog = dialog =>
            {
                var input = ((StackPanel)dialog.Content).Children.OfType<TextBox>().Single();
                // 验证对话框标题为"编辑描述"且输入框支持多行
                check(
                    dialog.Title?.ToString() == Ui("Edit description") && input.AcceptsReturn,
                    "description editor has its own multiline input"
                );
                // 修改描述并确认
                input.Text = "Updated description";
                return Task.FromResult(ContentDialogResult.Primary);
            };
            // 触发描述编辑
            await EditInstance("description");
            // 验证描述已更新且名称未被修改
            check(
                instance.Name == "Renamed fixture" && instance.Description == "Updated description",
                "editing the description leaves the name unchanged"
            );
            // 替换对话框委托，验证图标编辑对话框
            showInstanceEditDialog = dialog =>
            {
                var panel = (StackPanel)dialog.Content;
                // 验证图标对话框标题正确、不包含文本输入框、且包含"恢复默认图标"按钮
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
                // 返回取消结果，模拟用户取消图标编辑
                return Task.FromResult(ContentDialogResult.None);
            };
            // 触发图标编辑（取消）
            await EditInstance("icon");
            // 验证取消后图标路径为空且名称、描述均保持不变
            check(
                instance.IconPath == null
                    && instance.Name == "Renamed fixture"
                    && instance.Description == "Updated description",
                "canceling the icon editor preserves existing instance details"
            );
        }
        finally
        {
            // 恢复原始对话框委托
            showInstanceEditDialog = async dialog => await dialog.ShowAsync();
            // 恢复所有保存的页面状态
            selected = savedSelected;
            store.Config.SelectedInstanceId = savedSelectedId;
            kind = savedKind;
            page = savedPage;
            AppWindow.Resize(savedSize);
            // 保存配置并重新渲染以恢复界面
            await store.Save();
            await RenderAsync();
        }
    }
}