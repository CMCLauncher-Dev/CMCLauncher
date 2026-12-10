// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 验证存在继承依赖时，删除对话框显示引用方并阻止删除。
//
// Verifies that the deletion dialog identifies dependent versions and blocks deletion.
// ============================================================================

using System.Text.Json.Nodes;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    /// <summary>
    /// 验证删除警告显示引用方、只提供关闭按钮，并保留版本记录及文件。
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
                check(
                    body.Children.OfType<TextBlock>().Any(t => t.Text.Contains(childId)),
                    "dependency deletion warning names the actual referencing version"
                );
                check(
                    !body.Children.OfType<CheckBox>().Any()
                        && string.IsNullOrEmpty(dialog.PrimaryButtonText)
                        && dialog.CloseButtonText == Ui("Close")
                        && dialog.DefaultButton == ContentDialogButton.Close,
                    "dependency deletion warning only offers a close action"
                );
                var shown = dialog.ShowAsync();
                await Task.Delay(300);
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