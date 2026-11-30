using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    sealed class NavigationButtonPalette
    {
        internal readonly SolidColorBrush Background = new(Colors.Transparent);
        internal bool Selected,
            Hovered;
    }

    readonly Dictionary<string, NavigationButtonPalette> navigationButtonPalettes = new();

    void RefreshNavigationButtonPalette(NavigationButtonPalette palette)
    {
        palette.Background.Opacity = palette.Selected ? SelectionOpacity : 1;
        palette.Background.Color =
            palette.Selected
                ? PaletteColor(lightTheme ? ThemeTokens.LightSelection : ThemeTokens.DarkSelection)
            : palette.Hovered ? SoftSurfaceColor()
            : Colors.Transparent;
    }

    Storyboard? pageNavigationAnimation;
    string? displayedPageRoute;
    bool pageFrameReady;
    StackPanel? pendingPageBody;
    readonly Dictionary<string, Button> navigationButtons = new();
    readonly Dictionary<string, Border> navigationIndicators = new();
    readonly Dictionary<string, AnimatedNavigationIndicator> animatedNavigationIndicators = new();
    string? selectedRootIndicator,
        selectedPageIndicator;
    readonly Dictionary<string, StackPanel> navigationSubmenus = new();
    readonly Dictionary<string, AnimatedSubmenu> animatedSubmenus = new();
    internal string expandedNavigation = "home";

    const double SidebarExpandedWidth = 204;
    const double SidebarCollapsedWidth = 60;
    const double SidebarCollapseAnimationMs = 450;
    bool sidebarCollapsed;
    DispatcherTimer? sidebarAnimator;
    double sidebarScale = 1;
    string profileButtonLabel = "还未添加账号";
    MenuFlyout? collapsedSubmenu;

    // 侧栏只构建一次；页面正文按需重建，选中态由 SyncNavigation 单独同步。
    void BuildNavigation()
    {
        NavigationMenu.Children.Add(
            NavButton(
                "主页",
                "\uE80F",
                "root:home",
                () =>
                {
                    if (page == "home" && expandedNavigation == "home")
                        return;
                    expandedNavigation = "home";
                    page = "home";
                    Render();
                }
            )
        );
        foreach (var group in LauncherNavigation.Groups)
            AddNavGroup(
                group.Title,
                group.Glyph,
                group.Key,
                group
                    .Entries.Select(entry => (entry.Title, entry.Glyph, entry.WinUIRoute))
                    .ToArray()
            );
        SyncNavigation();
        ApplySidebarVisuals(sidebarCollapsed);
        SetSidebarColumnWidth(ScaledSidebarBaseWidth);
    }

    void AddNavGroup(
        string title,
        string glyph,
        string key,
        (string Title, string Glyph, string Page)[] children
    )
    {
        var menuBackground = new SolidColorBrush();
        var presenterStyle = new Style(typeof(MenuFlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(Control.BackgroundProperty, menuBackground));
        var menu = new MenuFlyout
        {
            Placement = FlyoutPlacementMode.Right,
            ShouldConstrainToRootBounds = true,
            MenuFlyoutPresenterStyle = presenterStyle,
        };
        menu.Opening += (_, _) =>
        {
            var color = SoftSurfaceColor();
            color.A = 217; // 85% opacity.
            menuBackground.Color = color;
        };
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(collapsedSubmenu, menu))
                collapsedSubmenu = null;
        };
        Button root = null!;
        root = NavButton(
            title,
            glyph,
            "root:" + key,
            () =>
            {
                if (sidebarCollapsed)
                {
                    var wasOpen = ReferenceEquals(collapsedSubmenu, menu);
                    CloseCollapsedSubmenu();
                    if (!wasOpen)
                    {
                        collapsedSubmenu = menu;
                        menu.ShowAt(root);
                    }
                    return;
                }
                expandedNavigation = expandedNavigation == key ? "" : key;
                SyncNavigation();
            }
        );
        NavigationMenu.Children.Add(root);
        var submenu = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(12, 1, 0, 5),
            Visibility = Visibility.Collapsed,
        };
        foreach (var child in children)
        {
            if (key == "downloads" && child.Page == "download-mod")
            {
                var description = Text(Ui("Community resources"), 11, true);
                description.Margin = new Thickness(11, 10, 0, 4);
                description.Foreground = Brush("CommunityResourcesHeading");
                submenu.Children.Add(description);
                menu.Items.Add(new MenuFlyoutSeparator());
                var heading = new MenuFlyoutItem { IsEnabled = false, FontSize = 11 };
                menu.Opening += (_, _) => heading.Text = Ui("Community resources");
                menu.Items.Add(heading);
            }
            void Navigate()
            {
                CloseCollapsedSubmenu();
                if (
                    page == child.Page
                    && expandedNavigation == key
                    && (page != "version-settings" || kind == "overview")
                )
                    return;
                page = child.Page;
                if (page == "version-settings")
                    kind = "overview";
                expandedNavigation = key;
                Render();
            }
            var item = new MenuFlyoutItem
            {
                Icon = new FontIcon { Glyph = child.Glyph, FontSize = 15 },
            };
            item.Click += (_, _) => Navigate();
            menu.Items.Add(item);
            var button = NavButton(
                child.Title,
                child.Glyph,
                child.Page,
                Navigate
            );
            menu.Opening += (_, _) => item.Text = Ui(child.Title);
            button.Padding = new Thickness(11, 2, 8, 2);
            button.MinHeight = 27;
            button.Height = 28;
            submenu.Children.Add(button);
        }
        var animated = new AnimatedSubmenu(submenu);
        NavigationMenu.Children.Add(animated.View);
        navigationSubmenus[key] = submenu;
        animatedSubmenus[key] = animated;
    }

    Button NavButton(string title, string glyph, string key, System.Action click)
    {
        var row = new Grid
        {
            ColumnSpacing = 9,
            MinHeight = 22,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
        );
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        var indicator = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
        };
        row.Children.Add(indicator);
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 16,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(icon, 1);
        row.Children.Add(icon);
        var label = Text(title, 14);
        label.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(label, 2);
        row.Children.Add(label);
        if (key.StartsWith("root:") && key != "root:home")
        {
            var chevron = new FontIcon
            {
                Glyph = "\uE70D",
                FontSize = 10,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            Grid.SetColumn(chevron, 3);
            row.Children.Add(chevron);
        }
        var button = new Button
        {
            Content = row,
            Tag = key,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 3, 8, 3),
            MinHeight = 30,
            Height = 32,
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        button.Click += (_, _) =>
        {
            // DEBUG 模式下记录每次侧栏模块导航，便于追踪用户操作路径。
            RuntimeLog.Debug("导航 · " + title + " (" + key + ")");
            click();
        };
        var navigationKey = key.StartsWith("root:") ? key : "page:" + key;
        var palette = new NavigationButtonPalette();
        navigationButtonPalettes[navigationKey] = palette;
        // Native pointer-state transitions must not swap the selection brush or replay its color.
        button.Background = palette.Background;
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" })
            button.Resources["ButtonBackground" + state] = palette.Background;
        button.PointerEntered += (_, _) =>
        {
            palette.Hovered = true;
            RefreshNavigationButtonPalette(palette);
        };
        button.PointerExited += (_, _) =>
        {
            palette.Hovered = false;
            RefreshNavigationButtonPalette(palette);
        };
        navigationButtons[navigationKey] = button;
        navigationIndicators[navigationKey] = indicator;
        animatedNavigationIndicators[navigationKey] = new AnimatedNavigationIndicator(indicator);
        return button;
    }

    void SyncNavigation()
    {
        TaskManagerButton.Background = TaskDrawer.IsPaneOpen
            ? Brush(lightTheme ? "#DDE8D6" : "#2C3550")
            : new SolidColorBrush(Colors.Transparent);
        TaskManagerButton.Background.Opacity = TaskDrawer.IsPaneOpen ? SelectionOpacity : 1;
        foreach (var state in new[] { "PointerOver", "Pressed", "Disabled" })
        {
            var key = "ButtonBackground" + state;
            if (TaskDrawer.IsPaneOpen)
                TaskManagerButton.Resources[key] = TaskManagerButton.Background;
            else
                TaskManagerButton.Resources.Remove(key);
        }
        foreach (var (key, submenu) in navigationSubmenus)
        {
            var visible = expandedNavigation == key && !sidebarCollapsed;
            animatedSubmenus[key]
                .SetExpanded(visible, pageFrameReady && systemUi.AnimationsEnabled);
        }
        var activeGroup = page switch
        {
            "home" or "version-settings" or "instances" or "modpack-export" => "home",
            "resource-detail"
            or "blueprint-detail"
            or "downloads"
            or "discover"
            or "packs"
            or "download-mod"
            or "download-datapack"
            or "download-resourcepack"
            or "download-shader"
            or "download-world"
            or "download-blueprint" => "downloads",
            "logs" => "",
            "settings" or "personalization" or "java" or "accounts" => "settings",
            _ => "more",
        };
        var rootKey = "root:" + activeGroup;
        var pageKey =
            "page:"
            + (
                page is "resource-detail" or "blueprint-detail" ? resourceReturnPage
                : page is "frpc" or "terracotta" or "minecraft-pfp" or "datapack-generator" or "command-generator" or "banner-designer" or "instance-transfer" or "seed-map" ? "toolbox"
                : page
            );
        var keys = navigationButtons.Keys.ToList();
        double Offset(string? oldKey, string newKey) =>
            oldKey != null && keys.Contains(oldKey) && keys.Contains(newKey)
                ? Math.Sign(keys.IndexOf(oldKey) - keys.IndexOf(newKey)) * 8
                : 0;
        var rootOffset = Offset(selectedRootIndicator, rootKey);
        var pageOffset = Offset(selectedPageIndicator, pageKey);
        foreach (var (key, button) in navigationButtons)
        {
            var selected = page != "logs" && (key == pageKey || key == rootKey);
            var palette = navigationButtonPalettes[key];
            palette.Selected = selected;
            RefreshNavigationButtonPalette(palette);
            if (navigationIndicators.TryGetValue(key, out var indicator))
            {
                indicator.Background = Brush(lightTheme ? "#416D37" : "#536DBD");
                animatedNavigationIndicators[key]
                    .SetSelected(
                        selected,
                        pageFrameReady && systemUi.AnimationsEnabled,
                        key.StartsWith("root:") ? rootOffset : pageOffset
                    );
            }
            if (button.Content is Grid row)
            {
                foreach (var icon in row.Children.OfType<FontIcon>())
                    icon.Foreground = Brush(
                        selected
                            ? (lightTheme ? "#30592B" : "#91A9F0")
                            : (lightTheme ? "#4A4B58" : "#D1D1DC")
                    );
                foreach (var label in row.Children.OfType<TextBlock>())
                    label.Foreground = Brush(
                        selected
                            ? (lightTheme ? "#30592B" : "#91A9F0")
                            : (lightTheme ? "#41424D" : "#E5E5EE")
                    );
            }
        }
        selectedRootIndicator = page == "logs" ? null : rootKey;
        selectedPageIndicator = page == "logs" ? null : pageKey;
        foreach (var group in new[] { "downloads", "settings", "more" })
            if (
                navigationButtons.TryGetValue("root:" + group, out var root)
                && root.Content is Grid grid
                && grid.Children.OfType<FontIcon>().LastOrDefault() is { } chevron
            )
                chevron.Glyph = expandedNavigation == group ? "\uE70E" : "\uE70D";
    }

    double SidebarScaledWidth(double baseWidth) => baseWidth * sidebarScale;
    double SidebarBaseWidth => sidebarCollapsed ? SidebarCollapsedWidth : SidebarExpandedWidth;
    double ScaledSidebarBaseWidth => SidebarScaledWidth(SidebarBaseWidth);

    void SetSidebarColumnWidth(double scaledWidth)
    {
        if (Sidebar.Parent is Grid layout && layout.ColumnDefinitions.Count > 0)
        {
            layout.ColumnDefinitions[0].Width = new GridLength(scaledWidth);
            CustomTitleBar.ColumnDefinitions[0].Width = new GridLength(scaledWidth);
        }
    }

    double CurrentSidebarWidth() =>
        Sidebar.Parent is Grid layout && layout.ColumnDefinitions.Count > 0
            ? layout.ColumnDefinitions[0].Width.Value
            : ScaledSidebarBaseWidth;

    async void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        sidebarCollapsed = !sidebarCollapsed;
        store.Config.Settings.SidebarCollapsed = sidebarCollapsed;
        try
        {
            await store.Save();
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("WARN", "Sidebar state save: " + ex.Message);
        }
        SyncSidebarCollapse(true);
    }

    void SyncSidebarCollapse(bool animate)
    {
        var collapsed = sidebarCollapsed;
        if (!collapsed)
            CloseCollapsedSubmenu();
        var to = ScaledSidebarBaseWidth;
        if (!animate || !pageFrameReady || !systemUi.AnimationsEnabled)
        {
            ApplySidebarVisuals(collapsed);
            SetSidebarColumnWidth(to);
            return;
        }
        var from = CurrentSidebarWidth();
        // 收起时立即隐藏文字与子菜单，展开中途再显露内容，避免内容溢出到相邻页面。
        if (collapsed)
            ApplySidebarVisuals(true);
        sidebarAnimator?.Stop();
        sidebarAnimator = null;
        var clock = Stopwatch.StartNew();
        var contentShown = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            var t = Math.Clamp(clock.Elapsed.TotalMilliseconds / SidebarCollapseAnimationMs, 0, 1);
            var eased = 1 - Math.Pow(1 - t, 3);
            SetSidebarColumnWidth(from + (to - from) * eased);
            if (!collapsed && !contentShown && eased >= .45)
            {
                contentShown = true;
                ApplySidebarVisuals(false);
            }
            if (t >= 1)
            {
                timer.Stop();
                if (ReferenceEquals(sidebarAnimator, timer))
                    sidebarAnimator = null;
                SetSidebarColumnWidth(to);
                if (!collapsed)
                    ApplySidebarVisuals(false);
            }
        };
        sidebarAnimator = timer;
        timer.Start();
    }

    void CloseCollapsedSubmenu()
    {
        var menu = collapsedSubmenu;
        collapsedSubmenu = null;
        menu?.Hide();
    }

    // 折叠态下同步导航元素显隐：隐藏文字标签、展开箭头与子菜单，图标保持原位居中。
    void ApplySidebarVisuals(bool collapsed)
    {
        var animate = pageFrameReady && systemUi.AnimationsEnabled;
        foreach (var (key, submenu) in navigationSubmenus)
            animatedSubmenus[key].SetExpanded(!collapsed && expandedNavigation == key, animate);
        foreach (var button in navigationButtons.Values)
        {
            if (button.Content is not Grid row)
                continue;
            if (button.Tag is string key && key.StartsWith("root:", StringComparison.Ordinal))
                button.Padding = collapsed ? new Thickness(0, 3, 0, 3) : new Thickness(10, 3, 8, 3);
            if (collapsed)
            {
                row.ColumnSpacing = 0;
                row.ColumnDefinitions[0].Width = new GridLength(0);
                row.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
                row.ColumnDefinitions[2].Width = new GridLength(0);
                if (row.ColumnDefinitions.Count > 3)
                    row.ColumnDefinitions[3].Width = new GridLength(0);
            }
            else
            {
                row.ColumnSpacing = 9;
                row.ColumnDefinitions[0].Width = new GridLength(4);
                row.ColumnDefinitions[1].Width = new GridLength(18);
                row.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
                if (row.ColumnDefinitions.Count > 3)
                    row.ColumnDefinitions[3].Width = new GridLength(14);
            }
            foreach (var child in row.Children)
            {
                if (child is FontIcon icon && Grid.GetColumn(icon) == 1)
                    icon.HorizontalAlignment = collapsed
                        ? HorizontalAlignment.Center
                        : HorizontalAlignment.Stretch;
                else if (child is TextBlock label && Grid.GetColumn(label) == 2)
                    label.Visibility = collapsed
                        ? Visibility.Collapsed
                        : Visibility.Visible;
                else if (child is FontIcon chevron && Grid.GetColumn(chevron) == 3)
                    chevron.Visibility = collapsed
                        ? Visibility.Collapsed
                        : Visibility.Visible;
            }
        }
        var horizontalVisibility = collapsed
            ? ScrollBarVisibility.Disabled
            : ScrollBarVisibility.Auto;
        NavigationScroll.HorizontalScrollBarVisibility = horizontalVisibility;
        NavigationScroll.HorizontalScrollMode = collapsed ? ScrollMode.Disabled : ScrollMode.Auto;
        if (collapsed)
            NavigationScroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        else
            NavigationScroll.ClearValue(Control.HorizontalContentAlignmentProperty);
        TitleLabel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        TitleBrandContent.HorizontalAlignment = collapsed
            ? HorizontalAlignment.Center
            : HorizontalAlignment.Stretch;
        TitleBrandContent.Margin = collapsed
            ? new Thickness(
                Sidebar.Padding.Left + Sidebar.BorderThickness.Left,
                0,
                Sidebar.Padding.Right + Sidebar.BorderThickness.Right,
                0)
            : new Thickness(18, 0, 0, 0);
        ApplyToggleButtonCollapse(collapsed);
        ApplyTaskManagerCollapse(collapsed);
        SyncProfileButtonLabel();
    }

    void ApplyToggleButtonCollapse(bool collapsed)
    {
        SidebarToggle.HorizontalContentAlignment = collapsed
            ? HorizontalAlignment.Stretch
            : HorizontalAlignment.Left;
        SidebarToggle.Padding = collapsed ? new Thickness(0, 2, 0, 2) : new Thickness(10, 2, 10, 2);
        SidebarToggleRow.ColumnDefinitions.Clear();
        if (collapsed)
        {
            SidebarToggleRow.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
            );
            Grid.SetColumn(SidebarToggleIcon, 0);
            SidebarToggleIcon.HorizontalAlignment = HorizontalAlignment.Center;
            SidebarToggleIcon.Glyph = "\uE700";
        }
        else
        {
            SidebarToggleRow.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(4) }
            );
            SidebarToggleRow.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(18) }
            );
            SidebarToggleRow.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
            );
            Grid.SetColumn(SidebarToggleIcon, 1);
            SidebarToggleIcon.HorizontalAlignment = HorizontalAlignment.Stretch;
            SidebarToggleIcon.Glyph = "\uE76C";
        }
    }

    void ApplyTaskManagerCollapse(bool collapsed)
    {
        TaskManagerButton.Padding = collapsed
            ? new Thickness(0, 8, 0, 8)
            : new Thickness(10, 8, 10, 8);
        TaskManagerLabel.Visibility = collapsed
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (collapsed)
        {
            // 收纳为图标行：图标居中，计数徽章移到图标右上角，列与间距全部置零避免错位。
            TaskManagerRow.ColumnSpacing = 0;
            TaskManagerRow.ColumnDefinitions[0].Width = new GridLength(
                1,
                GridUnitType.Star
            );
            TaskManagerRow.ColumnDefinitions[1].Width = new GridLength(0);
            TaskManagerRow.ColumnDefinitions[2].Width = new GridLength(0);
            TaskManagerIcon.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(TaskCountBadge, 0);
            TaskCountBadge.HorizontalAlignment = HorizontalAlignment.Right;
            TaskCountBadge.VerticalAlignment = VerticalAlignment.Top;
            TaskCountBadge.Margin = new Thickness(0, -8, 2, 0);
        }
        else
        {
            TaskManagerRow.ColumnSpacing = 10;
            TaskManagerRow.ColumnDefinitions[0].Width = GridLength.Auto;
            TaskManagerRow.ColumnDefinitions[1].Width = new GridLength(
                1,
                GridUnitType.Star
            );
            TaskManagerRow.ColumnDefinitions[2].Width = GridLength.Auto;
            TaskManagerIcon.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(TaskCountBadge, 2);
            TaskCountBadge.HorizontalAlignment = HorizontalAlignment.Stretch;
            TaskCountBadge.VerticalAlignment = VerticalAlignment.Center;
            TaskCountBadge.Margin = new Thickness(0);
        }
    }

    void ApplyProfileButtonLabel(string label)
    {
        profileButtonLabel = label;
        SyncProfileButtonLabel();
    }

    void SyncProfileButtonLabel()
    {
        ProfileButton.HorizontalContentAlignment = sidebarCollapsed
            ? HorizontalAlignment.Center
            : HorizontalAlignment.Left;
        ProfileButton.Content = sidebarCollapsed
            ? new FontIcon { Glyph = "\uE77B", FontSize = 16 }
            : profileButtonLabel;
    }

    void Profile_Click(object sender, RoutedEventArgs e)
    {
        page = "accounts";
        Render();
    }

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        page = "settings";
        expandedNavigation = "settings";
        Render();
    }

    void Download_Click(object sender, RoutedEventArgs e)
    {
        page = "downloads";
        Render();
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => task?.Cancel();

    internal async void Render()
    {
        await RenderAsync();
    }

    async Task LoadImportedMetadata()
    {
        try
        {
            await core.RefreshImportedMetadata();
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("WARN", "Imported version metadata refresh failed: " + ex.Message);
        }
    }

    // 每次渲染使用新的正文容器，旧异步请求不能把结果挂到新页面上。
    async Task RenderAsync(bool preserveDirectoryDrawer = false)
    {
        RuntimeLog.Debug(
            $"Render page={page}; section={kind}; generation={renderVersion + 1}; instance={selected?.Id ?? "none"}"
        );
        // 离开页面时取消搜索，同时用代次挡住未及时响应取消的结果。
        activePopconfirm?.Hide();
        if (!preserveDirectoryDrawer)
            ClearCommunityFilterDrawer();
        var generation = ++renderVersion;
        await importedMetadataLoad;
        if (generation != renderVersion)
            return;
        terracotta.Active = page == "terracotta";
        var nextBody = new StackPanel { Spacing = 11 };
        PageBody = nextBody;
        homePerformanceTimer?.Stop();
        homePerformanceTimer = null;
        resourceSearch?.Cancel();
        resourceSearch?.Dispose();
        resourceSearch = null;
        launchStatusText = null;
        launchCardProgress = null;
        launchCardCancel = null;
        launchCardProgressRow = null;
        launchCardStop = null;
        SyncNavigation();
        PageBody.Children.Clear();
        taskButtons.Clear();
        themeCards.Clear();
        selected ??=
            store.Config.Instances.FirstOrDefault(i => i.Id == store.Config.SelectedInstanceId)
            ?? store.Config.Instances.FirstOrDefault();
        if (selected != null && store.Config.SelectedInstanceId != selected.Id)
        {
            store.Config.SelectedInstanceId = selected.Id;
            try
            {
                await store.Save();
            }
            catch (Exception ex)
            {
                Report("无法保存当前版本：" + ex.Message);
            }
        }
        var account = store.Config.Accounts.FirstOrDefault(a =>
            a.Key == store.Config.SelectedAccount
        );
        ApplyProfileButtonLabel(account?.ToString() ?? "还未添加账号");
        try
        {
            switch (page)
            {
                case "blueprint-detail":
                    await BlueprintDetailPage();
                    break;
                case "resource-detail":
                    await ResourceDetail();
                    break;
                case "home":
                    Home();
                    break;
                case "version-settings":
                    await VersionSettings();
                    break;
                case "download-blueprint":
                    await BlueprintsPage();
                    break;
                case "download-world":
                case "download-mod":
                case "download-datapack":
                case "download-resourcepack":
                case "download-shader":
                    Discover(page[9..]);
                    break;
                case "more":
                case "toolbox":
                    MorePage();
                    break;
                case "datapack-generator":
                    DataPackGeneratorPage();
                    break;
                case "instance-transfer":
                    InstanceTransferPage();
                    break;
                case "seed-map":
                    SeedMapPage();
                    break;
                case "banner-designer":
                    BannerDesignerPage();
                    break;
                case "command-generator":
                    CommandGeneratorPage();
                    break;
                case "terracotta":
                    TerracottaPage();
                    break;
                case "about":
                    AboutPage();
                    break;
                case "stats":
                    StatsPage();
                    break;
                case "frpc":
                    FrpcPage();
                    break;
                case "minecraft-pfp":
                    await MinecraftPfpPage();
                    break;
                case "instances":
                    Instances();
                    break;
                case "downloads":
                    await Downloads();
                    break;
                case "mods":
                    await Manage("mod");
                    break;
                case "resourcepack":
                case "datapack":
                case "shader":
                    kind = page;
                    await Manage(kind);
                    break;
                case "content":
                    await Manage(kind);
                    break;
                case "packs":
                    Discover("modpack");
                    break;
                case "discover":
                    Discover();
                    break;
                case "personalization":
                    Personalization();
                    break;
                case "java":
                    new JavaSettingsPage(this).Build();
                    break;
                case "accounts":
                    Accounts();
                    break;
                case "tasks":
                    Tasks();
                    break;
                case "logs":
                    new LogsPage(this).Build();
                    break;
                default:
                    new SettingsPage(this).Build();
                    break;
                case "modpack-export":
                    await ModpackExportPage();
                    break;
            }
        }
        catch (Exception ex)
        {
            if (generation == renderVersion)
            {
                Report(ex.Message);
                PageBody.Children.Add(Text(ex.Message));
            }
        }
        if (generation == renderVersion)
        {
            if (
                pageFrameReady
                && (
                    PageFrame.Content is not LauncherContentPage currentPage
                    || !ReferenceEquals(currentPage.Content, nextBody)
                )
            )
                NavigatePage(nextBody);
            else
                pendingPageBody = nextBody;
            DispatcherQueue.TryEnqueue(ApplyPersonalization);
        }
    }

    string CurrentPageRoute() =>
        page == "version-settings" ? $"{page}:{kind}:{selected?.Id}" : page;

    void StopPageTransition()
    {
        var animation = pageNavigationAnimation;
        pageNavigationAnimation = null;
        animation?.Stop();
        PageViewport.Opacity = 1;
        OutgoingPageViewport.Visibility = Visibility.Collapsed;
        OutgoingPageViewport.Content = null;
    }

    void AnimatePageTransition(UIElement outgoing, double scrollOffset)
    {
        OutgoingPageViewport.Content = outgoing;
        OutgoingPageViewport.Visibility = Visibility.Visible;
        OutgoingPageViewport.UpdateLayout();
        OutgoingPageViewport.ChangeView(null, scrollOffset, null, true);

        var duration = TimeSpan.FromMilliseconds(DesktopMotion.PageCrossFade * DesktopMotion.WinUiDurationFactor);
        var storyboard = new Storyboard();
        AddFade(OutgoingPageViewport, 1, 0);
        AddFade(PageViewport, 0, 1);
        pageNavigationAnimation = storyboard;
        storyboard.Completed += (_, _) =>
        {
            if (ReferenceEquals(pageNavigationAnimation, storyboard))
                StopPageTransition();
        };
        storyboard.Begin();
        _ = ReleaseOutgoingPageAsync(storyboard, duration);

        void AddFade(UIElement target, double from, double to)
        {
            var fade = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = new Duration(duration),
            };
            Storyboard.SetTarget(fade, target);
            Storyboard.SetTargetProperty(fade, "Opacity");
            storyboard.Children.Add(fade);
        }
    }

    async Task ReleaseOutgoingPageAsync(Storyboard storyboard, TimeSpan duration)
    {
        // An inactive window may stop presenting frames before the storyboard completes.
        await Task.Delay(duration + TimeSpan.FromMilliseconds(50));
        if (ReferenceEquals(pageNavigationAnimation, storyboard))
            StopPageTransition();
    }

    void NavigatePage(StackPanel body)
    {
        var route = CurrentPageRoute();
        var changedRoute = displayedPageRoute != route;
        var outgoingPage = PageFrame.Content as LauncherContentPage;
        var scrollOffset = PageViewport.VerticalOffset;
        if (changedRoute)
            StopPageTransition();
        if (
            !PageFrame.Navigate(
                typeof(LauncherContentPage),
                body,
                new SuppressNavigationTransitionInfo()
            )
        )
            throw new InvalidOperationException("无法打开页面");
        PageFrame.BackStack.Clear();
        if (changedRoute && displayedPageRoute != null && systemUi.AnimationsEnabled
            && outgoingPage?.Content is UIElement outgoing)
        {
            outgoingPage.Content = null;
            AnimatePageTransition(outgoing, scrollOffset);
        }
        displayedPageRoute = route;
        // The outer ScrollViewer survives navigation and otherwise retains the list's offset.
        PageViewport.UpdateLayout();
        PageViewport.ChangeView(0, 0, null, true);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(body, PageBody))
                return;
            ApplyPersonalization();
            PageViewport.UpdateLayout();
            PageViewport.ChangeView(0, 0, null, true);
        });
    }
}
