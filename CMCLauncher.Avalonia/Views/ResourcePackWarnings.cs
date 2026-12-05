// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Avalonia 主窗口扩展：资源包依赖警告对话框。在导入资源包前检查缺失的
// 声明依赖与自定义实体模型（CEM）支持情况，并展示带项目链接的确认对话框。
//
// Avalonia main window extension: resource pack dependency warning dialog.
// Before importing a resource pack, checks for missing declared dependencies
// and custom entity model (CEM) support, and shows a confirmation dialog
// with project links.
// ============================================================================

using Avalonia.Controls;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    private async Task<bool> ConfirmLocalResourcePackAsync(string game, Instance instance, string path)
    {
        var warning = await Task.Run(() => ResourcePackDependencies.CheckAsync(game, instance, path));
        return warning is null || await ConfirmResourcePackAsync(warning, default);
    }

    private async Task<bool> ConfirmResourcePackAsync(ResourcePackWarning warning, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var content = Stack(T(warning.Pack, 15, true));
        if (warning.Missing.Count > 0)
        {
            content.Children.Add(T("Required dependencies not found in this instance."));
            foreach (var dependency in warning.Missing)
                if (ResourcePackDependencies.ProjectLink(dependency.Url) is { } url)
                    content.Children.Add(new HyperlinkButton
                    {
                        Content = new TextBlock
                        {
                            Text = dependency.Name,
                            TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
                        },
                        NavigateUri = url,
                    });
                else
                    content.Children.Add(T(dependency.Name));
        }
        if (warning.CustomEntityModels)
        {
            content.Children.Add(T("This pack includes custom entity models (CEM). No enabled CEM provider was detected. Install a compatible provider such as Entity Model Features or OptiFine before using these models."));
            content.Children.Add(new HyperlinkButton { Content = "Entity Model Features",
                NavigateUri = ResourcePackDependencies.EntityModelFeaturesProject });
            content.Children.Add(new HyperlinkButton { Content = "OptiFine",
                NavigateUri = ResourcePackDependencies.OptiFineDownloads });
        }
        var accepted = await Dialog("Resource pack dependencies", content, true, confirmLabel: "Continue anyway");
        token.ThrowIfCancellationRequested();
        return accepted;
    }
}
