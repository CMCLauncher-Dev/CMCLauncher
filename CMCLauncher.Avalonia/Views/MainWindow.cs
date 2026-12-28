// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Avalonia  前端的主窗口主类：承载导航、页面框架与各功能页面的组装入口。
//
// The  main  window  class  of  the  Avalonia  frontend:  hosts  the
// navigation,  page  frame,  and  the  assembly  entry  point  for  all
// feature  pages.
// ============================================================================

using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using CMCLauncher.Avalonia.ViewModels;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow : Window
{
    internal readonly LauncherSession session;
    readonly LayoutTransformControl scaling = new();
    readonly TransitioningContentControl pageContent = new()
    {
        PageTransition = new global::Avalonia.Animation.CrossFade(TimeSpan.FromMilliseconds(DesktopMotion.PageCrossFade)),
    };
    readonly SplitView drawer = new()
    {
        DisplayMode = SplitViewDisplayMode.Overlay,
        PanePlacement = SplitViewPanePlacement.Right,
        OpenPaneLength = TaskDrawerWidth,
    };
    const double TaskDrawerWidth = 440;
    readonly StackPanel navigation = new() { Spacing = 3 };
    readonly Border pageBack = new();
    readonly Grid pageHeader = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
    readonly TextBlock pageTitle = new() { FontSize = 23, FontWeight = FontWeight.SemiBold };
    readonly TranslateTransform toastOffset = new();
    static readonly TimeSpan toastFadeDuration = TimeSpan.FromMilliseconds(DesktopMotion.ToastExit);
    readonly TextBlock pageSubtitle = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    readonly Border toast = new()
    {
        CornerRadius = new CornerRadius(24),
        Padding = new Thickness(16, 8),
        IsVisible = false,
        IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(24),
        MaxWidth = 440,
    };
    readonly Border sidebar;
    internal CancellationTokenSource? navigationRequest;
    long generation;
    internal string route = "home";
    bool closing,
        closeSaved;

    string Palette(string token, string fallback, bool? lightOverride = null)
    {
        var settings = session.Store.Config.Settings;
        var light = lightOverride ?? Light;
        var custom = light ? settings.CustomLightColors : settings.CustomDarkColors;
        var role = token.Replace("Light", "").Replace("Dark", "") switch
        {
            "Bg" or "BgAlt" => "background",
            "Sidebar" => "sidebar",
            "Surface" or "SurfaceAlt" => "surface",
            "Text" or "TextCaption" => "text",
            "Accent" or "AccentText" => "accent",
            "Border" => "border",
            "Muted" or "MutedAlt" or "TextSub" => "muted",
            _ => token,
        };
        if (
            settings.ColorPreset == "custom"
            && (custom.TryGetValue(role, out var value) || custom.TryGetValue(token, out value))
            && Color.TryParse(value, out _)
        )
            return value;
        return session.Themes.Resolve(settings.ColorPreset, token, light, fallback);
    }

    public bool Verifying { get; }
    public string? VerificationDirectory { get; }
    readonly SolidColorBrush backgroundBrush = new(Color.Parse("#F6F7F9"));
    readonly SolidColorBrush sidebarBrush = new(Color.Parse("#EBEFF3"));
    readonly SolidColorBrush textBrush = new(Color.Parse("#202124"));
    readonly SolidColorBrush accentBrush = new(Color.Parse("#0078D4"));
    readonly SolidColorBrush cardSurfaceBrush = new();
    readonly SolidColorBrush surfaceBrush = new(Color.Parse("#FFFFFF"));
    readonly SolidColorBrush drawerSurfaceBrush = new(Colors.White, 0.9);
    readonly SolidColorBrush borderBrush = new(Color.Parse("#E6E8F0"));
    bool applyingTheme;
    IBrush Accent => accentBrush;

    // Saved positions/working areas are physical pixels; window sizes are device-independent units.
    static PixelPoint ConstrainWindowPosition(
        PixelPoint saved,
        PixelRect work,
        double scaling,
        Size size
    )
    {
        var pixels = PixelSize.FromSize(
            size,
            double.IsFinite(scaling) && scaling > 0 ? scaling : 1
        );
        return new PixelPoint(
            Math.Clamp(saved.X, work.X, Math.Max(work.X, work.Right - pixels.Width)),
            Math.Clamp(saved.Y, work.Y, Math.Max(work.Y, work.Bottom - pixels.Height))
        );
    }

    Color AccentColor(bool light) =>
        session.Store.Config.Settings.ColorPreset == "native"
            ? Application.Current?.PlatformSettings?.GetColorValues().AccentColor1
                ?? Color.Parse("#0078D4")
            : Color.Parse(
                Palette(light ? "LightAccent" : "DarkAccent", light ? "#416D37" : "#536DBD", light)
            );

    bool Light =>
        session.Store.Config.Settings.Theme == "light"
        || session.Store.Config.Settings.Theme == "system"
            && ActualThemeVariant == ThemeVariant.Light;

    internal string Ui(string key) => session.Ui(key);

    public MainWindow()
    {
        var arguments = Program.Arguments;
        Verifying = arguments.Length == 2 && (arguments[0] is "--verify-ui" or "--verify-datapack-ui");
        if (Verifying)
            pageContent.PageTransition = null;
        VerificationDirectory = Verifying ? Path.GetFullPath(arguments[1]) : null;
        session = new LauncherSession(
            action => Dispatcher.UIThread.Post(action),
            Verifying ? Path.Combine(VerificationDirectory!, "data") : null,
            Verifying ? verificationTransport : null
        );
        ConfigureScrollBars();
        ConfigureControlAppearance();
        Title = "CMCLauncher";
        if (OperatingSystem.IsLinux())
        {
            using var icon = global::Avalonia.Platform.AssetLoader.Open(LinuxLauncherIconUri);
            Icon = new WindowIcon(icon);
        }
        MinWidth = 850;
        MinHeight = 600;
        Width = Math.Clamp(session.Store.Config.Settings.WindowWidth, 850, 2400);
        Height = Math.Clamp(session.Store.Config.Settings.WindowHeight, 600, 1600);
        if (
            session.Store.Config.Settings.WindowX is int x
            && session.Store.Config.Settings.WindowY is int y
        )
        {
            var saved = new PixelPoint(x, y);
            var screen = Screens.ScreenFromPoint(saved) ?? Screens.Primary;
            if (screen != null)
                Position = ConstrainWindowPosition(
                    saved,
                    screen.WorkingArea,
                    screen.Scaling,
                    new Size(Width, Height)
                );
            else
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        else
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (session.Store.Config.Settings.StartMaximized)
            WindowState = WindowState.Maximized;
        var shell = new Grid { ColumnDefinitions = new ColumnDefinitions("204,*") };
        sidebar = new Border
        {
            Padding = new Thickness(10, 16, 10, 14),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = NavigationLayout(),
        };
        var tint = new Border { Background = wallpaperTint, IsHitTestVisible = false };
        Grid.SetColumnSpan(wallpaper, 2);
        Grid.SetColumnSpan(tint, 2);
        shell.Children.Add(wallpaper);
        shell.Children.Add(tint);
        Closed += (_, _) =>
        {
            wallpaperSwitchTimer?.Stop();
            SetWallpaper(null);
        };
        Closed += async (_, _) => await ReleaseTools();
        Grid.SetColumnSpan(aeroHighlight, 2);
        shell.Children.Add(sidebar);
        var body = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Margin = new Thickness(34, 16, 34, 20),
        };
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var titles = Stack(pageTitle, pageSubtitle);
        titles.Spacing = 6;
        pageTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        pageBack.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(titles, 1);
        heading.Children.Add(pageBack);
        heading.Children.Add(titles);
        pageHeader.Children.Add(heading);
        body.Children.Add(pageHeader);
        var scroll = new ScrollViewer
        {
            Content = pageContent,
            Margin = new Thickness(0, 18, 0, 14),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        drawer.Content = scroll;
        uiExportScroll = scroll;
        drawer.PaneBackground = drawerSurfaceBrush;
        Grid.SetRow(drawer, 1);
        body.Children.Add(drawer);
        Grid.SetRow(marketHost, Grid.GetRow(drawer));
        body.Children.Add(marketHost);
        Grid.SetColumn(body, 1);
        shell.Children.Add(body);
        shell.Children.Add(aeroHighlight);
        toast.RenderTransform = toastOffset;
        Grid.SetColumnSpan(toast, 2);
        shell.Children.Add(toast);
        if (OperatingSystem.IsLinux())
        {
            shell.RowDefinitions = new RowDefinitions("Auto,*");
            Grid.SetRow(sidebar, 1);
            Grid.SetRow(body, 1);
            foreach (var layer in new Control[] { wallpaper, tint, aeroHighlight, toast })
                Grid.SetRowSpan(layer, 2);

            var caption = LinuxWindowCaption();
            linuxCaption = caption;
            Grid.SetColumnSpan(caption, 2);
            shell.Children.Add(caption);
            ApplyLinuxTitleBar();
        }
        scaling.Child = shell;
        Content = scaling;
        InitializeUiExport(shell);
        PropertyChanged += (_, args) =>
        {
            if (args.Property == ActualTransparencyLevelProperty)
                RefreshGlassSurfaces();
        };
        session.GameCrashed += notice =>
        {
            try { ShowGameCrash(notice); }
            catch (Exception error)
            {
                session.Log("WARN", "Crash window: " + error.Message);
                ShowToast(notice.ArchivePath ?? Ui("The game crashed"));
            }
        };
        session.GameStarted += () =>
        {
            switch (session.Store.Config.Settings.LauncherVisibility)
            {
                case "minimize":
                    WindowState = WindowState.Minimized;
                    break;
                case "hide_reopen":
                case "hide_close":
                    Hide();
                    break;
                case "close":
                    Close();
                    break;
            }
        };
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(session.Toast))
                ShowToast(session.Toast);
        };
        session.GameExited += async () =>
        {
            switch (session.Store.Config.Settings.LauncherVisibility)
            {
                case "hide_close":
                    if (gameCrashWindowsOpen == 0)
                        Close();
                    return;
                case "hide_reopen":
                    Show();
                    break;
                case "minimize" when WindowState == WindowState.Minimized:
                    WindowState = WindowState.Normal;
                    break;
            }
            if (!Verifying)
                await ShowStartupOptionsRecoveries();
        };
        ApplyTheme();
        BuildNavigation();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ActualThemeVariantProperty && !applyingTheme)
                Dispatcher.UIThread.Post(() =>
                {
                    if (!closing)
                        ApplyTheme();
                });
        };
        if (Application.Current?.PlatformSettings is { } platformSettings)
        {
            EventHandler<global::Avalonia.Platform.PlatformColorValues> changed = (_, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    if (!closing)
                        ApplyTheme();
                });
            platformSettings.ColorValuesChanged += changed;
            Closed += (_, _) => platformSettings.ColorValuesChanged -= changed;
        }
        Opened += async (_, _) =>
        {
            _ = InitializePluginsAsync();
            try
            {
                await session.Core.RefreshImportedMetadata();
                // 启动时校验上次选中的实例是否仍存在于本地目录。
                // Verifies at startup that the previously selected instance still
                // exists in its local directory.
                if (!Verifying)
                    await CheckSelectedInstance();
                await Navigate("home");
                if (Verifying)
                {
                    if (arguments[0] == "--verify-datapack-ui") await VerifyDataPackUi();
                    else await VerifyUi();
                }
                else
                {
                    if (session.Store.RecoveredSettingsPath is { } backup)
                        await Dialog("Launcher settings recovered", Stack(
                            T("The settings file was damaged. Default settings are now in use. The original file is saved at:"),
                            new SelectableTextBlock { Text = backup, TextWrapping = TextWrapping.Wrap }
                        ), false);
                    if (session.Store.NewlyHiddenImportedInstances.Count is > 0 and var count
                        && await Dialog(
                            "Unavailable imported instances",
                            new TextBlock
                            {
                                Text = string.Format(Ui("{0} imported instance(s) were hidden because their version files could not be read. Remove their launcher records? Game files are kept."), count),
                                TextWrapping = TextWrapping.Wrap,
                            },
                            true,
                            confirmLabel: "Remove records"
                        ))
                        await session.Store.ForgetHiddenImportedInstances();
                    if (session.Store.Config.Settings.MinecraftDirectorySetupPending)
                        await FirstRun();
                }
                if (!Verifying) await ShowStartupOptionsRecoveries();
                if (!Verifying && Program.LinkActivation is { } activation)
                    _ = ReceiveLauncherLinksAsync(activation);
                if (IsLauncherRelease && !Verifying && session.Store.Config.Settings.CheckLauncherUpdates)
                    _ = CheckDesktopUpdates(false);
            }
            catch (Exception ex)
            {
                await Error(ex);
            }
        };
        observedWindowState = WindowState is WindowState.Normal or WindowState.Maximized
            ? WindowState
            : null;
        PropertyChanged += async (_, change) =>
        {
            if (change.Property != WindowStateProperty)
                return;
            CapturePlacement();
            try
            {
                await session.Save();
            }
            catch (Exception ex)
            {
                session.Log("ERROR", "Could not save window state: " + ex);
            }
        };
        PositionChanged += (_, _) => CapturePlacement();
        SizeChanged += (_, _) => CapturePlacement();
        Closing += async (_, e) =>
        {
            if (closeSaved)
                return;
            e.Cancel = true;
            if (closing)
                return;
            closing = true;
            Program.LinkActivation?.SetMcpEnabled(false);
            try
            {
                CapturePlacement();
                await session.Save();
            }
            catch (Exception ex)
            {
                session.Log("ERROR", ex.ToString());
            }
            finally
            {
                closeSaved = true;
                telemetry.Dispose();
                session.Dispose();
                Close();
            }
        };
    }

    WindowState? observedWindowState;
    void CapturePlacement()
    {
        if (WindowState is not (WindowState.Normal or WindowState.Maximized))
            return;
        var settings = session.Store.Config.Settings;
        if (observedWindowState != WindowState)
            settings.StartMaximized = WindowState == WindowState.Maximized;
        observedWindowState = WindowState;
        if (WindowState != WindowState.Normal)
            return;
        settings.WindowX = Position.X;
        settings.WindowY = Position.Y;
        settings.WindowWidth = (int)Width;
        settings.WindowHeight = (int)Height;
    }

    internal async Task Navigate(string target, bool preserveDirectoryDrawer = false, string? crashLog = null)
    {
        if (target == "tasks")
        {
            drawer.OpenPaneLength = TaskDrawerWidth;
            var close = Btn(
                "",
                () =>
                {
                    drawer.IsPaneOpen = false;
                    return Task.CompletedTask;
                }
            );
            close.MinWidth = close.Width = 34;
            close.Height = 34;
            close.Padding = new Thickness(7);
            close.Content = IconGlyph("\uE72B", 16);
            ToolTip.SetTip(close, Ui("Close"));
            global::Avalonia.Automation.AutomationProperties.SetName(close, Ui("Close"));
            var header = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 10,
            };
            header.Children.Add(close);
            var title = T("Tasks", 20, true);
            title.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(title, 1);
            header.Children.Add(title);
            var pane = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*,Auto"),
                RowSpacing = 18,
                Margin = new Thickness(20),
            };
            pane.Children.Add(header);
            var tasks = new ScrollViewer { Content = TasksPage() };
            Grid.SetRow(tasks, 1);
            pane.Children.Add(tasks);
            var logs = Btn("", () => Navigate("logs"));
            logs.MinWidth = logs.Width = 34;
            logs.Height = 34;
            logs.Padding = new Thickness(7);
            logs.Content = new global::Avalonia.Controls.Shapes.Path
            {
                Data = PathGeometry.Parse(
                    "M3,1 L13,1 L17,5 L17,19 L3,19 Z M13,1 L13,5 L17,5 M6,9 L14,9 M6,12 L14,12 M6,15 L12,15"
                ),
                Width = 18,
                Height = 20,
                Stroke = textBrush,
                StrokeThickness = 1.5,
                Fill = Brushes.Transparent,
            };
            ToolTip.SetTip(logs, Ui("Runtime logs"));
            global::Avalonia.Automation.AutomationProperties.SetName(logs, Ui("Runtime logs"));
            logs.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(logs, 2);
            pane.Children.Add(logs);
            drawer.Pane = pane;
            drawer.IsPaneOpen = true;
            return;
        }
        navigationRequest?.Cancel();
        navigationRequest?.Dispose();
        navigationRequest = new();
        if (!preserveDirectoryDrawer)
            drawer.IsPaneOpen = false;
        var token = navigationRequest.Token;
        var revision = ++generation;
        CloseMarket(false);
        refreshPluginCards = null;
        await LeavePluginPageAsync();
        target = ResolveToolRoute(target);
        // 设置页同步构建客户端面板，因此需要先等待 frpc 工具加载完成。
        // Load frpc before the settings page builds its client panel synchronously.
        if (target == "settings" && HasTool("frpc"))
            await LoadTool("frpc", token);
        if (revision != generation)
            return;
        route = target;
        session.Terracotta.Active = target == "terracotta";
        SyncNavigation(expandForRoute: true);
        if (pageHeader.Children.Count > 1)
            pageHeader.Children.RemoveAt(1);
        SetPageBack(target switch
        {
            _ when target.StartsWith("plugin:", StringComparison.Ordinal) => () => Navigate("toolbox"),
            "frpc" or "pfp" or "terracotta" or "datapack-generator" or "command-generator" or "banner-designer" or "instance-transfer" or "seed-map" or "developer-ui" =>
                () => Navigate("toolbox"),
            _ => null,
        });
        if (target == "home")
        {
            var customize = HomeCustomizeAction();
            Grid.SetColumn(customize, 1);
            pageHeader.Children.Add(customize);
        }
        pageSubtitle.IsVisible = target == "accounts";
        if (pageSubtitle.IsVisible)
            pageSubtitle.Text = Ui("选择用于启动游戏的身份，或添加新的账号。");
        pageTitle.Text = Ui(
            target switch
            {
                "home" => "Home",
                "instances" => "Instances",
                "downloads" => "Download game",
                "blueprints" => "Blueprints",
                "settings" => "Launcher settings",
                "appearance" => "Personalization",
                "java" => "Java",
                "accounts" => "Accounts",
                "logs" => "Runtime logs",
                "datapack-generator" => "Data pack generator",
                "instance-transfer" => "Instance transfer",
                "seed-map" => "Seed map",
                "banner-designer" => "Banner designer",
                "command-generator" => "Command generator",
                "toolbox" => "Toolbox",
                "developer-ui" => UiAssetExport.ToolLabel,
                _ when target.StartsWith("plugin:", StringComparison.Ordinal) =>
                    Market.Store.Installed.FirstOrDefault(p => p.Manifest.Id == target[7..])?.Manifest.Name ?? "Plugin",
                "terracotta" => "Terracotta",
                "frpc" => "frpc",
                "pfp" => "MinecraftPFP",
                "stats" => "System status",
                "about" => "About",
                _ => "Community resources",
            }
        );
        if (target == "downloads" && gameCatalog == null)
            pageContent.Content = Card(Stack(
                T("Fetching official version list…"),
                new ProgressBar { IsIndeterminate = true, Height = 6 }
            ));
        else if (pageContent.Content == null)
            pageContent.Content = T("Loading…");
        try
        {
            Control page = target switch
            {
                "home" => HomePage(),
                "instances" => await InstancesPage(),
                "downloads" => await DownloadsPage(token),
                "mod" or "modpack" or "datapack" or "resourcepack" or "shader" or "world" =>
                    CommunityPage(target),
                "blueprints" => await BlueprintsPage(),
                "settings" => SettingsPage(),
                "appearance" => AppearancePage(),
                "java" => JavaPage(),
                "accounts" => AccountsPage(),
                "logs" => LogsPage(),
                "datapack-generator" => await OpenTool("datapack-generator", token),
                "instance-transfer" => await OpenTool("instance-transfer", token),
                "seed-map" => await OpenTool("seed-map", token),
                "banner-designer" => await OpenTool("banner-designer", token),
                "command-generator" => await OpenTool("command-generator", token),
                "toolbox" => ToolboxPage(),
                "developer-ui" => session.Store.Config.Settings.DeveloperMode ? await OpenTool("developer-ui", token) : ToolboxPage(),
                _ when target.StartsWith("plugin:", StringComparison.Ordinal) => await CreatePluginPageAsync(target[7..], token, crashLog),
                "terracotta" => TerracottaPage(),
                "frpc" => await OpenTool("frpc", token),
                "pfp" => await OpenTool("pfp", token),
                "stats" => StatsPage(),
                "about" => AboutPage(),
                _ => T("Page not found"),
            };
            if (revision == generation)
                pageContent.Content = page;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (revision == generation)
                pageContent.Content = Stack(T(ex.Message), Btn("Retry", () => Navigate(target)));
            session.Log("ERROR", ex.ToString());
        }
    }

    void ApplyTheme()
    {
        if (applyingTheme)
            return;
        applyingTheme = true;
        try
        {
            var settings = session.Store.Config.Settings;
            Classes.Set("show-scrollbars", settings.ShowScrollBars);
            RequestedThemeVariant =
                settings.Theme == "light" ? ThemeVariant.Light
                : settings.Theme == "dark" ? ThemeVariant.Dark
                : ThemeVariant.Default;
            accentBrush.Color = AccentColor(Light);
            pluginPage?.AppearanceChanged();
            surfaceBrush.Color = Color.Parse(
                Palette(Light ? "LightSurface" : "DarkSurface", Light ? "#FFFFFF" : "#242730")
            );
            cardSurfaceBrush.Color = surfaceBrush.Color;
            drawerSurfaceBrush.Color = Color.FromRgb(surfaceBrush.Color.R, surfaceBrush.Color.G, surfaceBrush.Color.B);
            borderBrush.Color = Color.Parse(
                Palette(Light ? "LightBorder" : "DarkBorder", Light ? "#E6E8F0" : "#3A3B4B")
            );
            string ColorValue(string token, string fallback) => Palette(token, fallback);
            backgroundBrush.Color = Color.Parse(
                ColorValue(Light ? "LightBg" : "DarkBg", Light ? "#F6F7F9" : "#17191F")
            );
            textBrush.Color = Color.Parse(
                Palette(Light ? "LightText" : "DarkText", Light ? "#202124" : "#F0F0F0")
            );
            sidebarBrush.Color = Color.Parse(
                ColorValue(Light ? "LightSidebar" : "DarkSidebar", Light ? "#EBEFF3" : "#20232B")
            );
            controlSurfaceBrush.Color = Color.Parse(
                Palette(Light ? "LightSurfaceAlt" : "DarkSurfaceAlt", Light ? "#F1F2F5" : "#343044")
            );
            Classes.Set("custom-appearance", settings.ColorPreset != "native");
            Background = backgroundBrush;
            Foreground = textBrush;
            sidebar.Background = sidebarBrush;

            ApplyAppearanceSizing();
            pageTitle.FontSize = 23 * FontSize / 14;
            pageSubtitle.FontSize = 13 * FontSize / 14;
            FontFamily = AppearanceFont(settings.UiFontFamily);
            scaling.LayoutTransform = new ScaleTransform(settings.UiScale, settings.UiScale);
            Resources["SystemAccentColor"] = ((SolidColorBrush)Accent).Color;
            Resources["SystemControlHighlightAccentBrush"] = Accent;
#if WINDOWS81
            if (
                Application
                    .Current?.Styles.OfType<global::Avalonia.Themes.Fluent.FluentTheme>()
                    .FirstOrDefault() is
                { } fluent
            )
            {
                foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    var light = variant == ThemeVariant.Light;
                    Color Token(string role, string fallback) =>
                        Color.Parse(Palette((light ? "Light" : "Dark") + role, fallback, light));
                    var palette = new global::Avalonia.Themes.Fluent.ColorPaletteResources
                    {
                        Accent = AccentColor(light),
                    };
                    if (settings.ColorPreset != "native")
                    {
                        var surface = Token("Surface", light ? "#FFFFFF" : "#242730");
                        var alternate = Token("SurfaceAlt", light ? "#F1F2F5" : "#343044");
                        var border = Token("Border", light ? "#E6E8F0" : "#3A3B4B");
                        palette.RegionColor = surface;
                        palette.ChromeLow = Token("Bg", light ? "#F6F7F9" : "#17191F");
                        palette.ChromeMediumLow = alternate;
                        palette.ChromeMedium = surface;
                        palette.ChromeHigh = border;
                        palette.ChromeWhite = surface;
                        palette.BaseHigh = Token("Text", light ? "#202124" : "#F0F0F0");
                        palette.BaseMedium = Token("TextSub", light ? "#4A4B58" : "#D1D1DC");
                        palette.ListLow = alternate;
                        palette.ListMedium = Token("Selection", light ? "#DDE8D6" : "#2C3550");
                    }
                    fluent.Palettes[variant] = palette;
                }
            }
#else
            var fluent = Application.Current?.Styles
                .OfType<global::FluentAvalonia.Styling.FluentAvaloniaTheme>()
                .FirstOrDefault();
            if (fluent is not null)
                fluent.CustomAccentColor = ((SolidColorBrush)Accent).Color;
#endif

            RefreshSelectionOpacityResources();
            sidebarBorderBrush.Color = Color.Parse(
                Palette(Light ? "LightBorder" : "DarkBorder", Light ? "#E6E8F0" : "#30313E")
            );
            sidebar.BorderBrush = sidebarBorderBrush;
            SyncWallpaperSlideshow();
            RefreshWallpaper();
            ApplyGlassAppearance();
            if (
                sidebar.Child is DockPanel navLayout
                && navLayout.Children[0] is Button { Content: Grid taskRow }
            )
            {
                foreach (var text in taskRow.Children.OfType<TextBlock>())
                    text.Foreground = Foreground;
            }
            toast.Background = Accent;
            if (navigationButtons.Count > 0)
            {
                ApplyNavigationMetrics();
                SyncNavigation();
            }
        }
        finally
        {
            applyingTheme = false;
        }
    }

    // 创建统一主题的文本块。selectable 允许框选并通过 Ctrl+C 复制，同时隐藏主题自带的右键菜单。
    // Creates a themed text block. selectable enables Ctrl+C copying and hides the theme's context menu.
    internal TextBlock T(
        string text,
        double size = 14,
        bool bold = false,
        bool selectable = false
    )
    {
        TextBlock block = selectable ? new SelectableTextBlock() : new TextBlock();
        block.Text = Ui(text);
        block.FontSize = size * session.Store.Config.Settings.UiFontSize / 14;
        block.FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal;
        block.TextWrapping = TextWrapping.Wrap;
        if (selectable)
        {
            // 只保留 Ctrl+C 复制，隐藏 Fluent 主题自带的右键复制菜单。
            // Keep Ctrl+C copy only; hide the right-click copy flyout from the Fluent theme.
            block.ContextFlyout = null;
            block.ContextMenu = null;
        }
        textSizes.Add(block, new TextSize(size, block.FontSize));
        return block;
    }

    internal StackPanel Stack(params Control[] controls)
    {
        var panel = new StackPanel { Spacing = 12 };
        foreach (var control in controls)
            panel.Children.Add(control);
        return panel;
    }

    internal WrapPanel Row(params Control[] controls)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var control in controls)
        {
            control.Margin = new Thickness(0, 0, 10, 8);
            row.Children.Add(control);
        }
        return row;
    }

    double SelectionOpacity => Math.Clamp(session.Store.Config.Settings.SelectionOpacityPercent, 0, 100) / 100d;

    void RefreshSelectionOpacityResources()
    {
        var selection = Color.Parse(Palette(Light ? "LightSelection" : "DarkSelection", Light ? "#DDE8D6" : "#2C3550"));
        foreach (var key in new[]
        {
            "SystemControlHighlightListAccentLowBrush", "SystemControlHighlightListAccentMediumBrush",
            "SystemControlHighlightListAccentHighBrush", "ComboBoxItemBackgroundSelected",
            "ComboBoxItemBackgroundSelectedPointerOver", "ComboBoxItemBackgroundSelectedPressed",
            "ComboBoxItemBackgroundSelectedDisabled", "ListViewItemBackgroundSelected",
            "ListViewItemBackgroundSelectedPointerOver", "ListViewItemBackgroundSelectedPressed",
            "ListViewItemBackgroundSelectedDisabled",
        })
        {
            if (SelectionOpacity == 1)
            {
                Resources.Remove(key);
                continue;
            }
            if (Application.Current?.TryGetResource(key, ActualThemeVariant, out var resource) == true
                && resource is ISolidColorBrush original)
                Resources[key] = new SolidColorBrush(original.Color, original.Opacity * SelectionOpacity);
            else
                Resources[key] = new SolidColorBrush(selection, SelectionOpacity);
        }
    }

    internal Border Card(Control child) =>
        new()
        {
            Child = child,
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = cardBorderBrush,
            Background = cardSurfaceBrush,
        };

    internal TextBox Input(string text = "", string? watermark = null, bool multiline = false) =>
        new()
        {
            Text = text,
            Watermark = watermark == null ? null : Ui(watermark),
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 180 : 38,
            MinWidth = 0,
            Padding = new Thickness(12, 8),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

    internal Control Field(string name, Control input)
    {
        var label = T(name, 13);
        label.MaxLines = 1;
        label.LineHeight = label.FontSize * 1.4;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(label, Ui(name));
        return Stack(label, input);
    }

    void LocalizeToggle(ToggleSwitch toggle)
    {
        toggle.OnContent = Ui("context.settingspage.on");
        toggle.OffContent = Ui("Off");
    }

    internal ComboBox Choice<T>(IEnumerable<T> values, T? selected = default)
    {
        var combo = new ComboBox
        {
            ItemsSource = values.ToList(),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 130,
            ItemTemplate = new global::Avalonia.Controls.Templates.FuncDataTemplate<object>(
                (value, _) =>
                    this.T(
                        value switch
                        {
                            ThemePreset theme => Ui(theme.DisplayName),
                            CustomAppearancePreset preset => preset.Name,
                            CommunityCategory category => category.DisplayName ?? category.Name,
                            JavaInstallation java => java.Version + " · " + java.Vendor,
                            Account account => account.Name
                                + " · "
                                + (
                                    account.Type == "offline" ? Ui("Offline identity")
                                    : account.Type == "microsoft" ? "Microsoft"
                                    : account.AuthServer
                                ),
                            string option => option switch
                            {
                                "" => Ui("All"),
                                "vanilla" => Ui("Vanilla"),
                                "fabric" => "Fabric",
                                "forge" => "Forge",
                                "neoforge" => "NeoForge",
                                "quilt" => "Quilt",
                                "modrinth" => "Modrinth",
                                "curseforge" => "CurseForge",
                                "system" => Ui("System default"),
                                "direct" => Ui("No proxy"),
                                "custom" => Ui("Custom"),
                                "official" => Ui("Official sources only"),
                                "auto" => Ui("Automatic"),
                                "zh_cn" => Ui("Simplified Chinese"),
                                "zh_tw" => Ui("Traditional Chinese"),
                                "en_us" => "English",
                                "ja_jp" => Ui("Japanese"),
                                "preserve" => Ui("context.settingspage.keep_current"),
                                "mirror" => Ui("Prefer mirrors"),
                                "light" => Ui("Light"),
                                "dark" => Ui("Dark"),
                                "normal" => Ui("Normal"),
                                "high" => Ui("High"),
                                "above" => Ui("Above normal"),
                                "below" => Ui("Below normal"),
                                "idle" => Ui("Idle"),
                                "realtime" => Ui("Realtime"),
                                "keep" => Ui("Keep launcher visible"),
                                "minimize" => Ui("Minimize launcher"),
                                "hide_reopen" => Ui("Hide and reopen after the game exits"),
                                "hide_close" => Ui("Hide and close after the game exits"),
                                "close" => Ui("Close launcher"),
                                _ => Ui(option),
                            },
                            _ => value?.ToString() ?? "",
                        }
                    )
            ),
        };
        if (selected != null)
            combo.SelectedItem = selected;
        if (combo.SelectedIndex < 0)
            combo.SelectedIndex = 0;
        return combo;
    }

    internal readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        Button,
        Func<bool>
    > buttonAvailability = new();

    void SetPageBack(Func<Task>? action)
    {
        pageBack.Child = null;
        if (action == null)
            return;
        if (pageHeader.Children.Count > 1)
            pageHeader.Children.RemoveAt(1);

        var button = Btn("Back", action);
        button.Name = "PageBackButton";
        button.Content = IconGlyph("\uE72B", 16);
        button.MinWidth = button.MinHeight;
        button.Padding = new Thickness(0);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.Margin = new Thickness(0, 0, 12, 0);
        ToolTip.SetTip(button, Ui("Back"));
        global::Avalonia.Automation.AutomationProperties.SetName(button, Ui("Back"));
        pageBack.Child = button;
    }

    internal Button Btn(string title, Func<Task> action, bool primary = false)
    {
        var button = new Button
        {
            Content = Ui(title),
            Padding = new Thickness(
                12 * session.Store.Config.Settings.UiButtonScale,
                7 * session.Store.Config.Settings.UiButtonScale
            ),
            MinWidth = 84 * session.Store.Config.Settings.UiButtonScale,
            MinHeight = 34 * session.Store.Config.Settings.UiButtonScale,
            CornerRadius = new CornerRadius(5),
        };
        buttonSizes.Add(button, new ButtonSize(session.Store.Config.Settings.UiButtonScale));
        if (primary)
        {
            button.Background = Accent;
            button.Foreground = Brushes.White;
        }
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                await Error(ex);
            }
            finally
            {
                button.IsEnabled = buttonAvailability.TryGetValue(button, out var available)
                    ? available()
                    : true;
            }
        };
        return button;
    }

    internal async Task Error(Exception exception)
    {
        session.Log("ERROR", exception.ToString());
        await Dialog("Operation incomplete", Stack(T(exception.Message)), false);
    }

    internal async Task<bool> Confirm(string title, string message) =>
        await Dialog(title, Stack(T(message)), true);

    internal async Task<bool> Dialog(string title, Control content, bool confirm, bool danger = false, string? confirmLabel = null, SelectingItemsControl? requiredSelection = null)
    {
        var window = new Window
        {
            Title = Ui(title),
            Width = 540,
            SizeToContent = SizeToContent.Height,
            MaxHeight = 700,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            RequestedThemeVariant = RequestedThemeVariant,
            Background = Background,
            Foreground = Foreground,
        };
        PrepareDialog(window);
        window.MaxHeight = Math.Max(240, Math.Min(700, Bounds.Height - 40));
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var heading = T(title, 20, true);
        heading.Margin = new Thickness(22, 22, 22, 14);
        layout.Children.Add(heading);
        var scroll = new ScrollViewer { Content = content, Margin = new Thickness(22, 0, 22, 20) };
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);
        var buttons = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ColumnSpacing = 10,
        };
        var approve = Btn(
            confirm ? confirmLabel ?? "Confirm" : "OK",
            () =>
            {
                window.Close(true);
                return Task.CompletedTask;
            },
            !danger
        );
        approve.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (requiredSelection != null)
        {
            approve.IsEnabled = requiredSelection.SelectedIndex >= 0;
            requiredSelection.SelectionChanged += (_, _) =>
                approve.IsEnabled = requiredSelection.SelectedIndex >= 0;
        }
        if (danger)
        {
            approve.Foreground = new SolidColorBrush(Color.Parse("#E85A64"));
            approve.BorderBrush = approve.Foreground;
            approve.BorderThickness = new Thickness(1);
            approve.Background = new SolidColorBrush(Color.Parse(Light ? "#FFF0F1" : "#391D25"));
        }
        buttons.Children.Add(approve);
        if (confirm)
        {
            var cancel = Btn(
                "Cancel",
                () =>
                {
                    window.Close(false);
                    return Task.CompletedTask;
                }
            );
            cancel.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(cancel, 1);
            buttons.Children.Add(cancel);
        }
        else
            Grid.SetColumnSpan(approve, 2);
        var footer = new Border
        {
            Child = buttons,
            Padding = new Thickness(22, 16),
            Background = new SolidColorBrush(
                Color.Parse(
                    Palette(
                        Light ? "LightSurfaceAlt" : "DarkSurfaceAlt",
                        Light ? "#F1F2F5" : "#242530"
                    )
                )
            ),
        };
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);
        window.Content = layout;
        return await window.ShowDialog<bool>(this);
    }

    internal async Task<string?> OpenFile(params string[] patterns)
    {
        var files = await StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                AllowMultiple = false,
                FileTypeFilter =
                    patterns.Length == 0
                        ? null
                        : [new FilePickerFileType("Files") { Patterns = patterns }],
            }
        );
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    internal async Task<string?> Folder() =>
        (
            await StorageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions { AllowMultiple = false }
            )
        )
            .FirstOrDefault()
            ?.TryGetLocalPath();

    internal async Task<string?> SaveFile(string name, string extension)
    {
        var file = await StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions
            {
                SuggestedFileName = name,
                DefaultExtension = extension.TrimStart('.'),
                FileTypeChoices =
                [
                    new FilePickerFileType(extension) { Patterns = ["*" + extension] },
                ],
            }
        );
        return file?.TryGetLocalPath();
    }

    internal static void Open(string path) =>
        Process.Start(
            CMCLauncher.Platform.PlatformCommand.SystemEnvironment(
                new ProcessStartInfo(path) { UseShellExecute = true }
            )
        );

    long toastRevision;

    internal async void ShowToast(string text)
    {
        var revision = ++toastRevision;
        toast.Transitions = null;
        toastOffset.Transitions = null;
        toast.Opacity = 1;
        toastOffset.Y = 28;
        toast.Child = T(text);
        toast.IsVisible = true;
        toastOffset.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = TranslateTransform.YProperty,
                Duration = TimeSpan.FromMilliseconds(DesktopMotion.ToastEnter),
                Easing = new CubicEaseOut(),
            },
        };
        toastOffset.Y = 0;

        await Task.Delay(3400);
        if (revision != toastRevision)
            return;
        toast.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = toastFadeDuration },
        };
        toast.Opacity = 0;
        await Task.Delay(toastFadeDuration);
        if (revision == toastRevision)
            toast.IsVisible = false;
    }
}
