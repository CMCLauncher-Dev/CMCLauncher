// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：侧栏导航与页面渲染部分。构建侧栏导航菜单、同步选中状态、处理侧栏折叠/展开动画，并将页面内容渲染到页面框架中。
//
// Main  window  (partial):  the  sidebar  navigation  and  page  rendering 
// part.  Builds  the  sidebar  navigation  menu,  syncs  selection  state, 
// handles  sidebar  collapse/expand  animation,  and  renders  page  content 
// into  the  page  frame.
// ============================================================================

using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.UI;
using CMCLauncher.Plugins;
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

/// <summary>
/// Main window (partial): sidebar navigation and page rendering part.
/// Builds the sidebar navigation menu, syncs selection state, handles sidebar
/// collapse/expand animation, and renders page content into the page frame.
/// 主窗口（partial）：侧栏导航与页面渲染部分。
/// 构建侧栏导航菜单、同步选中状态、处理侧栏折叠/展开动画，
/// 并将页面内容渲染到页面框架中。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// Per-button color palette for navigation buttons.
    /// Holds the shared background brush and the selected/hovered state flags.
    /// 导航按钮的每按钮调色板。
    /// 持有共享的背景画刷和选中/悬停状态标志。
    /// </summary>
    sealed class NavigationButtonPalette
    {
        internal readonly SolidColorBrush Background = new(Colors.Transparent);
        internal bool Selected,
            Hovered;
    }

    /// <summary>Maps navigation keys to their button palettes.</summary>
    /// <summary>导航键到按钮调色板的映射。</summary>
    readonly Dictionary<string, NavigationButtonPalette> navigationButtonPalettes = new();

    /// <summary>
    /// Refreshes the background brush of a navigation button based on its state:
    /// selected takes priority over hovered; neither yields a transparent background.
    /// 根据导航按钮的状态刷新其背景画刷：
    /// 选中优先于悬停；两者皆无时背景透明。
    /// </summary>
    void RefreshNavigationButtonPalette(NavigationButtonPalette palette)
    {
        palette.Background.Opacity = palette.Selected ? SelectionOpacity : 1;
        palette.Background.Color =
            palette.Selected
                ? PaletteColor(lightTheme ? ThemeTokens.LightSelection : ThemeTokens.DarkSelection)
            : palette.Hovered ? SoftSurfaceColor()
            : Colors.Transparent;
    }

    /// <summary>The in-flight page cross-fade animation, if any.</summary>
    /// <summary>当前正在进行的页面交叉淡入淡出动画（如有）。</summary>
    Storyboard? pageNavigationAnimation;
    /// <summary>The route currently displayed in the page frame.</summary>
    /// <summary>页面框架中当前显示的页面路由。</summary>
    string? displayedPageRoute;
    /// <summary>Whether the page frame has completed its first layout.</summary>
    /// <summary>页面框架是否已完成首次布局。</summary>
    bool pageFrameReady;
    /// <summary>A page body waiting to be navigated until the frame is ready.</summary>
    /// <summary>等待页面框架就绪后再导航的页面正文。</summary>
    StackPanel? pendingPageBody;
    /// <summary>Maps navigation keys to their buttons.</summary>
    /// <summary>导航键到按钮的映射。</summary>
    readonly Dictionary<string, Button> navigationButtons = new();
    /// <summary>Maps navigation keys to their selection indicator borders.</summary>
    /// <summary>导航键到选中指示器边框的映射。</summary>
    readonly Dictionary<string, Border> navigationIndicators = new();
    /// <summary>Maps navigation keys to their animated selection indicators.</summary>
    /// <summary>导航键到动画选中指示器的映射。</summary>
    readonly Dictionary<string, AnimatedNavigationIndicator> animatedNavigationIndicators = new();
    /// <summary>The navigation keys of the currently selected root and page indicators.</summary>
    /// <summary>当前选中的根指示器和页面指示器的导航键。</summary>
    string? selectedRootIndicator,
        selectedPageIndicator;
    /// <summary>Maps group keys to their submenu panels.</summary>
    /// <summary>分组键到子菜单面板的映射。</summary>
    readonly Dictionary<string, StackPanel> navigationSubmenus = new();
    /// <summary>Maps group keys to their animated submenu wrappers.</summary>
    /// <summary>分组键到动画子菜单包装器的映射。</summary>
    readonly Dictionary<string, AnimatedSubmenu> animatedSubmenus = new();
    /// <summary>Groups whose inline submenu is currently open.</summary>
    /// <summary>当前展开了内联子菜单的分组。</summary>
    readonly HashSet<string> expandedGroups = new();
    /// <summary>Backing field for the navigation target group.</summary>
    /// <summary>导航目标分组字段的存储。</summary>
    string expandedNavigationTarget = "home";

    /// <summary>
    /// The group the current page belongs to. Setting it also opens that group, so callers
    /// that jump straight to a page still see its submenu; passing an empty string closes
    /// every group, which is what the previous single-value field did.
    /// 当前页面所属的分组。赋值时同时展开该分组，直接跳转到某页的调用方仍能看到子菜单；
    /// 传入空串会收起全部分组，与原先的单值字段行为一致。
    /// </summary>
    internal string expandedNavigation
    {
        get => expandedNavigationTarget;
        set
        {
            expandedNavigationTarget = value;
            if (value.Length == 0)
                expandedGroups.Clear();
            else
                expandedGroups.Add(value);
        }
    }

    /// <summary>Whether the given group's submenu is open (groups open independently).</summary>
    /// <summary>给定分组的子菜单是否展开（各分组独立展开）。</summary>
    bool IsGroupExpanded(string key) => expandedGroups.Contains(key);

    /// <summary>Sidebar width in the expanded state (px).</summary>
    /// <summary>侧栏展开状态的宽度（px）。</summary>
    const double SidebarExpandedWidth = 204;
    /// <summary>Sidebar width in the collapsed state (px).</summary>
    /// <summary>侧栏折叠状态的宽度（px）。</summary>
    const double SidebarCollapsedWidth = 60;
    /// <summary>Duration of the sidebar collapse/expand animation (ms).</summary>
    /// <summary>侧栏折叠/展开动画的时长（ms）。</summary>
    const double SidebarCollapseAnimationMs = 450;
    /// <summary>Whether the sidebar is currently collapsed.</summary>
    /// <summary>侧栏当前是否处于折叠状态。</summary>
    bool sidebarCollapsed;
    /// <summary>The running sidebar animation timer, if any.</summary>
    /// <summary>正在运行的侧栏动画计时器（如有）。</summary>
    DispatcherTimer? sidebarAnimator;
    /// <summary>Scale factor applied to sidebar widths (from UI font size).</summary>
    /// <summary>应用于侧栏宽度的缩放系数（来自 UI 字体大小）。</summary>
    double sidebarScale = 1;
    /// <summary>The label shown on the profile button.</summary>
    /// <summary>个人资料按钮上显示的标签。</summary>
    string profileButtonLabel = "还未添加账号";
    /// <summary>The flyout submenu currently shown in collapsed mode, if any.</summary>
    /// <summary>折叠模式下当前显示的弹出子菜单（如有）。</summary>
    MenuFlyout? collapsedSubmenu;

    // The sidebar is built only once; page bodies are rebuilt on demand,
    // and the selection state is synced separately by SyncNavigation.
    // 侧栏只构建一次；页面正文按需重建，选中态由 SyncNavigation 单独同步。
    internal void RebuildNavigation()
    {
        CloseCollapsedSubmenu();
        NavigationMenu.Children.Clear();
        navigationButtons.Clear();
        navigationButtonPalettes.Clear();
        navigationIndicators.Clear();
        navigationSubmenus.Clear();
        animatedSubmenus.Clear();
        animatedNavigationIndicators.Clear();
        selectedRootIndicator = selectedPageIndicator = null;
        BuildNavigation();
    }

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
        NavigationMenu.Children.Add(
            NavButton(
                "Instances",
                "\uE7C1",
                "root:instances",
                () =>
                {
                    if (page == "instances" && expandedNavigation == "instances")
                        return;
                    expandedNavigation = "instances";
                    page = "instances";
                    Render();
                }
            )
        );
        foreach (var group in LauncherNavigation.VisibleGroups(store.Config.Settings.DeveloperMode))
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

    /// <summary>
    /// Adds a navigation group (root button + inline submenu + collapsed flyout menu)
    /// to the sidebar. In collapsed mode the group's children are shown in a flyout
    /// anchored to the root button instead of the inline submenu.
    /// 向侧栏添加一个导航分组（根按钮 + 内联子菜单 + 折叠弹出菜单）。
    /// 折叠模式下，分组的子项通过锚定在根按钮上的弹出菜单显示，而非内联子菜单。
    /// </summary>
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
                // 各分组独立展开：打开另一组不会收起已经展开的分组。
                // Groups open independently: expanding another group leaves this one open.
                if (IsGroupExpanded(key))
                    expandedGroups.Remove(key);
                else
                    expandedGroups.Add(key);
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
                    && IsGroupExpanded(key)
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

    /// <summary>
    /// Creates a single navigation button with an indicator bar, icon, label,
    /// and (for group roots) an expand chevron. Registers the button, its palette,
    /// and its animated indicator in the navigation dictionaries.
    /// 创建单个导航按钮，包含指示条、图标、标签，
    /// 以及（对于分组根按钮）展开箭头。将按钮、其调色板和动画指示器
    /// 注册到导航字典中。
    /// </summary>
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
        if (key.StartsWith("root:") && key is not ("root:home" or "root:instances"))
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
            // Logs each sidebar module navigation in DEBUG mode to trace the user's path.
            // DEBUG 模式下记录每次侧栏模块导航，便于追踪用户操作路径。
            RuntimeLog.Debug("导航 · " + title + " (" + key + ")");
            click();
        };
        var navigationKey = key.StartsWith("root:") ? key : "page:" + key;
        var palette = new NavigationButtonPalette();
        navigationButtonPalettes[navigationKey] = palette;
        // Native pointer-state transitions must not swap the selection brush or replay its color.
        // 原生指针状态切换不得替换选中画刷或重放其颜色。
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

    /// <summary>
    /// Synchronizes the visual state of all navigation elements with the current page:
    /// updates the task manager button highlight, submenu expansion, selection indicators,
    /// icon/label colors, and group chevron glyphs.
    /// 将所有导航元素的视觉状态与当前页面同步：
    /// 更新任务管理器按钮高亮、子菜单展开、选中指示器、图标/标签颜色和分组箭头字形。
    /// </summary>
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
            var visible = IsGroupExpanded(key) && !sidebarCollapsed;
            animatedSubmenus[key]
                .SetExpanded(visible, pageFrameReady && systemUi.AnimationsEnabled);
        }
        var activeGroup = page switch
        {
            "home" or "version-settings" or "modpack-export" => "home",
            "instances" => "instances",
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
                chevron.Glyph = IsGroupExpanded(group) ? "\uE70E" : "\uE70D";
    }

    /// <summary>Applies the sidebar scale factor to a base width.</summary>
    /// <summary>对基准宽度应用侧栏缩放系数。</summary>
    double SidebarScaledWidth(double baseWidth) => baseWidth * sidebarScale;
    /// <summary>The unscaled sidebar width for the current collapse state.</summary>
    /// <summary>当前折叠状态下的未缩放侧栏宽度。</summary>
    double SidebarBaseWidth => sidebarCollapsed ? SidebarCollapsedWidth : SidebarExpandedWidth;
    /// <summary>The scaled sidebar width for the current collapse state.</summary>
    /// <summary>当前折叠状态下的缩放后侧栏宽度。</summary>
    double ScaledSidebarBaseWidth => SidebarScaledWidth(SidebarBaseWidth);

    /// <summary>
    /// Sets the first column width of the layout grid and the custom title bar
    /// to the given scaled sidebar width.
    /// 将布局网格和自定义标题栏的首列宽度设置为给定的缩放后侧栏宽度。
    /// </summary>
    void SetSidebarColumnWidth(double scaledWidth)
    {
        if (Sidebar.Parent is Grid layout && layout.ColumnDefinitions.Count > 0)
        {
            layout.ColumnDefinitions[0].Width = new GridLength(scaledWidth);
            CustomTitleBar.ColumnDefinitions[0].Width = new GridLength(scaledWidth);
        }
    }

    /// <summary>Gets the current actual sidebar width from the layout grid.</summary>
    /// <summary>从布局网格获取当前实际侧栏宽度。</summary>
    double CurrentSidebarWidth() =>
        Sidebar.Parent is Grid layout && layout.ColumnDefinitions.Count > 0
            ? layout.ColumnDefinitions[0].Width.Value
            : ScaledSidebarBaseWidth;

    /// <summary>
    /// Toggle button click: flips the sidebar collapse state, persists it to settings,
    /// and runs the collapse/expand animation.
    /// 切换按钮点击：翻转侧栏折叠状态、持久化到设置，并运行折叠/展开动画。
    /// </summary>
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

    /// <summary>
    /// Animates (or immediately applies) the sidebar collapse/expand transition.
    /// When collapsing, text and submenus are hidden immediately; when expanding,
    /// content is revealed partway through the animation to avoid overflow.
    /// 动画（或立即应用）侧栏折叠/展开过渡。
    /// 折叠时立即隐藏文字和子菜单；展开时在动画中途显露内容以避免溢出。
    /// </summary>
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
        // When collapsing, hide text and submenus immediately; when expanding,
        // reveal content partway through to avoid content overflowing into the adjacent page.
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

    /// <summary>Hides the flyout submenu currently shown in collapsed mode, if any.</summary>
    /// <summary>隐藏折叠模式下当前显示的弹出子菜单（如有）。</summary>
    void CloseCollapsedSubmenu()
    {
        var menu = collapsedSubmenu;
        collapsedSubmenu = null;
        menu?.Hide();
    }

    // Syncs the visibility of navigation elements in the collapsed state:
    // hides text labels, expand chevrons, and submenus; icons stay in place, centered.
    // 折叠态下同步导航元素显隐：隐藏文字标签、展开箭头与子菜单，图标保持原位居中。
    void ApplySidebarVisuals(bool collapsed)
    {
        var animate = pageFrameReady && systemUi.AnimationsEnabled;
        foreach (var (key, submenu) in navigationSubmenus)
            animatedSubmenus[key].SetExpanded(!collapsed && IsGroupExpanded(key), animate);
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

    /// <summary>
    /// Adjusts the sidebar toggle button for the collapsed state:
    /// re-centers the icon and swaps its glyph between the two arrow directions.
    /// 调整侧栏切换按钮以适配折叠状态：
    /// 重新居中图标，并在两个箭头方向之间切换其字形。
    /// </summary>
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

    /// <summary>
    /// Adjusts the task manager button for the collapsed state:
    /// hides the label and repositions the count badge onto the icon.
    /// 调整任务管理器按钮以适配折叠状态：
    /// 隐藏标签，并将计数徽章重新定位到图标上。
    /// </summary>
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
            // Collapses into an icon row: the icon is centered, the count badge moves
            // to the top-right of the icon, and all columns/spacing are zeroed to avoid misalignment.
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

    /// <summary>Updates the profile button label and re-syncs its display.</summary>
    /// <summary>更新个人资料按钮标签并重新同步其显示。</summary>
    void ApplyProfileButtonLabel(string label)
    {
        profileButtonLabel = label;
        SyncProfileButtonLabel();
    }

    /// <summary>
    /// Syncs the profile button content: shows a person icon when the sidebar is
    /// collapsed, otherwise shows the account label.
    /// 同步个人资料按钮内容：侧栏折叠时显示人物图标，否则显示账号标签。
    /// </summary>
    void SyncProfileButtonLabel()
    {
        ProfileButton.HorizontalContentAlignment = sidebarCollapsed
            ? HorizontalAlignment.Center
            : HorizontalAlignment.Left;
        ProfileButton.Content = sidebarCollapsed
            ? new FontIcon { Glyph = "\uE77B", FontSize = 16 }
            : profileButtonLabel;
    }

    /// <summary>Profile button click: navigates to the accounts page.</summary>
    /// <summary>个人资料按钮点击：导航到账号页面。</summary>
    void Profile_Click(object sender, RoutedEventArgs e)
    {
        page = "accounts";
        Render();
    }

    /// <summary>Settings button click: navigates to the settings page and expands its group.</summary>
    /// <summary>设置按钮点击：导航到设置页面并展开其分组。</summary>
    void Settings_Click(object sender, RoutedEventArgs e)
    {
        page = "settings";
        expandedNavigation = "settings";
        Render();
    }

    /// <summary>Download button click: navigates to the downloads page.</summary>
    /// <summary>下载按钮点击：导航到下载页面。</summary>
    void Download_Click(object sender, RoutedEventArgs e)
    {
        page = "downloads";
        Render();
    }

    /// <summary>Cancel button click: cancels the current task.</summary>
    /// <summary>取消按钮点击：取消当前任务。</summary>
    void Cancel_Click(object sender, RoutedEventArgs e) => task?.Cancel();

    /// <summary>Entry point for re-rendering the current page (fire-and-forget).</summary>
    /// <summary>重新渲染当前页面的入口（即发即忘）。</summary>
    internal async void Render()
    {
        await RenderAsync();
    }

    /// <summary>
    /// Refreshes imported version metadata from the core service,
    /// logging a warning on failure.
    /// 从核心服务刷新导入的版本元数据，失败时记录警告。
    /// </summary>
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

    // Each render uses a fresh body container so stale async requests
    // cannot attach their results to the new page.
    // 每次渲染使用新的正文容器，旧异步请求不能把结果挂到新页面上。
    async Task RenderAsync(bool preserveDirectoryDrawer = false, string? crashLog = null,
        string? requestedGameVersion = null)
    {
        RuntimeLog.Debug(
            $"Render page={page}; section={kind}; generation={renderVersion + 1}; instance={selected?.Id ?? "none"}"
        );
        // Cancels the search when leaving the page, and uses the generation counter
        // to block results that did not respond to cancellation in time.
        // 离开页面时取消搜索，同时用代次挡住未及时响应取消的结果。
        activePopconfirm?.Hide();
        if (!preserveDirectoryDrawer)
            ClearCommunityFilterDrawer();
        var generation = ++renderVersion;
        ModSelectionFooter.Visibility = Visibility.Collapsed;
        ModSelectionFooter.Content = null;
        CloseMarket(false);
        refreshPluginCards = null;
        pluginNavigation?.Cancel();
        pluginNavigation?.Dispose();
        pluginNavigation = new CancellationTokenSource();
        var pluginToken = pluginNavigation.Token;
        await LeavePluginPageAsync();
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
                case "developer-ui":
                    if (store.Config.Settings.DeveloperMode)
                        DeveloperUiPage();
                    else
                        MorePage();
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
                    await Downloads(requestedGameVersion);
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
                    if (page.StartsWith("plugin:", StringComparison.Ordinal))
                    {
                        var pluginId = page[7..];
                        Header(Market.Store.Installed.FirstOrDefault(p => p.Manifest.Id == pluginId)?.Manifest.Name ?? "Plugin", "");
                        var control = await CreatePluginPageAsync(pluginId, pluginToken, pluginId == CrashAnalysis.WinUIPluginId ? crashLog : null);
                        if (generation == renderVersion)
                            nextBody.Children.Add(control);
                    }
                    else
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
                if (page.StartsWith("plugin:", StringComparison.Ordinal))
                    PageBody.Children.Add(MarketButton("Retry", Render));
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
            QueueTaskbarPreview();
        }
    }

    /// <summary>
    /// Gets the route key for the current page. The version-settings page
    /// includes its section and instance id so switching between them counts
    /// as a route change.
    /// 获取当前页面的路由键。版本设置页面包含其分区和实例 id，
    /// 因此在它们之间切换视为路由变化。
    /// </summary>
    string CurrentPageRoute() =>
        page == "version-settings" ? $"{page}:{kind}:{selected?.Id}" : page;

    /// <summary>Stops the in-flight page transition and resets the viewports.</summary>
    /// <summary>停止正在进行的页面过渡并重置视口。</summary>
    void StopPageTransition()
    {
        var animation = pageNavigationAnimation;
        pageNavigationAnimation = null;
        animation?.Stop();
        PageViewport.Opacity = 1;
        OutgoingPageViewport.Visibility = Visibility.Collapsed;
        OutgoingPageViewport.Content = null;
    }

    /// <summary>
    /// Runs the cross-fade transition between the outgoing page and the new page:
    /// the outgoing page fades out in a separate viewport while the new page fades in.
    /// 运行旧页面与新页面之间的交叉淡入淡出过渡：
    /// 旧页面在独立视口中淡出，同时新页面淡入。
    /// </summary>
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

    /// <summary>
    /// Releases the outgoing page after the transition duration elapses.
    /// An inactive window may stop presenting frames before the storyboard completes,
    /// so a timed fallback guarantees cleanup.
    /// 在过渡时长结束后释放旧页面。
    /// 非活动窗口可能在故事板完成前停止呈现帧，因此定时兜底保证清理。
    /// </summary>
    async Task ReleaseOutgoingPageAsync(Storyboard storyboard, TimeSpan duration)
    {
        // An inactive window may stop presenting frames before the storyboard completes.
        // 非活动窗口可能在故事板完成前停止呈现帧。
        await Task.Delay(duration + TimeSpan.FromMilliseconds(50));
        if (ReferenceEquals(pageNavigationAnimation, storyboard))
            StopPageTransition();
    }

    /// <summary>
    /// Navigates the page frame to the given body, starting a cross-fade transition
    /// when the route changed, and resets the scroll position to the top.
    /// 将页面框架导航到给定正文，路由变化时启动交叉淡入淡出过渡，
    /// 并将滚动位置重置到顶部。
    /// </summary>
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
        // 外层 ScrollViewer 在导航后依然存在，否则会保留列表的偏移量。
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
