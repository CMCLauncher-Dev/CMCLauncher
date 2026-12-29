// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：验证基础设施部分，提供  UI  自动化验证的公共支撑逻辑。
//
// Main  window  (partial):  the  verification  infrastructure  part,
// providing  common  supporting  logic  for  automated  UI  verification.
// ============================================================================

using System.IO.Compression;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using Windows.Storage;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    // Runs against a dedicated Store only, never the user's launcher configuration.
    internal async Task VerifyUi(string directory)
    {
        if (File.Exists(Path.Combine(directory, "capture-promo.txt")))
        {
            await CapturePromoPages(directory);
            return;
        }
        // 用固定项目和搜索结果替换网络入口，交互断言不依赖社区服务的实时数据。
        fetchCommunityFilters = _ =>
            Task.FromResult(
                new CommunityFilterCatalog(
                    [
                        new("1.21.1", "release"),
                        new("1.20.1", "release"),
                        new("24w10a", "snapshot"),
                        new("1.21-pre1", "snapshot"),
                        new("26.4-snapshot-5", "snapshot"),
                        new("26.4-rc-1", "snapshot"),
                        new("20w14infinite", "snapshot"),
                        new("25w14craftmine", "snapshot"),
                    ],
                    [
                        new("adventure", "mod", "categories"),
                        new("optimization", "modpack", "categories"),
                        new("realistic", "resourcepack", "categories"),
                        new("16x", "resourcepack", "resolutions"),
                        new("pbr", "resourcepack", "features"),
                        new("realistic", "shader", "categories"),
                        new("low", "shader", "performance impact"),
                    ],
                    [
                        new("fabric", ["mod", "modpack"]),
                        new("forge", ["mod", "modpack"]),
                        new("iris", ["shader"]),
                        new("minecraft", ["resourcepack"]),
                    ],
                    [new("MIT", "MIT License"), new("ARR", "All Rights Reserved")]
                )
            );
        var passed = new List<string>();
        var resourceRequests = new List<string>();
        fetchProject = (_, _) =>
            Task.FromResult(
                new CommunityProject(
                    "详情测试项目",
                    "项目摘要",
                    "# 使用说明\n\n支持 **粗体**、*斜体*、`代码` 和 [项目链接](https://modrinth.com)。\n\n- 自动解析依赖\n- 选择兼容版本\n\n> 保留原生界面。\n\n```text\n示例代码\n```\n\n| 版本 | 加载器 |\n| --- | --- |\n| 1.21.1 | Fabric |",
                    "",
                    123456,
                    100,
                    ["fabric"]
                )
            );
        fetchProjectVersions = (_, _) =>
            Task.FromResult(
                new List<CommunityVersion>
                {
                    new(
                        "new",
                        "新版测试文件",
                        "2.0",
                        "release",
                        "2026-10-21T00:00:00Z",
                        ["1.21.1"],
                        ["fabric"]
                    ),
                    new(
                        "old",
                        "旧版测试文件",
                        "1.0",
                        "beta",
                        "2025-01-01T00:00:00Z",
                        ["1.20.1"],
                        ["forge"]
                    ),
                    new(
                        "snapshot",
                        "资源正式发布但支持快照",
                        "3.0",
                        "release",
                        "2026-10-21T00:00:00Z",
                        ["24w10a", "24w14potato"],
                        ["fabric"]
                    ),
                }
            );
        fetchVersions = async ct =>
        {
            await Task.Delay(20, ct);
            return
            [
                new GameRelease("1.21.1", "release"),
                new GameRelease("1.20.1", "release"),
                new GameRelease("24w10a", "snapshot"),
                new GameRelease("24w14potato", "snapshot"),
            ];
        };
        searchResourcePage = async (query, type, ct, offset, limit, filters) =>
        {
            resourceRequests.Add(type);
            await Task.Delay(30, ct);
            return new CommunitySearchPage(
                [new SearchResult("fixture", "榜单测试 · " + type, "隔离榜单数据", type, "")],
                offset,
                limit,
                1
            );
        };
        async Task WaitForPageNavigation()
        {
            await Task.Delay(20);
            for (
                var attempt = 0;
                attempt < 80 && displayedPageRoute != CurrentPageRoute();
                attempt++
            )
                await Task.Delay(20);
        }
        void Check(bool value, string message)
        {
            if (!value)
                throw new Exception(message);
            passed.Add(message);
            File.AppendAllText(
                Path.Combine(directory, "passed.txt"),
                message + Environment.NewLine
            );
        }
        Check(new Settings().LauncherLanguage == "en_us", "new installations default to English");
        var crashStore = new Store(Path.Combine(directory, "crash-audit"));
        var crashInstance = new Instance
        {
            Directory = Path.Combine(directory, "crash-audit", "game"),
        };
        var crashDirectory = Path.Combine(crashStore.GameDirectory(crashInstance), "crash-reports");
        Directory.CreateDirectory(crashDirectory);
        var oldCrash = Path.Combine(crashDirectory, "old-crash.txt");
        await File.WriteAllTextAsync(oldCrash, "old unrelated crash");
        var crashStarted = DateTimeOffset.UtcNow;
        File.SetLastWriteTimeUtc(oldCrash, crashStarted.UtcDateTime.AddHours(-1));
        Check(
            CrashReport.LatestCrashFile(crashStore, crashInstance, crashStarted) == null,
            "old crash reports are excluded from the current launch"
        );
        var fatalLog = Path.Combine(crashStore.GameDirectory(crashInstance), "hs_err_pid123.log");
        await File.WriteAllTextAsync(
            fatalLog,
            "current JVM native crash --accessToken audit.private+token.value"
        );
        File.SetLastWriteTimeUtc(fatalLog, crashStarted.UtcDateTime.AddSeconds(1));
        Check(
            CrashReport.LatestCrashFile(crashStore, crashInstance, crashStarted) == fatalLog,
            "current JVM fatal error logs are included in crash diagnostics"
        );
        using (var auditProcess = System.Diagnostics.Process.GetCurrentProcess())
        {
            var crashReport = CrashReport.Build(
                crashStore,
                crashInstance,
                auditProcess,
                [],
                crashStarted
            );
            Check(
                !crashReport.Text.Contains("audit.private+token.value"),
                "exported JVM crash logs redact command-line access tokens"
            );
            Check(
                crashReport.Text.Contains("current JVM native crash")
                    && !crashReport.Text.Contains("old unrelated crash"),
                "exported crash report describes the current launch instead of a historical failure"
            );
        }
        await SwitchLanguage("zh_cn");
        await RenderAsync();
        var savedTaskPageTitle = PageTitle.Text;
        try
        {
            PageTitle.Text = "";
            await Run(_ =>
            {
                Tasks();
                Check(
                    Descendants(TaskDrawerBody).OfType<TextBlock>().Any(text =>
                        text.Text == "安装 · Sodium" && text.Visibility == Visibility.Visible),
                    "resource installation task keeps its project title with an empty page header"
                );
                return Task.CompletedTask;
            }, "安装 · Sodium");
        }
        finally
        {
            PageTitle.Text = savedTaskPageTitle;
        }

        page = "home";
        await RenderAsync();
        var oldPage = PageFrame.Content;
        var oldBody = PageBody;
        page = "more";
        await RenderAsync();
        bool HasDeveloperEntry() => AppearanceElements(PageBody).OfType<Button>()
            .Any(button => Equals(button.Tag, "toolbox-open:developer-ui"));
        Check(!HasDeveloperEntry() && !navigationButtons.ContainsKey("page:developer-ui"),
            "developer UI is hidden by default");
        page = "settings";
        await RenderAsync();
        var developerToggle = AppearanceElements(PageBody).OfType<ToggleSwitch>()
            .Single(toggle => Equals(toggle.Tag, "developer-mode"));
        developerToggle.IsOn = true;
        Check(navigationButtons.ContainsKey("page:developer-ui") == HasTool("developer-ui"),
            "enabling developer mode immediately adds the More menu entry");
        developerToggle.IsOn = false;
        Check(!navigationButtons.ContainsKey("page:developer-ui"),
            "disabling developer mode immediately removes the More menu entry");
        developerToggle.IsOn = true;
        page = "more";
        await RenderAsync();
        if (HasTool("developer-ui"))
        {
            Check(HasDeveloperEntry(), "developer UI is visible with developer mode enabled");
            page = "developer-ui";
            await RenderAsync();
            await WaitForPageNavigation();
            await WaitForUiExportLayout();
            var uiSources = DescribeUi();
            var uiOutput = await WriteUiExport(directory, uiSources, null, false);
            Check(Directory.EnumerateFiles(Path.Combine(uiOutput, "assets"), "*.svg").Any()
                && Directory.EnumerateFiles(Path.Combine(uiOutput, "assets"), "*.png").Any()
                && File.Exists(Path.Combine(uiOutput, "blank.png")) && File.Exists(Path.Combine(uiOutput, "reference.png")),
                "developer UI exports independent vector and raster assets from the live visual tree");
            var textLayer = uiSources.Last(source => source.Vector != null && source.Layer.Text != null);
            var singleLayer = await WriteUiExport(directory, uiSources, new HashSet<int> { textLayer.Layer.Id }, false);
            Check(Directory.EnumerateFiles(Path.Combine(singleLayer, "assets")).Single().EndsWith(".svg", StringComparison.Ordinal),
                "developer UI selected layer export excludes unrelated controls");
            var referenceOnly = await WriteUiExport(directory, uiSources, null, true);
            Check(File.Exists(Path.Combine(referenceOnly, "reference.png")) && !Directory.Exists(Path.Combine(referenceOnly, "assets")),
                "developer UI reference mode writes the reference without splitting the visual tree");
            var batch = await CaptureUiBatch(directory, ["developer-ui", "settings"], CancellationToken.None);
            using (var batchIndex = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(batch.Directory, "batch.json"))))
            {
                var exported = batchIndex.RootElement.GetProperty("pages");
                Check(batch.Completed == 2 && page == "developer-ui" && exported[1].GetProperty("views").GetArrayLength() >= 2,
                    "batch UI export covers scrolling pages and restores the original route");
            }
        }
        store.Config.Settings.DeveloperMode = false;
        RebuildNavigation();
        var wallpaperFixture = Path.Combine(directory, "personalization-wallpaper-fixture.png");
        await Capture(wallpaperFixture);
        var previousWallpaper = store.Config.Settings.CustomBackground;
        try
        {
            store.Config.Settings.CustomBackground = wallpaperFixture;
            ApplyTheme();
            var wallpaperSource = backgroundBrush.ImageSource;
            var sidebarSurface = Sidebar.Background;
            page = "personalization";
            await RenderAsync();
            await WaitForUiExportLayout();
            Check(wallpaperSource != null && ReferenceEquals(wallpaperSource, backgroundBrush.ImageSource)
                && ReferenceEquals(sidebarSurface, Sidebar.Background),
                "opening personalization preserves the loaded wallpaper and window palette");
        }
        finally
        {
            store.Config.Settings.CustomBackground = previousWallpaper;
            ApplyTheme();
        }
        page = "home";
        await RenderAsync();
        oldPage = PageFrame.Content;
        oldBody = PageBody;
        page = "more";
        await RenderAsync();
        Check(
            PageFrame.Content is LauncherContentPage
                && !ReferenceEquals(oldPage, PageFrame.Content)
                && !ReferenceEquals(oldBody, PageBody),
            "navigation creates distinct native pages and content containers"
        );
        Check(
            (PageFrame.ContentTransitions == null || PageFrame.ContentTransitions.Count == 0)
                && PageFrame.BackStack.Count == 0,
            "native Frame suppresses vertical entrance transitions and does not retain page history"
        );
        Check(
            ReferenceEquals(PageHeader.Parent, PageSurface)
                && ReferenceEquals(PageViewport.Parent, PageSurface),
            "page heading and body share one stationary transition surface"
        );
        var currentFade = pageNavigationAnimation;
        if (systemUi.AnimationsEnabled)
        {
            Check(currentFade != null && ReferenceEquals(OutgoingPageViewport.Content, oldBody)
                && currentFade.Children.Count == 2
                && currentFade.Children.All(animation => animation.Duration.TimeSpan.TotalMilliseconds == 160),
                "page navigation crossfades both bodies over 160 ms");
        }
        await RenderAsync();
        Check(
            pageNavigationAnimation == null
                || ReferenceEquals(pageNavigationAnimation, currentFade),
            "same-page content refresh does not restart the page fade"
        );
        for (var attempt = 0; attempt < 50 && pageNavigationAnimation != null; attempt++)
            await Task.Delay(20);
        Check(
            PageViewport.Opacity == 1 && pageNavigationAnimation == null
                && OutgoingPageViewport.Content == null,
            "page fade settles at full opacity without moving the content"
        );
        var fadeRoute = page;
        page = "settings";
        var immediateNavigation = RenderAsync();
        Check(
            displayedPageRoute == "settings" && immediateNavigation.IsCompleted,
            "navigation mounts the new page immediately without waiting for an exit animation"
        );
        await immediateNavigation;
        page = fadeRoute;
        await RenderAsync();
        for (var attempt = 0; attempt < 50 && pageNavigationAnimation != null; attempt++)
            await Task.Delay(20);
        Check(
            PageViewport.Opacity == 1 && pageNavigationAnimation == null
                && OutgoingPageViewport.Content == null,
            "rapid return settles at full opacity without a stale transition"
        );
        await File.WriteAllTextAsync(
            Path.Combine(directory, "motion-state.txt"),
            "Windows animations enabled: " + systemUi.AnimationsEnabled
        );
        var savedVersionCatalog = cachedVersions;
        var savedVersionFetch = fetchVersions;
        var savedInstance = selected;
        var savedRoute = page;
        var savedKind = kind;
        var catalogStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var catalogCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? editorTask = null;
        ContentDialog? instanceEditor = null;
        try
        {
            cachedVersions = [];
            fetchVersions = async ct =>
            {
                catalogStarted.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
                finally { catalogCancelled.TrySetResult(); }
                return [];
            };
            selected = new Instance { GameVersion = "1.21.1" };
            page = "version-settings";
            kind = "overview";
            editorTask = EditInstanceRuntime(selected);
            await catalogStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            for (var attempt = 0; instanceEditor == null && attempt < 20; attempt++)
            {
                instanceEditor = VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot)
                    .Where(popup => popup.Child != null)
                    .SelectMany(popup => Descendants(popup.Child).Prepend(popup.Child))
                    .OfType<ContentDialog>().FirstOrDefault();
                if (instanceEditor == null)
                    await Task.Delay(25);
            }
            Check(dialogOpen && instanceEditor != null && !editorTask.IsCompleted,
                "instance editor opens while the Minecraft catalog request is still pending");
            Check(instanceEditor!.Content is StackPanel { Children: var fields }
                && fields[0] is Grid { ColumnDefinitions.Count: 3 }
                && fields.OfType<TextBlock>().Any(label => label.Visibility == Visibility.Collapsed),
                "instance editor aligns its three selectors and collapses unused status");
            instanceEditor.Hide();
            await editorTask.WaitAsync(TimeSpan.FromSeconds(4));
            await catalogCancelled.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Check(!dialogOpen, "closing the instance editor cancels the pending catalog request");

            var editable = selected!;
            store.PrepareIsolatedInstance(editable);
            store.Config.Instances.Add(editable);
            var targetVersion = "1.21.2";
            await Store.AtomicJson(Store.SafePath(store.StorageDirectory(editable), $"versions/{targetVersion}/{targetVersion}.json"),
                new System.Text.Json.Nodes.JsonObject { ["id"] = targetVersion, ["mainClass"] = "fixture.Main" });
            cachedVersions = [new(targetVersion, "release")];
            instanceEditor = null;
            try
            {
                editorTask = EditInstanceRuntime(editable);
                Button? startButton = null;
                for (var attempt = 0; startButton == null && attempt < 40; attempt++)
                {
                    instanceEditor = VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot)
                        .Where(popup => popup.Child != null)
                        .SelectMany(popup => Descendants(popup.Child).Prepend(popup.Child))
                        .OfType<ContentDialog>().FirstOrDefault();
                    startButton = instanceEditor == null ? null : Descendants(instanceEditor).OfType<Button>()
                        .FirstOrDefault(button => Equals(button.Content, Ui("Start modification")));
                    if (startButton == null)
                        await Task.Delay(25);
                }
                Check(startButton != null, "instance editor exposes the Start modification action");
                var editorGrid = (Grid)((StackPanel)instanceEditor!.Content).Children[0];
                ((ComboBox)editorGrid.Children[0]).SelectedItem = targetVersion;
                using var releaseStatusLog = new ManualResetEventSlim();
                var statusLogThread = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var preparation = Ui("Preparing instance changes…");
                void HoldStatusLog(string line)
                {
                    if (!line.Contains(preparation, StringComparison.Ordinal))
                        return;
                    statusLogThread.TrySetResult(DispatcherQueue.HasThreadAccess);
                    releaseStatusLog.Wait(TimeSpan.FromSeconds(5));
                }
                RuntimeLog.Written += HoldStatusLog;
                try
                {
                    ((IInvokeProvider)new ButtonAutomationPeer(startButton!).GetPattern(PatternInterface.Invoke)).Invoke();
                    var loggedOnUi = await statusLogThread.Task.WaitAsync(TimeSpan.FromSeconds(4));
                    Check(!loggedOnUi && !editorTask.IsCompleted && task == null && TaskDrawer.IsPaneOpen
                        && backgroundWork.Values.Any(entry => entry.Work.Name == Ui("Edit instance"))
                        && reservations.Conflicts(WorkTargets.Files(store.GameDirectory(editable))),
                        "starting an instance modification keeps slow task logging off the UI thread");
                    TaskDrawer.IsPaneOpen = false;
                    await Task.Yield();
                    Check(!TaskDrawer.IsPaneOpen && !editorTask.IsCompleted,
                        "task drawer remains operable while an active instance modification waits for its log sink");
                    TaskDrawer.IsPaneOpen = true;
                }
                finally
                {
                    releaseStatusLog.Set();
                    RuntimeLog.Written -= HoldStatusLog;
                }
                await editorTask.WaitAsync(TimeSpan.FromSeconds(12));
                Check(editable.GameVersion == targetVersion && TaskDrawer.IsPaneOpen && task == null
                    && !reservations.Any && backgroundWork.Count == 0,
                    "starting an instance modification opens task progress and applies the selected version");
            }
            finally
            {
                TaskDrawer.IsPaneOpen = false;
                store.Config.Instances.Remove(editable);
                await store.Save();
            }
        }
        finally
        {
            instanceEditor?.Hide();
            cachedVersions = savedVersionCatalog;
            fetchVersions = savedVersionFetch;
            selected = savedInstance;
            page = savedRoute;
            kind = savedKind;
        }

        page = "home";
        await RenderAsync();

        if (HasTool("banner-designer")) await ((IToolVerification)await LoadTool("banner-designer")).Verify(Check, directory);
        await VerifyInstanceDebugMode(Check);
        await VerifyCrashExit(Check, directory);
        await VerifyFeedbackAndSchematics(Check, directory);
        if (HasTool("frpc")) await ((IToolVerification)await LoadTool("frpc")).Verify(Check, directory);
        await VerifyToolboxUi(Check, directory);
        if (HasTool("pfp")) await VerifyMinecraftPfp(Check, directory);
        await VerifyProxySettings(Check, directory);
        await VerifyJsonLocalization(Check);
        await VerifyJsonThemes(Check);
        await VerifyVersionOverview(Check, directory);
        await VerifyDeletionReasons(Check, directory);
        await VerifyCommunityFilterDrawer(Check, directory);
        Check(
            IsModpackFile("Pack.MRPACK") && IsModpackFile("Pack.ZIP") && !IsModpackFile("mod.jar"),
            "drag import recognizes both archive extensions case insensitively"
        );
        Check(
            Thread.CurrentThread.GetApartmentState() == ApartmentState.STA
                && ModpackDropRoot.AllowDrop
                && ModpackDropRoot.Background != null,
            "file drop window runs on STA with a hit-testable drop surface"
        );
        showModpackImportDialog = dialog =>
        {
            Check(
                dialogOpen
                    && dialog.DefaultButton == ContentDialogButton.Close
                    && dialog.CloseButtonText.Length > 0,
                "drag import requires explicit confirmation and allows cancellation"
            );
            Check(
                dialog.Content is StackPanel panel
                    && panel.Children.OfType<TextBlock>().Any(t => t.Text.Contains("Example.zip")),
                "drag confirmation displays dropped archive filename"
            );
            return Task.FromResult(ContentDialogResult.None);
        };
        Check(
            !await ConfirmModpackDrop(["Example.zip"]) && !dialogOpen && task == null,
            "cancelling dragged pack starts no task and releases dialog guard"
        );
        showModpackImportDialog = _ => Task.FromResult(ContentDialogResult.Primary);
        Check(
            await ConfirmModpackDrop(["Example.mrpack"]) && !dialogOpen,
            "confirming dragged pack accepts installation and releases dialog guard"
        );
        showModpackImportDialog = async dialog => await dialog.ShowAsync();
        store.Config.Settings.GameLanguage = "en_us";
        await store.Save();
        Check(
            Program.LoadedMuiLanguages.Count > 0,
            "WinUI language resources staged from languages folder"
        );
        // 前面的页面测试可能改变导航状态，先恢复主页并收起分组。
        // Earlier checks can change navigation. Start with Home selected and groups collapsed.
        page = "home";
        expandedGroups.Clear();
        SyncNavigation();
        await Task.Delay(300);
        var navRoots = NavigationMenu.Children.OfType<Button>().ToArray();
        Check(
            navRoots
                .Select(button =>
                    button.Content is Grid row ? row.Children.OfType<TextBlock>().Single().Text : ""
                )
                .SequenceEqual(new[] { "主页", "实例", "下载", "设置", "更多" }),
            "primary sidebar includes the Instances entry"
        );
        Check(
            navigationIndicators["root:home"].Opacity == 1
                && navigationIndicators["root:downloads"].Opacity == 0,
            "selected navigation item shows the native accent indicator"
        );
        Check(
            !navigationButtons.ContainsKey("page:version-settings"),
            "version settings not duplicated in settings sidebar"
        );
        Check(
            navigationSubmenus["downloads"]
                .Children.OfType<Button>()
                .Select(button => ((Grid)button.Content).Children.OfType<TextBlock>().Single().Text)
                .SequenceEqual(new[] { "原版游戏", "Mod", "整合包", "数据包", "资源包", "光影包", "地图", "投影/蓝图" })
                && navigationSubmenus["downloads"]
                    .Children.OfType<TextBlock>()
                    .Any(t => t.Text == "社区资源" && t.Opacity == 1),
            "community resource label is visible above resource categories"
        );
        expandedGroups.Add("downloads");
        SyncNavigation();
        ((FrameworkElement)Content).UpdateLayout();
        Check(
            navRoots.All(button => button.Visibility == Visibility.Visible)
                && navigationSubmenus["downloads"].Visibility == Visibility.Visible,
            "expanding download retains all parent menus"
        );
        Check(
            !systemUi.AnimationsEnabled || animatedSubmenus["downloads"].IsAnimating,
            "download submenu animates open when Windows animations are enabled"
        );
        expandedGroups.Add("settings");
        SyncNavigation();
        expandedGroups.Remove("downloads");
        SyncNavigation();
        expandedGroups.Add("downloads");
        SyncNavigation();
        await Task.Delay(300);
        Check(
            navigationSubmenus["downloads"].Visibility == Visibility.Visible
                && !animatedSubmenus["downloads"].IsAnimating,
            "submenu finishes at the latest state after rapid toggle reversal"
        );
        expandedGroups.Remove("downloads");
        SyncNavigation();
        Check(
            !systemUi.AnimationsEnabled || animatedSubmenus["downloads"].IsAnimating,
            "download submenu animates closed before hiding"
        );
        await Task.Delay(300);
        Check(
            navigationSubmenus["downloads"].Visibility == Visibility.Collapsed
                && animatedSubmenus["downloads"].View.Visibility == Visibility.Collapsed
                && navigationSubmenus["settings"].Visibility == Visibility.Visible,
            "collapsed submenu releases sidebar space after animation"
        );
        var oldHomeBrush = navigationButtons["root:home"].Background;
        page = "downloads";
        SyncNavigation();
        Check(
            !systemUi.AnimationsEnabled
                || animatedNavigationIndicators["root:downloads"].IsAnimating,
            "selected navigation blue indicator animates when Windows animations are enabled"
        );
        SyncNavigation();
        Check(
            ReferenceEquals(oldHomeBrush, navigationButtons["root:home"].Background),
            "navigation reuses the old selection brush during page changes"
        );
        var oldHome = navigationButtons["root:home"];
        foreach (var state in new[] { "PointerOver", "Pressed", "Normal" })
        {
            VisualStateManager.GoToState(oldHome, state, false);
            SyncNavigation();
            Check(
                ReferenceEquals(oldHome.Background, oldHomeBrush)
                    && ReferenceEquals(oldHome.Resources["ButtonBackgroundPressed"], oldHomeBrush),
                "old navigation item cannot restore its previous selection in native state " + state
            );
        }
        page = "settings";
        SyncNavigation();
        page = "home";
        SyncNavigation();
        await Task.Delay(260);
        Check(
            navigationIndicators["root:home"].Opacity == 1
                && navigationIndicators["root:downloads"].Opacity == 0
                && navigationIndicators["root:settings"].Opacity == 0
                && animatedNavigationIndicators.Values.All(indicator => !indicator.IsAnimating),
            "rapid navigation changes settle the blue indicator on the latest selection"
        );
        Check(
            navigationIndicators["root:home"].RenderTransform
                is CompositeTransform { ScaleY: 1, TranslateY: 0 },
            "navigation indicator finishes at its original size and position"
        );
        animatedNavigationIndicators["root:home"].SetSelected(false, false);
        animatedNavigationIndicators["root:home"].SetSelected(true, false);
        Check(
            navigationIndicators["root:home"].Opacity == 1
                && !animatedNavigationIndicators["root:home"].IsAnimating,
            "navigation indicator supports immediate updates without animation"
        );
        Check(
            LauncherCore.LoaderBuildPrefix("1.21.1", "neoforge") == "21.1.",
            "NeoForge build prefix maps Minecraft version"
        );
        Check(
            LauncherCore.LoaderBuildPrefix("1.20.1", "forge") == "1.20.1-",
            "Forge build prefix includes Minecraft version"
        );
        // 这三种界面语言没有对应的 WinUI 原生资源，使用随包提供的英文回退资源。
        // These UI locales have no native WinUI pack and use the bundled English fallback.
        var languageRoot = Path.Combine(AppContext.BaseDirectory, "languages");
        Check(
            Directory.EnumerateFiles(Path.Combine(languageRoot, "en-US"), "*.mui").Any()
            && Directory
                .GetDirectories(languageRoot)
                .Select(path => Path.GetFileName(path).ToLowerInvariant())
                .OrderBy(name => name)
                .SequenceEqual(
                    typeof(LocalizationCatalog)
                        .Assembly.GetManifestResourceNames()
                        .Where(name =>
                            name.StartsWith("CMCLauncher.Locales.") && name.EndsWith(".json")
                        )
                        .Select(name =>
                            name.Replace("CMCLauncher.Locales.", "")
                                .Replace(".json", "")
                                .Replace('_', '-')
                                .ToLowerInvariant()
                        )
                        .Where(name => name is not ("en-bs" or "lo-ls" or "zh-wy"))
                        .OrderBy(name => name)
                ),
            "WinUI resources cover supported native locales and include the English fallback"
        );
        Check(
            !File.Exists(Path.ChangeExtension(Environment.ProcessPath, ".pdb")),
            "published launcher does not ship debug symbols"
        );
        var stagedLanguages = Directory
            .GetDirectories(AppContext.BaseDirectory)
            .Select(Path.GetFileName)
            .Where(name =>
                name is not null
                && System.Text.RegularExpressions.Regex.IsMatch(
                    name,
                    "^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})+$"
                )
            )
            .ToArray();
        Check(
            Program.LoadedMuiLanguages.All(language =>
                stagedLanguages.Contains(language, StringComparer.OrdinalIgnoreCase)
            ),
            "preferred native language resources remain available across launcher processes"
        );
        // 后续导入、筛选和安装位置检查都使用隔离配置中的测试实例。
        var instance = new Instance
        {
            Name = "测试世界",
            GameVersion = "1.21.1",
            Loader = "fabric",
        };
        store.Config.Instances.Add(instance);
        selected = instance;
        foreach (var loader in new[] { "vanilla", "forge", "neoforge", "quilt" })
            store.Config.Instances.Add(
                new Instance
                {
                    Name = "测试 " + loader,
                    GameVersion = "1.20.1",
                    Loader = loader,
                }
            );
        var renameCandidate = new Instance { Name = instance.Name };
        showModpackNameDialog = async dialog =>
        {
            var shown = dialog.ShowAsync();
            await Task.Delay(100);
            Check(
                !dialog.IsPrimaryButtonEnabled,
                "modpack duplicate dialog prevents accepting original conflicting name"
            );
            var input = ((StackPanel)dialog.Content).Children.OfType<TextBox>().Single();
            input.Text = "重命名整合包";
            await Task.Delay(30);
            Check(
                dialog.IsPrimaryButtonEnabled,
                "valid modpack replacement name enables continued installation"
            );
            await Capture(Path.Combine(directory, "modpack-rename.png"));
            dialog.Hide();
            await shown;
            return ContentDialogResult.Primary;
        };
        await ResolveModpackName(renameCandidate, CancellationToken.None);
        Check(
            renameCandidate.Name == "重命名整合包" && !dialogOpen,
            "modpack name resolver returns chosen name to installer"
        );
        showModpackNameDialog = async dialog => await dialog.ShowAsync();
        var gameDir = store.GameDirectory(instance);
        Directory.CreateDirectory(Path.Combine(gameDir, "mods"));
        using (
            var zip = ZipFile.Open(
                Path.Combine(gameDir, "mods", "fixture.jar"),
                ZipArchiveMode.Create
            )
        )
        using (var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open()))
            await writer.WriteAsync(
                "{\"id\":\"fixture\",\"name\":\"测试 Mod\",\"version\":\"1.0\",\"description\":\"原生元数据识别\"}"
            );
        foreach (var name in new[] { "世界 A", "世界 B" })
        {
            var root = Path.Combine(gameDir, "saves", name, "datapacks");
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(
                Path.Combine(Path.GetDirectoryName(root)!, "level.dat"),
                "fixture"
            );
            using var zip = ZipFile.Open(Path.Combine(root, name + ".zip"), ZipArchiveMode.Create);
            using var writer = new StreamWriter(zip.CreateEntry("pack.mcmeta").Open());
            await writer.WriteAsync(
                "{\"pack\":{\"pack_format\":48,\"description\":\"" + name + " 数据包\"}}"
            );
        }
        foreach (var theme in new[] { "light", "dark" })
        {
            store.Config.Settings.Theme = theme;
            ApplyTheme();
            page = "home";
            await RenderAsync();
            await Task.Delay(200);
            Check(
                ((FrameworkElement)Content).ActualTheme
                    == (theme == "light" ? ElementTheme.Light : ElementTheme.Dark),
                theme + " root theme"
            );
            Check(
                ExtendsContentIntoTitleBar
                    && CustomTitleBar.ActualHeight == 40
                    && ((SolidColorBrush)CustomTitleBar.Background).Color == WindowBackground.Color
                    && CaptionButtonInset.ActualWidth >= 138,
                theme + " custom title bar matches theme and reserves system caption controls"
            );
            var launchButton = taskButtons.Single(b => b.Content?.ToString() == "启动游戏");
            var samplePrimary = Action("颜色检查", (_, _) => { }, true);
            taskButtons.Remove(samplePrimary);
            Check(
                ((SolidColorBrush)launchButton.Background).Color
                    == ((SolidColorBrush)samplePrimary.Background).Color
                    && ((SolidColorBrush)samplePrimary.Background).Color
                        == Brush(theme == "light" ? "#416D37" : "#536DBD").Color,
                theme + " primary actions match the home launch theme color"
            );
            Check(
                samplePrimary.Resources["ButtonBackgroundPointerOver"] is SolidColorBrush
                    && samplePrimary.Resources["ButtonBackgroundPressed"] is SolidColorBrush,
                theme + " primary actions provide themed native hover and pressed colors"
            );
            foreach (
                var name in new[]
                {
                    "home",
                    "instances",
                    "discover",
                    "mods",
                    "content",
                    "accounts",
                    "logs",
                    "settings",
                }
            )
            {
                page = name;
                await RenderAsync();
                await contentLoad;
                ((FrameworkElement)Content).UpdateLayout();
                await Task.Delay(150);
                var buttons = taskButtons.ToArray();
                // 折叠的批量操作栏不参与布局，其子按钮没有可验证的尺寸。
                // Buttons in a collapsed bulk action bar have no layout size to verify.
                static bool ParticipatesInLayout(Button button)
                {
                    for (DependencyObject? node = button; node != null; node = VisualTreeHelper.GetParent(node))
                        if (node is UIElement { Visibility: Visibility.Collapsed })
                            return false;
                    return button.IsLoaded;
                }
                var undersized = buttons.Where(ParticipatesInLayout)
                    .Where(b => b.ActualWidth < b.MinWidth || b.ActualHeight < 28)
                    .Select(b => $"{b.Content} ({b.ActualWidth}×{b.ActualHeight})")
                    .ToArray();
                Check(
                    undersized.Length == 0,
                    theme + " " + name + " button dimensions " + string.Join(", ", undersized)
                );
                Check(
                    buttons.All(b => b.Foreground != null),
                    theme + " " + name + " button foreground"
                );
                await Capture(Path.Combine(directory, theme + "-" + name + ".png"));
            }
        }
        page = "home";
        await RenderAsync();
        Check(
            Descendants(PageBody).OfType<Button>().Any(b => b.Content?.ToString() == "启动游戏"),
            "home has primary launch control"
        );
        var homeLaunch = Descendants(PageBody)
            .OfType<Button>()
            .Single(b => b.Content?.ToString() == "启动游戏");
        Check(
            homeLaunch.Style == null,
            "launch button retains the built-in WinUI template and native pressed-state feedback"
        );
        Check(
            homeLaunch.MinWidth >= 172
                && homeLaunch.Height == 44
                && Descendants(PageBody)
                    .OfType<Button>()
                    .Any(b => b.Content?.ToString() == "切换版本")
                && Descendants(PageBody)
                    .OfType<Button>()
                    .Any(b => b.Content?.ToString() == "版本设置")
                && Descendants(PageBody)
                    .OfType<Button>()
                    .Any(b => b.Content?.ToString() == "添加账号"),
            "home presents compact version actions and a separate account entry"
        );
        Check(
            HomeCustomizeButton.Visibility == Visibility.Visible
                && store
                    .Config.Settings.HomeCards.Select(c => c.Id)
                    .SequenceEqual(new[] { "account", "game" }),
            "home customization starts with only account and game cards"
        );
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(HomeCustomizeButton).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(150);
        OpenHomeCardDrawer(homeAddCardButton!);
        await Task.Delay(100);
        var addPerformance = Descendants(CommunityFilterDrawerBody)
            .OfType<Button>()
            .Single(b => b.Tag?.ToString() == "home-add:performance");
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(addPerformance).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(250);
        Check(
            store.Config.Settings.HomeCards.Any(c => c.Id == "performance" && c.Width == 1),
            "optional performance card can be added and defaults to half width"
        );
        var accountWidth = Descendants(PageBody)
            .OfType<ComboBox>()
            .First(c => c.Header?.ToString() == "宽度");
        accountWidth.SelectedIndex = 1;
        await Task.Delay(200);
        var accountHeight = Descendants(PageBody)
            .OfType<ComboBox>()
            .First(c => c.Header?.ToString() == "高度");
        accountHeight.SelectedIndex = 2;
        await Task.Delay(200);
        Check(
            store.Config.Settings.HomeCards[0].Width == 1
                && store.Config.Settings.HomeCards[0].Height == 3,
            "home card width and height choices persist immediately"
        );
        var moveDown = Descendants(PageBody)
            .OfType<Button>()
            .First(b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b) == "下移");
        (
            (IInvokeProvider)new ButtonAutomationPeer(moveDown).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(200);
        Check(store.Config.Settings.HomeCards[0].Id == "game", "home cards can be reordered");
        var removePerformance = Descendants(PageBody)
            .OfType<Button>()
            .Single(b => b.Tag?.ToString() == "home-remove:performance");
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(removePerformance).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(200);
        Check(
            !store.Config.Settings.HomeCards.Any(c => c.Id == "performance"),
            "optional home cards can be removed"
        );
        var removeLaunch = Descendants(PageBody)
            .OfType<Button>()
            .Single(b => b.Tag?.ToString() == "home-remove:game");
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(removeLaunch).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(200);
        Check(
            store.Config.Settings.HomeCards.All(c => c.Id != "game"),
            "the home launch card can be removed"
        );
        OpenHomeCardDrawer(homeAddCardButton!);
        await Task.Delay(100);
        var addLaunch = Descendants(CommunityFilterDrawerBody)
            .OfType<Button>()
            .Single(b => b.Tag?.ToString() == "home-add:game");
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(addLaunch).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(250);
        Check(
            store.Config.Settings.HomeCards.Any(c => c.Id == "game"),
            "the home launch card can be restored"
        );
        store.Config.Settings.HomeCards =
        [
            new HomeCardPlacement { Id = "account" },
            new HomeCardPlacement { Id = "game" },
        ];
        await store.Save();
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(HomeCustomizeButton).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(150);
        await ConfigureInstance();
        await WaitForPageNavigation();
        Check(
            page == "version-settings"
                && PageBackButton.Visibility == Visibility.Visible,
            "version settings uses a header back arrow"
        );
        Check(
            !Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "存档管理"),
            "overview page omits the world-management panel"
        );
        kind = "files";
        await RenderAsync();
        Check(
            !Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "截图查看")
                && Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "存档管理")
                && Descendants(PageBody)
                    .OfType<Button>()
                    .Any(b => b.Content?.ToString() == "导入存档 ZIP")
                && Descendants(PageBody)
                    .OfType<Button>()
                    .Any(b => b.Content?.ToString() == "导出 ZIP"),
            "world tab omits screenshots and retains world import/export"
        );
        foreach (
            var tab in new[] { "overview", "files", "mod", "resourcepack", "datapack", "shader" }
        )
        {
            kind = tab;
            await RenderAsync();
            await contentLoad;
            Check(
                PageBackButton.Visibility == Visibility.Visible
                    && !Descendants(PageBody)
                        .OfType<Button>()
                        .Any(b => b.Content?.ToString() == "← 返回主页")
                    && !Descendants(PageBody)
                        .OfType<ComboBox>()
                        .Any(c => c.ItemsSource is IEnumerable<Instance>),
                tab + " keeps a single header arrow and the selected instance"
            );
        }
        PageBack_Click(this, new RoutedEventArgs());
        await WaitForPageNavigation();
        Check(
            page == "home" && PageBackButton.Visibility == Visibility.Collapsed,
            "header back arrow returns home and hides"
        );
        var originalListContent = listContent;
        var cacheFixture = Path.Combine(gameDir, "mods", "fixture.jar");
        var secondCopy = Path.Combine(store.Root, "cache-copy", "renamed-copy.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(secondCopy)!);
        File.Copy(cacheFixture, secondCopy);
        var beforeInspect = ContentInspectionCache.InspectionCount;
        var cachedFirst = await ContentInspectionCache.GetAsync(
            cacheFixture,
            "mod",
            true,
            store.Root
        );
        var afterFirst = ContentInspectionCache.InspectionCount;
        var cachedCopy = await ContentInspectionCache.GetAsync(
            secondCopy,
            "mod",
            false,
            store.Root
        );
        Check(
            cachedFirst.Item.Name == cachedCopy.Item.Name
                && cachedCopy.Item.File == "renamed-copy.jar"
                && !cachedCopy.Item.Enabled
                && ContentInspectionCache.InspectionCount == afterFirst,
            "content cache reuses identical files across instances and keeps local filename and enabled state"
        );
        File.Delete(secondCopy);
        using (var changed = ZipFile.Open(secondCopy, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(changed.CreateEntry("fabric.mod.json").Open()))
            await writer.WriteAsync(
                "{\"id\":\"changed\",\"name\":\"更新后的 Mod\",\"version\":\"2\"}"
            );
        var changedCopy = await ContentInspectionCache.GetAsync(
            secondCopy,
            "mod",
            true,
            store.Root
        );
        Check(
            changedCopy.Item.Name == "更新后的 Mod"
                && ContentInspectionCache.InspectionCount == afterFirst + 1,
            "changed content invalidates metadata cache"
        );
        ContentInspectionCache.ClearMemory();
        var diskCached = await ContentInspectionCache.GetAsync(secondCopy, "mod", true, store.Root);
        Check(
            diskCached.Item.Name == "更新后的 Mod"
                && ContentInspectionCache.InspectionCount == afterFirst + 1,
            "persisted metadata cache is reused after clearing process memory"
        );
        var pendingList = new TaskCompletionSource<List<ContentItem>>();
        listContent = (_, _, _) => pendingList.Task;
        page = "version-settings";
        kind = "mod";
        var oldRender = RenderAsync();
        await WaitForPageNavigation();
        Check(
            oldRender.IsCompleted
                && !pendingList.Task.IsCompleted
                && PageFrame.Content is LauncherContentPage,
            "content page opens before delayed file identification completes"
        );
        var oldLoad = contentLoad;
        page = "home";
        await RenderAsync();
        pendingList.SetResult([]);
        await oldRender;
        await oldLoad;
        Check(
            PageTitle.Text == "主页"
                && PageBackButton.Visibility == Visibility.Collapsed
                && !Descendants(PageBody)
                    .OfType<Button>()
                    .Any(b => b.Content?.ToString() == "Mods"),
            "late settings load cannot add tabs or overwrite another page heading"
        );
        listContent = originalListContent;
        var savedProject = fetchProject;
        var savedProjectVersions = fetchProjectVersions;
        var delayedProject = new TaskCompletionSource<CommunityProject>();
        fetchProject = (_, _) => delayedProject.Task;
        selectedProject = new SearchResult("delayed", "旧详情", "", "mod", "");
        page = "resource-detail";
        var oldDetails = RenderAsync();
        await WaitForPageNavigation();
        Check(
            PageFrame.Content is LauncherContentPage
                && Descendants(PageBody).OfType<ProgressRing>().Any(),
            "project details opens immediately while metadata loads"
        );
        page = "home";
        await RenderAsync();
        delayedProject.SetResult(new CommunityProject("旧详情", "", "", "", 0, 0, []));
        await oldDetails;
        Check(
            PageTitle.Text == "主页"
                && PageBackButton.Visibility == Visibility.Collapsed
                && !Descendants(PageBody).OfType<Expander>().Any(),
            "late community details cannot replace the current page"
        );
        fetchProject = savedProject;
        fetchProjectVersions = savedProjectVersions;
        await VerifyResourceDetailLoading(Check);
        var savedVersions = fetchVersions;
        var delayedVersions = new TaskCompletionSource<List<GameRelease>>();
        fetchVersions = _ => delayedVersions.Task;
        page = "downloads";
        await RenderAsync();
        page = "home";
        await RenderAsync();
        delayedVersions.SetException(new HttpRequestException("old request failure"));
        await Task.Delay(60);
        Check(
            PageTitle.Text == "主页"
                && !Descendants(PageBody)
                    .OfType<TextBlock>()
                    .Any(t => t.Text.Contains("old request failure")),
            "late game catalog failure cannot modify the current page"
        );
        fetchVersions = savedVersions;
        var delayedContent = new TaskCompletionSource<List<ContentItem>>();
        listContent = (_, _, _) => delayedContent.Task;
        page = "version-settings";
        kind = "mod";
        var failedSettings = RenderAsync();
        await WaitForPageNavigation();
        var failedLoad = contentLoad;
        page = "home";
        await RenderAsync();
        delayedContent.SetException(new IOException("old content failure"));
        await failedSettings;
        await failedLoad;
        Check(
            PageTitle.Text == "主页"
                && !Descendants(PageBody)
                    .OfType<TextBlock>()
                    .Any(t => t.Text.Contains("old content failure")),
            "late content failure cannot add an error to another page"
        );
        listContent = originalListContent;
        page = "home";
        await RenderAsync();
        var modVersion = new CommunityVersion(
            "compatible",
            "测试",
            "1",
            "release",
            "",
            ["1.21.1"],
            ["fabric"]
        );
        var destinationPrompts = 0;
        showInstallDialog = dialog =>
        {
            destinationPrompts++;
            return Task.FromResult(ContentDialogResult.Primary);
        };
        var directDestination = await ResolveInstallDestination("mod", modVersion);
        Check(
            directDestination?.Instance == instance && destinationPrompts == 0,
            "compatible Mod installs to home instance without prompting"
        );
        // 其他测试也会创建原版实例，按名称和加载器定位安装测试的实例。
        // Other checks also create vanilla instances. Identify the install fixture by name and loader.
        var vanillaHome = store.Config.Instances.Single(i => i.Name == "测试 vanilla" && i.Loader == "vanilla");
        selected = vanillaHome;
        var alternateDestination = await ResolveInstallDestination("mod", modVersion);
        Check(
            alternateDestination?.Instance == instance
                && selected == vanillaHome
                && destinationPrompts == 1,
            "incompatible Mod prompts for compatible location without changing home selection"
        );
        showInstallDialog = dialog => Task.FromResult(ContentDialogResult.None);
        Check(
            await ResolveInstallDestination("mod", modVersion) == null && selected == vanillaHome,
            "cancelling location dialog leaves home instance unchanged"
        );
        Check(
            InstallationReason(instance, "shader", modVersion)?.Contains("Iris") == true,
            "shader checks enabled shader runtime rather than Mod loader alone"
        );
        var irisFile = Path.Combine(gameDir, "mods", "renamed-shader-runtime.jar");
        using (var shaderJar = ZipFile.Open(irisFile, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(shaderJar.CreateEntry("fabric.mod.json").Open()))
            await writer.WriteAsync("{\"id\":\"iris\",\"name\":\"Iris\",\"version\":\"1\"}");
        Check(
            InstallationReason(instance, "shader", modVersion) == null,
            "shader accepts enabled Iris identified from metadata"
        );
        File.Move(irisFile, irisFile + ".disabled");
        Check(
            InstallationReason(instance, "shader", modVersion) != null,
            "disabled Iris does not enable shader installation"
        );
        File.Delete(irisFile + ".disabled");
        showInstallDialog = async dialog => await dialog.ShowAsync();
        selected = instance;
        Check(
            Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "测试世界")
                && Descendants(PageBody)
                    .OfType<TextBlock>()
                    .Any(t => t.Text.StartsWith("Minecraft 1.21.1"))
                && Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "当前账号"),
            "home shows current game version and account"
        );
        store.Config.Settings.LauncherLanguage = "en_us";
        page = "home";
        await RenderAsync();
        var englishHomeText = Descendants(PageBody)
            .OfType<TextBlock>()
            .Select(t => t.Text)
            .ToArray();
        Check(
            englishHomeText.Contains("Sign in with Microsoft to unlock offline accounts.")
                && englishHomeText.Contains("Add an account to launch the game")
                && !englishHomeText.Any(text =>
                    text.Contains("登录正版账号") || text.Contains("添加账号后即可启动")
                ),
            "English home localizes account and launch status copy"
        );
        Check(
            Ui("Screenshots") == "Screenshots"
                && Ui("Java") == "Java"
                && Ui("Current file progress") == "Current file progress"
                && Ui("Installation options") == "Installation options",
            "English localization covers screenshots, Java, task status, and install options"
        );
        store.Config.Settings.LauncherLanguage = "zh_cn";
        await RenderAsync();
        foreach (var category in new[] { "mod", "resourcepack", "datapack", "shader" })
        {
            page = "download-" + category;
            await RenderAsync();
            for (
                var wait = 0;
                wait < 100
                    && !Descendants(PageBody)
                        .OfType<TextBlock>()
                        .Any(t => t.Text == "榜单测试 · " + category);
                wait++
            )
                await Task.Delay(20);
            Check(
                resourceRequests.Contains(category)
                    && Descendants(PageBody)
                        .OfType<TextBlock>()
                        .Any(t => t.Text == "榜单测试 · " + category),
                category + " ranking loads automatically on entry"
            );
            Check(
                !Descendants(PageBody)
                    .OfType<ComboBox>()
                    .Any(c => c.ItemsSource is IEnumerable<Instance>),
                category + " download page has no instance dropdown"
            );
            Check(
                Descendants(PageBody)
                    .OfType<ComboBox>()
                    .Any(c => c.Tag?.ToString() == "community-filter-version"),
                category + " resource list exposes a game version filter"
            );
            Check(
                !Descendants(PageBody).OfType<ComboBox>().Any(c => c.Items.Contains("modpack"))
                    && Descendants(PageBody)
                        .OfType<Button>()
                        .Any(b => b.Content?.ToString() == "搜索")
                    && !Descendants(PageBody)
                        .OfType<Button>()
                        .Any(b => b.Content?.ToString() is "停用" or "移除" or "导入 ZIP"),
                category + " download page searches online content only"
            );
        }
        await VerifyCommunityPagination(Check, directory);
        await communityFilterLoad;
        await Task.Delay(500);
        var detailsButton = Descendants(PageBody)
            .OfType<Button>()
            .First(b => b.Content?.ToString() == "查看详情");
        PageBody.Children.Add(new Border { Height = 1800 });
        PageViewport.UpdateLayout();
        PageViewport.ChangeView(null, 420, null, true);
        await Task.Delay(80);
        Check(
            PageViewport.VerticalOffset > 100,
            "community list is scrolled before opening project details"
        );
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(detailsButton).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await WaitForPageNavigation();
        await Task.Delay(100);
        ((FrameworkElement)Content).UpdateLayout();
        Check(
            page == "resource-detail"
                && Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "详情测试项目"),
            "community list opens native project details"
        );
        Check(
            PageViewport.VerticalOffset < 1,
            "project details reset outer scroll position to show the information card first"
        );
        Check(
            !Descendants(PageBody)
                .OfType<ComboBox>()
                .Any(c => c.ItemsSource is IEnumerable<Instance>),
            "project details default to home instance without instance dropdown"
        );
        Check(
            PageTitle.Visibility == Visibility.Collapsed
                && PageSubtitle.Visibility == Visibility.Collapsed,
            "project detail removes duplicate page title and subtitle"
        );
        store.Config.Settings.LauncherLanguage = "en_us";
        await RenderAsync();
        await Task.Delay(80);
        Check(
            Descendants(PageBody)
                .OfType<Expander>()
                .Any(e => e.Header?.ToString() == "Project description")
                && Descendants(PageBody)
                    .OfType<ComboBox>()
                    .Any(c => c.Header?.ToString() == "Minecraft version type")
                && Descendants(PageBody)
                    .OfType<TextBlock>()
                    .Any(t => t.Text.Contains("downloads") && t.Text.Contains("followers")),
            "English community detail localizes introduction, game category, and statistics"
        );
        store.Config.Settings.LauncherLanguage = "zh_cn";
        await RenderAsync();
        await Task.Delay(80);
        var introduction = Descendants(PageBody)
            .OfType<Expander>()
            .Single(e => e.Header?.ToString() == "项目介绍");
        // 切换语言后，展开器的内容可能要到后续布局帧才进入可视树。
        // After a language switch, the expander content may enter the visual tree on a later frame.
        bool HasHeading() => Descendants(introduction).OfType<TextBlock>().Any(t => t.FontSize == 23);
        for (var attempt = 0; attempt < 40 && !HasHeading(); attempt++)
            await Task.Delay(50);
        Check(
            introduction.IsExpanded && HasHeading(),
            "Markdown headings rendered as native formatted text"
        );
        var markdownContent = RenderMarkdown(
            "**bold and *nested*** [link](https://modrinth.com)\n\n3. ordered\n\n```\ncode\n```\n\n| a | b |\n| --- | --- |\n| c | d |"
        );
        Check(
            markdownContent.Children.OfType<Grid>().Count() == 2
                && markdownContent.Children.OfType<Border>().Any(),
            "Markdown list table and fenced code render native controls"
        );
        var inlineText = markdownContent.Children.OfType<TextBlock>().First();
        Check(
            inlineText.Inlines.OfType<Microsoft.UI.Xaml.Documents.Span>().Any()
                && inlineText.Inlines.OfType<Microsoft.UI.Xaml.Documents.Hyperlink>().Any(),
            "Markdown nested emphasis and links preserve native inline formatting"
        );

        Check(
            Descendants(PageBody)
                .OfType<Expander>()
                .Count(e => e.Header?.ToString()?.StartsWith("Minecraft ") == true) == 4,
            "project files grouped by Minecraft version"
        );
        var communityVersionType = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Header?.ToString() == "Minecraft 游戏版本类型");
        communityVersionType.SelectedItem = "快照版";
        await Task.Delay(80);
        Check(
            Descendants(PageBody)
                .OfType<Expander>()
                .Count(e => e.Header?.ToString()?.StartsWith("Minecraft ") == true) == 1
                && Descendants(PageBody)
                    .OfType<Expander>()
                    .Any(e => e.Header?.ToString()?.StartsWith("Minecraft 24w10a") == true),
            "community snapshot filter uses game type rather than resource release type"
        );
        communityVersionType.SelectedItem = "愚人节版";
        await Task.Delay(60);
        Check(
            Descendants(PageBody)
                .OfType<Expander>()
                .Any(e => e.Header?.ToString()?.StartsWith("Minecraft 24w14potato") == true),
            "community April Fools filter separates special snapshots"
        );
        communityVersionType.SelectedItem = "正式版";
        await Task.Delay(60);
        foreach (
            var group in Descendants(PageBody)
                .OfType<Expander>()
                .Where(e => e.Header?.ToString()?.StartsWith("Minecraft ") == true)
        )
            group.IsExpanded = true;
        ((FrameworkElement)Content).UpdateLayout();
        Check(
            Descendants(PageBody)
                .OfType<Expander>()
                .Count(e => e.Header?.ToString()?.StartsWith("Minecraft ") == true) == 2
                && Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "旧版测试文件"),
            "community release game filter retains beta resources for release Minecraft"
        );
        communityVersionType.SelectedItem = "全部";
        await Task.Delay(60);
        Check(
            Descendants(PageBody)
                .OfType<Expander>()
                .Single(e => e.Header?.ToString()?.StartsWith("Minecraft 1.21.1") == true)
                .IsExpanded,
            "selected instance game version expanded automatically"
        );
        await Capture(Path.Combine(directory, "community-details.png"));
        store.Config.Settings.ExpandProjectIntroduction = false;
        await RenderAsync();
        Check(
            !Descendants(PageBody)
                .OfType<Expander>()
                .Single(e => e.Header?.ToString() == "项目介绍")
                .IsExpanded,
            "project introduction defaults to collapsed when configured"
        );
        store.Config.Settings.ExpandProjectIntroduction = true;
        await RenderAsync();
        Check(
            PageBackButton.Visibility == Visibility.Visible,
            "community detail uses the shared header back arrow"
        );
        PageBack_Click(this, new RoutedEventArgs());
        await WaitForPageNavigation();
        await Task.Delay(100);
        Check(
            page == "download-shader"
                && PageTitle.Visibility == Visibility.Visible
                && PageSubtitle.Visibility == Visibility.Collapsed,
            "project details return to category with heading and no redundant description"
        );
        page = "instances";
        await RenderAsync();
        // 实例列表是一级导航页，只有下级版本设置页显示返回箭头。
        // Instances is a root page. Its version settings child shows the back arrow.
        Check(
            PageBackButton.Visibility == Visibility.Collapsed
                && !Descendants(PageBody)
                    .OfType<Button>()
                    .Any(b => b.Content?.ToString() == "← 返回主页"),
            "top-level instance library has no back control"
        );
        await Capture(Path.Combine(directory, "version-selection.png"));
        page = "version-settings";
        kind = "mod";
        await RenderAsync();
        await contentLoad;
        var versionTabs = Descendants(PageBody)
            .OfType<Button>()
            .Select(b => b.Content?.ToString())
            .ToArray();
        Check(PageBackButton.Visibility == Visibility.Visible, "version settings shows the shared back arrow");
        Check(
            versionTabs.Contains("存档")
                && Array.IndexOf(versionTabs, "存档") < Array.IndexOf(versionTabs, "Mods")
                && Descendants(PageBody).OfType<Button>().Any(b =>
                    Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b) == Ui("Disable"))
                && versionTabs.Contains("资源包"),
            "world management has a separate tab before Mods"
        );
        await Capture(Path.Combine(directory, "version-settings.png"));
        kind = "resourcepack";
        Report("配色已应用并保存");
        await Task.Delay(250);
        Check(
            StatusText.Visibility == Visibility.Collapsed
                && logs.Any(line => line.Contains("配色已应用并保存")),
            "idle status messages are logged without showing footer notification"
        );
        var taskOriginalPage = page;
        var taskOriginalFrame = PageFrame.Content;
        Check(TaskCountBadge.Visibility == Visibility.Collapsed, "idle task count badge is hidden");
        UpdateTaskCount(12);
        TaskCountBadge.UpdateLayout();
        Check(
            TaskCountText.Text == "12" && TaskCountBadge.ActualHeight == 16
                && TaskCountBadge.ActualWidth >= TaskCountText.ActualWidth + 6,
            "task badge renders two digit text"
        );
        UpdateTaskCount(123);
        TaskCountBadge.UpdateLayout();
        Check(
            TaskCountText.Text == "123"
                && TaskCountBadge.ActualWidth >= TaskCountText.ActualWidth + 6,
            "task badge expands to fit three digits"
        );
        UpdateTaskCount(0);
        TaskManager_Click(this, new RoutedEventArgs());
        Check(
            TaskDrawer.IsPaneOpen
                && page == taskOriginalPage
                && ReferenceEquals(taskOriginalFrame, PageFrame.Content),
            "task drawer preserves the current page on open"
        );
        TaskDrawer.UpdateLayout();
        var drawerBackPosition = TaskDrawerBackButton
            .TransformToVisual(TaskDrawerTitle)
            .TransformPoint(new Windows.Foundation.Point());
        Check(
            TaskDrawerScrim.Visibility == Visibility.Visible
                && TaskDrawerBackButton.Content?.ToString() == "\uE72B"
                && drawerBackPosition.X < 0,
            "task drawer uses a left back arrow and dims the page behind it"
        );
        Check(
            TaskManagerButton.Visibility == Visibility.Visible
                && Descendants(TaskDrawerBody)
                    .OfType<TextBlock>()
                    .Any(t => t.Text == "当前没有进行中的任务。"),
            "bottom sidebar task manager opens idle task view"
        );
        try
        {
            await Run(
                async ct =>
                {
                    UpdateDownloadProgress(42);
                    Interlocked.Add(ref activeWork!.Bytes, 1048576);
                    await Task.Delay(550);
                    RefreshTaskMetrics();
                    Check(
                        TaskCountBadge.Visibility == Visibility.Visible
                            && TaskCountText.Text == "1",
                        "running task displays circular count badge"
                    );
                    Check(
                        taskProgress?.Value == 42
                            && taskMetrics!.Text.Contains("MiB")
                            && taskMetrics.Text.Contains("/s")
                            && taskElapsed!.Text.StartsWith("耗时："),
                        "task manager displays progress transferred bytes speed and elapsed time"
                    );
                    Check(
                        TaskDrawerBody
                            .Children.OfType<Border>()
                            .Any(card =>
                                card.Tag?.ToString() == "task-card"
                                && Descendants(card).Contains(taskProgress!)
                            ),
                        "active task progress is enclosed in a separate themed card"
                    );
                    activeWork!.CompletedElapsed = TimeSpan.FromHours(27.5);
                    AppWindow.Resize(new Windows.Graphics.SizeInt32(740, 820));
                    await Task.Delay(300);
                    TaskDrawer.IsPaneOpen = true;
                    Tasks();
                    await Task.Delay(300);
                    RefreshTaskMetrics();
                    ((FrameworkElement)Content).UpdateLayout();
                    var elapsedPosition = taskElapsed!
                        .TransformToVisual(Content)
                        .TransformPoint(new Windows.Foundation.Point());
                    Check(
                        taskElapsed.Text == "耗时：27:30:00"
                            && taskElapsed.ActualHeight > 0
                            && elapsedPosition.X >= 0
                            && elapsedPosition.X + taskElapsed.ActualWidth
                                <= ((FrameworkElement)Content).ActualWidth + 1,
                        "elapsed time stays visible on its own row in a narrow window"
                    );
                    var footer = (Grid)taskElapsed.Parent;
                    var footerCancel = footer.Children.OfType<Button>().Single();
                    Check(
                        Grid.GetColumn(taskElapsed) == 0
                            && Grid.GetColumn(footerCancel) == 1
                            && footerCancel.HorizontalAlignment == HorizontalAlignment.Right,
                        "task cancellation sits at the lower right beside elapsed time"
                    );
                    Check(
                        ReferenceEquals(taskProgress!.Foreground, ComboAccentBrush),
                        "task progress uses the selected theme accent"
                    );
                    await Capture(Path.Combine(directory, "task-elapsed-narrow.png"));
                    activeWork.CompletedElapsed = null;
                    AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));
                    await Task.Delay(100);
                    var cancelTask = Descendants(TaskDrawerBody)
                        .OfType<Button>()
                        .Single(b => b.Content?.ToString() == "取消任务");
                    (
                        (IInvokeProvider)
                            new ButtonAutomationPeer(cancelTask).GetPattern(PatternInterface.Invoke)
                    ).Invoke();
                    Check(ct.IsCancellationRequested, "task manager cancels active operation");
                    ct.ThrowIfCancellationRequested();
                },
                "任务测试"
            );
        }
        catch (OperationCanceledException) { }
        Check(
            recentWork[0].State == "已取消" && activeWork == null,
            "cancelled operation is retained in recent task history"
        );
        Check(
            TaskCountBadge.Visibility == Visibility.Collapsed,
            "task count badge disappears after cancellation"
        );
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(TaskDrawerBackButton).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        Check(
            !TaskDrawer.IsPaneOpen
                && TaskDrawerScrim.Visibility == Visibility.Collapsed
                && ReferenceEquals(taskOriginalFrame, PageFrame.Content),
            "task drawer back arrow removes the scrim without replacing the original page"
        );
        page = "version-settings";
        await RenderAsync();
        await contentLoad;
        Check(FooterStatusPanel.Visibility == Visibility.Collapsed, "global task footer removed");
        TaskDrawer.IsPaneOpen = true;
        Tasks();
        await Run(async _ =>
        {
            Check(
                FooterStatusPanel.Visibility == Visibility.Collapsed,
                "download has no global footer"
            );
            Check(
                taskProgress?.IsIndeterminate == true,
                "download preparation appears in task drawer"
            );
            UpdateDownloadProgress(45);
            Check(
                taskProgress?.Value == 45 && !taskProgress.IsIndeterminate,
                "download progress updates only task drawer"
            );
            await Capture(Path.Combine(directory, "download-progress.png"));
        });
        Check(
            activeWork == null && TaskCountBadge.Visibility == Visibility.Collapsed,
            "completed download clears active task"
        );
        TaskDrawer.IsPaneOpen = false;
        page = "home";
        await RenderAsync();
        // 人工送入倒序进度，验证主页进度不回退，也不计入普通下载任务角标。
        launching = true;
        launchProgressValue = 0;
        UpdateLaunchProgress(60, "游戏资源 25/100");
        UpdateLaunchProgress(55, "游戏资源 20/100");
        Check(
            launchCardProgress!.Value == 60
                && launchCardPercent!.Text == "60%"
                && launchStatusText!.Text.Contains("游戏资源"),
            "home launch progress stays monotonic and separates stage from percentage"
        );
        Check(
            launchCardCancel!.Content is FontIcon cancelIcon
                && cancelIcon.Glyph == "\uE8BB"
                && launchCardProgressRow!.Visibility == Visibility.Visible
                && FooterStatusPanel.Visibility == Visibility.Collapsed,
            "home launch progress has icon only cancel and no footer"
        );
        await RenderAsync();
        Check(
            launchCardProgress!.Value == 60
                && launchCardProgressRow!.Visibility == Visibility.Visible,
            "launch progress survives home rerender"
        );
        await Task.Delay(450);
        ((FrameworkElement)Content).UpdateLayout();
        await Capture(Path.Combine(directory, "launch-progress.png"));
        await Run(
            ct =>
            {
                Check(
                    TaskCountBadge.Visibility == Visibility.Collapsed
                        && launchCardCancel!.IsEnabled,
                    "launch is excluded from normal task badge and enables home cancel"
                );
                (
                    (IInvokeProvider)
                        new ButtonAutomationPeer(launchCardCancel!).GetPattern(
                            PatternInterface.Invoke
                        )
                ).Invoke();
                Check(ct.IsCancellationRequested, "home icon cancels active launch");
                return Task.CompletedTask;
            },
            "启动取消测试"
        );
        launching = false;
        RefreshLaunchCard();
        var missingAccountFailed = false;
        try
        {
            await Launch(instance);
        }
        catch (Exception ex) when (ex.Message == "请先添加账号")
        {
            missingAccountFailed = true;
        }
        Check(
            missingAccountFailed
                && !launching
                && task == null
                && launchCardProgressRow!.Visibility == Visibility.Collapsed
                && !launchCardCancel!.IsEnabled,
            "failed launch clears home progress and cancellation"
        );
        page = "downloads";
        await RenderAsync();
        ((FrameworkElement)Content).UpdateLayout();
        await Task.Delay(60);
        var gameVersions = Descendants(PageBody).OfType<ListView>().Single();
        var downloadForm = Descendants(PageBody)
            .OfType<Grid>()
            .Single(g => g.Tag?.ToString() == "game-download-form");
        var versionStep = downloadForm
            .Children.OfType<Border>()
            .Single(card => card.Tag?.ToString() == "game-version-step");
        var installationStep = downloadForm
            .Children.OfType<Border>()
            .Single(card => card.Tag?.ToString() == "game-install-step");
        Check(
            gameVersions.Items.Count == 2
                && gameVersions.SelectedItem == null
                && versionStep.Visibility == Visibility.Visible
                && installationStep.Visibility == Visibility.Collapsed,
            "download first step shows only game version selection"
        );
        await Task.Delay(350);
        ((FrameworkElement)Content).UpdateLayout();
        await Capture(Path.Combine(directory, "game-download-step-1.png"));
        gameVersions.SelectedItem = "1.21.1";
        await Task.Delay(40);
        ((FrameworkElement)Content).UpdateLayout();
        var gameLoader = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Header?.ToString() == "加载器");
        var installationName = Descendants(PageBody)
            .OfType<TextBox>()
            .Single(c => c.Header?.ToString() == "安装名称");
        var installGame = Descendants(PageBody)
            .OfType<Button>()
            .Single(b => b.Content?.ToString() == "下载并安装");
        Check(
            versionStep.Visibility == Visibility.Collapsed
                && installationStep.Visibility == Visibility.Visible,
            "choosing a game version automatically opens installation step"
        );
        Check(
            gameLoader.IsEnabled && installationName.IsEnabled && installGame.IsEnabled,
            "selecting a game version enables installation controls"
        );
        Check(
            installationName.Text == "1.21.1",
            "vanilla installation name defaults to selected Minecraft version"
        );
        var installationBack = Descendants(PageBody)
            .OfType<Button>()
            .Single(button => button.Tag?.ToString() == "game-download-back");
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(installationBack).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(40);
        Check(
            versionStep.Visibility == Visibility.Visible
                && installationStep.Visibility == Visibility.Collapsed
                && gameVersions.SelectedItem?.ToString() == "1.21.1",
            "installation back returns to version selection and preserves current version"
        );
        gameVersions.SelectedItem = "1.20.1";
        await Task.Delay(40);
        Check(
            installationStep.Visibility == Visibility.Visible && installationName.Text == "1.20.1",
            "choosing another version updates the installation step"
        );
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(installationBack).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(40);
        gameVersions.SelectedItem = "1.21.1";
        await Task.Delay(40);
        await Capture(Path.Combine(directory, "game-download-step-2.png"));
        installationName.Text = instance.Name;
        await Task.Delay(30);
        Check(
            !installGame.IsEnabled
                && Descendants(PageBody)
                    .OfType<TextBlock>()
                    .Any(t =>
                        t.Text.Contains("已存在同名版本") && t.Visibility == Visibility.Visible
                    ),
            "duplicate version name shows inline error and prevents installation"
        );
        var nameValidation = Descendants(PageBody)
            .OfType<TextBlock>()
            .Single(t => t.Tag?.ToString() == "installation-name-error");
        Check(
            nameValidation.Foreground is Microsoft.UI.Xaml.Media.SolidColorBrush errorBrush
                && errorBrush.Color == RawColor(lightTheme ? "#C42B1C" : "#FF99A4"),
            "duplicate-name validation uses a readable error color instead of a border color"
        );
        var validationPreset = store.Config.Settings.ColorPreset;
        var validationLight = lightTheme;
        try
        {
            foreach (var preset in new[] { "native", "custom", "craft" })
            foreach (var light in new[] { true, false })
            {
                store.Config.Settings.ColorPreset = preset;
                lightTheme = light;
                Check(
                    PaletteColor("ValidationError") == RawColor(light ? "#C42B1C" : "#FF99A4"),
                    preset + " validation status keeps its light/dark error color"
                );
            }
        }
        finally
        {
            store.Config.Settings.ColorPreset = validationPreset;
            lightTheme = validationLight;
        }
        installationName.Text = "1.21.1";
        await Task.Delay(30);
        fetchDownloadLoaderBuilds = async (_, type, ct) =>
        {
            await Task.Delay(20, ct);
            return type == "forge" ? ["1.21.1-52.0.1"]
                : type == "fabric" ? ["0.16.10"]
                : ["21.1.42"];
        };
        gameLoader.SelectedIndex = 1;
        await Task.Delay(50);
        Check(
            installationName.Text == "1.21.1_Fabric0.16.10" && installGame.IsEnabled,
            "Fabric installation name includes resolved loader version"
        );
        gameLoader.SelectedIndex = 2;
        await Task.Delay(50);
        Check(
            installationName.Text == "1.21.1_Forge52.0.1",
            "Forge installation name strips the repeated Minecraft build prefix"
        );
        installationName.Text = "My custom name";
        gameLoader.SelectedIndex = 3;
        await Task.Delay(50);
        Check(
            installationName.Text == "My custom name",
            "loader changes preserve a manually edited version name"
        );
        installationName.Text = "";
        gameLoader.SelectedIndex = 0;
        Check(
            installationName.Text == "1.21.1" && installGame.IsEnabled,
            "switching back to vanilla restores automatic base version name"
        );
        var savedLoaderBuilds = fetchDownloadLoaderBuilds;
        fetchDownloadLoaderBuilds = (_, _, _) =>
            Task.FromException<List<string>>(new HttpRequestException("loader fixture failure"));
        gameLoader.SelectedIndex = 1;
        await Task.Delay(50);
        var retryLoader = Descendants(PageBody)
            .OfType<Button>()
            .Single(b => b.Tag?.ToString() == "game-loader-retry");
        Check(
            retryLoader.Visibility == Visibility.Visible && !installGame.IsEnabled,
            "failed loader lookup offers retry and blocks installation"
        );
        fetchDownloadLoaderBuilds = savedLoaderBuilds;
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(retryLoader).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(80);
        Check(
            retryLoader.Visibility == Visibility.Collapsed && installGame.IsEnabled,
            "loader retry restores installation without changing the selection"
        );
        gameLoader.SelectedIndex = 0;
        await Task.Delay(30);
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(installationBack).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(40);
        var releaseTypes = Descendants(PageBody)
            .OfType<RadioButton>()
            .Where(b => b.Content?.ToString() is "正式版" or "快照版" or "愚人节版")
            .ToArray();
        void SelectReleaseType(string label) =>
            releaseTypes.Single(b => b.Content?.ToString() == label).IsChecked = true;
        SelectReleaseType("快照版");
        Check(
            gameVersions.Items.Count == 1
                && gameVersions.Items[0]?.ToString() == "24w10a"
                && gameVersions.SelectedItem == null
                && !installGame.IsEnabled,
            "snapshot filter excludes April Fools and clears previous selection"
        );
        SelectReleaseType("愚人节版");
        Check(
            gameVersions.Items.Count == 1 && gameVersions.Items[0]?.ToString() == "24w14potato",
            "April Fools filter shows special versions"
        );
        SelectReleaseType("正式版");
        gameVersions.SelectedItem = "1.20.1";
        ((FrameworkElement)Content).UpdateLayout();
        await Task.Delay(450);
        Check(
            installationStep.Visibility == Visibility.Visible
                && versionStep.Visibility == Visibility.Collapsed,
            "release selection advances to installation after changing category"
        );
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(installationBack).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(40);
        var versionSearch = Descendants(PageBody)
            .OfType<TextBox>()
            .Single(t => t.Tag?.ToString() == "game-version-search");
        versionSearch.Text = "1.21";
        await Task.Delay(50);
        Check(
            gameVersions.Items.Count == 1
                && gameVersions.Items[0]?.ToString() == "1.21.1"
                && gameVersions.SelectedItem == null
                && !installGame.IsEnabled,
            "version search filters catalog and clears an incompatible selection"
        );
        versionSearch.Text = "no-such-version";
        await Task.Delay(50);
        Check(
            gameVersions.Items.Count == 0 && !installGame.IsEnabled,
            "empty version search cannot enable installation"
        );
        versionSearch.Text = "";
        await Task.Delay(50);
        Check(gameVersions.Items.Count == 2, "clearing version search restores catalog");
        foreach (var width in new[] { 740, 1600 })
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(width, 820));
            await Task.Delay(350);
            ((FrameworkElement)Content).UpdateLayout();
            Check(
                versionStep.Visibility == Visibility.Visible
                    && installationStep.Visibility == Visibility.Collapsed,
                width + " first download step hides installation options"
            );
            Check(
                releaseTypes.All(button => button.ActualHeight < 60),
                width + " release category labels do not wrap into vertical text"
            );
            await Capture(Path.Combine(directory, "game-download-select-" + width + ".png"));
            gameVersions.SelectedItem = null;
            gameVersions.SelectedItem = "1.21.1";
            await Task.Delay(50);
            ((FrameworkElement)Content).UpdateLayout();
            Check(
                installationStep.Visibility == Visibility.Visible
                    && versionStep.Visibility == Visibility.Collapsed
                    && installGame.ActualWidth > 0
                    && installGame.ActualWidth <= PageViewport.ActualWidth,
                width + " second download step fits viewport"
            );
            await Capture(Path.Combine(directory, "game-download-install-" + width + ".png"));
            (
                (IInvokeProvider)
                    new ButtonAutomationPeer(installationBack).GetPattern(PatternInterface.Invoke)
            ).Invoke();
            await Task.Delay(40);
        }
        await Capture(Path.Combine(directory, "download-version-types.png"));
        fetchVersions = ct =>
            Task.FromException<List<GameRelease>>(
                new HttpRequestException("fixture network failure")
            );
        page = "downloads";
        await RenderAsync();
        await Task.Delay(60);
        Check(
            Descendants(PageBody).OfType<ListView>().Single().Items.Count == 2
                && Descendants(PageBody)
                    .OfType<TextBlock>()
                    .Any(t => t.Text.Contains("已保留上次列表")),
            "version refresh failure retains previous list and explains retry"
        );
        Check(
            Descendants(Content).OfType<TextBlock>().Any(t => t.Text == "版本下载"),
            "download page uses the version download heading"
        );
        Descendants(PageBody).OfType<ListView>().Single().SelectedItem = "1.21.1";
        await Task.Delay(40);
        ((FrameworkElement)Content).UpdateLayout();
        var dropdowns = Descendants(PageBody).OfType<BelowComboBox>().ToArray();
        Check(
            dropdowns.Length >= 1
                && Descendants(PageBody).OfType<ComboBox>().Count() == dropdowns.Length,
            "all dropdowns use the bottom anchored native control"
        );
        dropdowns[0].ApplyTemplate();
        Check(
            dropdowns[0].DropDownPopup?.DesiredPlacement
                == Microsoft.UI.Xaml.Controls.Primitives.PopupPlacementMode.BottomEdgeAlignedLeft,
            "dropdown popup anchors below its field"
        );
        Check(
            dropdowns[0].DropDownPopup?.VerticalOffset == 0
                && ReferenceEquals(
                    dropdowns[0].DropDownPopup?.PlacementTarget,
                    dropdowns[0].InputBorder
                ),
            "dropdown popup removes header gap and aligns with its field"
        );
        Check(
            Descendants(PageBody).OfType<ComboBox>().Any(c => c.Items.Contains("NeoForge"))
                && Descendants(PageBody).OfType<ComboBox>().Any(c => c.Items.Contains("Forge")),
            "Forge and NeoForge download choices"
        );
        Check(
            FindNamedCancelButton().Visibility == Visibility.Collapsed,
            "idle cancel control stays hidden"
        );
        selected = store.Config.Instances.Single(i => i.Id == vanillaHome.Id);
        page = "download-mod";
        await RenderAsync();
        var modSearch = Descendants(PageBody)
            .OfType<Button>()
            .Single(b => b.Content?.ToString() == "搜索");
        var searchBox = Descendants(PageBody)
            .OfType<TextBox>()
            .Single(b => b.PlaceholderText == "搜索社区内容");
        Check(
            ReferenceEquals(
                VisualTreeHelper.GetParent(modSearch),
                VisualTreeHelper.GetParent(searchBox)
            )
                && Grid.GetColumn(modSearch) > Grid.GetColumn(searchBox),
            "community search button is aligned beside the query field"
        );
        Check(
            modSearch.IsEnabled,
            "unsupported home instance can still browse and search community Mods"
        );
        page = "packs";
        await RenderAsync();
        Check(
            Descendants(PageBody)
                .OfType<Button>()
                .Single(b => b.Content?.ToString() == "搜索")
                .IsEnabled,
            "modpack search remains available for vanilla instance"
        );
        Check(
            !Descendants(PageBody)
                .OfType<ComboBox>()
                .Any(c => c.Header?.ToString() == "Minecraft 游戏版本类型"),
            "modpack page hides game version type filter"
        );
        store.Config.Settings.LauncherLanguage = "en_us";
        await RenderAsync();
        Check(
            PageTitle.Text == "Download modpacks"
                && Descendants(PageBody)
                    .OfType<ComboBox>()
                    .Any(c => c.Header?.ToString() == "Game version")
                && Descendants(PageBody)
                    .OfType<Button>()
                    .Any(b => b.Content?.ToString() == "Search")
                && !Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "整合包"),
            "modpack navigation, filters, and search UI are translated in English"
        );
        store.Config.Settings.LauncherLanguage = "zh_cn";
        await RenderAsync();
        communityGameCategory = "快照版";
        await Task.Delay(50);
        page = "packs";
        await RenderAsync();
        await Task.Delay(60);
        Check(
            resourceRequests.Last() == "modpack",
            "modpack search ignores prior version category filter"
        );
        communityGameCategory = "全部";
        var modalCalls = 0;
        showInstallDialog = _ =>
        {
            modalCalls++;
            return Task.FromResult(ContentDialogResult.None);
        };
        page = "mods";
        await RenderAsync();
        await Task.Delay(80);
        Check(
            modalCalls == 1
                && Descendants(PageBody)
                    .OfType<TextBlock>()
                    .Any(t => t.Text.Contains("不支持安装 Mod")),
            "unsupported instance opens a Mod installation warning"
        );
        showInstallDialog = _ => Task.FromResult(ContentDialogResult.None);
        selected = instance;
        page = "mods";
        await RenderAsync();
        Check(
            Descendants(PageBody)
                .OfType<ComboBox>()
                .Single(combo => combo.ItemsSource is IEnumerable<Instance>)
                .DisplayMemberPath == nameof(Instance.Name),
            "instance selectors display only the instance name"
        );
        page = "settings";
        store.Config.Settings.GameLanguage = "ja_jp";
        await RenderAsync();
        // Advanced network settings now live inside a collapsed settings section.
        ((FrameworkElement)Content).UpdateLayout();
        var advancedNetwork = Descendants(PageBody)
            .OfType<Expander>()
            .Single(e => e.Header?.ToString() == Ui("Advanced network options"));
        advancedNetwork.IsExpanded = true;
        await Task.Delay(100);
        var automaticMemory = Descendants(PageBody)
            .OfType<ToggleSwitch>()
            .Single(c => c.Header?.ToString() == "游戏内存");
        var windowMode = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Header?.ToString() == "启动器默认窗口状态");
        var introPreference = Descendants(PageBody)
            .OfType<ToggleSwitch>()
            .Single(c => c.Header?.ToString() == "项目简介默认展开");
        var ignoreSslErrors = Descendants(PageBody)
            .OfType<ToggleSwitch>()
            .Single(c => c.Header?.ToString() == "忽略 SSL 证书错误");
        ignoreSslErrors.IsOn = true;
        await Task.Delay(200);
        Check(
            new Store(store.Root).Config.Settings.IgnoreSslErrors,
            "SSL certificate validation override persists immediately"
        );
        ignoreSslErrors.IsOn = false;
        await Task.Delay(200);
        windowMode.SelectedIndex = 0;
        await Task.Delay(200);
        Check(
            !new Store(store.Root).Config.Settings.StartMaximized,
            "windowed startup preference saves immediately"
        );
        windowMode.SelectedIndex = 1;
        introPreference.IsOn = false;
        var manualMemory = Descendants(PageBody)
            .OfType<Slider>()
            .Single(c => c.Tag?.ToString() == "settings-memory-slider");
        var downloadThreads = Descendants(PageBody)
            .OfType<NumberBox>()
            .Single(c => c.Header?.ToString() == "同时下载线程数");
        Check(
            downloadThreads.Value == 8
                && downloadThreads.Minimum == 1
                && downloadThreads.Maximum == 256,
            "download concurrency defaults to 8 and is bounded to 1-256"
        );
        downloadThreads.Value = 32;
        // 保存是异步的，等待磁盘配置更新，不触发额外保存。
        // Wait for the asynchronous disk write without forcing another save.
        for (var attempt = 0; attempt < 20 && new Store(store.Root).Config.Settings.DownloadThreads != 32; attempt++)
            await Task.Delay(50);
        Check(
            new Store(store.Root).Config.Settings.DownloadThreads == 32,
            "download concurrency persists without an explicit save"
        );
        downloadThreads.Value = 8;
        await Task.Delay(150);
        Check(
            automaticMemory.IsOn && !manualMemory.IsEnabled,
            "automatic memory enabled by default"
        );
        automaticMemory.IsOn = false;
        manualMemory.Value = 3072;
        Check(manualMemory.IsEnabled, "manual memory enabled when automatic allocation is off");
        page = "personalization";
        expandedGroups.Add("settings");
        await RenderAsync();
        await Task.Delay(100);
        Check(
            PageTitle.Text == "个性化" && navigationButtons.ContainsKey("page:personalization"),
            "personalization is a settings submenu"
        );
        var themePicker = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Header?.ToString() == "外观");
        var fontPicker = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Header?.ToString() == "字体");
        Check(
            fontPicker.SelectedItem?.ToString() == "Segoe UI Variable Text"
                && fontPicker.MaxDropDownHeight <= 360,
            "font picker defaults to the application font and bounds its dropdown"
        );
        ((FrameworkElement)Content).UpdateLayout();
        fontPicker.IsDropDownOpen = true;
        await Task.Delay(180);
        Check(
            fontPicker.MaxDropDownHeight <= 360 && fontPicker.MaxDropDownHeight > 0,
            "font dropdown adapts its height to the space below the field"
        );
        fontPicker.IsDropDownOpen = false;
        fontPicker.SelectedItem = "Segoe UI";
        foreach (var choice in new[] { 0, 1, 2, 0 })
        {
            themePicker.SelectedIndex = choice;
            await Task.Delay(250);
            var expected = choice switch
            {
                0 => "light",
                1 => "dark",
                _ => "system",
            };
            Check(
                new Store(store.Root).Config.Settings.Theme == expected,
                "theme picker immediately persists " + expected
            );
            if (choice != 2)
                Check(
                    ((FrameworkElement)Content).ActualTheme
                        == (choice == 0 ? ElementTheme.Light : ElementTheme.Dark),
                    "theme picker immediately applies " + expected
                );
            Check(
                fontPicker.SelectedItem?.ToString() == "Segoe UI"
                    && Descendants(PageBody).Contains(fontPicker),
                "theme change preserves pending settings " + expected
            );
        }
        fontPicker.SelectedItem = "Segoe UI Variable Text";
        var presetPicker = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Header?.ToString() == "预设");
        var savedPresetPicker = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Header?.ToString() == "已保存的预设");
        Check(
            savedPresetPicker.Items.Count == 0 && !savedPresetPicker.IsEnabled,
            "saved preset picker is disabled while the list is empty"
        );
        fontPicker.SelectedItem = "Segoe UI";
        Descendants(PageBody)
            .OfType<NumberBox>()
            .Single(c => c.Header?.ToString() == "控件大小 / %")
            .Value = 125;
        Descendants(PageBody)
            .OfType<NumberBox>()
            .Single(c => c.Header?.ToString() == "按钮大小 / %")
            .Value = 115;
        Descendants(PageBody)
            .OfType<NumberBox>()
            .Single(c => c.Header?.ToString() == "菜单大小 / %")
            .Value = 120;
        Descendants(PageBody)
            .OfType<NumberBox>()
            .Single(c => c.Header?.ToString() == "字体大小")
            .Value = 18;
        presetPicker.SelectedIndex = ColorPresetIndex("native");
        await Task.Delay(200);
        // 配色切换只改变颜色，保留字体和缩放。
        // Palette changes preserve typography and scaling.
        var nativeSettings = new Store(store.Root).Config.Settings;
        Check(
            nativeSettings.ColorPreset == "native"
                && Descendants(PageBody).Contains(fontPicker)
                && fontPicker.SelectedItem?.ToString() == "Segoe UI",
            "native color preset persists without rebuilding settings inputs"
        );
        Check(
            nativeSettings.UiScale == 1.25
                && nativeSettings.UiButtonScale == 1.15
                && nativeSettings.UiMenuScale == 1.2
                && nativeSettings.UiFontFamily == "Segoe UI"
                && nativeSettings.UiFontSize == 18
                && Descendants(PageBody)
                    .OfType<NumberBox>()
                    .Single(c => c.Header?.ToString() == "控件大小 / %")
                    .Value == 125,
            "native palette preserves font, menu and button scaling"
        );
        fontPicker.SelectedItem = DefaultFontFamily;
        foreach (var header in new[] { "控件大小 / %", "按钮大小 / %", "菜单大小 / %", "字体大小" })
            Descendants(PageBody).OfType<NumberBox>().Single(c => c.Header?.ToString() == header)
                .Value = header == "字体大小" ? 14 : 100;
        await Task.Delay(250);
        foreach (var appearance in new[] { 1, 0 })
        {
            themePicker.SelectedIndex = appearance;
            await Task.Delay(200);
            ApplyTheme();
            var sidebarSeparator = (SolidColorBrush)Sidebar.BorderBrush;
            Check(
                TitleLabel.Text == "CMCLauncher",
                "custom title bar removes the brand-name space"
            );
            Check(
                appearance == 0 ? sidebarSeparator.Color.R > 180 : sidebarSeparator.Color.R < 100,
                "sidebar separator follows light and dark theme contrast"
            );
            var background = WindowBackground.Color;
            var foreground = ((SolidColorBrush)PageTitle.Foreground).Color;
            Check(
                background.A == 255
                    && (
                        appearance == 0
                            ? background.R > 180 && foreground.R < 100
                            : background.R < 100 && foreground.R > 180
                    ),
                "native preset has matching background and readable text in appearance "
                    + appearance
            );
            foreach (var loaderName in new[] { "vanilla", "fabric", "forge", "neoforge", "quilt", "optifine" })
            {
                var icon = InstanceIcon(new Instance { Loader = loaderName });
                var correctIcon = loaderName is "vanilla" or "fabric" or "forge" or "neoforge" or "optifine"
                    ? icon is Image
                    : icon is Border { Child: TextBlock };
                Check(
                    correctIcon,
                    "version icon uses grass block or bundled loader logo "
                        + loaderName
                        + " appearance "
                        + appearance
                );
            }
        }
        presetPicker.SelectedIndex = ColorPresetIndex("custom");
        await Task.Delay(100);
        Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Header?.ToString() == "编辑配色")
            .SelectedIndex = 0;
        var customPicker = Descendants(PageBody).OfType<ColorPicker>().FirstOrDefault();
        var backgroundSwatch = Descendants(PageBody)
            .OfType<Button>()
            .First(b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b) == "背景");
        customPicker = (ColorPicker)((Flyout)backgroundSwatch.Flyout).Content;
        customPicker.Color = RawColor("#E8EEF4");
        await Task.Delay(200);
        Check(
            WindowBackground.Color == RawColor("#E8EEF4")
                && new Store(store.Root).Config.Settings.CustomLightColors.GetValueOrDefault(
                    "background"
                ) == "#E8EEF4",
            "custom background applies immediately and persists"
        );
        Check(
            PageViewport.VerticalScrollBarVisibility == ScrollBarVisibility.Auto
                && Descendants(Content)
                    .OfType<ScrollViewer>()
                    .All(s => s.VerticalScrollBarVisibility != ScrollBarVisibility.Visible),
            "scroll indicators hidden while page scrolling remains enabled"
        );
        presetPicker.SelectedIndex = ColorPresetIndex("craft");
        await Task.Delay(100);
        Check(
            store.Config.Settings.UiScale == 1
                && store.Config.Settings.UiButtonScale == 1
                && store.Config.Settings.UiMenuScale == 1
                && store.Config.Settings.UiFontFamily == DefaultFontFamily
                && WindowBackground.Color == RawColor("#F6F8F7"),
            "fresh green palette preserves default sizing and ignores custom colors"
        );
        presetPicker.SelectedIndex = ColorPresetIndex("custom");
        await Task.Delay(100);
        var sizeControl = Descendants(PageBody)
            .OfType<NumberBox>()
            .Single(c => c.Header?.ToString() == "控件大小 / %");
        var fontControl = Descendants(PageBody)
            .OfType<NumberBox>()
            .Single(c => c.Header?.ToString() == "字体大小");
        var navHeight = navigationButtons["root:home"].Height;
        sizeControl.Value = 125;
        Descendants(PageBody)
            .OfType<NumberBox>()
            .Single(c => c.Header?.ToString() == "按钮大小 / %")
            .Value = 115;
        Descendants(PageBody)
            .OfType<NumberBox>()
            .Single(c => c.Header?.ToString() == "菜单大小 / %")
            .Value = 120;
        fontControl.Value = 18;
        fontPicker.SelectedItem = "Segoe UI";
        await Task.Delay(250);
        ApplyPersonalization();
        Descendants(PageBody).OfType<TextBox>().Single(c => c.PlaceholderText == "预设名称").Text =
            "验证预设";
        var savePreset = Descendants(PageBody)
            .OfType<Button>()
            .Single(b => b.Content?.ToString() == "保存当前设置为预设");
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(savePreset).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(250);
        Check(
            new Store(store.Root).Config.Settings.CustomAppearancePresets.Any(p =>
                p.Name == "验证预设"
                && p.UiScale == 1.25
                && p.UiButtonScale == 1.15
                && p.UiMenuScale == 1.2
                && p.UiFontFamily == "Segoe UI"
            ),
            "named custom appearance preset saves independent control scales"
        );
        sizeControl = Descendants(PageBody)
            .OfType<NumberBox>()
            .Single(c => c.Header?.ToString() == "控件大小 / %");
        fontControl = Descendants(PageBody)
            .OfType<NumberBox>()
            .Single(c => c.Header?.ToString() == "字体大小");
        sizeControl.Value = 100;
        fontControl.Value = 14;
        await Task.Delay(200);
        Check(
            savedPresetPicker.IsEnabled,
            "saved preset picker becomes available after saving the first preset"
        );
        presetPicker.SelectedIndex = ColorPresetIndex("native");
        await Task.Delay(100);
        savedPresetPicker.SelectedItem = "验证预设";
        await Task.Delay(300);
        Check(
            new Store(store.Root).Config.Settings.UiScale == 1.25
                && new Store(store.Root).Config.Settings.UiFontFamily == "Segoe UI",
            "saved custom appearance preset can be selected and applied"
        );
        Check(
            store.Config.Settings.ColorPreset == "custom"
                && presetPicker.SelectedIndex == ColorPresetIndex("custom"),
            "restoring custom preset preserves its palette without resetting scale or font"
        );
        var deletePresetButton = Descendants(PageBody)
            .OfType<Button>()
            .Single(b => b.Content?.ToString() == "删除所选预设");
        Check(deletePresetButton.IsEnabled, "selecting a saved preset enables its delete action");
        var selectedPresetPageBody = PageBody;
        var selectedPresetRenderVersion = renderVersion;
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(navigationButtons["page:personalization"]).GetPattern(
                    PatternInterface.Invoke
                )
        ).Invoke();
        await WaitForPageNavigation();
        await Task.Delay(100);
        Check(
            ReferenceEquals(selectedPresetPageBody, PageBody)
                && renderVersion == selectedPresetRenderVersion,
            "reselecting current navigation page does not replay its transition"
        );
        var savedAppearance = new Store(store.Root).Config.Settings;
        Check(
            savedAppearance.UiScale == 1.25
                && savedAppearance.UiButtonScale == 1.15
                && savedAppearance.UiMenuScale == 1.2
                && savedAppearance.UiFontSize == 18
                && savedAppearance.UiFontFamily == "Segoe UI",
            "personalization font and control settings persist immediately"
        );
        Check(
            navigationButtons["root:home"].Height > navHeight && PageTitle.FontSize > 23,
            "personalization enlarges menu controls and page text"
        );
        var exportedAppearance = System.Text.Json.Nodes.JsonNode.Parse(AppearanceJson())!;
        Check(
            exportedAppearance["uiScale"]!.GetValue<double>() == 1.25
                && exportedAppearance["uiButtonScale"]!.GetValue<double>() == 1.15
                && exportedAppearance["uiMenuScale"]!.GetValue<double>() == 1.2
                && exportedAppearance["theme"] != null
                && exportedAppearance["accounts"] == null
                && exportedAppearance["proxy"] == null,
            "personalization export contains appearance only"
        );
        var importedAppearance = ImportAppearancePreset(AppearanceJson(), "导入验证");
        Check(
            importedAppearance.Name == "导入验证"
                && importedAppearance.UiButtonScale == 1.15
                && importedAppearance.UiMenuScale == 1.2,
            "personalization export imports as a reusable named preset"
        );
        var appearanceNode = System.Text.Json.Nodes.JsonNode.Parse(AppearanceJson())!;
        appearanceNode["colorPreset"] = "lakecyan";
        var lakePreset = ImportAppearancePreset(appearanceNode.ToJsonString(), "浅湖青验证");
        store.Config.Settings.CustomAppearancePresets.Add(lakePreset);
        savedPresetPicker.ItemsSource = store
            .Config.Settings.CustomAppearancePresets.Select(p => p.Name)
            .ToArray();
        savedPresetPicker.SelectedItem = lakePreset.Name;
        await Task.Delay(250);
        Check(
            store.Config.Settings.ColorPreset == "lakecyan"
                && presetPicker.SelectedIndex == ColorPresetIndex("lakecyan")
                && store.Config.Settings.UiScale == 1.25
                && store.Config.Settings.UiFontSize == 18,
            "restoring Lake Cyan preserves saved typography and scale"
        );
        Check(
            ImportAppearancePreset(AppearanceJson(), "往返验证").ColorPreset == "lakecyan",
            "Lake Cyan export imports without losing palette identity"
        );
        savedPresetPicker.SelectedItem = "验证预设";
        await Task.Delay(250);
        store.Config.Settings.CustomAppearancePresets.Remove(lakePreset);
        var invalidAppearanceRejected = false;
        try
        {
            ImportAppearancePreset("{}", "无效");
        }
        catch (InvalidDataException)
        {
            invalidAppearanceRejected = true;
        }
        Check(
            invalidAppearanceRejected,
            "invalid personalization files are rejected before changing settings"
        );
        var savePresetButton = Descendants(PageBody)
            .OfType<Button>()
            .Single(b => b.Content?.ToString() == "保存当前设置为预设");
        Check(
            ReferenceEquals(savePresetButton.Parent, deletePresetButton.Parent)
                && savePresetButton.Parent is StackPanel { Orientation: Orientation.Horizontal },
            "save and delete preset actions share one row"
        );
        Check(
            Descendants(PageBody).OfType<Button>().Any(b => b.Content?.ToString() == "导入预设"),
            "personalization provides preset import action"
        );
        await Capture(Path.Combine(directory, "personalization.png"));
        popconfirmOverride = _ => Task.FromResult(true);
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(deletePresetButton).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(200);
        Check(
            !new Store(store.Root).Config.Settings.CustomAppearancePresets.Any(p =>
                p.Name == "验证预设"
            ) && !deletePresetButton.IsEnabled,
            "confirmed preset deletion removes it and disables the delete action"
        );
        popconfirmOverride = null;
        store.Config.Settings.UiFontSize = 12;
        for (var pass = 0; pass < 3; pass++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            ApplyPersonalization();
        }
        var shrunkSidebarFont = NavigationMenu
            .Children.OfType<Button>()
            .Select(button => ((Grid)button.Content).Children.OfType<TextBlock>().Single().FontSize)
            .ToArray();
        Check(
            shrunkSidebarFont.Length > 0
                && shrunkSidebarFont.All(size => Math.Abs(size - 12) < 0.01),
            "sidebar labels keep baseline font size across GC and repeated personalization"
        );
        // 后续布局检查使用默认比例，不能沿用预设测试的按钮和菜单缩放。
        // Restore all scale factors before checking the default layout.
        store.Config.Settings.UiScale = 1;
        store.Config.Settings.UiButtonScale = 1;
        store.Config.Settings.UiMenuScale = 1;
        store.Config.Settings.UiFontSize = 14;
        store.Config.Settings.UiFontFamily = "Segoe UI Variable Text";
        await store.Save();
        ApplyPersonalization();
        var restoredSidebarFont = NavigationMenu
            .Children.OfType<Button>()
            .Select(button => ((Grid)button.Content).Children.OfType<TextBlock>().Single().FontSize)
            .ToArray();
        Check(
            restoredSidebarFont.Length > 0
                && restoredSidebarFont.All(size => Math.Abs(size - 14) < 0.01),
            "sidebar labels restore to baseline 14px after font size reset"
        );
        await Task.Delay(150);
        page = "settings";
        await RenderAsync();
        await Task.Delay(100);
        Check(
            !Descendants(PageBody).OfType<ComboBox>().Any(c => c.Header?.ToString() == "预设"),
            "general settings no longer duplicate personalization"
        );
        var language = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Header?.ToString() == "游戏语言");
        Check(language.SelectedIndex == 4, "language preference restored");
        language.SelectedIndex = 1;
        await Task.Delay(250);
        Check(
            new Store(store.Root).Config.Settings.GameLanguage == "zh_cn",
            "language setting persists immediately"
        );
        Check(
            !new Store(store.Root).Config.Settings.AutoMemory
                && new Store(store.Root).Config.Settings.MemoryMb == 3072,
            "manual memory choice persists immediately"
        );
        var restoredMemory = Descendants(PageBody)
            .OfType<ToggleSwitch>()
            .Single(c => c.Header?.ToString() == "游戏内存");
        restoredMemory.IsOn = true;
        await Task.Delay(250);
        Check(
            !Descendants(PageBody).OfType<Button>().Any(b => b.Content?.ToString() == "保存设置"),
            "settings page has no save button"
        );
        Check(
            new Store(store.Root).Config.Settings.AutoMemory
                && new Store(store.Root).Config.Settings.MemoryMb == 3072,
            "automatic memory saves without losing manual value"
        );
        Check(
            new Store(store.Root).Config.Settings.StartMaximized
                && !new Store(store.Root).Config.Settings.ExpandProjectIntroduction,
            "window and project introduction preferences persist"
        );
        var launcherLanguage = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Header?.ToString() == "启动器语言");
        launcherLanguage.SelectedItem = launcherLanguage
            .Items.OfType<InterfaceLanguage>()
            .Single(l => l.Code == "en_us");
        await Task.Delay(250);
        Check(
            new Store(store.Root).Config.Settings.LauncherLanguage == "en_us"
                && PageTitle.Text == "Launcher settings",
            "launcher language changes and persists immediately"
        );
        Check(
            Descendants(PageBody)
                .OfType<ComboBox>()
                .Any(c => c.Header?.ToString() == "Game language")
                && Descendants(PageBody)
                    .OfType<ComboBox>()
                    .Any(c => c.Header?.ToString() == "Default window mode")
                && Descendants(PageBody)
                    .OfType<ToggleSwitch>()
                    .Any(c => c.Header?.ToString() == "Game memory"),
            "English settings localizes language, window, and memory controls"
        );
        Check(
            NavigationMenu
                .Children.OfType<Button>()
                .Select(button => ((Grid)button.Content).Children.OfType<TextBlock>().Single().Text)
                .SequenceEqual(new[] { "Home", "Instances", "Downloads", "Settings", "More" })
                && TaskManagerLabel.Text == "Tasks"
                && TaskDrawerTitle.Text == "Tasks in progress",
            "English navigation and task drawer labels update immediately"
        );
        var englishLanguage = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Header?.ToString() == "Launcher language");
        englishLanguage.SelectedItem = englishLanguage
            .Items.OfType<InterfaceLanguage>()
            .Single(l => l.Code == "zh_cn");
        await Task.Delay(250);
        Check(
            new Store(store.Root).Config.Settings.LauncherLanguage == "zh_cn"
                && PageTitle.Text == "启动器设置",
            "launcher language can switch back to Chinese"
        );
        var javaFixturePath = Path.Combine(store.Root, "java-fixture.exe");
        await File.WriteAllTextAsync(javaFixturePath, "preserve");
        var javaFixture = JavaManager.Parse(
            javaFixturePath,
            "    java.version = 21.0.8\n    java.vendor = Eclipse Adoptium\n    os.arch = amd64\n"
        );
        JavaManager.Register(store.Config.Settings, javaFixture);
        Check(
            JavaManager.AffectedByJava4Shell(javaFixture)
                && JavaManager.AffectedByJava4Shell(
                    JavaManager.Parse(
                        "x",
                        "    java.version = 17.0.10\n    java.vendor = Eclipse Adoptium\n    os.arch = amd64\n"
                    )
                )
                && !JavaManager.AffectedByJava4Shell(
                    JavaManager.Parse(
                        "x",
                        "    java.version = 21.0.13.1\n    java.vendor = Eclipse Adoptium\n    os.arch = amd64\n"
                    )
                )
                && !JavaManager.AffectedByJava4Shell(
                    JavaManager.Parse(
                        "x",
                        "    java.version = 17.0.5\n    java.vendor = Eclipse Adoptium\n    os.arch = amd64\n"
                    )
                )
                && !JavaManager.AffectedByJava4Shell(
                    JavaManager.Parse(
                        "x",
                        "    java.version = 21.0.8\n    java.vendor = Eclipse Adoptium\n    os.arch = aarch64\n"
                    )
                )
                && !JavaManager.AffectedByJava4Shell(
                    JavaManager.Parse(
                        "x",
                        "    java.version = 1.8.0_452\n    java.vendor = Eclipse Adoptium\n    os.arch = amd64\n"
                    )
                ),
            "Java4Shell (CVE-2026-114938) affected release detection is correct"
        );
        page = "java";
        expandedGroups.Add("settings");
        await RenderAsync();
        Check(
            navigationButtons.ContainsKey("page:java")
                && Descendants(PageBody)
                    .OfType<TextBlock>()
                    .Any(t => t.Text.Contains("21.0.8") && t.Text.Contains("Eclipse Adoptium")),
            "Java management shows version and vendor"
        );
        Check(
            Descendants(PageBody)
                .OfType<TextBlock>()
                .Any(t => t.Text.Contains("Java4Shell") && t.Text.Contains("CVE-2026-114938")),
            "Java management flags Java4Shell affected releases"
        );
        Check(
            new[] { "导入 Java", "扫描 Java", "扫描文件夹", "下载 Java" }.All(label =>
                Descendants(PageBody).OfType<Button>().Any(b => b.Content?.ToString() == label)
            ),
            "Java management provides import, scan and download"
        );
        // 通过无障碍名称找到图标按钮，只确认移除测试登记的请求。
        // Locate the icon by its accessible name and confirm only the fixture removal.
        var removeJava = Descendants(PageBody).OfType<Button>().Single(b =>
            Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b) == Ui("Remove from list"));
        var previousConfirmation = popconfirmOverride;
        var confirmedRemoval = false;
        try
        {
            popconfirmOverride = request => Task.FromResult(confirmedRemoval =
                request.Anchor == removeJava && request.Title == Ui("Remove Java entry?"));
            ((IInvokeProvider)new ButtonAutomationPeer(removeJava).GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(300);
        }
        finally
        {
            popconfirmOverride = previousConfirmation;
        }
        Check(confirmedRemoval, "Java entry removal requires confirmation");
        Check(
            File.Exists(javaFixturePath)
                && !new Store(store.Root).Config.Settings.JavaInstallations.Any(),
            "Java UI removal preserves local executable"
        );
        await Task.Delay(450);
        await Capture(Path.Combine(directory, "java-management.png"));
        page = "home";
        await RenderAsync();
        ((FrameworkElement)Content).UpdateLayout();
        var homeCards = Descendants(PageBody)
            .OfType<Border>()
            .Where(card => card.Child is StackPanel)
            .ToArray();
        var accountCardIndex = Array.FindIndex(
            homeCards,
            card => Descendants(card).OfType<TextBlock>().Any(t => t.Text == "当前账号")
        );
        var gameCardIndex = Array.FindIndex(
            homeCards,
            card => Descendants(card).OfType<TextBlock>().Any(t => t.Text == "当前游戏版本")
        );
        Check(
            accountCardIndex >= 0 && gameCardIndex > accountCardIndex,
            "account card appears above game version"
        );
        await Task.Delay(450);
        await Capture(Path.Combine(directory, "home-final.png"));
        page = "accounts";
        await RenderAsync();
        Check(
            !taskButtons.Any(b => (b.Content?.ToString() ?? "").Contains("PCL"))
                && !store
                    .Config.Settings.GetType()
                    .GetProperties()
                    .Any(p => p.Name.Contains("Pcl", StringComparison.OrdinalIgnoreCase)),
            "account page no longer offers PCL synchronization"
        );
        Check(
            Descendants(PageBody)
                .OfType<TextBlock>()
                .Any(t => t.Text == MicrosoftAuth.OfflineLockedMessage)
                == !MicrosoftAuth.IsMainlandMachine
                && Descendants(PageBody)
                    .OfType<Button>()
                    .Any(b => b.Content?.ToString() == "添加离线身份")
                    == MicrosoftAuth.IsMainlandMachine,
            "offline identity creation is locked before profile verification"
        );
        var verified = new Account
        {
            Type = "microsoft",
            Name = "FixturePlayer",
            Uuid = Guid.NewGuid().ToString("N"),
            Secret = CredentialVault.Protect(
                new System.Text.Json.Nodes.JsonObject
                {
                    ["accessToken"] = "fixture",
                    ["refreshToken"] = "fixture",
                    ["xuid"] = "fixture",
                    ["minecraftProfileVerified"] = true,
                }
            ),
        };
        store.Config.Accounts.Add(verified);
        store.Config.SelectedAccount = verified.Uuid;
        await store.Save();
        await RenderAsync();
        Check(
            Descendants(PageBody)
                .OfType<ContentControl>()
                .Single(e => e.Tag?.ToString() == "external-account-form")
                .IsEnabled,
            "Microsoft profile verification unlocks external sign-in"
        );
        await Capture(Path.Combine(directory, "external-sign-in.png"));
        Check(
            Descendants(PageBody)
                .OfType<Button>()
                .Any(b => b.Content?.ToString() == "添加离线身份"),
            "verified Microsoft Java account unlocks offline identity creation"
        );
        Check(
            Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "FixturePlayer")
                && Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "Microsoft"),
            "Microsoft account type is shown below the player name"
        );
        var offlineAccount = Account.Offline("FixtureOffline");
        store.Config.Accounts.Add(offlineAccount);
        var externalAccount = new Account
        {
            Type = "yggdrasil",
            Name = "ExternalFixture",
            Uuid = verified.Uuid,
            AuthServer = "https://skin.example/api/yggdrasil/",
            LoginName = "fixture",
        };
        await SaveAccount(externalAccount);
        Check(
            store.Config.Accounts.Contains(verified)
                && store.Config.SelectedAccount == externalAccount.Key,
            "external accounts cannot overwrite a Microsoft account with the same UUID"
        );
        await store.Save();
        await ForgetAccount(verified);
        // 删除微软账号后，仅在当前外置账号仍可用时保留选择。
        // Preserve the selected external account only where it remains eligible.
        Check(
            !store.Config.Accounts.Any(a => a.Key == verified.Key)
                && store.Config.Accounts.Contains(externalAccount)
                && store.Config.SelectedAccount == (MicrosoftAuth.IsMainlandMachine ? externalAccount.Key : null),
            "removing the last verified account preserves only an eligible external selection"
        );
        await RenderAsync();
        Check(
            Descendants(PageBody)
                    .OfType<ContentControl>()
                    .Single(e => e.Tag?.ToString() == "external-account-form")
                    .IsEnabled == MicrosoftAuth.IsMainlandMachine
                && MicrosoftAuth.CanUseAccount(store.Config.Accounts, externalAccount) == MicrosoftAuth.IsMainlandMachine,
            "external sign-in and selection both follow regional eligibility after removal"
        );
        Check(
            Descendants(PageBody).OfType<Button>().Any(b => b.Content?.ToString() == "添加离线身份")
                == MicrosoftAuth.IsMainlandMachine,
            "offline identity is locked again after removing the verified account"
        );
        page = "mods";
        await RenderAsync();
        await contentLoad;
        Check(
            Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "测试 Mod"),
            "Fabric metadata shown"
        );
        Check(
            Descendants(PageBody)
                .OfType<TextBlock>()
                .Any(t => t.Text.Contains("已识别 · 1.0 · fabric")),
            "recognized mod status and loader shown"
        );
        var modFilter = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Items.Contains("全部 Mods"));
        modFilter.SelectedItem = "Fabric";
        await Task.Delay(300);
        Check(
            Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "测试 Mod"),
            "mod loader filter shows matching mod"
        );
        modFilter = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Items.Contains("全部 Mods"));
        modFilter.SelectedItem = "未识别";
        await Task.Delay(300);
        Check(
            Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text.Contains("显示 0 个 Mod")),
            "unrecognized mod filter excludes recognized metadata"
        );
        modFilter = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Items.Contains("全部 Mods"));
        modFilter.SelectedItem = "全部 Mods";
        await Task.Delay(300);
        var toggle = Descendants(PageBody)
            .OfType<Button>()
            .Single(b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b) == "停用");
        (
            (IInvokeProvider)new ButtonAutomationPeer(toggle).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(500);
        Check(
            !ContentManager.List(gameDir, "mod").Single().Enabled,
            "Mod toggle button changes files"
        );
        page = "content";
        kind = "datapack";
        world = "世界 A";
        await RenderAsync();
        await contentLoad;
        Check(
            Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "世界 A 数据包"),
            "first world's data pack shown"
        );
        var worlds = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Header?.ToString() == "目标存档");
        worlds.SelectedItem = "世界 B";
        await Task.Delay(500);
        Check(
            Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "世界 B 数据包"),
            "world picker refreshes data pack list"
        );
        Check(
            !Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "世界 A 数据包"),
            "old world's data pack removed from UI"
        );
        toggle = Descendants(PageBody)
            .OfType<Button>()
            .Single(b => b.Content?.ToString() == "停用");
        (
            (IInvokeProvider)new ButtonAutomationPeer(toggle).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(500);
        Check(
            ContentManager.List(gameDir, "datapack", "世界 A").Single().Enabled
                && !ContentManager.List(gameDir, "datapack", "世界 B").Single().Enabled,
            "data pack toggle targets selected world only"
        );
        page = "instances";
        instanceFilter = "全部实例";
        instanceQuery = "";
        instanceDirectoryFilter = "";
        instanceSort = 0;
        await RenderAsync();
        // 自动扫描可能发现额外实例，列表和平铺都应覆盖全部未隐藏实例。
        // Auto-discovery can add instances. Both layouts must show every non-hidden instance.
        var visibleInstances = store.Config.Instances.Count(i => !i.HiddenFromInstanceList);
        Check(
            new[] { "原版", "Fabric", "Forge", "NeoForge", "Quilt" }.All(category =>
                Descendants(PageBody)
                    .OfType<TextBlock>()
                    .Any(t => t.Text.StartsWith(category + " · "))
            ),
            "instances grouped by loader category"
        );
        Check(
            Descendants(PageBody).OfType<Border>().Count(b => b.Tag?.ToString() == "instance-card")
                == visibleInstances,
            "instances use compact grouped cards"
        );
        var vanillaCard = Descendants(PageBody)
            .OfType<Border>()
            .Single(b =>
                b.Tag?.ToString() == "instance-card"
                && Descendants(b).OfType<TextBlock>().Any(t => t.Text == "测试 vanilla")
            );
        var favoriteButton = Descendants(vanillaCard)
            .OfType<Button>()
            .Single(b => b.Content is FontIcon icon && icon.Glyph == "\uE734");
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(favoriteButton).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        await Task.Delay(180);
        Check(
            new Store(store.Root).Config.Instances.Single(i => i.Name == "测试 vanilla").Favorite,
            "version favorites persist"
        );
        var layoutPicker = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Items.Contains("平铺排列"));
        layoutPicker.SelectedIndex = 1;
        await Task.Delay(220);
        Check(
            new Store(store.Root).Config.Settings.InstanceView == "tile"
                && Descendants(PageBody)
                    .OfType<Border>()
                    .Count(b => b.Tag?.ToString() == "instance-card") == visibleInstances,
            "version grid layout persists and renders all instances"
        );
        layoutPicker = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Items.Contains("平铺排列"));
        layoutPicker.SelectedIndex = 0;
        await Task.Delay(220);
        vanillaCard = Descendants(PageBody)
            .OfType<Border>()
            .Single(b =>
                b.Tag?.ToString() == "instance-card"
                && Descendants(b).OfType<TextBlock>().Any(t => t.Text == "测试 vanilla")
            );
        var unstarButton = Descendants(vanillaCard)
            .OfType<Button>()
            .Single(b => b.Content is FontIcon icon && icon.Glyph == "\uE735");
        (
            (IInvokeProvider)
                new ButtonAutomationPeer(unstarButton).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        // 取消收藏会在异步保存后重建卡片，等待旧卡片被替换再测量。
        // Unstarring rebuilds the cards after saving. Measure only after the old card is replaced.
        for (var attempt = 0; attempt < 60 && Descendants(PageBody).Contains(vanillaCard); attempt++)
            await Task.Delay(50);
        await WaitForPageNavigation();
        ((FrameworkElement)Content).UpdateLayout();
        Check(
            !Descendants(PageBody).Contains(vanillaCard)
                && !new Store(store.Root).Config.Instances.Single(i => i.Id == vanillaHome.Id).Favorite,
            "removing a favorite persists and refreshes the instance list"
        );
        var launchHeights = Descendants(PageBody).OfType<Border>()
            .Where(card => card.Tag?.ToString() == "instance-card")
            .Select(card => Descendants(card).OfType<Button>()
                .Single(b => b.Tag?.ToString() == "instance-launch").ActualHeight)
            .ToArray();
        Check(
            launchHeights.Length == visibleInstances && launchHeights.All(height => height is > 0 and <= 36),
            $"compact launch buttons for {visibleInstances} instances, heights [{string.Join(", ", launchHeights)}]"
        );
        var instanceFilterControl = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Items.Contains("全部实例"));
        instanceFilterControl.SelectedItem = "Forge";
        await Task.Delay(300);
        Check(
            Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "测试 forge"),
            "instance category filter shows matching loader"
        );
        Check(
            !Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "测试 neoforge"),
            "instance category filter hides other loaders"
        );
        instance.Description = "生存建造 · 自定义版本描述";
        await ChooseInstance();
        await WaitForPageNavigation();
        ((FrameworkElement)Content).UpdateLayout();
        Check(
            page == "instances"
                && Descendants(PageBody)
                    .OfType<TextBlock>()
                    .Any(t => t.Text == instance.Description),
            "switch version opens all versions page with descriptions"
        );
        Check(
            Descendants(PageBody).OfType<FontIcon>().Any()
                && Descendants(PageBody)
                    .OfType<ComboBox>()
                    .Any(c => c.Items.Contains(Ui("All directories"))),
            "version selection shows icons and Minecraft folder controls"
        );
        await Capture(Path.Combine(directory, "version-selection.png"));
        await SelectInstanceFromCard(vanillaHome);
        await WaitForPageNavigation();
        await Task.Delay(60);
        Check(
            page == "home"
                && selected == vanillaHome
                && new Store(store.Root).Config.SelectedInstanceId == selected?.Id,
            "selecting instance returns home and saves current version"
        );
        var deleteDirectory = Store.SafePath(store.Library, "versions/delete-version-fixture");
        Directory.CreateDirectory(deleteDirectory);
        var disposable = new Instance
        {
            Name = "待删除版本",
            GameVersion = "1.20.1",
            Loader = "fabric",
            Directory = deleteDirectory,
        };
        store.Config.Instances.Add(disposable);
        await store.Save();
        page = "instances";
        instanceFilter = "全部实例";
        await RenderAsync();
        // Let the page transition and native layout settle before opening the test modal.
        await Task.Delay(360);
        ((FrameworkElement)Content).UpdateLayout();
        var disposableCard = Descendants(PageBody)
            .OfType<Border>()
            .Single(b =>
                b.Tag?.ToString() == "instance-card"
                && Descendants(b).OfType<TextBlock>().Any(t => t.Text == disposable.Name)
            );
        // 记录回收站调用参数来验证删除流程，不在验证期间触碰系统回收站。
        var recycledDirectory = "";
        showVersionDeletionDialog = async dialog =>
        {
            Check(
                dialog.DefaultButton == ContentDialogButton.Close
                    && dialog.PrimaryButtonText == Ui("Delete version"),
                "version deletion uses a modal with cancel as the safe default"
            );
            var panel = (StackPanel)((ScrollViewer)dialog.Content).Content;
            // 删除实例不再提供“只删记录”的选项：确认框只说明文件会一并移入回收站。
            Check(
                !panel.Children.OfType<CheckBox>().Any()
                    && panel.Children.OfType<TextBlock>().Any(t => t.Text == deleteDirectory),
                "version deletion modal shows the exact folder and always deletes its files"
            );
            var shown = dialog.ShowAsync();
            await Task.Delay(150);
            Check(
                dialog.IsLoaded && dialog.ActualWidth > 0 && dialogOpen,
                "version deletion modal is displayed before confirmation"
            );
            await Capture(Path.Combine(directory, "delete-version-modal.png"), dialog);
            dialog.Hide();
            await shown;
            return ContentDialogResult.Primary;
        };
        recycleInstanceDirectory = path =>
        {
            recycledDirectory = path;
            Directory.Delete(path, true);
        };
        var moreButton = Descendants(disposableCard)
            .OfType<Button>()
            .Single(b => b.Flyout is MenuFlyout);
        var deleteItem = ((MenuFlyout)moreButton.Flyout).Items.OfType<MenuFlyoutItem>()
            .Single(item => item.Text == Ui("Delete version"));
        Check(deleteItem.IsEnabled, "instance menu enables deletion for the disposable version");
        Check(!reservations.Any && !dialogOpen && !AnyGameLaunching,
            "completed operations release the instance before deletion");
        moreButton.Flyout.ShowAt(moreButton);
        for (var attempt = 0; attempt < 40 && !deleteItem.IsLoaded; attempt++)
            await Task.Delay(25);
        Check(deleteItem.IsLoaded, "version deletion action is attached to the open menu");
        ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(deleteItem).GetPattern(PatternInterface.Invoke)).Invoke();
        for (
            var attempt = 0;
            attempt < 60
                && (
                    store.Config.Instances.Any(i => i.Id == disposable.Id)
                    || Directory.Exists(deleteDirectory)
                );
            attempt++
        )
            await Task.Delay(50);
        Check(
            !Directory.Exists(deleteDirectory)
                && recycledDirectory == deleteDirectory
                && !new Store(store.Root).Config.Instances.Any(i => i.Id == disposable.Id),
            "deleting a version persists removal and recycles its isolated directory"
        );
        showVersionDeletionDialog = async dialog => await dialog.ShowAsync();
        var sharedDirectory = store.GameDirectory(store.Config.Instances[0]);
        var sharedReference = new Instance
        {
            Name = "共享目录保护测试",
            GameVersion = store.Config.Instances[0].GameVersion,
            Loader = "vanilla",
            Directory = sharedDirectory,
        };
        store.Config.Instances.Add(sharedReference);
        Check(
            DeletableInstanceDirectory(store.Config.Instances[0]) == null,
            "shared version directories are protected from file deletion"
        );
        store.Config.Instances.Remove(sharedReference);
        await store.Save();
        var oldGameDirectory = store.GameDirectory(instance);
        var minecraftRoot = Path.Combine(directory, "custom .minecraft");
        await Store.AtomicJson(
            Store.SafePath(minecraftRoot, "versions/local-fixture/local-fixture.json"),
            new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = "local-fixture",
                ["libraries"] = new System.Text.Json.Nodes.JsonArray(),
            }
        );
        await SetMinecraftFolder(minecraftRoot);
        await SetMinecraftFolder(minecraftRoot);
        Check(
            store.MinecraftRoot == minecraftRoot
                && new Store(store.Root).MinecraftRoot == minecraftRoot,
            "Minecraft folder setting persists across reloads"
        );
        Check(
            store.Config.Instances.Count(i => i.ImportRoot == minecraftRoot) == 1
                && store.GameDirectory(instance) == oldGameDirectory,
            "folder scans import existing versions once and preserve old locations"
        );
        var multilineDescription =
            "First line\r\nSecond line\rThird line\nNext line\u0085More\u2028Paragraph\u2029\t"
            + new string('测', 250);
        searchResourcePage = (_, type, _, offset, limit, _) =>
            Task.FromResult(
                new CommunitySearchPage(
                    [
                        new(
                            "responsive",
                            "BattleArmory TACZ 长标题布局测试 Long Resource Title",
                            multilineDescription,
                            type,
                            ""
                        ),
                    ],
                    offset,
                    limit,
                    1
                )
            );
        page = "download-mod";
        await RenderAsync();
        // 用长标题和不同窗口宽度检查操作按钮是否仍在可见范围内。
        foreach (var width in new[] { 900, 740, 1280 })
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(width, 820));
            await Task.Delay(500);
            ((FrameworkElement)Content).UpdateLayout();
            var resultCard = Descendants(PageBody)
                .OfType<Grid>()
                .Single(g => g.Tag?.ToString() == "community-result");
            var summary = Descendants(resultCard)
                .OfType<TextBlock>()
                .Single(t => t.Tag?.ToString() == "community-summary");
            Check(
                summary.ActualHeight <= summary.FontSize * 1.6
                    && summary.IsTextTrimmed
                    && ToolTipService.GetToolTip(resultCard)?.ToString() == multilineDescription,
                width
                    + " multiline community description renders as one ellipsized line and retains the original tooltip"
            );
            var details = resultCard.Children.OfType<Button>().Single();
            var buttonPosition = details
                .TransformToVisual(PageViewport)
                .TransformPoint(new Windows.Foundation.Point());
            Check(
                PageFrame.ActualWidth <= PageViewport.ActualWidth + 1
                    && resultCard.ActualWidth <= PageViewport.ActualWidth + 1,
                width + " resource card fits viewport"
            );
            Check(
                buttonPosition.X >= 0
                    && buttonPosition.X + details.ActualWidth <= PageViewport.ActualWidth + 1,
                width + " resource details action remains visible"
            );
            Check(
                Grid.GetRow(details) == (resultCard.ActualWidth < 480 ? 1 : 0),
                width + " resource action adapts to available width"
            );
            var filterPanel = Descendants(PageBody)
                .OfType<StackPanel>()
                .Single(p => p.Tag?.ToString() == "community-filters");
            var queryField = Descendants(PageBody)
                .OfType<TextBox>()
                .Single(t => t.Tag?.ToString() == "community-query");
            var resetFilters = Descendants(PageBody)
                .OfType<Button>()
                .Single(b => b.Tag?.ToString() == "community-filter-reset");
            var resetPosition = resetFilters
                .TransformToVisual(PageViewport)
                .TransformPoint(new Windows.Foundation.Point());
            Check(
                filterPanel.ActualWidth <= PageViewport.ActualWidth + 1
                    && queryField.ActualWidth >= 80,
                width + " filters and search field fit the available width"
            );
            Check(
                resetPosition.X >= 0
                    && resetPosition.X + resetFilters.ActualWidth <= PageViewport.ActualWidth + 1,
                width + " reset filter action remains visible"
            );
            await Capture(Path.Combine(directory, "responsive-" + width + ".png"));
        }
        await VerifyCommunityVersionOptions(Check, directory);
        await VerifyDropdownPalette(Check, directory);

        await File.WriteAllLinesAsync(Path.Combine(directory, "passed.txt"), passed);
    }

    Button FindNamedCancelButton() =>
        Descendants(Content).OfType<Button>().First(b => b.Content?.ToString() == "取消");

    internal static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var nested in Descendants(child))
                yield return nested;
        }
    }

    // 截取当前 XAML 内容，不含系统窗口边框；保存 PNG 供人工核对布局。
    async Task CapturePromoPages(string directory)
    {
        store.Config.Settings.LauncherLanguage = "zh_cn";
        store.Config.Settings.Theme = "light";
        var instance = new Instance { Name = "生存世界", GameVersion = "1.21.1", Loader = "fabric" };
        store.Config.Instances.Add(instance);
        selected = instance;
        var gameDirectory = store.GameDirectory(instance);
        Directory.CreateDirectory(gameDirectory);
        await File.WriteAllTextAsync(Path.Combine(gameDirectory, "options.txt"), "renderDistance:12\n");
        core.OptionsBackups.BackupNow(instance);
        ApplyTheme();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1920, 1081));
        foreach (var route in new[] { "home", "instances", "version-settings", "download-mod", "instance-transfer", "personalization", "java", "toolbox" })
        {
            page = route;
            await RenderAsync();
            ((FrameworkElement)Content).UpdateLayout();
            await Task.Delay(500);
            await Capture(Path.Combine(directory, route + ".png"));
        }
        ToggleMarket();
        await Task.Delay(550);
        if (marketStatus is not null && marketStatus.Text == Ui("Loading…"))
            await Task.Delay(3500);
        await Capture(Path.Combine(directory, "plugin-market.png"));
        if (marketLayer is not null)
            CloseMarket(false);
        page = "version-settings";
        await RenderAsync();
        PageBody.Children.Clear();
        InstanceOverview(instance);
        ((FrameworkElement)Content).UpdateLayout();
        await Task.Delay(500);
        await Capture(Path.Combine(directory, "instance-overview.png"));
        var previousDialog = showOptionsRecoveryDialog;
        try
        {
            showOptionsRecoveryDialog = async dialog =>
            {
                var pending = dialog.ShowAsync();
                try
                {
                    await Task.Delay(550);
                    await Capture(Path.Combine(directory, "options-restore-dialog.png"), dialog);
                }
                finally
                {
                    dialog.Hide();
                }
                return await pending;
            };
            await ShowOptionsBackups(instance);
        }
        finally
        {
            showOptionsRecoveryDialog = previousDialog;
        }
        store.Config.Settings.Theme = "dark";
        ApplyTheme();
        page = "personalization";
        await RenderAsync();
        await Task.Delay(500);
        await Capture(Path.Combine(directory, "personalization-dark.png"));
    }

    internal async Task Capture(string path, FrameworkElement? element = null)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element ?? (FrameworkElement)Content);
        CryptographicBuffer.CopyToByteArray(await bitmap.GetPixelsAsync(), out var pixels);
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(path)!);
        var file = await folder.CreateFileAsync(
            Path.GetFileName(path),
            CreationCollisionOption.ReplaceExisting
        );
        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        stream.Size = 0;
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth,
            (uint)bitmap.PixelHeight,
            96,
            96,
            pixels
        );
        await encoder.FlushAsync();
    }
}
