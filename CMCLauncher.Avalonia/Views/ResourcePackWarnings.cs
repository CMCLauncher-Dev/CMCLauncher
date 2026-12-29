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
    // 导入本地资源包前的依赖检查入口：后台线程执行检查，
    // 若发现缺失依赖或 CEM 问题则弹出确认对话框，否则直接放行。
    // Entry point for the dependency check before importing a local resource
    // pack: runs the check on a background thread, shows a confirmation
    // dialog if missing dependencies or CEM issues are found, otherwise
    // proceeds directly.
    private async Task<bool> ConfirmLocalResourcePackAsync(string game, Instance instance, string path)
    {
        var warning = await Task.Run(() => ResourcePackDependencies.CheckAsync(game, instance, path));
        return warning is null || await ConfirmResourcePackAsync(warning, default);
    }

    // 构建并显示资源包依赖警告对话框：
    // 列出缺失的必需依赖（带 CurseForge 项目链接），
    // 若包含 CEM 则提示安装 Entity Model Features / OptiFine，
    // 用户可选择"Continue anyway"强制继续。
    // Builds and shows the resource pack dependency warning dialog:
    // lists missing required dependencies (with CurseForge project links),
    // prompts to install Entity Model Features / OptiFine when CEM is
    // included, and lets the user force-continue with "Continue anyway".
    private async Task<bool> ConfirmResourcePackAsync(ResourcePackWarning warning, CancellationToken token)
    {
        using var prompt = await installPrompts.EnterAsync(token);
        token.ThrowIfCancellationRequested();
        // 对话框内容：包名标题 + 缺失依赖列表 + CEM 提示。
        // Dialog content: pack name title + missing dependency list + CEM notice.
        var content = Stack(T(warning.Pack, 15, true));
        if (warning.Missing.Count > 0)
        {
            content.Children.Add(T("Required dependencies not found in this instance."));
            // 有项目链接的依赖渲染为超链接，否则仅显示名称。
            // Dependencies with a project link render as hyperlinks;
            // otherwise only the name is shown.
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
        // CEM 提示：未检测到已启用的 CEM 提供程序时给出安装建议。
        // CEM notice: suggests installing a provider when no enabled CEM
        // provider is detected.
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
