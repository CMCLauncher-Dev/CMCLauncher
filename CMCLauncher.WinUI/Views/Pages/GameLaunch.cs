// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：游戏启动页面部分，提供游戏启动配置与启动操作。
//
// Main  window  (partial):  the  game  launch  page,  providing  game  launch 
// configuration  and  launch  actions.
// ============================================================================

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    GameDebugWindow? StartInstanceDebugLog(Instance instance)
    {
        if (!instance.DebugMode)
            return null;
        var log = new GameDebugWindow(lightTheme, PrimaryColor, instance.Name, Ui);
        gameLogs.Add(log);
        log.Closed += (_, _) => gameLogs.Remove(log);
        log.Activate();
        return log;
    }

    // 修改任意窗口标题；游戏主窗口出现后按设置重命名。
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool SetWindowText(IntPtr hWnd, string text);

    readonly RunningGames runningGames = new();
    // 按实例跟踪排队和启动中的任务。一个实例完成时只移除自己的标识。
    // Track queued and starting launches by instance. Each launch removes only its own key on completion.
    readonly HashSet<string> startingInstances = new();
    readonly HashSet<GameDebugWindow> gameLogs = new();
    readonly AsyncGate launchAuthentication = new();
    static string LaunchKey(Instance instance) => "game-launch:" + instance.Id;
    bool AnyGameLaunching => launching || startingInstances.Count != 0;
    Button? launchCardStop;
    bool launching;
    string? launcherExitBehavior;
    TextBlock? launchStatusText;
    ProgressBar? launchCardProgress;
    Button? launchCardCancel;

    // 先验证账号并补全依赖，出现游戏窗口后才把启动任务标记完成。
    async Task Launch(Instance instance)
    {
        if (updatingModpack)
            throw new IOException(Ui("Wait for the modpack update to finish."));
        var key = LaunchKey(instance);
        if (!startingInstances.Add(key))
            throw new IOException(Ui("Wait for the current game to finish starting."));
        var accountKey = store.Config.SelectedAccount;
        GameDebugWindow? launchDebugWindow = null;
        WorkItem? ownWork = null;
        void ReportLaunch(double value, string stage)
        {
            // 同一实例重试时会复用键，丢弃上一次启动延迟送达的进度。
            // A retry reuses the key. Ignore late progress from the previous launch.
            if (!backgroundWork.TryGetValue(key, out var work) || work.Work != ownWork)
                return;
            work.Work.Progress = Math.Max(work.Work.Progress ?? 0, value);
            work.Work.Stage = stage;
            launchDebugWindow?.SetProgress(value, Ui(stage));
            RefreshTaskMetrics();
        }
        var progress = new Progress<(double Value, string Stage)>(update =>
            ReportLaunch(update.Value, update.Stage));
        try
        {
            SetTaskButtonsEnabled(task == null);
            await Run(
                async ct =>
                {
                    ownWork = CurrentWork;
                    launchDebugWindow = StartInstanceDebugLog(instance);
                    var launchStarted = DateTimeOffset.UtcNow;
                    Account account;
                    System.Text.Json.Nodes.JsonNode credentials;
                    // 串行刷新账号并读取最新凭据，随后释放锁，让不同实例并行准备文件和启动游戏。
                    // Serialize account refresh and credential reads, then release the gate before file preparation and launch.
                    using (await launchAuthentication.EnterAsync(ct))
                    {
                        account =
                            store.Config.Accounts.FirstOrDefault(a =>
                                a.Key == accountKey
                            )
                            ?? throw new Exception(Ui("Add an account first."));
                        MicrosoftAuth.EnsureAccountAllowed(store.Config.Accounts, account);
                        ReportLaunch(0, "Verifying account…");
                        if (account.Type == "yggdrasil")
                        {
                            // 发送第三方令牌前，先刷新用于验证游戏所有权的账号。
                            // Refresh the ownership account before sending any third-party token.
                            var owner = store.Config.Accounts.First(
                                MicrosoftAuth.IsVerifiedMinecraftPlayer
                            );
                            var verified = await auth.Refresh(
                                owner,
                                MicrosoftAuth.ConfiguredClientId,
                                ct
                            );
                            store.Config.Accounts[store.Config.Accounts.IndexOf(owner)] = verified;
                            using var external = new ExternalAuth(store.Config.Settings);
                            var refreshed = await external.Refresh(store.Config.Accounts, account, ct);
                            store.Config.Accounts[store.Config.Accounts.IndexOf(account)] = refreshed;
                            account = refreshed;
                            await store.Save();
                        }
                        if (account.Type == "microsoft")
                        {
                            var refreshed = await auth.Refresh(
                                account,
                                MicrosoftAuth.ConfiguredClientId,
                                ct
                            );
                            store.Config.Accounts[store.Config.Accounts.IndexOf(account)] = refreshed;
                            account = refreshed;
                            await store.Save();
                        }
                        credentials = CredentialVault.Read(account);
                    }
                    var launchedGame = await core.Launch(
                        instance,
                        account,
                        credentials,
                        ct,
                        progress,
                        localization,
                        launchDebugWindow == null ? null : launchDebugWindow.GameOutput
                    );
                    var visibilityOnLaunch = store.Config.Settings.LauncherVisibility;
                    var acknowledgeExit = visibilityOnLaunch is "close" or "hide_close"
                        ? (Action)(() => { })
                        : GameExitRestart.Watch(
                            launchedGame,
                            LauncherUpdateInstaller.Executable,
                            Path.Combine(store.Root, "logs", "game-exit-restart.log")
                        );
                    var running = runningGames.Add(instance, store.GameDirectory(instance), launchedGame);
                    RefreshLaunchCard();
                    // 界面正常处理退出时通知监视进程；只有界面失去响应才由它恢复启动器。
                    var monitoringDone = new TaskCompletionSource(
                        TaskCreationOptions.RunContinuationsAsynchronously
                    );
                    async Task ObserveExit()
                    {
                        try
                        {
                            // Observe kernel exit without waiting for inherited output pipes to close.
                            while (!launchedGame.HasExited)
                                await Task.Delay(250);
                            await monitoringDone.Task;
                            AddLog(instance.Name + ": game exited; applying launcher visibility setting");
                        }
                        catch (Exception ex)
                        {
                            AddLog("Game exit monitoring failed: " + ex.Message);
                        }
                        finally
                        {
                            await monitoringDone.Task;
                            try
                            {
                                acknowledgeExit();
                            }
                            catch (Exception ex)
                            {
                                AddLog("Game-exit acknowledgment failed: " + ex.Message);
                            }
                            launchDebugWindow?.SetProgress(100, Ui("Game exited"));
                            try
                            {
                                if (!ct.IsCancellationRequested && !running.StopRequested)
                                    await HandleGameExit(instance, launchedGame, launchStarted);
                                else
                                    await core.CompleteOptionsLaunch(launchedGame);
                            }
                            catch (Exception ex)
                            {
                                AddLog("Game exit finalization failed: " + ex.Message);
                            }
                            finally
                            {
                                runningGames.Remove(running);
                                launchedGame.Dispose();
                                SetTaskButtonsEnabled(task == null);
                                RefreshLaunchCard();
                                if (!runningGames.Any && !AnyGameLaunching)
                                    ApplyLauncherVisibilityOnExit();
                            }
                        }
                    }
                    _ = ObserveExit();
                    try
                    {
                        instance.LastPlayed = DateTime.Now;
                        await store.Save();
                        ReportLaunch(99, "Waiting for the game window…");
                        while (true)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (running.StopRequested)
                                throw new OperationCanceledException();
                            launchedGame.Refresh();
                            if (launchedGame.HasExited)
                                throw new Exception(
                                    UiFormat("The game exited before its window appeared (code {0}). Check the game log.", launchedGame.ExitCode)
                                );
                            if (launchedGame.MainWindowHandle != IntPtr.Zero)
                                break;
                            await Task.Delay(250, ct);
                        }
                        ReportLaunch(100, "Game window detected");
                        launchDebugWindow?.SetProgress(100, Ui("Game is running"));
                        if (!string.IsNullOrWhiteSpace(store.Config.Settings.GameWindowTitle))
                            SetWindowText(
                                launchedGame.MainWindowHandle,
                                store.Config.Settings.GameWindowTitle
                            );
                        await Task.Delay(350, ct);
                        if (running.StopRequested)
                            throw new OperationCanceledException();
                        if (launchedGame.HasExited)
                            throw new Exception(
                                UiFormat("The game exited during startup (code {0}). Check the game log.", launchedGame.ExitCode)
                            );
                    }
                    catch (OperationCanceledException)
                    {
                        runningGames.Stop(running);
                        await launchedGame.WaitForExitAsync();
                        throw;
                    }
                    finally
                    {
                        monitoringDone.TrySetResult();
                    }
                },
                Ui("Launch game · ") + instance.Name, backgroundKey: key, isLaunch: true,
                targets: WorkTargets.Launch(store.GameDirectory(instance))
            );
            Report("Game is running");
            if (startingInstances.Count == 1)
                ApplyLaunchVisibility();
        }
        catch (OperationCanceledException)
        {
            launchDebugWindow?.SetProgress(0, Ui("Cancelled"));
            throw;
        }
        catch (Exception ex)
        {
            launchDebugWindow?.SetProgress(0, ex.Message);
            throw;
        }
        finally
        {
            startingInstances.Remove(key);
            SetTaskButtonsEnabled(task == null);
            RefreshLaunchCard();
            if (!runningGames.Any && !AnyGameLaunching)
                ApplyLauncherVisibilityOnExit();
        }
    }

    // 根据「启动器可见性」设置决定游戏启动后对窗口的处置。
    void ApplyLaunchVisibility()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter)
            return;
        switch (store.Config.Settings.LauncherVisibility)
        {
            case "hide_close":
                launcherExitBehavior = "close";
                AppWindow.Hide();
                break;
            case "hide_reopen":
                launcherExitBehavior = "reopen";
                AppWindow.Hide();
                break;
            case "minimize":
                presenter.Minimize();
                break;
            case "close":
                Close();
                break;
        }
    }

    // 「隐藏并重新打开」：游戏退出后在弹崩溃报告前先行恢复窗口，
    // 使崩溃对话框有可见的宿主窗口，否则在隐藏窗口上显示会异常或卡住。
    async Task RestoreLauncherWindowAsync()
    {
        if (launcherExitBehavior != "reopen")
            return;
        launcherExitBehavior = null;
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (AppWindow.Presenter is OverlappedPresenter presenter)
                    AppWindow.Show();
            }
            catch (Exception ex)
            {
                AddLog("Restore launcher window failed: " + ex.Message);
            }
            finally
            {
                completion.TrySetResult();
            }
        });
        await completion.Task;
    }

    // 游戏退出后，依据先前选择的可见性偏好恢复/关闭启动器窗口。
    void ApplyLauncherVisibilityOnExit()
    {
        // 一次性消费：仅当退出前确实设置了退出行为才处理，随后复位，防止重复触发。
        if (launcherExitBehavior is not { } behavior)
            return;
        launcherExitBehavior = null;

        DispatcherQueue.TryEnqueue(() => ApplyWindowBehavior(behavior));
    }

    // 将字符串行为码映射为具体的窗口副作用。
    void ApplyWindowBehavior(string behavior)
    {
        // 分派表：把「行为标识 -> 副作用」的对应关系收敛到一处，方便后续扩展新行为。
        var dispatchTable = new Dictionary<string, Action?>
        {
            ["close"] = Close,
            ["reopen"] = () =>
            {
                if (AppWindow.Presenter is OverlappedPresenter presenter)
                    AppWindow.Show();
            },
        };

        // 未知行为码视为空操作 —— 保守地忽略，避免误关窗或误显示。
        dispatchTable.GetValueOrDefault(behavior)?.Invoke();
    }
//猜你看不懂-—-fuzhu
    // 并发依赖的进度回调可能乱序，显示值只前进，不往回跳。
    void UpdateLaunchProgress(double value, string stage)
    {
        if (!launching)
            return;
        launchProgressValue = Math.Max(launchProgressValue, Math.Clamp(value, 0, 100));
        if (activeWork != null)
        {
            activeWork.Progress = launchProgressValue;
            activeWork.Stage = stage;
            RefreshTaskMetrics();
        }
        RefreshLaunchCard(stage);
    }
}