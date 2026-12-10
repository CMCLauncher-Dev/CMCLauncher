// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：崩溃报告部分，收集与展示崩溃报告信息。
//
// Main  window  (partial):  the  crash  report  part,  collecting  and 
// displaying  crash  report  information.
// ============================================================================

using System.Diagnostics;
using System.Text;
using CMCLauncher.Plugins;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Microsoft.UI.Text;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    enum CrashWindowAction { Close, Export, Restore, Analyze }

    Func<Window, Task<CrashWindowAction>>? showCrashReportWindow;

    async Task<CrashWindowAction> ShowCrashReportWindow(Window window, Func<CrashWindowAction> result)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        void CloseWithLauncher(object sender, WindowEventArgs args)
        {
            if (!closed.Task.IsCompleted)
                window.Close();
        }
        Closed += CloseWithLauncher;
        try
        {
            window.Activate();
            await closed.Task;
            return result();
        }
        finally
        {
            Closed -= CloseWithLauncher;
        }
    }

    // 正常退出且没有本次新产生的崩溃文件时，不弹报告对话框。
    async Task HandleGameExit(Instance instance, Process process, DateTimeOffset launchStarted)
    {
        var restoringOptions = false;
        try
        {
            process.Refresh();
            var exitCode = process.ExitCode;
            OptionsRecovery? optionsRecovery = null;
            try
            {
                await core.CompleteOptionsLaunch(process);
                optionsRecovery = await Task.Run(() => core.OptionsBackups.PendingRecovery(instance));
            }
            catch (Exception ex) { AddLog("Options backup check failed: " + ex.Message); }
            var crashFile = await Task.Run(() =>
                CrashReport.LatestCrashFile(store, instance, launchStarted)
            );
            if (
                exitCode == 0 && optionsRecovery == null
                && (
                    crashFile == null
                    || File.GetLastWriteTimeUtc(crashFile) < launchStarted.UtcDateTime
                )
            )
                return;
            // Restore the launcher for actions that use its window, including the export picker.
            await RestoreLauncherWindowAsync();
            AppWindow.Show();
            if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter
                && presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                presenter.Restore();
            Activate();
            var logSnapshot = logs.ToArray();
            var gameDirectory = store.GameDirectory(instance);
            var summary = $"Minecraft {instance.GameVersion} ({instance.Loader}){Environment.NewLine}Exit code: {exitCode}";
            var (report, log) = await Task.Run(() => (
                CrashReport.Build(store, instance, process, logSnapshot, launchStarted),
                GameCrashArchive.ReadForAnalysis(process, gameDirectory, launchStarted, summary)
            ));
            AddLog(Ui("The game exited unexpectedly; a crash report summary is ready."));
            var content = new StackPanel { Spacing = 10 };
            content.Children.Add(new TextBlock
            {
                Text = instance.Name,
                FontSize = 19,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(
                new TextBlock
                {
                    Text = UiFormat("The game exited with code {0}.", exitCode),
                    TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
                }
            );
            content.Children.Add(
                new TextBlock
                {
                    Text = report.Summary,
                    TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
                    MaxLines = 5,
                    TextTrimming = Microsoft.UI.Xaml.TextTrimming.CharacterEllipsis,
                    Opacity = .8,
                }
            );
            content.Children.Add(
                new TextBlock
                {
                    Text = Ui("Log analysis"),
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, 6, 0, 0),
                }
            );
            if (report.Analysis.Count == 0)
            {
                content.Children.Add(
                    new TextBlock
                    {
                        Text = Ui("No common issues detected"),
                        Foreground = new SolidColorBrush(Microsoft.UI.Colors.Green),
                        TextWrapping = TextWrapping.Wrap,
                    }
                );
            }
            else
            {
                foreach (var issue in report.Analysis)
                {
                    var item = new StackPanel { Spacing = 2 };
                    item.Children.Add(
                        new TextBlock
                        {
                            Text = Ui(issue.TitleKey),
                            FontWeight = FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
                            TextWrapping = TextWrapping.Wrap,
                        }
                    );
                    item.Children.Add(
                        new TextBlock
                        {
                            Text = issue.Line,
                            FontSize = 11,
                            Opacity = .7,
                            TextWrapping = TextWrapping.Wrap,
                            MaxLines = 3,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        }
                    );
                    content.Children.Add(item);
                }
            }
            if (optionsRecovery != null)
                content.Children.Insert(0, Text(OptionsRecoveryText(optionsRecovery)));
            content.Children.Add(new Expander
            {
                Header = Ui("Game logs"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new TextBlock
                {
                    Text = log,
                    IsTextSelectionEnabled = true,
                    TextWrapping = TextWrapping.Wrap,
                },
            });
            var title = Ui(optionsRecovery == null ? "The game crashed" : "Resource reload failed");
            var window = new Window { Title = title };
            var layout = new Grid
            {
                Padding = new Thickness(24),
                RowSpacing = 16,
                RequestedTheme = lightTheme ? ElementTheme.Light : ElementTheme.Dark,
                Background = new SolidColorBrush(lightTheme ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black),
                RowDefinitions =
                {
                    new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                    new RowDefinition { Height = GridLength.Auto },
                },
            };
            layout.Children.Add(new ScrollViewer { Content = content });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var actionScroll = new ScrollViewer
            {
                Content = buttons,
                HorizontalScrollMode = ScrollMode.Enabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            Grid.SetRow(actionScroll, 1);
            layout.Children.Add(actionScroll);
            window.Content = layout;
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest
            ).WorkArea;
            var scale = Content.XamlRoot?.RasterizationScale ?? 1;
            var width = Math.Min((int)(760 * scale), area.Width);
            var height = Math.Min((int)(500 * scale), area.Height);
            window.AppWindow.MoveAndResize(new RectInt32(
                area.X + (area.Width - width) / 2,
                area.Y + (area.Height - height) / 2,
                width,
                height
            ));
            window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "assets", "cmc-logo.ico"));

            var action = CrashWindowAction.Close;
            void AddAction(string label, CrashWindowAction choice)
            {
                var button = new Button { Content = label };
                button.Click += (_, _) =>
                {
                    action = choice;
                    window.Close();
                };
                buttons.Children.Add(button);
            }

            AddAction(Ui("Export error report"), CrashWindowAction.Export);
            if (optionsRecovery != null)
                AddAction(
                    Ui(optionsRecovery.Recommended == null ? "Choose a backup" : "Restore options"),
                    CrashWindowAction.Restore
                );
            if ((exitCode != 0 || crashFile != null) && CrashAnalysis.ShouldPrompt(Market, CrashAnalysis.WinUIPluginId))
            {
                var chinese = MarketLocale?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true;
                AddAction(chinese ? "打开 AI 日志分析" : "Open AI Log Analysis", CrashWindowAction.Analyze);
            }
            AddAction(Ui("context.crashreport.close"), CrashWindowAction.Close);

            var result = showCrashReportWindow is { } show
                ? await show(window)
                : await ShowCrashReportWindow(window, () => action);
            if (result == CrashWindowAction.Export)
                await ExportCrashReport(report, process, gameDirectory, launchStarted);
            else if (result == CrashWindowAction.Restore && optionsRecovery?.Recommended != null)
            {
                restoringOptions = true;
                EnsureGameFilesIdle();
                await Task.Run(() => core.OptionsBackups.Restore(instance, optionsRecovery.Recommended.Id));
                Report(Ui("Options restored. They will take effect on the next game launch."));
            }
            else if (result == CrashWindowAction.Restore && optionsRecovery != null)
            {
                restoringOptions = true;
                while (dialogOpen)
                    await Task.Delay(150);
                await ShowOptionsBackups(instance);
            }
            if (optionsRecovery != null)
                await Task.Run(() => core.OptionsBackups.Acknowledge(instance, optionsRecovery.Failure.Id));
            if (result == CrashWindowAction.Analyze && CrashAnalysis.ShouldPrompt(Market, CrashAnalysis.WinUIPluginId))
            {
                page = "plugin:" + CrashAnalysis.WinUIPluginId;
                await RenderAsync(crashLog: log);
            }
        }
        catch (Exception ex)
        {
            AddLog("Crash report failed: " + ex.Message);
            if (restoringOptions) await Error(ex);
        }
    }

    async Task ExportCrashReport(CrashReport report, Process process, string game, DateTimeOffset launchStarted)
    {
        var picker = new DesktopFileSavePicker { SuggestedFileName = report.FileName };
        DesktopPicker.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeChoices.Add(Ui("Error report"), [".zip"]);
        var file = await picker.PickSaveFileAsync();
        if (file == null)
            return;
        await GameCrashArchive.Export(file.Path, process, game, RuntimeLog.FilePath, report.Text, launchStarted);
        Report(Ui("Error report exported."));
    }
}

public sealed record CrashReport(
    string FileName,
    string Summary,
    string Text,
    IReadOnlyList<LogIssue> Analysis
)
{
    public static string? LatestCrashFile(
        Store store,
        Instance instance,
        DateTimeOffset? since = null
    )
    {
        var directory = Path.Combine(store.GameDirectory(instance), "crash-reports");
        var reports = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.txt") : [];
        var game = store.GameDirectory(instance);
        var fatalLogs = Directory.Exists(game) ? Directory.GetFiles(game, "hs_err_pid*.log") : [];
        return reports
            .Concat(fatalLogs)
            .Where(file =>
                since == null || File.GetLastWriteTimeUtc(file) >= since.Value.UtcDateTime
            )
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    // 汇总游戏崩溃文件和日志片段，某份日志读不到也要能导出其他诊断信息。
    public static CrashReport Build(
        Store store,
        Instance instance,
        Process process,
        IEnumerable<string> launcherLog,
        DateTimeOffset? launchStarted = null
    )
    {
        var gameDir = store.GameDirectory(instance);
        var crash = LatestCrashFile(store, instance, launchStarted);
        var latest = Path.Combine(gameDir, "logs", "latest.log");
        var logText = ReadTail(latest, 120_000);
        var crashText = crash == null ? "(no crash report file found)" : ReadTail(crash, 200_000);
        var summary = crash != null ? Path.GetFileName(crash) : FindSummary(logText);
        var text = new StringBuilder()
            .AppendLine("CMCLauncher game error report")
            .AppendLine("Generated: " + DateTimeOffset.Now.ToString("O"))
            .AppendLine("Instance: " + instance.Name)
            .AppendLine("Minecraft: " + instance.GameVersion)
            .AppendLine(
                "Loader: "
                    + instance.Loader
                    + (
                        string.IsNullOrWhiteSpace(instance.LoaderVersion)
                            ? ""
                            : " " + instance.LoaderVersion
                    )
            )
            .AppendLine("Exit code: " + SafeExitCode(process))
            .AppendLine()
            .AppendLine("Crash report:")
            .AppendLine(crashText)
            .AppendLine()
            .AppendLine("latest.log (tail):")
            .AppendLine(logText)
            .AppendLine()
            .AppendLine("Launcher log (tail):")
            .AppendLine(RuntimeLog.ReadTail())
            .AppendLine(string.Join(Environment.NewLine, launcherLog.Select(RuntimeLog.Redact)))
            .ToString();
        return new CrashReport(
            GameCrashArchive.FileName(),
            summary,
            text,
            LogAnalyzer.Analyze(text)
        );
    }

    static int SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch
        {
            return -1;
        }
    }

    static string ReadTail(string path, int max)
    {
        try
        {
            if (!File.Exists(path))
                return "(file not found)";
            return RuntimeLog.Redact(LogTail.Read(path, max));
        }
        catch (Exception ex)
        {
            return "(cannot read log: " + ex.Message + ")";
        }
    }

    static string FindSummary(string log) =>
        log.Split('\n')
            .Reverse()
            .FirstOrDefault(line =>
                line.Contains("Exception", StringComparison.OrdinalIgnoreCase)
                || line.Contains("ERROR", StringComparison.OrdinalIgnoreCase)
            )
            ?.Trim()
        ?? "No crash report file was found; see latest.log below.";
}
