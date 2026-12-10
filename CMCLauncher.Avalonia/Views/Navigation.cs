// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：导航菜单部分，构建侧边导航菜单及其分组与视觉元素。
//
// Main  window  (partial):  the  navigation  menu,  building  the  sidebar 
// navigation  menu  and  its  groups  and  visual  elements.
// ============================================================================

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    sealed class NavigationGroupView(Border view, StackPanel content)
    {
        public Border View { get; } = view;
        public StackPanel Content { get; } = content;
        public bool IsExpanded { get; set; }
    }

    sealed class NavigationVisual(
        Button button,
        Border indicator,
        TextBlock label,
        TextBlock icon,
        SolidColorBrush background
    )
    {
        public Button Button { get; } = button;
        public Border Indicator { get; } = indicator;
        public TextBlock Label { get; } = label;
        public TextBlock Icon { get; } = icon;
        public SolidColorBrush Background { get; } = background;
        public ScaleTransform Scale { get; } = new(1, .55);
        public TranslateTransform Offset { get; } = new();
        public bool Selected { get; set; }
        public bool Hovered { get; set; }
    }

    readonly Dictionary<string, Button> navigationButtons = new();
    readonly Dictionary<string, NavigationVisual> navigationVisuals = new();
    readonly Dictionary<string, NavigationGroupView> navigationGroups = new();
    readonly Dictionary<string, string> navigationParents = new();
    readonly Dictionary<
        object,
        (Stopwatch Clock, double Duration, Action<double> Draw, Action Finish)
    > navigationTweens = new();
    readonly DispatcherTimer navigationTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    bool navigationTimerReady;
    readonly HashSet<string> expandedGroups = new();
    string expandedNavigationTarget = "home";

    /// <summary>
    /// 当前页面所属的分组。赋值时同时展开该分组，直接跳转到某页的调用方仍能看到子菜单；
    /// 传入空串会收起全部分组，与原先单值字段的行为一致。
    /// The group the current page belongs to. Setting it also opens that group; an empty
    /// string closes every group, matching the previous single-value field.
    /// </summary>
    string expandedNavigation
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

    /// <summary>分组子菜单是否展开（各分组独立展开）。</summary>
    bool IsGroupExpanded(string key) => expandedGroups.Contains(key);
    string? previousRoot,
        previousPage;

    Button? taskNavigationButton;
    Button sidebarToggle = null!;
    ScrollViewer sidebarScroll = null!;
    MenuFlyout? collapsedNavigationMenu;
    Border? taskCountBadge;
    TextBlock? taskCountText;

    void RefreshTaskNavigation()
    {
        if (taskCountBadge == null || taskCountText == null || taskNavigationButton == null)
            return;
        var count = session.Operations.Count(operation => operation.IsRunning);
        taskCountText.Text = count.ToString();
        taskCountBadge.IsVisible = count > 0;
        taskCountBadge.Background = Accent;
        taskCountText.Foreground = Brushes.White;
        taskNavigationButton.Background = drawer.IsPaneOpen
            ? new SolidColorBrush(
                Color.Parse(
                    Palette(
                        Light ? "LightSelection" : "DarkSelection",
                        Light ? "#DDE8D6" : "#2C3550"
                    )
                )
            )
            : Brushes.Transparent;
        if (taskNavigationButton.Background is SolidColorBrush selection)
            selection.Opacity = SelectionOpacity;
    }

    void ApplyNavigationMetrics()
    {
        var settings = session.Store.Config.Settings;
        var menuScale = settings.UiMenuScale;
        var fontScale = settings.UiFontSize / 14;
        var factor = Math.Max(menuScale, fontScale);
        var collapsed = settings.SidebarCollapsed;
        if (scaling.Child is Grid shell)
            shell.ColumnDefinitions[0].Width = new GridLength((collapsed ? 60 : 204) * factor);
        sidebarToggle.IsVisible = settings.ShowSidebarToggle;
        sidebarToggle.Height = 32 * factor;
        sidebarToggle.HorizontalContentAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        sidebarToggle.Padding = new Thickness(collapsed ? 0 : 23 * menuScale, 2);
        if (sidebarToggle.Content is TextBlock toggleIcon)
            {
            toggleIcon.Foreground = Foreground;
            toggleIcon.Text = collapsed ? "\uE76C" : "\uE700";
        }
        sidebarScroll.HorizontalScrollBarVisibility = collapsed
            ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        foreach (var (key, visual) in navigationVisuals)
        {
            var child = !key.StartsWith("root:");
            var iconOnly = collapsed && !child;
            visual.Button.Height = (child ? 28 : 32) * factor;
            visual.Button.MinHeight = (child ? 27 : 30) * factor;
            visual.Button.Padding = child
                ? new Thickness(11 * menuScale, 2 * menuScale, 8 * menuScale, 2 * menuScale)
                : new Thickness(iconOnly ? 0 : 10 * menuScale, 3 * menuScale, iconOnly ? 0 : 8 * menuScale, 3 * menuScale);
            visual.Label.FontSize = 14 * fontScale;
            visual.Icon.FontSize = (child ? 15 : 18) * fontScale;
            if (!child && visual.Button.Content is Grid row)
            {
                row.ColumnSpacing = iconOnly ? 0 : 9;
                row.ColumnDefinitions[0].Width = new GridLength(iconOnly ? 0 : 4);
                row.ColumnDefinitions[1].Width = iconOnly ? GridLength.Star : new GridLength(18);
                row.ColumnDefinitions[2].Width = iconOnly ? new GridLength(0) : GridLength.Star;
                row.ColumnDefinitions[3].Width = new GridLength(iconOnly ? 0 : 14);
                visual.Indicator.IsVisible = visual.Label.IsVisible = !iconOnly;
                if (row.Children.LastOrDefault() is TextBlock { Tag: "chevron" } chevron)
                    chevron.IsVisible = !iconOnly;
            }
        }
        if (taskNavigationButton is { Content: Grid taskRow } tasks)
        {
            tasks.Padding = new Thickness(collapsed ? 0 : 10, 8);
            taskRow.ColumnSpacing = collapsed ? 0 : 10;
            taskRow.ColumnDefinitions[0].Width = collapsed ? GridLength.Star : new GridLength(16);
            taskRow.ColumnDefinitions[1].Width = collapsed ? new GridLength(0) : GridLength.Star;
            taskRow.ColumnDefinitions[2].Width = collapsed ? new GridLength(0) : GridLength.Auto;
            taskRow.Children.OfType<TextBlock>().Single(text => text.Tag == null).IsVisible = !collapsed;
            Grid.SetColumn(taskCountBadge!, collapsed ? 0 : 2);
            taskCountBadge!.HorizontalAlignment = collapsed ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
            taskCountBadge.VerticalAlignment = collapsed ? VerticalAlignment.Top : VerticalAlignment.Center;
            taskCountBadge.Margin = collapsed ? new Thickness(0, -8, 0, 0) : new Thickness(0);
        }
        RefreshTaskNavigation();
    }

    Control NavigationLayout()
    {
        var layout = new DockPanel();
        var tasks = Btn("Tasks", () => Navigate("tasks"));
        tasks.Name = "TaskDrawerButton";
        tasks.HorizontalAlignment = HorizontalAlignment.Stretch;
        tasks.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        tasks.MinWidth = 0;
        tasks.Padding = new Thickness(10, 8);
        tasks.CornerRadius = new CornerRadius(5);
        tasks.Margin = new Thickness(5, 14, 5, 0);
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("16,*,Auto"),
            ColumnSpacing = 10,
        };
        var taskIcon = IconGlyph("\uE9D9", 16);
        taskIcon.Tag = "task-icon";
        row.Children.Add(taskIcon);
        var label = T("任务", 14);
        label.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        taskCountText = T("", 12, true);
        taskCountText.HorizontalAlignment = HorizontalAlignment.Center;
        taskCountText.VerticalAlignment = VerticalAlignment.Center;
        taskCountBadge = new Border
        {
            Child = taskCountText,
            MinWidth = 22,
            Height = 22,
            Padding = new Thickness(5, 0),
            CornerRadius = new CornerRadius(11),
            IsVisible = false,
        };
        Grid.SetColumn(taskCountBadge, 2);
        row.Children.Add(taskCountBadge);
        taskNavigationButton = tasks;
        session.Operations.CollectionChanged += (_, e) =>
        {
            if (e.OldItems != null)
                foreach (ViewModels.OperationState item in e.OldItems)
                    item.PropertyChanged -= OperationChanged;
            if (e.NewItems != null)
                foreach (ViewModels.OperationState item in e.NewItems)
                    item.PropertyChanged += OperationChanged;
            RefreshTaskNavigation();
        };
        void OperationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ViewModels.OperationState.IsRunning))
                RefreshTaskNavigation();
        }
        drawer.PropertyChanged += (_, e) =>
        {
            if (e.Property == SplitView.IsPaneOpenProperty)
                RefreshTaskNavigation();
        };
        tasks.Content = row;
        DockPanel.SetDock(tasks, Dock.Bottom);
        layout.Children.Add(tasks);
        sidebarToggle = Btn("", async () =>
        {
            var settings = session.Store.Config.Settings;
            settings.SidebarCollapsed = !settings.SidebarCollapsed;
            collapsedNavigationMenu?.Hide();
            ApplyNavigationMetrics();
            SyncNavigation(false);
            await session.Save();
        });
        sidebarToggle.Content = IconGlyph("\uE700", 16);
        sidebarToggle.HorizontalAlignment = HorizontalAlignment.Stretch;
        sidebarToggle.Background = Brushes.Transparent;
        sidebarToggle.BorderThickness = new Thickness(0);
        sidebarToggle.MinWidth = 0;
        sidebarToggle.MinHeight = 0;
        sidebarToggle.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(sidebarToggle, Dock.Top);
        layout.Children.Add(sidebarToggle);
        sidebarScroll = new ScrollViewer
        {
            Content = navigation,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        layout.Children.Add(sidebarScroll);
        return layout;
    }

    void BuildNavigation()
    {
        collapsedNavigationMenu?.Hide();
        global::Avalonia.Automation.AutomationProperties.SetName(sidebarToggle, Ui("Toggle sidebar"));
        ToolTip.SetTip(sidebarToggle, Ui("Toggle sidebar"));
        navigationTimer.Stop();
        navigationTweens.Clear();
        navigation.Children.Clear();
        navigationButtons.Clear();
        navigationVisuals.Clear();
        navigationGroups.Clear();
        navigationParents.Clear();
        navigation.Children.Add(
            NavigationButton(
                "主页",
                "\uE80F",
                "root:home",
                () =>
                {
                    if (route == "home" && expandedNavigation == "home")
                        return Task.CompletedTask;
                    expandedNavigation = "home";
                    return Navigate("home");
                }
            )
        );
        navigation.Children.Add(
            NavigationButton(
                "Instances",
                "\uE7C1",
                "root:instances",
                () =>
                {
                    if (route == "instances" && expandedNavigation == "instances")
                        return Task.CompletedTask;
                    expandedNavigation = "instances";
                    return Navigate("instances");
                }
            )
        );
        foreach (var group in LauncherNavigation.VisibleGroups(session.Store.Config.Settings.DeveloperMode))
        {
            Button root = null!;
            root = NavigationButton(
                group.Title,
                group.Glyph,
                "root:" + group.Key,
                () =>
                {
                    if (session.Store.Config.Settings.SidebarCollapsed)
                    {
                        ShowCollapsedNavigationMenu(root, group);
                        return Task.CompletedTask;
                    }
                    // 各分组独立展开：打开另一组不会收起已经展开的分组。
                    // Groups open independently: expanding another group leaves this one open.
                    if (IsGroupExpanded(group.Key))
                        expandedGroups.Remove(group.Key);
                    else
                        expandedGroups.Add(group.Key);
                    SyncNavigation();
                    return Task.CompletedTask;
                }
            );
            navigation.Children.Add(root);
            var children = new StackPanel { Spacing = 2, Margin = new Thickness(12, 1, 0, 5) };
            foreach (var entry in group.Entries)
            {
                if (entry.AvaloniaRoute == "mod")
                {
                    var heading = T("Community resources", 11, true);
                    heading.Margin = new Thickness(11, 10, 0, 4);
                    heading.Foreground = new SolidColorBrush(
                        Color.Parse(
                            Palette(
                                Light
                                    ? "LightCommunityResourcesHeading"
                                    : "DarkCommunityResourcesHeading",
                                Light ? "#4C8150" : "#A5C995"
                            )
                        )
                    );
                    children.Children.Add(heading);
                }
                navigationParents[entry.AvaloniaRoute] = group.Key;
                children.Children.Add(
                    NavigationButton(
                        entry.Title,
                        entry.Glyph,
                        entry.AvaloniaRoute,
                        () =>
                            route == entry.AvaloniaRoute && IsGroupExpanded(group.Key)
                                ? Task.CompletedTask
                                : Navigate(entry.AvaloniaRoute),
                        true
                    )
                );
            }
            var viewport = new Border
            {
                Child = children,
                Height = 0,
                Opacity = 0,
                IsVisible = false,
                ClipToBounds = true,
            };
            navigationGroups[group.Key] = new(viewport, children);
            navigation.Children.Add(viewport);
        }
        if (
            sidebar.Child is DockPanel layout
            && layout.Children[0] is Button { Content: Grid taskRow }
        )
            taskRow.Children.OfType<TextBlock>().Single(text => text.Tag == null).Text = Ui("任务");
        previousRoot = previousPage = null;
        ApplyNavigationMetrics();
        SyncNavigation(false, true);
    }

    void ShowCollapsedNavigationMenu(Button anchor, NavigationGroup group)
    {
        collapsedNavigationMenu?.Hide();
        var menu = new MenuFlyout { Placement = PlacementMode.Right };
        if (this.TryFindResource(typeof(MenuFlyoutPresenter), out var resource)
            && resource is ControlTheme theme)
        {
            menu.FlyoutPresenterTheme = new ControlTheme(typeof(MenuFlyoutPresenter))
            {
                BasedOn = theme,
                Setters = { new Setter(TemplatedControl.BackgroundProperty,
                    new SolidColorBrush(sidebarBrush.Color, .85)) },
            };
        }
        foreach (var entry in group.Entries)
        {
            if (entry.AvaloniaRoute == "mod")
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(new MenuItem { Header = Ui("Community resources"), IsEnabled = false });
            }
            var item = new MenuItem { Header = Ui(entry.Title), Icon = IconGlyph(entry.Glyph, 15) };
            item.Click += async (_, _) =>
            {
                try { await Navigate(entry.AvaloniaRoute); }
                catch (Exception ex) { await Error(ex); }
            };
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(collapsedNavigationMenu, menu))
                collapsedNavigationMenu = null;
        };
        collapsedNavigationMenu = menu;
        menu.ShowAt(anchor);
    }

    global::Avalonia.Controls.Shapes.Path NavigationIcon(string path) =>
    new()
    {
        Data = PathGeometry.Parse(path),
        Width = 18,
        Height = 18,
        Stretch = Stretch.Uniform,
        Stroke = Foreground,
        StrokeThickness = 1.5,
        StrokeJoin = PenLineJoin.Round,
        StrokeLineCap = PenLineCap.Round,
        UseLayoutRounding = true,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    Button NavigationButton(
        string title,
        string glyph,
        string key,
        Func<Task> action,
        bool child = false
    )
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("4,18,*,14"),
            ColumnSpacing = 9,
            MinHeight = 22,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var indicator = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
            IsHitTestVisible = false,
            RenderTransformOrigin = RelativePoint.Center,
        };
        row.Children.Add(indicator);
        var icon = IconGlyph(glyph, child ? 15 : 18);
        Grid.SetColumn(icon, 1);
        row.Children.Add(icon);
        var label = T(title, 14);

        label.VerticalAlignment = VerticalAlignment.Center;
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(label, 2);
        row.Children.Add(label);
        if (key.StartsWith("root:") && key is not ("root:home" or "root:instances"))
        {
            var chevron = IconGlyph("\uE70D", 10);
            chevron.Tag = "chevron";
            Grid.SetColumn(chevron, 3);
            row.Children.Add(chevron);
        }
        var brush = new SolidColorBrush(Colors.Transparent);
        var button = new Button
        {
            Content = row,
            Tag = key,
            Background = brush,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = child ? new Thickness(11, 2, 8, 2) : new Thickness(10, 3, 8, 3),
            MinHeight = child ? 27 : 30,
            Height = child ? 28 : 32,
        };
        // A stable brush prevents the native hover/pressed template from flashing a stale selection.
        foreach (var state in new[] { ":pointerover", ":pressed" })
            button.Styles.Add(
                new Style(s =>
                    s.OfType<Button>().Class(state).Template().OfType<ContentPresenter>()
                )
                {
                    Setters = { new Setter(ContentPresenter.BackgroundProperty, brush) },
                }
            );
        var visual = new NavigationVisual(button, indicator, label, icon, brush);
        indicator.RenderTransform = new TransformGroup
        {
            Children = { visual.Scale, visual.Offset },
        };
        button.PointerEntered += (_, _) =>
        {
            visual.Hovered = true;
            PaintNavigation(visual);
        };
        button.PointerExited += (_, _) =>
        {
            visual.Hovered = false;
            PaintNavigation(visual);
        };
        button.Click += async (_, _) =>
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                await Error(ex);
            }
        };
        global::Avalonia.Automation.AutomationProperties.SetName(button, Ui(title));
        navigationButtons[key] = button;
        navigationVisuals[key] = visual;
        return button;
    }

    void PaintNavigation(NavigationVisual visual)
    {
        visual.Background.Color =
            visual.Selected
                ? Color.Parse(
                    Palette(
                        Light ? "LightSelection" : "DarkSelection",
                        Light ? "#E2E3E9" : "#2D2D32"
                    )
                )
            : visual.Hovered
                ? Color.Parse(
                    Palette(Light ? "LightSurface" : "DarkSurface", Light ? "#EDEDF2" : "#25252B")
                )
            : Colors.Transparent;
        visual.Background.Opacity = visual.Selected ? SelectionOpacity : 1;
        visual.Indicator.Background = Accent;
        var selectedText = new SolidColorBrush(
            Color.Parse(
                Palette(Light ? "DarkAccentText" : "LightAccentText", Light ? "#30592B" : "#91A9F0")
            )
        );
        visual.Label.Foreground = visual.Selected
            ? selectedText
            : new SolidColorBrush(
                Color.Parse(
                    Palette(
                        Light ? "LightTextCaption" : "DarkTextCaption",
                        Light ? "#41424D" : "#E5E5EE"
                    )
                )
            );
        visual.Icon.Foreground = visual.Selected
            ? selectedText
            : new SolidColorBrush(
                Color.Parse(
                    Palette(Light ? "LightTextSub" : "DarkTextSub", Light ? "#4A4B58" : "#D1D1DC")
                )
            );
    }

    void TweenNavigation(object key, double milliseconds, Action<double> draw, Action finish)
    {
        navigationTweens[key] = (Stopwatch.StartNew(), milliseconds, draw, finish);
        if (!navigationTimerReady)
        {
            navigationTimerReady = true;
            navigationTimer.Tick += (_, _) =>
            {
                foreach (var (target, tween) in navigationTweens.ToArray())
                {
                    var t = Math.Clamp(
                        tween.Clock.Elapsed.TotalMilliseconds / tween.Duration,
                        0,
                        1
                    );
                    tween.Draw(1 - Math.Pow(1 - t, 3));
                    if (t >= 1)
                    {
                        navigationTweens.Remove(target);
                        tween.Finish();
                    }
                }
                if (navigationTweens.Count == 0)
                    navigationTimer.Stop();
            };
            Closed += (_, _) =>
            {
                navigationTimer.Stop();
                navigationTweens.Clear();
            };
        }
        navigationTimer.Start();
    }

    void SetGroupExpanded(NavigationGroupView group, bool expanded, bool animate)
    {
        if (group.IsExpanded == expanded)
            return;
        group.IsExpanded = expanded;
        var view = group.View;
        var start = view.IsVisible ? view.Bounds.Height : 0;
        var opacity = view.Opacity;
        navigationTweens.Remove(view);
        view.IsVisible = group.Content.IsVisible = true;
        view.IsHitTestVisible = expanded;
        group.Content.Measure(
            new Size(Math.Max(1, sidebar.Bounds.Width - 20), double.PositiveInfinity)
        );
        var target = expanded ? group.Content.DesiredSize.Height : 0;
        void Finish()
        {
            view.Height = expanded ? double.NaN : 0;
            view.Opacity = expanded ? 1 : 0;
            view.IsVisible = group.Content.IsVisible = expanded;
        }
        if (!animate)
        {
            Finish();
            return;
        }
        view.Height = start;
        TweenNavigation(
            view,
            DesktopMotion.NavigationSubmenu,
            t =>
            {
                view.Height = start + (target - start) * t;
                view.Opacity = opacity + ((expanded ? 1 : 0) - opacity) * t;
            },
            Finish
        );
    }

    void SyncNavigation(bool animate = true, bool expandForRoute = false)
    {
        var selected = route is "frpc" or "pfp" or "terracotta" or "datapack-generator" or "command-generator" or "banner-designer" or "instance-transfer" or "seed-map" ? "toolbox" : route;
        var group = selected switch
        {
            "home" or "instance-settings" or "modpack-export" => "home",
            "instances" => "instances",
            _ => navigationParents.GetValueOrDefault(selected, selected == "logs" ? "" : "more"),
        };
        if (expandForRoute && navigationGroups.ContainsKey(group))
            expandedNavigation = group;
        foreach (var (key, submenu) in navigationGroups)
            SetGroupExpanded(submenu, !session.Store.Config.Settings.SidebarCollapsed && IsGroupExpanded(key), animate && IsLoaded);
        var rootKey = "root:" + group;
        var keys = navigationButtons.Keys.ToList();
        foreach (var (key, visual) in navigationVisuals)
        {
            var active = route != "logs" && (key == rootKey || key == selected);
            if (visual.Selected != active)
            {
                var previous = key.StartsWith("root:") ? previousRoot : previousPage;
                var offset =
                    previous != null && keys.Contains(previous)
                        ? Math.Sign(keys.IndexOf(previous) - keys.IndexOf(key)) * 8
                        : 0;
                var opacity = visual.Indicator.Opacity;
                var scale = visual.Scale.ScaleY;
                if (active && opacity < .01)
                    visual.Offset.Y = offset;
                var y = visual.Offset.Y;
                visual.Selected = active;
                navigationTweens.Remove(visual.Indicator);
                void Finish()
                {
                    visual.Indicator.Opacity = active ? 1 : 0;
                    visual.Scale.ScaleY = active ? 1 : .55;
                    visual.Offset.Y = 0;
                }
                if (animate && IsLoaded)
                    TweenNavigation(
                        visual.Indicator,
                        DesktopMotion.NavigationIndicator,
                        t =>
                        {
                            visual.Indicator.Opacity = opacity + ((active ? 1 : 0) - opacity) * t;
                            visual.Scale.ScaleY = scale + ((active ? 1 : .55) - scale) * t;
                            visual.Offset.Y = y * (1 - t);
                        },
                        Finish
                    );
                else
                    Finish();
            }
            PaintNavigation(visual);
            if (
                visual.Button.Content is Grid row
                && row
                    .Children.OfType<TextBlock>()
                    .LastOrDefault(p => p.Tag?.ToString() == "chevron")
                    is { } chevron
            )
                chevron.Text = IsGroupExpanded(key.Replace("root:", "")) ? "\uE70E" : "\uE70D";
        }
        previousRoot = route == "logs" ? null : rootKey;
        previousPage = route == "logs" ? null : selected;
    }
}