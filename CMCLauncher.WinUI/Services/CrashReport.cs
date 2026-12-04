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
using Microsoft.UI.Text;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    internal Func<ContentDialog, Task<ContentDialogResult>> showCrashReportDialog =
        async dialog => await dialog.ShowAsync();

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
            // A crash needs a visible dialog owner even when the launcher was hidden
            // or minimized for play. A clean exit returns before changing the window.
            await RestoreLauncherWindowAsync();
            AppWindow.Show();
            if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter
                && presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                presenter.Restore();
            Activate();
            while (dialogOpen)
                await Task.Delay(150);
            var logSnapshot = logs.ToArray();
            var report = await Task.Run(() =>
                CrashReport.Build(store, instance, process, logSnapshot, launchStarted)
            );
            // Another dialog may have opened while the report was being read.
            while (dialogOpen)
                await Task.Delay(150);
            AddLog(Ui("The game exited unexpectedly; a crash report summary is ready."));
            var content = new StackPanel { Spacing = 8 };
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
            if (optionsRecovery != null) content.Children.Insert(0, Text(OptionsRecoveryText(optionsRecovery)));
            var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                RequestedTheme = lightTheme
                    ? Microsoft.UI.Xaml.ElementTheme.Light
                    : Microsoft.UI.Xaml.ElementTheme.Dark,
                Title = Ui(optionsRecovery == null ? "The game crashed" : "Resource reload failed"),
                Content = content,
                PrimaryButtonText = Ui("Export error report"),
                SecondaryButtonText = optionsRecovery == null ? "" : Ui(optionsRecovery.Recommended == null ? "Choose a backup" : "Restore options"),
                CloseButtonText = Ui("context.crashreport.close"),
                DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Primary,
            };
            var openAnalysis = false;
            if ((exitCode != 0 || crashFile != null) && CrashAnalysis.ShouldPrompt(Market, CrashAnalysis.WinUIPluginId))
            {
                var chinese = MarketLocale?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true;
                var analyze = new Button { Content = chinese ? "打开 AI 日志分析" : "Open AI Log Analysis" };
                analyze.Click += (_, _) =>
                {
                    openAnalysis = true;
                    dialog.Hide();
                };
                content.Children.Insert(0, analyze);
            }
            dialogOpen = true;
            try
            {
                var result = await showCrashReportDialog(dialog);
                dialogOpen = false;
                if (result == ContentDialogResult.Primary)
                    await ExportCrashReport(report, process, store.GameDirectory(instance), launchStarted);
                else if (result == ContentDialogResult.Secondary && optionsRecovery?.Recommended != null)
                {
                    restoringOptions = true;
                    EnsureGameFilesIdle();
                    await Task.Run(() => core.OptionsBackups.Restore(instance, optionsRecovery.Recommended.Id));
                    Report(Ui("Options restored. They will take effect on the next game launch."));
                }
                else if (result == ContentDialogResult.Secondary && optionsRecovery != null)
                {
                    restoringOptions = true;
                    await ShowOptionsBackups(instance);
                }
                if (optionsRecovery != null)
                    await Task.Run(() => core.OptionsBackups.Acknowledge(instance, optionsRecovery.Failure.Id));
                if (openAnalysis && CrashAnalysis.ShouldPrompt(Market, CrashAnalysis.WinUIPluginId))
                {
                    var summary = $"Minecraft {instance.GameVersion} ({instance.Loader}){Environment.NewLine}Exit code: {exitCode}";
                    var log = await Task.Run(() =>
                        GameCrashArchive.ReadForAnalysis(process, store.GameDirectory(instance), launchStarted, summary));
                    if (CrashAnalysis.ShouldPrompt(Market, CrashAnalysis.WinUIPluginId))
                    {
                        page = "plugin:" + CrashAnalysis.WinUIPluginId;
                        await RenderAsync(crashLog: log);
                    }
                }
            }
            finally
            {
                dialogOpen = false;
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