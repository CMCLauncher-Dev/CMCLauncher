// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// WinUI（Windows  App 
// SDK）前端的主应用程序窗口。职责：拥有核心服务（LauncherCore、Modrinth、CurseForge、社区聚合、Microsoft 
// 认证）并将其状态/进度事件接入任务抽屉和日志视图；管理窗口外观（透明分层背景、DWM 
// 圆角、自定义标题栏按钮、窗口大小/位置持久化）；承载导航侧栏、页面框架、任务抽屉和拖放模组包导入表面；支持  CI  使用的无头"验证"模式。本 
// partial  类持有服务接线、窗口样式、日志和窗口位置持久化；导航构建和页面渲染位于  MainWindow.Navigation.cs。
//
// The  main  application  window  for  the  WinUI  (Windows  App  SDK) 
// front-end.  Responsibilities:  owns  the  core  services  (LauncherCore, 
// Modrinth,  CurseForge,  community  aggregation,  Microsoft  auth)  and 
// wires  their  status/progress  events  into  the  task  drawer  and  log 
// view;  manages  window  chrome  (transparent  layered  backdrop,  DWM 
// rounded  corners,  custom  caption  buttons,  window  size/position 
// persistence);  hosts  the  navigation  sidebar,  page  frame,  task  drawer, 
// and  the  drag-and-drop  modpack  import  surface;  supports  a  headless 
// "verification"  mode  used  by  CI.  This  partial  class  holds  service 
// wiring,  window  styling,  logging,  and  window-placement  persistence; 
// navigation  building  and  page  rendering  live  in 
// MainWindow.Navigation.cs.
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
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Windows.Storage.Pickers;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

/// <summary>
/// The main application window for the WinUI (Windows App SDK) front-end.
/// <para>
/// Responsibilities:
/// <list type="bullet">
/// <item>Owns the core services (<see cref="LauncherCore"/>, Modrinth, CurseForge,
///     community aggregation, Microsoft auth) and wires their status/progress
///     events into the task drawer and log view.</item>
/// <item>Manages window chrome: transparent layered backdrop, DWM rounded
///     corners, custom caption buttons, and window size/position persistence.</item>
/// <item>Hosts the navigation sidebar, page frame, task drawer, and the
///     drag-and-drop modpack import surface.</item>
/// <item>Supports a headless "verification" mode used by CI to capture UI
///     screenshots without showing the window on a desktop.</item>
/// </list>
/// </para>
/// <para>
/// This partial class holds service wiring, window styling, logging, and
/// window-placement persistence. Navigation building and page rendering live
/// in <c>MainWindow.Navigation.cs</c>.
/// </para>
/// </summary>
public sealed partial class MainWindow : Window
{
    /// <summary>Persistent settings/data store (instances, accounts, settings).</summary>
    readonly Store store;
    /// <summary>Core launcher engine: version catalog, downloads, game launch.</summary>
    readonly LauncherCore core;
    /// <summary>Modrinth API client (search, project details, downloads).</summary>
    readonly ModrinthService modrinth;
    /// <summary>CurseForge API client (search, project details, downloads).</summary>
    readonly CurseForgeCommunityService curseforge;
    /// <summary>Aggregates Modrinth + CurseForge into a unified community view.</summary>
    readonly CommunityService community;
    /// <summary>Microsoft OAuth flow for Minecraft Java accounts.</summary>
    readonly MicrosoftAuth auth;

    /// <summary>Identifier of the currently displayed page (e.g. "home", "download-mod").</summary>
    string page = "home",
        /// <summary>Kind of resource being browsed on the current download page.</summary>
        kind = "resourcepack";

    /// <summary>Instance filter label shown in the instance picker ("all instances" by default).</summary>
    string instanceFilter = "全部实例",
        /// <summary>Free-text query applied to the instance filter list.</summary>
        instanceQuery = "",
        /// <summary>Mod filter label shown in the mod list ("all mods" by default).</summary>
        modFilter = "全部 Mods",
        /// <summary>Free-text query applied to the mod list.</summary>
        modQuery = "";

    /// <summary>The instance currently selected in the sidebar (null = none).</summary>
    Instance? selected;
    /// <summary>World (save) currently selected for world-scoped operations, if any.</summary>
    string? world;
    /// <summary>Monotonically increasing counter bumped on every Render() call;
    /// pages compare it to detect stale async results.</summary>
    int renderVersion;

    // ---- Internal properties exposed to CMCPage subclasses ----

    /// <summary>Settings/data store, shared with page implementations.</summary>
    internal Store Store => store;
    /// <summary>Core launcher engine, shared with page implementations.</summary>
    internal LauncherCore Core => core;
    /// <summary>Modrinth service, shared with page implementations.</summary>
    internal ModrinthService ModrinthService => modrinth;
    /// <summary>Microsoft auth service, shared with page implementations.</summary>
    internal MicrosoftAuth Auth => auth;
    /// <summary>The instance currently selected in the sidebar.</summary>
    internal Instance? SelectedInstance => selected;
    /// <summary>Identifier of the currently displayed page.</summary>
    internal string CurrentPage
    {
        get => page;
        set => page = value;
    }
    /// <summary>Top-level navigation group currently expanded in the sidebar.</summary>
    internal string ExpandedNavigation
    {
        get => expandedNavigation;
        set => expandedNavigation = value;
    }
    /// <summary>Version counter of the last Render() call; used by pages to
    /// discard results that arrived after a navigation change.</summary>
    internal int RenderVersion => renderVersion;
    /// <summary>Active cancellation source for the in-flight community resource search.</summary>
    internal CancellationTokenSource? resourceSearch;
    /// <summary>Community project currently selected in the project detail view.</summary>
    SearchResult? selectedProject;
    /// <summary>Page to return to after the project detail view is closed.</summary>
    string resourceReturnPage = "download-mod";

    // ---- Delegated fetchers (assigned in the constructor once services exist) ----

    /// <summary>Fetches full details for a community project by id.</summary>
    Func<string, CancellationToken, Task<CommunityProject>> fetchProject = null!;
    /// <summary>Fetches the version list for a community project by id.</summary>
    Func<string, CancellationToken, Task<List<CommunityVersion>>> fetchProjectVersions = null!;
    /// <summary>Fetches one page of versions for a CurseForge project (paged listing).</summary>
    Func<string, int, int, CancellationToken, Task<CommunityVersionPage>>? fetchProjectVersionPage;
    /// <summary>Game category filter currently applied to community search ("all" by default).</summary>
    string communityGameCategory = "全部";
    /// <summary>Executes a paged community search across the aggregated sources.</summary>
    Func<
        string,
        string,
        CancellationToken,
        int,
        int,
        CommunitySearchFilters?,
        Task<CommunitySearchPage>
    > searchResourcePage = null!;
    /// <summary>Lists local content files (mods/packs) for a directory, off the UI thread.</summary>
    Func<string, string, string?, Task<List<ContentItem>>> listContent = (
        directory,
        type,
        targetWorld
    ) => Task.Run(() => ContentManager.ListFiles(directory, type, targetWorld));
    /// <summary>Completion task for the in-flight local content listing.</summary>
    Task contentLoad = Task.CompletedTask;
    /// <summary>Completion task for the in-flight imported-instance metadata load.</summary>
    Task importedMetadataLoad = Task.CompletedTask;

    /// <summary>Ring buffer of the most recent log lines (capped at 1000).</summary>
    internal readonly Queue<string> logs = new();
    /// <summary>The log TextBox on the "logs" page, if it is currently realized.</summary>
    internal TextBox? logView;
    /// <summary>True while a modal ContentDialog is open; suppresses some UI updates.</summary>
    bool dialogOpen;
    // ---- Win32 interop for custom window chrome (layered window, DWM frame) ----

    /// <summary>Reads a window long (extended style, etc.) from the window handle.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    /// <summary>Writes a window long (extended style, etc.) to the window handle.</summary>
    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    /// <summary>Sets color-key or alpha transparency on a layered window.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);

    /// <summary>Moves/resizes the window; used here only to force a frame refresh
    /// (SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED).</summary>
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags
    );

    /// <summary>SetWindowPos flag: force the non-client frame to be rebuilt.</summary>
    const uint SWP_FRAMECHANGED = 0x0020;
    /// <summary>SetWindowPos flag: keep the current position.</summary>
    const uint SWP_NOMOVE = 0x0002;
    /// <summary>SetWindowPos flag: keep the current size.</summary>
    const uint SWP_NOSIZE = 0x0001;
    /// <summary>SetWindowPos flag: keep the current Z order.</summary>
    const uint SWP_NOZORDER = 0x0004;

    /// <summary>Extends the DWM-drawn frame into the client area by the given margins
    /// (a value of -1 means "extend to the edge").</summary>
    [DllImport("dwmapi.dll")]
    static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    /// <summary>Sets a DWM window attribute (corner preference, cloak, etc.).</summary>
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(
        IntPtr hWnd,
        int dwAttribute,
        ref int pvAttribute,
        int cbAttribute
    );

    /// <summary>DWM frame margins: negative values extend the frame into the client area.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    /// <summary>GetWindowLong index for the extended window style (WS_EX_*).</summary>
    const int GWL_EXSTYLE = -20;
    /// <summary>WS_EX_LAYERED: marks the window as layered (enables per-pixel alpha).</summary>
    const int WS_EX_LAYERED = 0x80000;
    // A transparent backdrop provides no system material, so DWM will not draw
    // rounded corners automatically; the corner preference must be set explicitly.
    /// <summary>DWM attribute: window corner preference.</summary>
    const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    /// <summary>Corner preference value: round all four corners.</summary>
    const int DWMWCP_ROUND = 2;
    /// <summary>Corner preference value: no rounding.</summary>
    const int DWMWCP_DONOTROUND = 1;
    /// <summary>SetLayeredWindowAttributes flag: use a color key for transparency.</summary>
    const uint LWA_COLORKEY = 0x1;
    /// <summary>SetLayeredWindowAttributes flag: use a per-window alpha value.</summary>
    const uint LWA_ALPHA = 0x2;

    /// <summary>True when running in headless UI-verification mode (CI). In this mode
    /// the transparent/layered styling is skipped because it is unstable in a
    /// non-interactive session.</summary>
    internal bool Verifying;
    /// <summary>Container panel that page implementations fill with their content.</summary>
    internal StackPanel PageBody = new() { Spacing = 11 };

    /// <summary>
    /// Shows the window in verification mode: the HWND is created and fully laid out
    /// (so screenshots can be captured) but cloaked from the desktop and hidden from
    /// the task switcher.
    /// </summary>
    internal void ShowVerificationWindow()
    {
        const int DwmwaCloak = 13;
        var hwnd = WindowNative.GetWindowHandle(this);
        var cloak = 1;
        // Keep a real, laid-out HWND for capture without showing it on the user's desktop.
        Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(hwnd, DwmwaCloak, ref cloak, sizeof(int)));
        AppWindow.IsShownInSwitchers = false;
        AppWindow.Show(false);
    }

    /// <summary>
    /// Main window constructor. Wires up all services, applies the custom window
    /// chrome (layered + DWM rounded corners + full-client frame), builds the
    /// navigation, and starts the log/task timers.
    /// <para>
    /// When launched with <c>--verify-ui</c> (or <c>--verify-cms-ui</c> /
    /// <c>--verify-datapack-ui</c>) plus a directory argument, a separate data
    /// directory is used so CI verification never touches the user's real
    /// instances or account configuration.
    /// </para>
    /// </summary>
    public MainWindow(string[] args, LauncherLinkActivation? activation = null)
    {
        // --- Custom window chrome: layered window + DWM rounded corners ---
        try
        {
            var hWnd = WindowNative.GetWindowHandle(this);
            // Add WS_EX_LAYERED so the window supports per-pixel transparency.
            var exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
            SetWindowLong(hWnd, GWL_EXSTYLE, exStyle | WS_EX_LAYERED);
            // TransparentBackdrop has no system material, so DWM will not round the
            // window automatically; request rounded corners explicitly.
            var corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(
                hWnd,
                DWMWA_WINDOW_CORNER_PREFERENCE,
                ref corner,
                sizeof(int)
            );
            // Extend the DWM frame into the entire client area so XAML content fills
            // all four edges and the translucent layer is not inset relative to the
            // window bounds.
            var extend = new MARGINS
            {
                cxLeftWidth = -1,
                cxRightWidth = -1,
                cyTopHeight = -1,
                cyBottomHeight = -1,
            };
            DwmExtendFrameIntoClientArea(hWnd, ref extend);
            // Force a frame rebuild so DwmExtendFrame takes effect immediately and
            // removes the content inset.
            SetWindowPos(
                hWnd,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED
            );
        }
        catch (Exception ex)
        {
            // Non-fatal: the window still works without the custom chrome.
            RuntimeLog.Write("ERROR", "Failed to set layered window style: " + ex);
        }
        // --- Verification mode detection ---
        // When launched with --verify-ui / --verify-cms-ui / --verify-datapack-ui
        // plus a directory argument, a separate data directory is used so CI
        // verification never touches the user's real instances or accounts.
        Verifying = args.Length == 2 && (args[0] is "--verify-ui" or "--verify-cms-ui" or "--verify-datapack-ui");
        store = new Store(
            args.Length == 2 && (args[0] is "--verify-ui" or "--verify-cms-ui" or "--verify-datapack-ui")
                ? Path.Combine(Path.GetFullPath(args[1]), "data")
                : args is ["--local-test"] ? Program.LocalTestProfile : null
        );
        if (Verifying)
            store.Config.Settings.MicaEffect = false;
        sidebarCollapsed = store.Config.Settings.SidebarCollapsed;
        InitializeComponent();

        // --- Root content rounded-corner clip ---
        // The transparent backdrop has no system material, so DWM only rounds the
        // bottom-most layer; the upper translucent background is a sharp rectangle.
        // Apply a Composition RectangleClip with a matching 8 px radius to the root
        // content so it aligns with the DWM-drawn corners.
        var rootVisual = ElementCompositionPreview.GetElementVisual(ModpackDropRoot);
        var compositor = rootVisual.Compositor;
        var rectClip = compositor.CreateRectangleClip();
        rectClip.TopLeftRadius = rectClip.TopRightRadius =
            rectClip.BottomLeftRadius = rectClip.BottomRightRadius = new Vector2(8, 8);
        // Re-sync the clip rectangle whenever the window is loaded or resized.
        // When maximized, the clip is removed (DWM handles corners in that state).
        void SyncClip()
        {
            if (IsZoomed(WindowNative.GetWindowHandle(this)))
            {
                rootVisual.Clip = null;
                return;
            }
            rootVisual.Clip = rectClip;
            rectClip.Left = 0;
            rectClip.Top = 0;
            rectClip.Right = (float)ModpackDropRoot.ActualWidth;
            rectClip.Bottom = (float)ModpackDropRoot.ActualHeight;
        }
        ModpackDropRoot.Loaded += (_, _) => SyncClip();
        ModpackDropRoot.SizeChanged += (_, _) => SyncClip();
        rootVisual.Clip = rectClip;

        // --- Sub-system initialization ---
        InitializeCommunityFilterDrawer();
        InitializeFeedback();
        RuntimeLog.DebugEnabled = store.Config.Settings.DebugLogging;

        // --- Runtime log flush timer (150 ms) ---
        // Batches log lines from the file writer into the in-memory ring buffer
        // and the live log view, keeping the UI thread responsive.
        runtimeLogTimer.Interval = TimeSpan.FromMilliseconds(150);
        runtimeLogTimer.Tick += (_, _) => FlushRuntimeLogs();
        runtimeLogTimer.IsRepeating = false;
        RuntimeLog.Written += RuntimeLogWritten;

        // --- Drag-and-drop modpack import handlers ---
        ModpackDropRoot.AddHandler(
            UIElement.DragEnterEvent,
            new DragEventHandler(Modpack_DragOver),
            true
        );
        ModpackDropRoot.AddHandler(
            UIElement.DragOverEvent,
            new DragEventHandler(Modpack_DragOver),
            true
        );
        ModpackDropRoot.AddHandler(UIElement.DropEvent, new DragEventHandler(Modpack_Drop), true);

        // --- Task drawer wiring ---
        TaskDrawer.RegisterPropertyChangedCallback(
            SplitView.IsPaneOpenProperty,
            (_, _) => SyncTaskDrawerOverlay()
        );
        TaskDrawer.SizeChanged += (_, _) => ApplyPersonalization();
        TaskDrawerTitle.Text = Ui("Tasks in progress");
        TaskManagerLabel.Text = Ui("Tasks");
        PageTitle.Text = Ui(PageTitle.Text);
        PageSubtitle.Text = Ui(PageSubtitle.Text);
        ToolTipService.SetToolTip(TaskDrawerBackButton, Ui("Back"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(TaskDrawerBackButton, Ui("Back"));

        // --- Title bar and caption buttons ---
        ExtendsContentIntoTitleBar = true;
        InitializeCaptionButtons();
        InitializeFullClientFrame();

        // --- System backdrop ---
        // Attach a transparent backdrop immediately at startup rather than waiting
        // for the Activated event: before activation, the default system material
        // degrades to an opaque white background on the layered-window path.
        // The actual liquid-glass upgrade is handled by ApplyBackdrop later.
        if (!Verifying)
            SystemBackdrop = new TransparentBackdrop();
        Activated += InitializeVisibleBackdrop;
        // --- Page frame: defer first navigation until the frame is loaded ---
        // The page body may be set before the frame is ready; it is cached in
        // pendingPageBody and navigated to once PageFrame fires Loaded.
        var startupUpdateChecked = false;
        PageFrame.Loaded += (_, _) => _ = InitializePluginsAsync();
        PageFrame.Loaded += async (_, _) =>
        {
            pageFrameReady = true;
            var hasLauncherActivation = activation is not null;
            if (activation is { } windowActivation)
            {
                activation = null;
                Closed += (_, _) => windowActivation.Dispose();
                _ = ReceiveLauncherLinksAsync(windowActivation);
            }
            // One-time startup checks (only when not in verification mode).
            if (!startupUpdateChecked && !Verifying && (args.Length == 0 || hasLauncherActivation))
            {
                startupUpdateChecked = true;
                // Notify the user if the settings file was corrupted and recovered.
                if (store.RecoveredSettingsPath is { } backup)
                {
                    var message = Text("The settings file was damaged. Default settings are now in use. The original file is saved at:");
                    message.Text += "\n\n" + backup;
                    message.IsTextSelectionEnabled = true;
                    await new ContentDialog
                    {
                        XamlRoot = Content.XamlRoot,
                        Title = Ui("Launcher settings recovered"),
                        Content = message,
                        CloseButtonText = Ui("OK"),
                    }.ShowAsync();
                }
                // Offer to remove launcher records for imported instances whose
                // version files could not be read (game files are kept).
                if (store.NewlyHiddenImportedInstances.Count is > 0 and var count)
                {
                    var message = Text("");
                    message.Text = string.Format(Ui("{0} imported instance(s) were hidden because their version files could not be read. Remove their launcher records? Game files are kept."), count);
                    var dialog = new ContentDialog
                    {
                        XamlRoot = Content.XamlRoot,
                        Title = Ui("Unavailable imported instances"),
                        Content = message,
                        PrimaryButtonText = Ui("Remove records"),
                        CloseButtonText = Ui("Keep hidden"),
                        DefaultButton = ContentDialogButton.Close,
                    };
                    if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                        await store.ForgetHiddenImportedInstances();
                }
                // First-run: prompt for the Minecraft directory if not yet set.
                if (store.Config.Settings.MinecraftDirectorySetupPending)
                    await SetupMinecraftDirectory();
                await ShowStartupOptionsRecoveries();
                // Check for launcher updates in the background.
                if (store.Config.Settings.CheckLauncherUpdates)
                    _ = CheckLauncherUpdate(true);
            }
            // Navigate to the cached initial page now that the frame is ready.
            if (pendingPageBody is { } initial)
            {
                pendingPageBody = null;
                NavigatePage(initial);
            }
            launcherLinkStartupReady.TrySetResult();
        };

        // --- Navigation, title, and icon ---
        BuildNavigation();
        Title = "CMCLauncher";
        TitleIcon.Source = new BitmapImage(
            new Uri(Path.Combine(AppContext.BaseDirectory, "assets", "cmc-logo.png"))
        );
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "assets", "cmc-logo.ico"));

        // --- Core service instantiation and wiring ---
        core = new LauncherCore(store);
        InitializeTerracotta();
        importedMetadataLoad = LoadImportedMetadata();
        InitializeFrpc(
            args.Length == 2 && (args[0] is "--verify-ui" or "--verify-cms-ui" or "--verify-datapack-ui")
                ? Path.Combine(Path.GetFullPath(args[1]), "program", "frpc", "configs")
                : null
        );
        modrinth = new ModrinthService(core, store);
        curseforge = new(core, store, modrinth);
        community = new(modrinth, curseforge);
        auth = new MicrosoftAuth(core);

        // Assign the delegated fetchers so page implementations can call them
        // without holding direct references to the services.
        fetchPfpSkin = FindPfpSkin;
        fetchVersions = ct => core.VersionCatalog(ct);
        fetchDownloadLoaderBuilds = core.LoaderBuilds;
        fetchProject = community.ProjectDetails;
        fetchProjectVersions = community.ProjectVersions;
        fetchProjectVersionPage = curseforge.ProjectVersionPage;
        searchResourcePage = community.SearchPage;
        fetchCommunityFilters = modrinth.FilterCatalog;
        fetchCurseForgeFilters = curseforge.FilterCatalog;

        // --- Status and download-byte events ---
        // All services report status through Report(), which updates the task drawer.
        core.Status += Report;
        modrinth.Status += Report;
        curseforge.Status += Report;
        // Accumulate downloaded bytes into the active work item for progress display.
        curseforge.DownloadBytes += bytes =>
        {
            if (activeWork is { } work)
                Interlocked.Add(ref work.Bytes, bytes);
        };
        core.DownloadBytes += bytes =>
        {
            if (activeWork is { } work)
                Interlocked.Add(ref work.Bytes, bytes);
        };

        // --- Task metrics refresh timer (200 ms) ---
        taskViewTimer = DispatcherQueue.CreateTimer();
        taskViewTimer.Interval = TimeSpan.FromMilliseconds(200);
        taskViewTimer.Tick += (_, _) => RefreshTaskMetrics();

        // --- Download progress with stale-result guard ---
        // Capture the task/work/phase at callback time; if the task has ended or
        // been replaced by the time the queued UI update runs, discard it.
        core.DownloadProgress += value =>
        {
            var activeTask = task;
            var work = activeWork;
            var phase = work == null ? 0 : Volatile.Read(ref work.Phase);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (
                    activeTask != null
                    && task == activeTask
                    && !AnyGameLaunching
                    && work == activeWork
                    && work != null
                    && phase == Volatile.Read(ref work.Phase)
                )
                    UpdateDownloadProgress(value);
            });
        };

        // --- Log wiring ---
        // Process output is already on a worker thread; disk logging must stay
        // off the UI queue to avoid deadlocks.
        core.Log += AddLog;
        core.DebugLog += RuntimeLog.Debug;

        // --- Initial render and window placement ---
        ApplyTheme();
        Render();
        RestoreWindowSize();

        // Restore maximized state if the user last closed the window maximized.
        if (
            AppWindow.Presenter is OverlappedPresenter presenter
            && store.Config.Settings.StartMaximized
        )
        {
            presenter.Maximize();
        }

        InitializeWindowSizeSaving();
        systemUi.ColorValuesChanged += SystemThemeChanged;
        RuntimeLog.Write("INFO", "应用启动 · 程序目录=" + AppContext.BaseDirectory);

        // --- Cleanup on window close ---
        Closed += (_, _) =>
        {
            debugWindow?.CloseSafe();
            debugWindow = null;
            updateLifetime.Cancel();
            statsTimer?.Stop();
            homePerformanceTimer?.Stop();
            RuntimeLog.Written -= RuntimeLogWritten;
            runtimeLogTimer.Stop();
            core.DebugLog -= RuntimeLog.Debug;
            RuntimeLog.Write("INFO", "应用关闭");
            taskViewTimer.Stop();
            toastTimer?.Stop();
            activePopconfirm?.Hide();
            resourceSearch?.Cancel();
            systemUi.ColorValuesChanged -= SystemThemeChanged;
            task?.Cancel();
            // Cancel all in-flight background work items.
            foreach (var entry in backgroundWork.Values.ToArray())
                entry.Cancellation.Cancel();
            StopWallpaperVideo();
            core.Dispose();
            curseforge.Dispose();
            cmsClient?.Dispose();
        };
    }

    /// <summary>
    /// Reports a status message from any service thread. The message is always
    /// appended to the log, but the task-drawer stage is only updated if the
    /// reporting task/work/phase is still the current one (stale-result guard).
    /// </summary>
    internal void Report(string message)
    {
        var reportingTask = task;
        var reportingWork = activeWork;
        var phase = reportingWork == null ? 0 : Interlocked.Increment(ref reportingWork.Phase);
        void Apply()
        {
            AddLog(message);
            // Discard if the task, work item, or phase has changed since the
            // callback was captured (the work is no longer current).
            if (
                reportingTask == null
                || reportingTask != task
                || activeWork == null
                || activeWork != reportingWork
                || phase != Volatile.Read(ref activeWork.Phase)
            )
                return;
            // A new stage message resets the progress bar (it was for the old stage).
            if (activeWork.Stage != message)
                activeWork.Progress = null;
            activeWork.Stage = message;
            RefreshTaskMetrics();
        }
        if (DispatcherQueue.HasThreadAccess)
            Apply();
        else
            DispatcherQueue.TryEnqueue(Apply);
    }

    /// <summary>Appends a line to the runtime log (file + in-memory buffer).</summary>
    internal void AddLog(string line) => RuntimeLog.Write("INFO", line);

    /// <summary>Lock guarding the pending runtime log queue.</summary>
    readonly object runtimeLogGate = new();
    /// <summary>Queue of log lines waiting to be flushed to the UI (max 500).</summary>
    readonly Queue<string> pendingRuntimeLogs = new();
    /// <summary>Dispatcher timer that flushes pending log lines every 150 ms.</summary>
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer runtimeLogTimer = Microsoft
        .UI.Dispatching.DispatcherQueue.GetForCurrentThread()
        .CreateTimer();

    /// <summary>
    /// Called from the file-writer thread whenever a log line is written.
    /// Enqueues the line (truncated to 16 KB) into the pending queue, dropping
    /// the oldest lines if the queue exceeds 500 entries.
    /// </summary>
    void RuntimeLogWritten(string line)
    {
        lock (runtimeLogGate)
        {
            // 首条待处理日志触发一次延迟刷新，后续日志合并到同一批。
            // The first pending line schedules a delayed flush for the whole batch.
            var scheduleFlush = pendingRuntimeLogs.Count == 0;
            // The file keeps every line; only the live view drops old lines during a flood.
            pendingRuntimeLogs.Enqueue(line.Length > 16_000 ? line[^16_000..] : line);
            while (pendingRuntimeLogs.Count > 500)
                pendingRuntimeLogs.Dequeue();
            if (scheduleFlush)
                DispatcherQueue.TryEnqueue(() => runtimeLogTimer.Start());
        }
    }

    /// <summary>
    /// Flushes the pending log batch into the in-memory ring buffer (capped at
    /// 1000 lines) and, if the "logs" page is visible, appends to the TextBox
    /// (capped at 250 KB of text).
    /// </summary>
    void FlushRuntimeLogs()
    {
        string[] batch;
        lock (runtimeLogGate)
        {
            if (pendingRuntimeLogs.Count == 0)
                return;
            batch = pendingRuntimeLogs.ToArray();
            pendingRuntimeLogs.Clear();
        }
        foreach (var line in batch)
        {
            logs.Enqueue(line);
            while (logs.Count > 1000)
                logs.Dequeue();
        }
        if (page == "logs" && logView != null)
        {
            var text = logView.Text + Environment.NewLine + string.Join(Environment.NewLine, batch);
            logView.Text = text.Length > 250_000 ? text[^250_000..] : text;
        }
    }

    /// <summary>
    /// Switches the UI language: reloads the localization resource, persists the
    /// choice, rebuilds the navigation sidebar, and re-renders the current page.
    /// </summary>
    internal async Task SwitchLanguage(string lang)
    {
        localization.Reload();
        store.Config.Settings.LauncherLanguage = lang;
        pluginPage?.AppearanceChanged();
        await store.Save();
        LocalizeStaticChrome();
        // Tear down all navigation visuals and rebuild from scratch.
        NavigationMenu.Children.Clear();
        StopPageTransition();
        displayedPageRoute = null;
        PageSurface.Opacity = 1;
        navigationButtons.Clear();
        navigationButtonPalettes.Clear();
        navigationIndicators.Clear();
        navigationSubmenus.Clear();
        animatedSubmenus.Clear();
        animatedNavigationIndicators.Clear();
        selectedRootIndicator = selectedPageIndicator = null;
        BuildNavigation();
        Render();
    }

    /// <summary>Debounced timer (500 ms) that saves window geometry after a change.</summary>
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? windowSizeSaveTimer;
    /// <summary>The presenter state last observed; used to detect state transitions.</summary>
    OverlappedPresenterState? observedWindowState;

    /// <summary>
    /// Restores the window size and position from persisted settings.
    /// <para>
    /// If a saved position exists, the window is placed on the display nearest
    /// to that point (clamped to the work area). Otherwise it is centered on
    /// the primary display. Width/height are clamped to [800, 3000] × [500, 2000]
    /// and further limited to the display work area.
    /// </para>
    /// </summary>
    private void RestoreWindowSize()
    {
        var settings = store.Config.Settings;

        int width = Math.Clamp(settings.WindowWidth, 800, 3000);
        int height = Math.Clamp(settings.WindowHeight, 500, 2000);

        var savedPosition = settings.WindowX.HasValue && settings.WindowY.HasValue;
        var point = new Windows.Graphics.PointInt32(settings.WindowX ?? 0, settings.WindowY ?? 0);
        // Use the display nearest to the saved point, or the primary display.
        var display = savedPosition
            ? DisplayArea.GetFromPoint(point, DisplayAreaFallback.Nearest)
            : DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var area = display.WorkArea;
        width = Math.Min(width, area.Width);
        height = Math.Min(height, area.Height);
        // Clamp the position to the work area, or center if no position was saved.
        var x = savedPosition
            ? Math.Clamp(point.X, area.X, area.X + area.Width - width)
            : area.X + (area.Width - width) / 2;
        var y = savedPosition
            ? Math.Clamp(point.Y, area.Y, area.Y + area.Height - height)
            : area.Y + (area.Height - height) / 2;
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, width, height));
    }

    /// <summary>
    /// Sets up debounced window-geometry saving:
    /// <list type="bullet">
    /// <item>A 500 ms non-repeating timer saves the placement after any
    ///     size/position/presenter change.</item>
    /// <item>The <c>AppWindow.Closing</c> handler cancels the close, saves the
    ///     final geometry, then re-issues <c>Close()</c> so the save is not
    ///     lost on an immediate close after a drag.</item>
    /// </list>
    /// </summary>
    private void InitializeWindowSizeSaving()
    {
        observedWindowState =
            AppWindow.Presenter is OverlappedPresenter initial
            && initial.State != OverlappedPresenterState.Minimized
                ? initial.State
                : null;
        windowSizeSaveTimer = DispatcherQueue.CreateTimer();
        windowSizeSaveTimer.Interval = TimeSpan.FromMilliseconds(500);
        windowSizeSaveTimer.IsRepeating = false;

        windowSizeSaveTimer.Tick += async (_, _) =>
        {
            try
            {
                CaptureWindowPlacement();
                await store.Save();
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("ERROR", "保存窗口尺寸失败 · " + ex);
            }
        };

        // Flush pending geometry before shutdown, including an immediate close after dragging.
        var closingSaved = false;
        var closingSaving = false;
        AppWindow.Closing += async (_, args) =>
        {
            if (closingSaved)
                return;
            // Cancel the close so we can save first, then re-issue Close().
            args.Cancel = true;
            if (closingSaving)
                return;
            closingSaving = true;
            windowSizeSaveTimer.Stop();
            try
            {
                CaptureWindowPlacement();
                await store.Save();
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("ERROR", "Could not save window placement: " + ex);
            }
            finally
            {
                closingSaved = true;
                Close();
            }
        };

        // Debounce: restart the 500 ms timer on every size/position/presenter change.
        AppWindow.Changed += (sender, args) =>
        {
            var state = (sender.Presenter as OverlappedPresenter)?.State;
            UpdateHomePerformanceTimer();
            if (
                !args.DidSizeChange && !args.DidPositionChange && !args.DidPresenterChange
                && state == observedWindowState
            )
                return;
            CaptureWindowPlacement();

            windowSizeSaveTimer.Stop();
            windowSizeSaveTimer.Start();
        };
    }

    /// <summary>
    /// Captures the current window geometry into settings.
    /// <para>
    /// Only updates <c>StartMaximized</c> on an actual state transition (so
    /// closing an unchanged window does not overwrite a user-selected mode).
    /// Size/position are only saved when the window is in the Restored state
    /// and meets the minimum size threshold.
    /// </para>
    /// </summary>
    void CaptureWindowPlacement()
    {
        if (
            AppWindow.Presenter is not OverlappedPresenter presenter
            || presenter.State == OverlappedPresenterState.Minimized
        )
            return;
        var settings = store.Config.Settings;
        // Only an actual state transition changes the startup preference. Closing an
        // unchanged window must not overwrite a mode explicitly selected in Settings.
        if (observedWindowState != presenter.State)
            settings.StartMaximized = presenter.State == OverlappedPresenterState.Maximized;
        observedWindowState = presenter.State;
        if (presenter.State != OverlappedPresenterState.Restored)
            return;
        var size = AppWindow.Size;
        if (size.Width < 800 || size.Height < 500)
            return;
        settings.WindowWidth = size.Width;
        settings.WindowHeight = size.Height;
        settings.WindowX = AppWindow.Position.X;
        settings.WindowY = AppWindow.Position.Y;
    }
}
