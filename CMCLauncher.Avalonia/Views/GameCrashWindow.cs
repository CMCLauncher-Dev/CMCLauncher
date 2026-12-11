using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CMCLauncher.Avalonia.ViewModels;
using CMCLauncher.Plugins;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    int gameCrashWindowsOpen;

    void ShowGameCrash(LauncherSession.GameCrashNotice notice)
    {
        var window = new Window
        {
            Title = Ui("The game crashed"),
            Width = 760,
            Height = 500,
            MinWidth = 420,
            MinHeight = 280,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        PrepareDialog(window);

        var summary = Stack(
            T(notice.Name, 19, true),
            T(string.Format(Ui("The game exited with code {0}."), notice.ExitCode)),
            T("Log analysis", 15, true)
        );
        summary.Spacing = 10;
        var findings = LogAnalyzer.Analyze(notice.Log);
        if (findings.Count == 0)
            summary.Children.Add(T("No common issues detected"));
        foreach (var finding in findings)
        {
            summary.Children.Add(T(finding.TitleKey, 13, true));
            summary.Children.Add(new SelectableTextBlock
            {
                Text = finding.Line,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        summary.Children.Add(new Expander
        {
            Header = Ui("Game logs"),
            Content = new SelectableTextBlock
            {
                Text = notice.Log,
                TextWrapping = TextWrapping.Wrap,
            },
        });

        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        if (notice.ArchivePath is { } archive)
        {
            summary.Children.Add(T("Error report", 13, true));
            summary.Children.Add(new SelectableTextBlock
            {
                Text = archive,
                TextWrapping = TextWrapping.Wrap,
            });
            actions.Children.Add(Btn("Open folder", () =>
            {
                Open(Path.GetDirectoryName(archive)!);
                return Task.CompletedTask;
            }));
        }
        var openAnalysis = false;
        if (CrashAnalysis.ShouldPrompt(Market, CrashAnalysis.AvaloniaPluginId))
        {
            var chinese = MarketLocale?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true;
            actions.Children.Add(Btn(chinese ? "打开 AI 日志分析" : "Open AI Log Analysis", async () =>
            {
                if (!CrashAnalysis.ShouldPrompt(Market, CrashAnalysis.AvaloniaPluginId))
                    return;
                openAnalysis = true;
                window.Close();
                await Navigate("plugin:" + CrashAnalysis.AvaloniaPluginId, crashLog: notice.Log);
            }));
        }
        actions.Children.Add(Btn("context.crashreport.close", () =>
        {
            window.Close();
            return Task.CompletedTask;
        }));

        var layout = new Grid
        {
            Margin = new Thickness(24),
            RowDefinitions = new RowDefinitions("*,Auto"),
            RowSpacing = 16,
        };
        layout.Children.Add(new ScrollViewer { Content = summary });
        Grid.SetRow(actions, 1);
        layout.Children.Add(actions);
        window.Content = layout;
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        window.Show(this);
        gameCrashWindowsOpen++;
        window.Closed += (_, _) =>
        {
            gameCrashWindowsOpen--;
            if (!closing && !openAnalysis && gameCrashWindowsOpen == 0 && !session.GameRunning
                && session.Store.Config.Settings.LauncherVisibility == "hide_close")
                Close();
        };
    }
}
