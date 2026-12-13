// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：首页仪表盘页面部分，展示实例概览与快捷操作卡片。
//
// Main  window  (partial):  the  home  dashboard  page,  showing  instance 
// overview  and  quick-action  cards.
// ============================================================================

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
    bool homeCustomizeMode;
    DispatcherTimer? homePerformanceTimer;
    ulong perfSysLastIdle,
        perfSysLastKernel,
        perfSysLastUser;
    bool perfSysFirst;

    // 首页性能卡可见时才采样，隐藏或最小化时暂停。
    // Sample the home performance card only while the window is visible and restored or maximized.
    void UpdateHomePerformanceTimer()
    {
        if (homePerformanceTimer == null)
            return;
        var visible = AppWindow.IsVisible
            && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        if (visible && !homePerformanceTimer.IsEnabled)
            homePerformanceTimer.Start();
        else if (!visible && homePerformanceTimer.IsEnabled)
            homePerformanceTimer.Stop();
    }

    void Home() => HomeDashboard();

    // 系统总体 CPU 占用率（%），首调返回负值表示需要下一次采样。
    double GetSystemCpuLoad()
    {
        GetSystemTimes(out var idleNow, out var kernelNow, out var userNow);
        var idle = FileTimeTick(idleNow);
        var kernel = FileTimeTick(kernelNow);
        var user = FileTimeTick(userNow);
        if (perfSysFirst)
        {
            perfSysLastIdle = idle;
            perfSysLastKernel = kernel;
            perfSysLastUser = user;
            perfSysFirst = false;
            return -1;
        }
        var di = idle - perfSysLastIdle;
        var dk = kernel - perfSysLastKernel;
        var du = user - perfSysLastUser;
        var total = dk + du;
        var busy = total > di ? total - di : 0UL;
        perfSysLastIdle = idle;
        perfSysLastKernel = kernel;
        perfSysLastUser = user;
        return total > 0 ? 100.0 * busy / total : 0;
    }

    void HomeCustomize_Click(object sender, RoutedEventArgs e)
    {
        homeCustomizeMode = !homeCustomizeMode;
        Render();
    }

    async Task SaveHomeLayout()
    {
        try
        {
            await store.Save();
        }
        catch (Exception ex)
        {
            await Error(ex);
        }
    }

    // 卡片顺序与尺寸来自配置，编辑布局后保存并重建主页。
    void HomeDashboard()
    {
        Header("主页", "");
        var settings = store.Config.Settings;
        settings.HomeCards ??= [];
        if (settings.HomeCards.Count == 0)
            settings.HomeCards.AddRange([
                new HomeCardPlacement { Id = "account" },
                new HomeCardPlacement { Id = "game" },
            ]);
        var area = new StackPanel
        {
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxWidth = 860,
        };
        if (homeCustomizeMode)
        {
            homeAddCardButton = Action(
                "Add cards",
                (sender, _) => OpenHomeCardDrawer((Button)sender)
            );
            homeAddCardButton.Tag = "home-open-catalog";
            area.Children.Add(homeAddCardButton);
        }
        var dashboard = new Grid
        {
            ColumnSpacing = 12,
            RowSpacing = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        dashboard.ColumnDefinitions.Add(new ColumnDefinition());
        dashboard.ColumnDefinitions.Add(new ColumnDefinition());
        var rowIndex = 0;
        var columnIndex = 0;
        dashboard.AllowDrop = homeCustomizeMode;
        dashboard.DragOver += HomeCard_DragOver;
        dashboard.Drop += async (_, args) => await DropHomeCard(args, dashboard, null);
        var placements = settings.HomeCards.ToArray();
        foreach (var placement in placements)
        {
            var card = BuildHomeCard(placement);
            FrameworkElement item = card;
            card.MinHeight =
                placement.Id == "game"
                    ? 220 + (Math.Clamp(placement.Height, 1, 3) - 1) * 70
                    : 105 + (Math.Clamp(placement.Height, 1, 3) - 1) * 65;
            if (homeCustomizeMode)
            {
                EnableHomeCardDrag(card, placement.Id);
                var tools = new Grid
                {
                    Tag = "home-card-tools",
                    ColumnSpacing = 6,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                foreach (
                    var size in new[]
                    {
                        GridLength.Auto,
                        GridLength.Auto,
                        GridLength.Auto,
                        new GridLength(1, GridUnitType.Star),
                        new GridLength(1, GridUnitType.Star),
                        GridLength.Auto,
                    }
                )
                    tools.ColumnDefinitions.Add(new ColumnDefinition { Width = size });
                var grip = HomeCardDragHandle(placement.Id);
                tools.Children.Add(grip);
                var index = settings.HomeCards.IndexOf(placement);
                var up = HomeCardTool(
                    "\uE74A",
                    "上移",
                    async () =>
                    {
                        if (index > 0)
                        {
                            (settings.HomeCards[index - 1], settings.HomeCards[index]) = (
                                settings.HomeCards[index],
                                settings.HomeCards[index - 1]
                            );
                            await SaveHomeLayout();
                            Render();
                        }
                    }
                );
                up.IsEnabled = index > 0;
                Grid.SetColumn(up, 1);
                tools.Children.Add(up);
                var down = HomeCardTool(
                    "\uE74B",
                    "下移",
                    async () =>
                    {
                        if (index >= 0 && index < settings.HomeCards.Count - 1)
                        {
                            (settings.HomeCards[index + 1], settings.HomeCards[index]) = (
                                settings.HomeCards[index],
                                settings.HomeCards[index + 1]
                            );
                            await SaveHomeLayout();
                            Render();
                        }
                    }
                );
                down.IsEnabled = index < settings.HomeCards.Count - 1;
                Grid.SetColumn(down, 2);
                tools.Children.Add(down);
                var width = new BelowComboBox
                {
                    Header = Ui("Width"),
                    ItemsSource = new[] { Ui("Full width"), Ui("Half width") },
                    SelectedIndex = placement.Width == 1 ? 1 : 0,
                    MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                width.SelectionChanged += async (_, _) =>
                {
                    if (width.SelectedIndex >= 0)
                    {
                        placement.Width = width.SelectedIndex == 1 ? 1 : 2;
                        await SaveHomeLayout();
                        Render();
                    }
                };
                var height = new BelowComboBox
                {
                    Header = Ui("Height"),
                    ItemsSource = new[] { Ui("Compact"), Ui("Standard"), Ui("Spacious") },
                    SelectedIndex = Math.Clamp(placement.Height, 1, 3) - 1,
                    MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                height.SelectionChanged += async (_, _) =>
                {
                    if (height.SelectedIndex >= 0)
                    {
                        placement.Height = height.SelectedIndex + 1;
                        await SaveHomeLayout();
                        Render();
                    }
                };
                Grid.SetColumn(width, 3);
                Grid.SetColumn(height, 4);
                tools.Children.Add(width);
                tools.Children.Add(height);
                tools.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                tools.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
                bool? narrowTools = null;
                tools.SizeChanged += (_, args) =>
                {
                    var narrow = args.NewSize.Width < 420;
                    if (narrowTools == narrow)
                        return;
                    narrowTools = narrow;
                    tools.RowDefinitions[1].Height = narrow ? GridLength.Auto : new GridLength(0);
                    tools.RowSpacing = narrow ? 6 : 0;
                    Grid.SetRow(width, narrow ? 1 : 0);
                    Grid.SetColumn(width, narrow ? 0 : 3);
                    Grid.SetColumnSpan(width, narrow ? 3 : 1);
                    Grid.SetRow(height, narrow ? 1 : 0);
                    Grid.SetColumn(height, narrow ? 3 : 4);
                    Grid.SetColumnSpan(height, narrow ? 3 : 1);
                };
                if (placement.Id != "account")
                {
                    var remove = HomeCardTool(
                        "\uE74D",
                        "移除卡片",
                        async () =>
                        {
                            settings.HomeCards.Remove(placement);
                            await SaveHomeLayout();
                            Render();
                        }
                    );
                    remove.Tag = "home-remove:" + placement.Id;
                    Grid.SetColumn(remove, 5);
                    tools.Children.Add(remove);
                }
                var wrapper = new StackPanel { Spacing = 8, Children = { tools, card } };
                wrapper.AllowDrop = true;
                wrapper.AddHandler(
                    UIElement.DragOverEvent,
                    new DragEventHandler(HomeCard_DragOver),
                    true
                );
                wrapper.AddHandler(
                    UIElement.DropEvent,
                    new DragEventHandler(
                        async (_, args) => await DropHomeCard(args, wrapper, placement.Id)
                    ),
                    true
                );
                item = wrapper;
            }
            // 全宽卡片不能从第二列开始；上一行只占半宽时先换行。
            var fullWidth = placement.Width != 1;
            if (columnIndex == 1 && fullWidth)
            {
                rowIndex++;
                columnIndex = 0;
            }
            while (dashboard.RowDefinitions.Count <= rowIndex)
                dashboard.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(item, rowIndex);
            Grid.SetColumn(item, columnIndex);
            Grid.SetColumnSpan(item, fullWidth ? 2 : 1);
            dashboard.Children.Add(item);
            if (fullWidth || columnIndex == 1)
            {
                rowIndex++;
                columnIndex = 0;
            }
            else
                columnIndex = 1;
        }
        if (columnIndex == 1)
            rowIndex++;
        bool? singleColumn = null;
        dashboard.SizeChanged += (_, args) =>
        {
            var narrow = args.NewSize.Width < 560;
            if (singleColumn == narrow)
                return;
            singleColumn = narrow;
            dashboard.RowDefinitions.Clear();
            var row = 0;
            var column = 0;
            for (var i = 0; i < dashboard.Children.Count; i++)
            {
                var element = (FrameworkElement)dashboard.Children[i];
                var full = narrow || placements[i].Width != 1;
                if (full && column == 1)
                {
                    row++;
                    column = 0;
                }
                while (dashboard.RowDefinitions.Count <= row)
                    dashboard.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(element, row);
                Grid.SetColumn(element, column);
                Grid.SetColumnSpan(element, full ? 2 : 1);
                if (full || column == 1)
                {
                    row++;
                    column = 0;
                }
                else
                    column = 1;
            }
        };
        area.Children.Add(dashboard);
        PageBody.Children.Add(area);
    }

    Button HomeCardTool(string glyph, string label, Func<Task> action)
    {
        var button = new Button
        {
            Content = new FontIcon
            {
                Glyph = glyph,
                FontSize = 13,
            },
            Width = 32,
            Height = 32,
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(0),
            MinWidth = 32,
        };
        ToolTipService.SetToolTip(button, Ui(label));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, Ui(label));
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
                if (button.IsLoaded)
                    button.IsEnabled = true;
            }
        };
        return button;
    }

    // 账号和游戏卡片保留固定职责，其他卡片按保存的 ID 构建。
    Border BuildHomeCard(HomeCardPlacement placement)
    {
        TextBlock Muted(string value, double size = 12)
        {
            var label = Text(value, size);
            label.Foreground = Brush(lightTheme ? "#73786F" : "#AAAAB7");
            return label;
        }
        var stack = new StackPanel { Spacing = 10 };
        if (placement.Id == "account")
        {
            var account = store.Config.Accounts.FirstOrDefault(a =>
                a.Key == store.Config.SelectedAccount
                && MicrosoftAuth.CanUseAccount(store.Config.Accounts, a)
            );
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            row.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
            );
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(AccountAvatar(account, 32));
            var info = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    Muted("当前账号", 11),
                    Text(account?.Name ?? "未选择账号", 14, true),
                    Muted(
                        account?.Type == "microsoft" ? "Microsoft 正版账号"
                            : account?.Type == "yggdrasil" ? "External account"
                            : account?.Type == "offline" ? "离线账号"
                            : "登录正版账号或添加离线身份",
                        11
                    ),
                },
            };
            Grid.SetColumn(info, 1);
            row.Children.Add(info);
            var manage = Action(
                account == null ? "添加账号" : "账号管理",
                (_, _) =>
                {
                    page = "accounts";
                    expandedNavigation = "settings";
                    Render();
                }
            );
            manage.MinWidth = 76;
            Grid.SetColumn(manage, 2);
            row.Children.Add(manage);
            stack.Children.Add(row);
            if (placement.Height >= 2)
                stack.Children.Add(HomeAccountActions(account));
        }
        else if (placement.Id == "game")
        {
            var current = selected;
            stack.Children.Add(Muted("当前游戏版本"));
            var identity = new Grid { ColumnSpacing = 14 };
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            identity.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
            );
            identity.Children.Add(
                current == null
                    ? new FontIcon
                    {
                        Glyph = "\uE7C1",
                        FontSize = 30,
                        Opacity = .55,
                    }
                    : InstanceIcon(current)
            );
            var version = new StackPanel
            {
                Spacing = 5,
                Children =
                {
                    Text(current?.Name ?? "还没有游戏版本", 23, true),
                    Muted(
                        current == null
                            ? "下载 Minecraft，或添加已有的 .minecraft 文件夹。"
                            : $"Minecraft {current.GameVersion}  ·  {LoaderCategory(current.Loader)}",
                        13
                    ),
                },
            };
            Grid.SetColumn(version, 1);
            identity.Children.Add(version);
            stack.Children.Add(identity);
            var footer = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
            footer.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
            );
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var switchVersion = Action("切换版本", async (_, _) => await ChooseInstance());
            switchVersion.Tag = "home-switch-instance";
            switchVersion.IsEnabled = task == null && HomeButtonAvailable(switchVersion);
            var tools = Buttons(switchVersion);
            if (current != null)
                tools.Children.Add(Action("版本设置", async (_, _) => await ConfigureInstance()));
            else
                tools.Children.Add(Action("添加本地游戏", async (_, _) => await ImportLocal()));
            Grid.SetColumnSpan(tools, 2);
            footer.Children.Add(tools);
            var account = store.Config.Accounts.FirstOrDefault(a =>
                a.Key == store.Config.SelectedAccount
                && MicrosoftAuth.CanUseAccount(store.Config.Accounts, a)
            );
            var readiness = new StackPanel
            {
                Spacing = 7,
                VerticalAlignment = VerticalAlignment.Center,
            };
            launchStatusText = Muted(
                current == null ? "从选择版本开始"
                : account == null ? "添加账号后即可启动"
                : "已准备就绪"
            );
            readiness.Children.Add(launchStatusText);
            launchCardProgressRow = new Grid
            {
                ColumnSpacing = 8,
                Visibility = Visibility.Collapsed,
            };
            launchCardProgressRow.ColumnDefinitions.Add(new ColumnDefinition());
            launchCardProgressRow.ColumnDefinitions.Add(
                new ColumnDefinition { Width = GridLength.Auto }
            );
            launchCardProgressRow.ColumnDefinitions.Add(
                new ColumnDefinition { Width = GridLength.Auto }
            );
            launchCardProgress = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                IsIndeterminate = false,
                Foreground = ComboAccentBrush,
                Background = ComboBorderBrush,
                Height = 5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            launchCardPercent = Muted("0%");
            launchCardPercent.MinWidth = 32;
            launchCardCancel = new Button
            {
                Content = new FontIcon { Glyph = "\uE8BB", FontSize = 12 },
                Width = 26,
                Height = 26,
                Padding = new Thickness(0),
            };
            ToolTipService.SetToolTip(launchCardCancel, "取消启动");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(launchCardCancel, "取消启动");
            launchCardCancel.Click += (_, _) =>
            {
                if (selected != null && backgroundWork.TryGetValue(LaunchKey(selected), out var work))
                    work.Cancellation.Cancel();
                else if (launching)
                    task?.Cancel();
            };
            launchCardProgressRow.Children.Add(launchCardProgress);
            Grid.SetColumn(launchCardPercent, 1);
            launchCardProgressRow.Children.Add(launchCardPercent);
            Grid.SetColumn(launchCardCancel, 2);
            launchCardProgressRow.Children.Add(launchCardCancel);
            readiness.Children.Add(launchCardProgressRow);
            Grid.SetRow(readiness, 1);
            footer.Children.Add(readiness);
            var launch = Action(
                current == null ? "下载游戏" : "启动游戏",
                async (_, _) =>
                {
                    if (current == null)
                    {
                        page = "downloads";
                        expandedNavigation = "downloads";
                        Render();
                    }
                    else
                        await Launch(current);
                },
                true
            );
            launch.Tag = "home-launch";
            launch.IsEnabled = task == null && HomeButtonAvailable(launch);
            launch.MinWidth = 172;
            launch.Height = 44;
            launch.Padding = new Thickness(22, 8, 22, 8);
            var stop = new Button
            {
                Content = new FontIcon { Glyph = "\uE71A", FontSize = 14 },
                Width = 48,
                Height = 44,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            launchCardStop = stop;
            ToolTipService.SetToolTip(stop, Ui("Stop running games"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(stop, Ui("Stop running games"));
            stop.Click += (_, _) =>
            {
                var menu = new MenuFlyout();
                foreach (var running in runningGames.Active)
                {
                    var item = new MenuFlyoutItem { Text = running.Label };
                    item.Click += async (_, _) =>
                    {
                        try { runningGames.Stop(running); }
                        catch (Exception ex) { await Error(ex, reportStatus: false); }
                    };
                    menu.Items.Add(item);
                }
                if (menu.Items.Count > 0)
                    menu.ShowAt(stop);
            };
            var launchActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            launchActions.Children.Add(launch);
            launchActions.Children.Add(stop);
            Grid.SetRow(launchActions, 1);
            Grid.SetColumn(launchActions, 1);
            footer.Children.Add(launchActions);
            stack.Children.Add(footer);
            RefreshLaunchCard();
        }
        else if (placement.Id == "performance")
        {
            homePerformanceTimer?.Stop();
            stack.Children.Add(Text("Performance monitor", 18, true));
            perfSysFirst = true;
            var memoryDetails = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
            memoryDetails.ColumnDefinitions.Add(new ColumnDefinition());
            memoryDetails.ColumnDefinitions.Add(new ColumnDefinition());
            memoryDetails.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            memoryDetails.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextBlock MemoryLabel(int row, int column)
            {
                var label = Muted("");
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                Grid.SetRow(label, row);
                Grid.SetColumn(label, column);
                memoryDetails.Children.Add(label);
                return label;
            }
            void SetMemoryLabel(TextBlock label, string value)
            {
                // 首页空闲时，未变化的读数应保持原样。
                // Unchanged readings should remain undisturbed while the home page is idle.
                if (label.Text == value)
                    return;
                label.Text = value;
                ToolTipService.SetToolTip(label, value);
            }
            var totalLabel = MemoryLabel(0, 0);
            var usedLabel = MemoryLabel(1, 0);
            var launcherLabel = MemoryLabel(0, 1);
            var budgetLabel = MemoryLabel(1, 1);
            var cpu = Muted("");
            var memoryBar = new Grid { Height = 5, Background = Brush(lightTheme ? "#E4E3ED" : "#3A3B4B") };
            for (var i = 0; i < 3; i++)
                memoryBar.ColumnDefinitions.Add(new ColumnDefinition());
            var launcherSegment = new Border { Background = Brush(PrimaryColor) };
            var gameSegment = new Border { Background = Brush(PrimaryColor), Opacity = 0.5 };
            Grid.SetColumn(gameSegment, 1);
            memoryBar.Children.Add(launcherSegment);
            memoryBar.Children.Add(gameSegment);
            var cpuBar = new ProgressBar { Maximum = 100, Height = 5, MinHeight = 5, Foreground = Brush(PrimaryColor) };
            stack.Children.Add(memoryDetails);
            stack.Children.Add(memoryBar);
            stack.Children.Add(cpu);
            stack.Children.Add(cpuBar);
            // 内存条的分区宽度取决于启动器和游戏各自的内存占比。
            // The bar widths reflect the launcher and game shares of memory.
            (double Launcher, double Game)? lastShares = null;
            void Update()
            {
                var physical = LauncherPlatform.Current.PhysicalMemory();
                var total = physical?.TotalMb ?? 0;
                var launcher = Environment.WorkingSet / 1048576d;
                var budget = GameMemory.Resolve(store.Config.Settings, physical);
                var unavailable = Ui("Unavailable");
                var totalValue = total > 0 ? $"{total:N0} MiB" : unavailable;
                var usedValue = physical is { TotalMb: > 0 } memory
                    ? $"{Math.Clamp(memory.TotalMb - memory.AvailableMb, 0, total):N0} MiB"
                    : unavailable;
                SetMemoryLabel(totalLabel, $"{Ui("System memory")}: {totalValue}");
                SetMemoryLabel(usedLabel, $"{Ui("Used system memory")}: {usedValue}");
                SetMemoryLabel(launcherLabel, $"{Ui("Launcher memory")}: {launcher:N0} MiB");
                SetMemoryLabel(budgetLabel, $"{Ui("Game memory budget")}: {budget:N0} MiB");

                // 总内存是整条的容量，启动器实际占用与游戏预算依次填充。
                // The full track represents physical memory, with segments for launcher usage and game budget.
                var launcherShare = total > 0 ? Math.Clamp(launcher / total, 0, 1) : 0;
                var gameShare = total > 0 ? Math.Clamp((double)budget / total, 0, 1 - launcherShare) : 0;
                if (lastShares != (launcherShare, gameShare))
                {
                    lastShares = (launcherShare, gameShare);
                    memoryBar.ColumnDefinitions[0].Width = new GridLength(
                        launcherShare,
                        GridUnitType.Star
                    );
                    memoryBar.ColumnDefinitions[1].Width = new GridLength(
                        gameShare,
                        GridUnitType.Star
                    );
                    memoryBar.ColumnDefinitions[2].Width = new GridLength(
                        1 - launcherShare - gameShare,
                        GridUnitType.Star
                    );
                }
                var usage = GetSystemCpuLoad();
                cpuBar.Value = Math.Max(0, usage);
                cpu.Text = usage >= 0
                    ? $"{Ui("CPU usage")}: {usage:N1}%"
                    : $"{Ui("CPU usage")}: {Ui("Unavailable")}";
            }

            Update();
            homePerformanceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            homePerformanceTimer.Tick += (_, _) => Update();
            UpdateHomePerformanceTimer();
        }
        else if (placement.Id == "note")
        {
            stack.Children.Add(Text("笔记", 18, true));
            var note = new TextBox
            {
                Text = store.Config.Settings.HomeNote,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 80,
                PlaceholderText = Ui("Write a note…"),
            };
            note.LostFocus += async (_, _) =>
            {
                store.Config.Settings.HomeNote = note.Text;
                await SaveHomeLayout();
            };
            stack.Children.Add(note);
        }
        else if (placement.Id == "news")
        {
            stack.Children.Add(Text("Minecraft 新闻", 18, true));
            stack.Children.Add(Muted("浏览 Minecraft 官方新闻与更新动态。"));
            stack.Children.Add(
                Buttons(
                    Action(
                        "官方新闻",
                        async (_, _) =>
                            await Windows.System.Launcher.LaunchUriAsync(
                                new Uri("https://www.minecraft.net/en-us/articles")
                            )
                    ),
                    Action(
                        "游戏更新",
                        async (_, _) =>
                            await Windows.System.Launcher.LaunchUriAsync(
                                new Uri("https://www.minecraft.net/en-us/updates")
                            )
                    )
                )
            );
        }
        UIElement content = stack;
        if (placement.Id == "account" && placement.Height >= 2)
        {
            var identity = stack.Children[0];
            var actions = (FrameworkElement)stack.Children[1];
            stack.Children.Clear();
            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }
            );
            layout.Children.Add(identity);
            actions.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(actions, 1);
            layout.Children.Add(actions);
            content = layout;
        }
        var card = Card(content);
        // Balance the action row against the visible card edge, rather than an
        // inner edge with an additional bottom padding below it.
        card.Padding =
            placement.Id == "account" && placement.Height >= 2
                ? new Thickness(18, 18, 18, 0)
                : new Thickness(18);
        return card;
    }

    Task ChooseInstance()
    {
        if (AnyGameLaunching)
            return Task.CompletedTask;
        page = "instances";
        expandedNavigation = "instances";
        instanceFilter = "全部实例";
        instanceQuery = "";
        Render();
        return Task.CompletedTask;
    }

    Task ConfigureInstance()
    {
        page = "version-settings";
        kind = "overview";
        expandedNavigation = "home";
        Render();
        return Task.CompletedTask;
    }

    async Task VersionSettings()
    {
        Header(
            "版本设置",
            selected == null
                ? "请先选择游戏版本。"
                : selected.Name
                    + " · Minecraft "
                    + selected.GameVersion
                    + " · "
                    + LoaderCategory(selected.Loader)
        );
        if (
            kind
            is not (
                "overview"
                or "files"
                or "mod"
                or "resourcepack"
                or "datapack"
                or "shader"
                or "schematics"
            )
        )
            kind = "overview";
        var instance = selected;
        var modded =
            instance != null
            && !string.IsNullOrWhiteSpace(instance.Loader)
            && !instance.Loader.Equals("vanilla", StringComparison.OrdinalIgnoreCase);
        if (kind == "schematics" && !modded)
            kind = "overview";
        var generation = renderVersion;
        var body = PageBody;
        var tabs = new FlowPanel();
        foreach (
            var (value, label) in new[]
            {
                ("overview", "常规"),
                ("files", "存档"),
                ("mod", "Mods"),
                ("resourcepack", "资源包"),
                ("datapack", "数据包"),
                ("shader", "光影包"),
            }
        )
            tabs.Children.Add(
                Action(
                    label,
                    (_, _) =>
                    {
                        kind = value;
                        Render();
                    },
                    kind == value
                )
            );
        PageBody.Children.Add(tabs);

        if (instance == null)
        {
            schematicAvailabilityLoad = Task.CompletedTask;
            PageBody.Children.Add(Text("请先下载或导入游戏版本。"));
            PageBody.Children.Add(Action("导入本地游戏", async (_, _) => await ImportLocal()));
            return;
        }
        var pendingSchematics =
            kind == "schematics"
                ? new ProgressRing
                {
                    IsActive = true,
                    Width = 24,
                    Height = 24,
                }
                : null;
        if (pendingSchematics != null)
            PageBody.Children.Add(pendingSchematics);
        // 先打开页面，Mod 扫描只在后台补充入口，不阻塞存档或 Mod 列表的展示。
        schematicAvailabilityLoad = modded ? DiscoverSchematics() : Task.CompletedTask;
        if (kind == "schematics")
            return;
        if (kind == "files")
        {
            InstanceFiles(instance, true);
            return;
        }
        if (kind != "overview")
        {
            await Manage(kind);
            return;
        }
        InstanceOverview(instance);
        InstanceFiles(instance, false);

        async Task DiscoverSchematics()
        {
            string? directory = null;
            try
            {
                directory = await Task.Run(() => SchematicManager.EnsureDirectory(store, instance));
            }
            catch (Exception ex)
            {
                AddLog(UiFormat("Projector detection failed: {0}", ex.Message));
            }
            if (
                generation != renderVersion
                || selected != instance
                || !ReferenceEquals(body, PageBody)
            )
                return;
            if (directory != null)
            {
                tabs.Children.Add(
                    Action(
                        Ui("Schematics"),
                        (_, _) =>
                        {
                            kind = "schematics";
                            Render();
                        },
                        kind == "schematics"
                    )
                );
                if (pendingSchematics != null)
                {
                    body.Children.Remove(pendingSchematics);
                    Schematics(instance, directory);
                }
                ApplyPersonalization();
            }
            else if (pendingSchematics != null)
            {
                kind = "overview";
                await RenderAsync();
            }
        }
    }
}