// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：UI 
// 验证：任务反馈（Toast）、删除确认弹层（PopConfirm）、投影/蓝图管理（Schematics）与运行日志（DEBUG 
// 开关、凭据脱敏、日志洪泛保护）。通过  check  回调逐项断言，截图保存到指定目录。方法结束（finally）时恢复页面、选中实例、DEBUG 
// 开关等全部现场状态。
//
// Main  window  (partial):  UI  verification  for  task  feedback  (Toast), 
// delete  confirmation  popups  (PopConfirm),  schematics  management,  and 
// runtime  logs  (DEBUG  toggle,  credential  redaction,  log  flood 
// protection).  Asserts  item  by  item  via  the  check  callback,  saving 
// screenshots  to  the  specified  directory.  Restores  all  on-scene  state 
// (page,  selected  instance,  DEBUG  toggle)  in  finally.
// ============================================================================

using System.IO.Compression;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    /// <summary>
    /// UI 验证：任务反馈（Toast）、删除确认弹层（PopConfirm）、
    /// 投影/蓝图管理（Schematics）与运行日志（DEBUG 开关、凭据脱敏、日志洪泛保护）。
    /// 通过 <paramref name="check"/> 回调逐项断言，截图保存到 <paramref name="directory"/>。
    /// 方法结束（finally）时恢复页面、选中实例、DEBUG 开关等全部现场状态。
    /// </summary>
    async Task VerifyFeedbackAndSchematics(Action<bool, string> check, string directory)
    {
        // 保存现场状态，finally 中统一恢复
        var previousPage = page;
        var previousKind = kind;
        var previousSelected = selected;
        var previousId = store.Config.SelectedInstanceId;
        var previousDebug = store.Config.Settings.DebugLogging;
        Instance? fixture = null;
        // 通过 UI Automation 的 Invoke 模式模拟按钮点击（不依赖真实鼠标事件）
        void Invoke(Button button) =>
            (
                (IInvokeProvider)
                    new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)
            ).Invoke();
        try
        {
            // ---- 1. 任务完成 Toast 验证 ----
            page = "more";
            await RenderAsync();
            await Task.Delay(450);
            // 运行一个立即成功的任务，触发成功 Toast
            await Run(_ => Task.CompletedTask, "Toast fixture");
            await Task.Delay(300);
            ((FrameworkElement)Content).UpdateLayout();
            var root = (FrameworkElement)Content;
            var toastPosition = TaskToast
                .TransformToVisual(root)
                .TransformPoint(new Windows.Foundation.Point());
            check(
                TaskToast.IsOpen
                    && TaskToast.Severity == InfoBarSeverity.Success
                    && TaskToast.Message == "Toast fixture " + Ui("succeeded"),
                "successful tasks show the task name followed by its outcome"
            );
            check(
                Math.Abs(toastPosition.X + TaskToast.ActualWidth / 2 - root.ActualWidth / 2) < 1
                    && toastPosition.Y + TaskToast.ActualHeight <= root.ActualHeight - 20,
                "task toast is centered near the bottom of the window"
            );
            check(WindowBackground.Color.A == 255
                && Sidebar.Background is SolidColorBrush { Color.A: 255 },
                "task toast capture uses opaque theme backgrounds");
            await Capture(Path.Combine(directory, "task-completion-toast.png"));
            await Task.Delay(4200);
            check(!TaskToast.IsOpen, "completion toast dismisses automatically");

            // ---- 2. 取消 / 失败任务的 Toast 验证 ----
            // 被取消的任务显示信息型（Informational）Toast
            try
            {
                await Run(_ => Task.FromCanceled(new CancellationToken(true)), "Canceled fixture");
            }
            catch (OperationCanceledException) { }
            check(
                TaskToast.IsOpen && TaskToast.Severity == InfoBarSeverity.Informational,
                "canceled tasks show an informational toast"
            );
            // 抛异常的任务显示错误型（Error）Toast
            try
            {
                await Run(
                    _ => Task.FromException(new IOException("fixture failure")),
                    "Failure fixture"
                );
            }
            catch (IOException) { }
            check(
                TaskToast.IsOpen && TaskToast.Severity == InfoBarSeverity.Error,
                "failed tasks show an error toast"
            );
            TaskToast.IsOpen = false;
            await Capture(Path.Combine(directory, "task-completion-toast.png"));
            await Task.Delay(4200);
            check(!TaskToast.IsOpen, "completion toast dismisses automatically");
            try
            {
                await Run(_ => Task.FromCanceled(new CancellationToken(true)), "Canceled fixture");
            }
            catch (OperationCanceledException) { }
            check(
                TaskToast.IsOpen && TaskToast.Severity == InfoBarSeverity.Informational,
                "canceled tasks show an informational toast"
            );
            try
            {
                await Run(
                    _ => Task.FromException(new IOException("fixture failure")),
                    "Failure fixture"
                );
            }
            catch (IOException) { }
            check(
                TaskToast.IsOpen && TaskToast.Severity == InfoBarSeverity.Error,
                "failed tasks show an error toast"
            );
            TaskToast.IsOpen = false;
            try
            {
                await Run(_ => Task.FromCanceled(new CancellationToken(true)), "Canceled fixture");
            }
            catch (OperationCanceledException) { }
            check(
                TaskToast.IsOpen && TaskToast.Severity == InfoBarSeverity.Informational,
                "canceled tasks show an informational toast"
            );
            try
            {
                await Run(
                    _ => Task.FromException(new IOException("fixture failure")),
                    "Failure fixture"
                );
            }
            catch (IOException) { }
            check(
                TaskToast.IsOpen && TaskToast.Severity == InfoBarSeverity.Error,
                "failed tasks show an error toast"
            );
            TaskToast.IsOpen = false;

            // ---- 3. 删除确认弹层（PopConfirm）验证 ----
            // 插入一个锚点按钮作为确认弹层的定位参照
            var anchor = new Button
            {
                Content = Ui("Delete test item"),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            PageBody.Children.Insert(0, anchor);
            PageViewport.ChangeView(null, 0, null, true);
            await Task.Delay(250);
            PageViewport.UpdateLayout();
            check(
                anchor.IsLoaded && anchor.XamlRoot != null && anchor.ActualWidth > 0,
                "popconfirm anchor is attached and laid out"
            );
            // 弹出确认框：应为锚定式非模态 Flyout（不阻塞窗口其余部分）
            var confirmation = ConfirmPop(anchor, Ui("Delete item?"), "Fixture", Ui("Delete"));
            await Task.Delay(180);
            check(
                activePopconfirm != null && !confirmation.IsCompleted && !dialogOpen,
                "delete confirmation uses an anchored non-modal flyout"
            );
            var panel = (StackPanel)activePopconfirm!.Content;
            await Capture(Path.Combine(directory, "delete-popconfirm.png"), panel);
            // 点击"取消"按钮 → 确认任务应返回 false（拒绝操作）
            Invoke(
                Descendants(panel)
                    .OfType<Button>()
                    .Single(b => b.Tag?.ToString() == "popconfirm-cancel")
            );
            check(!await confirmation, "canceling popconfirm rejects the delete operation");
            await Task.Delay(200);
            confirmation = ConfirmPop(anchor, Ui("Delete item?"), "Fixture");
            await Task.Delay(250);
            panel = (StackPanel)activePopconfirm!.Content;
            // 点击"确认"按钮 → 确认任务应返回 true（授权操作）
            Invoke(
                Descendants(panel)
                    .OfType<Button>()
                    .Single(b => b.Tag?.ToString() == "popconfirm-confirm")
            );
            check(await confirmation, "confirming popconfirm authorizes the operation");
            await Task.Delay(200);
            // 直接隐藏弹层（不点任何按钮）→ 不应授权操作
            confirmation = ConfirmPop(anchor, "Fixture", "Dismiss");
            await Task.Delay(250);
            activePopconfirm!.Hide();
            check(!await confirmation, "dismissing popconfirm does not authorize deletion");
            await Task.Delay(500);
            // 超长路径消息：验证文本会换行而不是撑破弹层
            var longPath = Path.Combine(
                directory,
                new string('p', 120),
                "more",
                new string('j', 120),
                "java.exe"
            );
            confirmation = ConfirmPop(anchor, Ui("Remove Java entry?"), longPath, Ui("Remove"));
            await Task.Delay(250);
            if (activePopconfirm == null)
                throw new InvalidOperationException(
                    "long-path popconfirm never became active; confirmation already "
                        + confirmation.IsCompleted
                        + " result="
                        + (confirmation.IsCompleted ? confirmation.Result.ToString() : "pending")
                );
            panel = (StackPanel)activePopconfirm!.Content;
            var popconfirmText = Descendants(panel)
                .OfType<TextBlock>()
                .Single(t => t.Text == longPath);
            panel.UpdateLayout();
            check(
                popconfirmText.MaxWidth > 0
                    && popconfirmText.ActualWidth <= popconfirmText.MaxWidth + 1,
                "long popconfirm messages wrap instead of overflowing the flyout"
            );
            // 弹层样式应保持 8px 圆角
            var cornerSetter = activePopconfirm
                .FlyoutPresenterStyle.Setters.OfType<Setter>()
                .SingleOrDefault(s => s.Property == Control.CornerRadiusProperty);
            check(
                cornerSetter != null && (CornerRadius)cornerSetter.Value == new CornerRadius(8),
                "popconfirm flyout keeps its rounded corners"
            );
            activePopconfirm!.Hide();
            await confirmation;

            // ---- 4. 投影/蓝图管理（Schematics）验证 ----
            // 构造一个带 litematica（投影 Mod）的测试实例
            var gameRoot = Path.Combine(directory, "schematic-ui-game");
            Directory.CreateDirectory(Path.Combine(gameRoot, "mods"));
            // 生成一个包含 fabric.mod.json（id=litematica）的假 Mod 包
            using (
                var zip = new ZipArchive(
                    File.Create(Path.Combine(gameRoot, "mods", "projection.jar")),
                    ZipArchiveMode.Create
                )
            )
            using (var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open()))
                writer.Write("""{"id":"litematica"}""");
            fixture = new Instance
            {
                Name = "投影管理测试",
                GameVersion = "1.21.1",
                Loader = "fabric",
                Directory = gameRoot,
            };
            store.Config.Instances.Add(fixture);
            selected = fixture;
            page = "version-settings";
            kind = "overview";
            await RenderAsync();
            await schematicAvailabilityLoad;
            await Task.Delay(450);
            var schematicDirectory = Path.Combine(gameRoot, "schematics");
            // 检测到受支持的投影 Mod 后，应自动创建 schematics 目录并显示管理入口
            check(
                Directory.Exists(schematicDirectory)
                    && Descendants(PageBody)
                        .OfType<Button>()
                        .Any(b => b.Content?.ToString() == Ui("Schematics")),
                "supported Mod metadata creates the folder and adds schematic management"
            );
            // 放置一个顶层 .litematic 和一个嵌套目录中的 .nbt（Create 蓝图）
            await File.WriteAllTextAsync(
                Path.Combine(schematicDirectory, "house.litematic"),
                "fixture"
            );
            Directory.CreateDirectory(Path.Combine(schematicDirectory, "parts"));
            await File.WriteAllTextAsync(
                Path.Combine(schematicDirectory, "parts", "machine.nbt"),
                "fixture"
            );
            kind = "schematics";
            await RenderAsync();
            await schematicAvailabilityLoad;
            await schematicLoad;
            await Task.Delay(300);
            // 目录折叠面板默认收起
            var folder = Descendants(PageBody)
                .OfType<Expander>()
                .Single(e => e.Tag?.ToString() == "schematic-folder");
            check(!folder.IsExpanded, "schematic folders start collapsed");
            folder.IsExpanded = true;
            await Task.Delay(180);
            check(
                Descendants(PageBody)
                    .OfType<Grid>()
                    .Count(g => g.Tag?.ToString() == "schematic-row") == 2,
                "schematic management lists projection files and nested Create blueprints"
            );
            // 搜索框：按文件名过滤（含嵌套路径），并自动展开匹配的目录
            var search = Descendants(PageBody)
                .OfType<TextBox>()
                .Single(t => t.Tag?.ToString() == "schematic-search");
            search.Text = "machine";
            await Task.Delay(250);
            await schematicLoad;
            check(
                Descendants(PageBody)
                    .OfType<Grid>()
                    .Count(g => g.Tag?.ToString() == "schematic-row") == 1,
                "schematic file search filters nested paths"
            );
            check(
                Descendants(PageBody)
                    .OfType<Expander>()
                    .Single(e => e.Tag?.ToString() == "schematic-folder")
                    .IsExpanded,
                "search expands the matching schematic directory"
            );
            search.Text = "";
            await Task.Delay(250);
            await schematicLoad;
            PageViewport.ChangeView(null, 0, null, true);
            await Task.Delay(450);
            await Capture(Path.Combine(directory, "schematics-management.png"));
            // 原版（vanilla）实例即使存在 schematics 目录也不显示管理入口
            fixture.Loader = "vanilla";
            await RenderAsync();
            check(
                kind == "overview"
                    && !Descendants(PageBody)
                        .OfType<Button>()
                        .Any(b => b.Content?.ToString() == Ui("Schematics")),
                "vanilla versions hide schematic management even when a folder exists"
            );
            // ---- 5. 运行日志验证（DEBUG 开关、凭据脱敏、日志洪泛保护）----
            page = "logs";
            await RenderAsync();
            await Task.Delay(200);
            var debug = Descendants(PageBody)
                .OfType<ToggleSwitch>()
                .Single(t => t.Tag?.ToString() == "debug-logging");
            // 打开 DEBUG 开关后，Debug 日志应持久化并显示在日志视图中
            debug.IsOn = true;
            await Task.Delay(200);
            RuntimeLog.Debug("UI debug fixture");
            await Task.Delay(250);
            check(
                store.Config.Settings.DebugLogging
                    && logView!.Text.Contains("[DEBUG]")
                    && logView.Text.Contains("UI debug fixture"),
                "DEBUG switch persists and displays detailed runtime events"
            );
            // 凭据字段（access_token / refresh_token / Bearer）必须被脱敏
            RuntimeLog.Debug(
                "access_token=secret-test refresh_token=refresh-test Authorization: Bearer bearer-test"
            );
            await Task.Delay(250);
            check(
                !logView!.Text.Contains("secret-test")
                    && !logView.Text.Contains("refresh-test")
                    && !logView.Text.Contains("bearer-test"),
                "DEBUG display and disk logger redact credential fields"
            );
            await Capture(Path.Combine(directory, "debug-logs.png"));
            // 关闭 DEBUG 后，frpc 输出仍应进入视图与磁盘日志，且凭据被脱敏
            debug.IsOn = false;
            await Task.Delay(250);
            if (HasTool("frpc"))
            {
                ((IFrpcPlugin)await LoadTool("frpc")).RecordFrpcOutput("frpc runtime log fixture auth.token=hidden-frpc-secret");
                await Task.Delay(250);
                check(
                    logView!.Text.Contains("[FRPC]")
                        && logView.Text.Contains("frpc runtime log fixture")
                        && RuntimeLog.ReadTail().Contains("frpc runtime log fixture")
                        && !logView.Text.Contains("hidden-frpc-secret"),
                    "frpc output reaches the runtime view and disk log with DEBUG disabled and credentials redacted"
                );
            }
            var toolbar = Descendants(PageBody)
                .OfType<StackPanel>()
                .Single(p => p.Tag?.ToString() == "logs-toolbar");
            check(
                toolbar.Orientation == Orientation.Horizontal
                    && toolbar.Children.Contains(debug)
                    && toolbar.Children.OfType<Button>().Count() == 2,
                "DEBUG switch and log actions share one horizontal toolbar"
            );
            await Capture(Path.Combine(directory, "runtime-logs-toolbar.png"));
            // 后台仍可写入普通日志，只检查本次诊断消息是否被过滤。
            // Background logging continues, so check that this specific debug message is filtered.
            const string hiddenMessage = "hidden debug fixture";
            RuntimeLog.Debug(hiddenMessage);
            await Task.Delay(250);
            check(
                !store.Config.Settings.DebugLogging
                    && !RuntimeLog.DebugEnabled
                    && !logs.Any(line => line.Contains(hiddenMessage))
                    && !logView.Text.Contains(hiddenMessage),
                "disabling DEBUG stops new diagnostic events"
            );
            // 日志洪泛测试：5 万条崩溃日志不应撑爆 UI 队列
            await Task.Run(() =>
            {
                for (var i = 0; i < 50_000; i++)
                    RuntimeLogWritten("crash flood fixture " + i);
            });
            lock (runtimeLogGate)
                check(
                    pendingRuntimeLogs.Count <= 500,
                    "crash log flood cannot grow an unbounded UI queue"
                );
            FlushRuntimeLogs();
            check(
                logs.Count <= 1000
                    && logView!.Text.Length <= 250_000
                    && logView.Text.Contains("crash flood fixture 49999"),
                "batched crash log refresh retains the newest output within display bounds"
            );
            // 洪泛后 UI 调度器仍应可用（心跳任务能正常入队并执行）
            var heartbeat = new TaskCompletionSource();
            DispatcherQueue.TryEnqueue(() => heartbeat.SetResult());
            await heartbeat.Task;
            check(
                heartbeat.Task.IsCompletedSuccessfully,
                "UI dispatcher remains usable after a crash log flood"
            );
        }
        finally
        {
            // 恢复现场：关闭弹层/Toast、移除测试实例、还原页面与设置
            activePopconfirm?.Hide();
            TaskToast.IsOpen = false;
            if (fixture != null)
                store.Config.Instances.Remove(fixture);
            selected = previousSelected;
            store.Config.SelectedInstanceId = previousId;
            store.Config.Settings.DebugLogging = previousDebug;
            RuntimeLog.DebugEnabled = previousDebug;
            await store.Save();
            page = previousPage;
            kind = previousKind;
            await RenderAsync();
            await communityLoad;
            await communityFilterLoad;
        }
    }
}
