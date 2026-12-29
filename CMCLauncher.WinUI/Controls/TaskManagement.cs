// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：任务管理部分，管理后台任务与工作项的调度与展示。
//
// Main  window  (partial):  the  task  management  part,  managing  the
// scheduling  and  display  of  background  tasks  and  work  items.
// ============================================================================

using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    CancellationTokenSource? task;
    readonly List<Button> taskButtons = new();
    internal readonly Dictionary<string, (WorkItem Work, CancellationTokenSource Cancellation)> backgroundWork = new();

    // 抽屉跨页面保留，卡片单独登记，避免页面重建后失去主题刷新。
    readonly List<Border> taskCards = new();

    Border TaskCard(UIElement content)
    {
        var card = Card(content);
        card.Tag = "task-card";
        themeCards.Remove(card);
        taskCards.Add(card);
        return card;
    }

    // 下载回调可以跨线程累计字节数，显示和状态切换统一在窗口线程处理。
    internal sealed record TaskStageSample(int Phase, string Message);

    internal sealed record DownloadProgressSample(int Phase, double? Value);

    internal sealed class WorkItem
    {
        internal string Name = "",
            Stage = "",
            State = "进行中";
        internal bool Launch;
        internal double? Progress;
        internal long Bytes;
        internal int Phase;
        internal TaskStageSample? PendingStage;
        internal DownloadProgressSample? PendingDownloadProgress;
        internal readonly Stopwatch Clock = Stopwatch.StartNew();
        internal TimeSpan? CompletedElapsed;
        internal long LastBytes;
        internal double LastSample,
            Speed;
    }

    readonly WorkReservations reservations = new();
    // 让进度和日志回调跟随发起任务的异步上下文，切换页面或实例后仍能找到原任务。
    // Carry task identity across awaits so callbacks still update the originating task after navigation.
    readonly AsyncLocal<WorkItem?> currentWork = new();
    internal WorkItem? CurrentWork => currentWork.Value;

    internal WorkItem? activeWork;
    readonly List<WorkItem> recentWork = [];
    readonly DispatcherQueueTimer taskViewTimer;
    TextBlock? taskStage,
        taskMetrics,
        taskElapsed;
    ProgressBar? taskProgress;
    Grid? launchCardProgressRow;
    TextBlock? launchCardPercent;
    double launchProgressValue;
    string launchStage = "Preparing to launch…";

    void RefreshLaunchCard(string? stage = null)
    {
        if (stage != null)
            launchStage = stage;
        if (launchCardStop != null)
            launchCardStop.Visibility = runningGames.Active.Any() ? Visibility.Visible : Visibility.Collapsed;
        if (
            launchStatusText == null
            || launchCardProgressRow == null
            || launchCardProgress == null
            || launchCardCancel == null
            || launchCardPercent == null
        )
            return;
        var selectedLaunch = selected == null ? default : backgroundWork.GetValueOrDefault(LaunchKey(selected));
        var hasProgress = selectedLaunch.Work != null || launching;
        var value = selectedLaunch.Work?.Progress ?? launchProgressValue;
        launchCardProgressRow.Visibility = hasProgress ? Visibility.Visible : Visibility.Collapsed;
        launchCardProgress.Value = value;
        launchCardPercent.Text = $"{value:0}%";
        launchCardCancel.IsEnabled = (selectedLaunch.Cancellation ?? (launching ? task : null))
            is { IsCancellationRequested: false };
        var account = store.Config.Accounts.FirstOrDefault(a =>
            a.Key == store.Config.SelectedAccount
        );
        launchStatusText.Text = Ui(
            selectedLaunch.Work?.Stage ?? (launching ? activeWork?.Stage ?? launchStage
            : selected == null ? "从选择版本开始"
            : account == null ? "添加账号后即可启动"
            : !MicrosoftAuth.CanUseAccount(store.Config.Accounts, account)
                ? "请先验证 Microsoft 正版账号"
            : "已准备就绪")
        );
    }

    void TaskManager_Click(object sender, RoutedEventArgs e)
    {
        CloseCommunityFilterDrawer();
        Tasks();
        TaskDrawer.IsPaneOpen = !TaskDrawer.IsPaneOpen;
    }

    void TaskLogs_Click(object sender, RoutedEventArgs e)
    {
        TaskDrawer.IsPaneOpen = false;
        page = "logs";
        Render();
    }

    void TaskDrawer_Close(object sender, RoutedEventArgs e) => TaskDrawer.IsPaneOpen = false;

    void TaskDrawerScrim_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        e.Handled = true;
        TaskDrawer.IsPaneOpen = false;
    }

    void SyncTaskDrawerOverlay()
    {
        TaskDrawerScrim.Visibility = TaskDrawer.IsPaneOpen
            ? Visibility.Visible
            : Visibility.Collapsed;
        SyncNavigation();
        RefreshTaskMetrics();
    }

    void TaskDrawer_StateChanged(object sender, object args) => SyncTaskDrawerOverlay();

    readonly Dictionary<WorkItem, (TextBlock Stage, ProgressBar Progress, TextBlock Metrics)> backgroundViews = new();

    void Tasks()
    {
        TaskDrawerBody.Children.Clear();
        taskCards.Clear();
        backgroundViews.Clear();
        taskStage = null;
        taskMetrics = null;
        taskElapsed = null;
        taskProgress = null;
        if (activeWork is { Launch: false } work)
        {
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(Text(Ui(work.Name), 17, true));
            taskStage = Text(work.Stage, 13);
            panel.Children.Add(taskStage);
            taskProgress = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Height = 5,
                Foreground = ComboAccentBrush,
                Background = ComboBorderBrush,
            };
            panel.Children.Add(taskProgress);
            taskMetrics = Text("", 12);
            panel.Children.Add(taskMetrics);
            taskElapsed = Text("", 12);

            var cancel = new Button
            {
                Content = Ui("Cancel task"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Background = ComboSurfaceBrush,
                Foreground = ComboTextBrush,
                BorderBrush = ComboBorderBrush,
                IsEnabled = task != null && !task.IsCancellationRequested,
                Padding = new Thickness(12, 6, 12, 6),
            };
            cancel.Resources["ButtonBackgroundPointerOver"] = ComboHoverBrush;
            cancel.Resources["ButtonBackgroundPressed"] = ComboPressedBrush;
            cancel.Resources["ButtonForegroundPointerOver"] = ComboTextBrush;
            cancel.Resources["ButtonForegroundPressed"] = ComboTextBrush;
            cancel.Click += (_, _) =>
            {
                task?.Cancel();
                cancel.IsEnabled = false;
                work.Stage = "Cancelling…";
                RefreshTaskMetrics();
            };
            var footer = new Grid { ColumnSpacing = 12 };
            footer.ColumnDefinitions.Add(new ColumnDefinition());
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            taskElapsed.VerticalAlignment = VerticalAlignment.Center;
            footer.Children.Add(taskElapsed);
            Grid.SetColumn(cancel, 1);
            footer.Children.Add(cancel);
            panel.Children.Add(footer);
            TaskDrawerBody.Children.Add(TaskCard(panel));
        }
        else if (backgroundWork.Count == 0)
            TaskDrawerBody.Children.Add(Text(Ui("No tasks in progress"), 14));
        foreach (var entry in backgroundWork.Values)
        {
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(Text(Ui(entry.Work.Name), 17, true));
            var stage = Text(Ui(entry.Work.Stage), 13);
            var progress = new ProgressBar { IsIndeterminate = true, Height = 5, MinHeight = 5 };
            var metrics = Text("", 12);
            backgroundViews[entry.Work] = (stage, progress, metrics);
            panel.Children.Add(stage);
            panel.Children.Add(progress);
            panel.Children.Add(metrics);
            var cancel = new Button { Content = Ui("Cancel task"), IsEnabled = !entry.Cancellation.IsCancellationRequested };
            cancel.Click += (_, _) =>
            {
                cancel.IsEnabled = false;
                entry.Cancellation.Cancel();
            };
            panel.Children.Add(cancel);
            TaskDrawerBody.Children.Add(TaskCard(panel));
        }
        if (recentWork.Any(w => !w.Launch))
        {
            TaskDrawerBody.Children.Add(Text(Ui("Recent tasks"), 15, true));
            foreach (var recent in recentWork.Where(w => !w.Launch))
            {
                var panel = new StackPanel { Spacing = 4 };
                panel.Children.Add(Text(Ui(recent.Name) + " · " + Ui(recent.State), 14, true));
                if (recent.Stage != recent.State)
                    panel.Children.Add(Text(Ui(recent.Stage), 12));
                if (Interlocked.Read(ref recent.Bytes) > 0)
                    panel.Children.Add(
                        Text(
                            UiFormat("Received {0}", ByteSize(Interlocked.Read(ref recent.Bytes))),
                            12
                        )
                    );
                panel.Children.Add(
                    Text(UiFormat("Elapsed {0}", FormatDuration(Elapsed(recent))), 12)
                );
                TaskDrawerBody.Children.Add(TaskCard(panel));
            }
        }
        RefreshTaskMetrics();
        ApplyPersonalization();
    }

    void UpdateTaskCount(int count)
    {
        TaskCountText.Text = Math.Max(0, count)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        TaskCountBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // 按采样间隔计算速度，不用每个下载块都重绘任务面板。
    internal void RefreshTaskMetrics()
    {
        UpdateTaskCount((activeWork is { Launch: false } ? 1 : 0) + backgroundWork.Count);
        RefreshLaunchCard();
        foreach (var entry in backgroundWork.Values)
        {
            var item = entry.Work;
            SampleWork(item, entry.Cancellation.IsCancellationRequested);
            if (!TaskDrawer.IsPaneOpen || !backgroundViews.TryGetValue(item, out var view))
                continue;
            view.Stage.Text = Ui(item.Stage);
            view.Progress.IsIndeterminate = !item.Progress.HasValue;
            view.Progress.Value = item.Progress ?? 0;
            var received = Interlocked.Read(ref item.Bytes);
            view.Metrics.Text = UiFormat("Elapsed: {0}", FormatDuration(Elapsed(item)))
                + (received > 0 ? " · " + UiFormat("Speed: {0}/s · Received {1}", ByteSize(item.Speed), ByteSize(received)) : "");
        }
        if (activeWork is not { } work)
            return;
        SampleWork(work, task?.IsCancellationRequested == true);
        RenderWork(work);
    }

    static void SampleWork(WorkItem work, bool cancelling)
    {
        var stage = Interlocked.Exchange(ref work.PendingStage, null);
        if (!cancelling && stage != null
            && stage.Phase == Volatile.Read(ref work.Phase) && work.Stage != stage.Message)
        {
            work.Stage = stage.Message;
            if (!work.Launch)
                work.Progress = null;
        }
        var pending = Interlocked.Exchange(ref work.PendingDownloadProgress, null);
        if (pending != null && !work.Launch && pending.Phase == Volatile.Read(ref work.Phase))
            work.Progress = pending.Value;
        var bytes = Interlocked.Read(ref work.Bytes);
        var now = work.Clock.Elapsed.TotalSeconds;
        if (now - work.LastSample >= .45)
        {
            work.Speed = Math.Max(0, (bytes - work.LastBytes) / (now - work.LastSample));
            work.LastBytes = bytes;
            work.LastSample = now;
        }
    }

    void RenderWork(WorkItem work)
    {
        var bytes = Interlocked.Read(ref work.Bytes);
        if (
            !TaskDrawer.IsPaneOpen
            || taskStage == null
            || taskMetrics == null
            || taskElapsed == null
            || taskProgress == null
        )
            return;
        var label =
            work.Launch ? Ui("Launch progress")
            : bytes > 0 ? Ui("Current file progress")
            : Ui("Progress");
        var progressText = work.Progress is double progressValue
            ? progressValue.ToString("0") + "%"
            : Ui(string.IsNullOrWhiteSpace(work.Stage) ? "Preparing" : work.Stage);
        taskStage.Text = Ui(work.Stage);
        taskProgress.IsIndeterminate = !work.Progress.HasValue;
        taskProgress.Value = work.Progress ?? 0;
        taskMetrics.Visibility =
            bytes > 0 || work.Progress.HasValue ? Visibility.Visible : Visibility.Collapsed;
        taskMetrics.Text =
            bytes > 0
                ? work.Progress.HasValue
                    ? UiFormat(
                        "{0}: {1}\nSpeed: {2}/s   ·   Received {3}",
                        label,
                        progressText,
                        ByteSize(work.Speed),
                        ByteSize(bytes)
                    )
                    : UiFormat("Speed: {0}/s · Received {1}", ByteSize(work.Speed), ByteSize(bytes))
                : work.Progress.HasValue
                    ? label + ": " + progressText
                    : "";
        taskElapsed.Text = UiFormat("Elapsed: {0}", FormatDuration(Elapsed(work)));
    }

    static TimeSpan Elapsed(WorkItem work) => work.CompletedElapsed ?? work.Clock.Elapsed;

    static string FormatDuration(TimeSpan elapsed)
    {
        var totalHours = (int)elapsed.TotalHours;
        return totalHours > 0
            ? $"{totalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    static string ByteSize(double bytes) =>
        bytes >= 1024 * 1024 * 1024 ? $"{bytes / (1024 * 1024 * 1024):0.0} GiB"
        : bytes >= 1024 * 1024 ? $"{bytes / (1024 * 1024):0.0} MiB"
        : bytes >= 1024 ? $"{bytes / 1024:0.0} KiB"
        : $"{bytes:0} B";

    void UpdateDownloadProgress(double? value)
    {
        if (activeWork != null && !launching)
        {
            activeWork.Progress = value;
            RefreshTaskMetrics();
        }
    }

    // 目标互不冲突的任务可并行，未指定目标的维护任务独占执行。
    // Independent targets can run together. Unscoped maintenance requires exclusive access.
    internal async Task Run(
        Func<CancellationToken, Task> operation,
        string? name = null,
        bool showSuccessToast = true,
        string? backgroundKey = null,
        bool isLaunch = false,
        WorkTargets? targets = null
    )
    {
        using var reservation = targets != null || backgroundKey == null
            ? reservations.Acquire(targets, Ui("A task is already running."))
            : null;
        if (targets != null)
            backgroundKey ??= Guid.NewGuid().ToString("N");
        if (backgroundKey == null ? task != null : backgroundWork.ContainsKey(backgroundKey))
            throw new InvalidOperationException(Ui("A task is already running."));

        using var cancellation = new CancellationTokenSource();
        var work = new WorkItem
        {
            Name = name ?? PageTitle.Text,
            Stage = (isLaunch || backgroundKey == null && launching) ? "Preparing to launch…" : "Processing…",
            Launch = (isLaunch || backgroundKey == null && launching),
        };
        if (backgroundKey == null)
        {
            task = cancellation;
            activeWork = work;
        }
        else
            backgroundWork.Add(backgroundKey, (work, cancellation));
        // 前台或后台任务存在时才定时刷新进度。
        // Poll progress only while foreground or background work is active.
        if (!taskViewTimer.IsRunning)
            taskViewTimer.Start();

        try
        {
            if (backgroundKey == null)
                SetTaskButtonsEnabled(false);
            RuntimeLog.Debug(
                $"Task started: name={work.Name}; page={page}; instance={selected?.Id ?? "none"}; game={selected?.GameVersion ?? "none"}; loader={selected?.Loader ?? "none"}; concurrency={LauncherCore.DownloadConcurrency(store.Config.Settings)}"
            );
            RefreshTaskMetrics();
            if (TaskDrawer.IsPaneOpen)
                Tasks();
            if (backgroundKey == null)
                UpdateDownloadProgress(null);

            // 先登记任务，使排队期间也能单独取消。取得名额后再次检查取消状态，防止误启动。
            // Register the job before waiting so it can be cancelled in the queue. Recheck cancellation after admission.
            var admission = targets == null ? null : reservations.EnterAsync(cancellation.Token);
            var initialStage = work.Stage;
            if (admission is { IsCompleted: false })
                work.Stage = Ui("Queued");
            using var slot = admission == null ? null : await admission;
            cancellation.Token.ThrowIfCancellationRequested();
            work.Stage = initialStage;
            currentWork.Value = work;
            await operation(cancellation.Token);
            work.State = "已完成";
            work.Stage = work.State;
            work.Progress = 100;
            AddLog(UiFormat("{0}: completed", Ui(work.Name)));
        }
        catch (OperationCanceledException)
        {
            work.State = "已取消";
            work.Stage = work.State;
            AddLog(UiFormat("{0}: canceled", Ui(work.Name)));
            throw;
        }
        catch (Exception ex)
        {
            RuntimeLog.Debug("Task exception: " + ex);
            work.State = "失败";
            work.Stage = ex.Message;
            AddLog(UiFormat("{0}: failed · {1}", work.Name, ex.Message));
            throw;
        }
        finally
        {
            work.Clock.Stop();
            // 完成后固定耗时，最近任务列表不会继续增加计时。
            work.CompletedElapsed = work.Clock.Elapsed;
            RuntimeLog.Debug(
                $"Task name={work.Name}; state={work.State}; elapsed={work.CompletedElapsed}; bytes={work.Bytes}; stage={work.Stage}; memory={Environment.WorkingSet / 1048576}MB"
            );
            if (showSuccessToast || work.State != "已完成")
            {
                var outcome =
                    work.State == "已完成" ? Ui("succeeded")
                    : work.State == "已取消" ? Ui("context.taskmanagement.canceled")
                    : Ui("context.taskmanagement.failed");
                ShowToast(
                    Ui(work.Name) + " " + outcome,
                    work.State == "已完成" ? InfoBarSeverity.Success
                        : work.State == "已取消" ? InfoBarSeverity.Informational
                        : InfoBarSeverity.Error
                );
            }
            recentWork.Insert(0, work);
            if (recentWork.Count > 12)
                recentWork.RemoveAt(recentWork.Count - 1);

            if (backgroundKey == null)
            {
                activeWork = null;
                task = null;
                SetTaskButtonsEnabled(true);
            }
            else
            {
                backgroundViews.Remove(work);
                backgroundWork.Remove(backgroundKey);
            }
            if (activeWork == null && backgroundWork.Count == 0)
                taskViewTimer.Stop();
            ActiveFrpc?.UpdateFrpcStatus();
            RefreshTaskMetrics();
            if (TaskDrawer.IsPaneOpen)
                Tasks();
        }
    }

    void SetTaskButtonsEnabled(bool enabled)
    {
        foreach (var button in taskButtons)
            button.IsEnabled = enabled && HomeButtonAvailable(button);
    }
}
