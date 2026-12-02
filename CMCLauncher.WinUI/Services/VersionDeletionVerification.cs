// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口扩展（partial）：提供版本删除依赖关系的自动化验证方法。本文件验证当版本之间存在继承（inheritsFrom）依赖时，删除父版本会弹出依赖
// 警告对话框，且对话框中的红色删除确认按钮保持圆角、红色文字/边框及原生按钮模板，取消操作不会删除版本及其文件。
//
// Main  window  (partial):  provides  automated  verification  methods  for 
// version  deletion  dependencies.  Verifies  that  when  versions  have 
// inheritance  (inheritsFrom)  dependencies,  deleting  a  parent  version 
// shows  a  dependency  warning  dialog,  and  the  red  delete  confirmation 
// button  retains  rounded  corners,  red  text/border,  and  the  native 
// button  template;  cancel  does  not  delete  the  version  or  its  files.
// ============================================================================

using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

/// <summary>
/// 主窗口扩展（partial）：提供版本删除依赖关系的自动化验证方法。
/// 本文件验证当版本之间存在继承（inheritsFrom）依赖时，
/// 删除父版本会弹出依赖警告对话框，且对话框中的
/// 红色删除确认按钮保持圆角、红色文字/边框及原生按钮模板，
/// 取消操作不会删除版本及其文件。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// 验证版本删除依赖警告的行为，覆盖以下场景：
    /// - 依赖删除警告显示实际引用该版本的子版本名称
    /// - 红色删除确认按钮保持圆角（5px）
    /// - 圆角删除确认按钮保留红色文字和边框
    /// - 红色删除按钮继承现代原生按钮模板
    /// - 删除按钮渲染边框使用圆角值
    /// - 悬停状态下删除按钮仍保持圆角
    /// - 取消依赖警告后版本及其文件均被保留
    /// </summary>
    /// <param name="check">断言回调，接收验证结果（是否通过）和描述信息。</param>
    /// <param name="directory">截图输出目录。</param>
    async Task VerifyDeletionReasons(Action<bool, string> check, string directory)
    {
        // 定义父版本和子版本的 ID，子版本通过 inheritsFrom 依赖父版本
        var parentId = "deletion-dependency-parent";
        var childId = "deletion-dependency-child";
        // 在版本库中创建父版本的 JSON 描述文件
        await Store.AtomicJson(
            Store.SafePath(store.Library, $"versions/{parentId}/{parentId}.json"),
            new JsonObject { ["id"] = parentId }
        );
        // 创建子版本的 JSON 描述文件，其中 inheritsFrom 指向父版本，建立依赖关系
        await Store.AtomicJson(
            Store.SafePath(store.Library, $"versions/{childId}/{childId}.json"),
            new JsonObject { ["id"] = childId, ["inheritsFrom"] = parentId }
        );
        // 构造父版本实例对象
        var parent = new Instance
        {
            Name = parentId,
            VersionId = parentId,
            GameVersion = parentId,
            ImportRoot = store.Library,
            Directory = store.Library,
        };
        // 构造子版本实例对象，GameVersion 指向父版本 ID 以体现继承关系
        var child = new Instance
        {
            Name = childId,
            VersionId = childId,
            GameVersion = parentId,
            ImportRoot = store.Library,
            Directory = store.Library,
        };
        // 保存原始的删除对话框委托，以便在 finally 中恢复
        var saved = showVersionDeletionDialog;
        // 将父版本和子版本添加到配置中
        store.Config.Instances.AddRange([parent, child]);
        try
        {
            // 替换删除对话框委托，在对话框显示时执行各项断言
            showVersionDeletionDialog = async dialog =>
            {
                // 获取对话框内容面板
                var body = (StackPanel)((ScrollViewer)dialog.Content).Content;
                // 验证依赖删除警告中"删除文件"复选框被禁用（因存在依赖），
                // 且警告文本中包含实际引用该版本的子版本名称
                check(
                    body.Children.OfType<CheckBox>().Single().IsEnabled == false
                        && body.Children.OfType<TextBlock>().Any(t => t.Text.Contains(childId)),
                    "dependency deletion warning names the actual referencing version"
                );
                // 显示对话框（异步），等待 300ms 让对话框完成渲染
                var shown = dialog.ShowAsync();
                await Task.Delay(300);
                // 获取对话框中的主按钮（红色删除确认按钮）
                var primary = Descendants(dialog)
                    .OfType<Button>()
                    .Single(b => b.Name == "PrimaryButton");
                // 验证红色删除确认按钮的左上角和右下角圆角为 5px
                check(
                    primary.CornerRadius.TopLeft == 5 && primary.CornerRadius.BottomRight == 5,
                    "red delete confirmation button keeps rounded corners"
                );
                // 验证圆角删除确认按钮的前景色和边框色均引用红色文字画刷
                check(
                    ReferenceEquals(primary.Foreground, versionDeleteText)
                        && ReferenceEquals(primary.BorderBrush, versionDeleteText),
                    "rounded delete confirmation retains its red text and border"
                );
                // 验证红色删除按钮基于某个样式（BasedOn 不为空）且已应用模板
                check(
                    dialog.PrimaryButtonStyle.BasedOn != null && primary.Template != null,
                    "red delete button inherits the modern native button template"
                );
                // 获取按钮模板中的内容呈现器（ContentPresenter）
                var presenter = Descendants(primary)
                    .OfType<ContentPresenter>()
                    .First(p => p.Name == "ContentPresenter");
                // 验证删除按钮渲染边框的左上角圆角为 5px
                check(
                    presenter.CornerRadius.TopLeft == 5,
                    "delete button rendered border uses its rounded corner value"
                );
                // 切换到悬停状态，验证圆角在悬停时保持不变
                VisualStateManager.GoToState(primary, "PointerOver", false);
                check(
                    presenter.CornerRadius.TopLeft == 5,
                    "delete button remains rounded while hovered"
                );
                // 恢复为正常状态
                VisualStateManager.GoToState(primary, "Normal", false);
                // 截图保存依赖删除对话框
                await Capture(Path.Combine(directory, "dependency-delete-modal.png"), dialog);
                // 隐藏对话框并等待显示任务完成
                dialog.Hide();
                await shown;
                // 返回取消结果，模拟用户取消删除
                return ContentDialogResult.None;
            };
            // 触发删除父版本操作，应弹出依赖警告对话框
            await ConfirmDeleteInstance(parent, PageTitle);
            // 验证取消依赖警告后，父版本仍在配置中且其文件目录仍然存在
            check(
                store.Config.Instances.Contains(parent)
                    && Directory.Exists(Store.SafePath(store.Library, "versions/" + parentId)),
                "canceling a dependency warning keeps the version and its files"
            );
        }
        finally
        {
            // 恢复原始删除对话框委托
            showVersionDeletionDialog = saved;
            // 清理测试用的父版本和子版本
            store.Config.Instances.Remove(parent);
            store.Config.Instances.Remove(child);
        }
    }
}