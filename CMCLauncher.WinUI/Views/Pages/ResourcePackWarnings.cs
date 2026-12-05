// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// WinUI 主窗口扩展：资源包依赖警告对话框。在导入本地资源包前检查缺失的
// 声明依赖与 CEM（自定义实体模型）支持，弹出对话框列出依赖项目链接
// （Entity Model Features / OptiFine），由用户选择继续或取消。
//
// WinUI main window extension: resource pack dependency warning dialog.
// Before importing a local resource pack, checks for missing declared
// dependencies and CEM (custom entity model) support, then shows a dialog
// listing dependency project links (Entity Model Features / OptiFine) so the
// user can choose to continue or cancel.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    private static HyperlinkButton DependencyLink(string name, Uri url) => new()
    {
        Content = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap },
        NavigateUri = url,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Left,
    };

    private async Task<bool> ConfirmLocalResourcePackAsync(string game, Instance instance, string path)
    {
        var warning = await Task.Run(() => ResourcePackDependencies.CheckAsync(game, instance, path));
        return warning is null || await ConfirmResourcePackAsync(warning, default);
    }

    private async Task<bool> ConfirmResourcePackAsync(ResourcePackWarning warning, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        while (dialogOpen)
            await Task.Delay(100, token);
        dialogOpen = true;
        try
        {
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(Text(warning.Pack, 15, true));
            if (warning.Missing.Count > 0)
            {
                panel.Children.Add(Text("Required dependencies not found in this instance."));
                foreach (var dependency in warning.Missing)
                    if (ResourcePackDependencies.ProjectLink(dependency.Url) is { } url)
                        panel.Children.Add(DependencyLink(dependency.Name, url));
                    else
                        panel.Children.Add(Text(dependency.Name));
            }
            if (warning.CustomEntityModels)
            {
                panel.Children.Add(Text("This pack includes custom entity models (CEM). No enabled CEM provider was detected. Install a compatible provider such as Entity Model Features or OptiFine before using these models."));
                panel.Children.Add(DependencyLink("Entity Model Features", ResourcePackDependencies.EntityModelFeaturesProject));
                panel.Children.Add(DependencyLink("OptiFine", ResourcePackDependencies.OptiFineDownloads));
            }
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = Ui("Resource pack dependencies"),
                Content = new ScrollViewer
                {
                    Content = panel,
                    MaxHeight = 440,
                    HorizontalScrollMode = ScrollMode.Disabled,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                },
                PrimaryButtonText = Ui("Continue anyway"),
                CloseButtonText = Ui("Cancel"),
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = lightTheme ? ElementTheme.Light : ElementTheme.Dark
            };
            var result = await dialog.ShowAsync();
            token.ThrowIfCancellationRequested();
            return result == ContentDialogResult.Primary;
        }
        finally { dialogOpen = false; }
    }
}
