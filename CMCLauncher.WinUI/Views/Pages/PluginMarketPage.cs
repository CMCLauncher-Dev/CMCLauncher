// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：插件市场页面部分，用于浏览与安装插件。
//
// Main  window  (partial):  the  plugin  market  page,  for  browsing  and
// installing  plugins.
// ============================================================================

using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using CMCLauncher.Plugin;
using CMCLauncher.Plugins;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    private PluginMarket<Microsoft.UI.Xaml.Controls.Control>? pluginMarket;
    private PluginRuntime<Microsoft.UI.Xaml.Controls.Control>.PageLease? pluginPage;
    private CancellationTokenSource? pluginNavigation;
    private Grid? marketLayer;
    private Button? marketAnchor;
    private StackPanel? marketItems;
    private double marketOffset;
    private ScrollViewer? marketScroll;
    private ComboBox? marketCategory;
    private bool MarketChinese => MarketLocale?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true;
    // 安全提示固定在筛选区，滚动列表时仍可见。安装确认框复用相同样式。
    // Keep the warning above the scrolling list and reuse its styling in installation prompts.
    private TextBlock SafetyText()
    {
        var warning = Text(PluginSafety, 14, true);
        warning.Foreground = new SolidColorBrush(lightTheme
            ? Windows.UI.Color.FromArgb(255, 196, 30, 40)
            : Windows.UI.Color.FromArgb(255, 255, 107, 107));
        warning.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
        return warning;
    }

    // 网页只能请求安装。由启动器显示解析出的版本和来源，并等待用户确认。
    // A website can only request installation. Show the resolved version and source and wait for confirmation.
    private async Task InstallPluginLinkAsync(string id)
    {
        var zh = MarketChinese;
        if (Market.Operation != null)
        {
            Report(zh ? "插件市场正忙，请稍后重试。" : "Plugin market is busy. Try again shortly.");
            return;
        }
        Report((zh ? "正在查找插件 " : "Looking up plugin ") + id);
        await RunMarketCoreAsync(async token =>
        {
            var (detail, release) = await Market.ResolveInstallLinkAsync(id, zh, token);
            var badge = PluginLabel(detail.IsOfficial, detail.Author);
            var message = $"{detail.NameFor(MarketLocale)} ({id})\n{release.Version} · {release.Channel} · {badge}\n{PluginRegistry.OfficialIndex.Host}\n{PluginSafety}";
            if (!await ConfirmPluginAsync(zh ? "安装或更新插件" : "Install or update plugin", message, token))
                return;
            await InstallFromMarketAsync(detail, release, token);
            Report((zh ? "已安装 " : "Installed ") + id);
        });
        if (Market.Status is { Length: > 0 } status)
            Report(status);
    }

    private string PluginLabel(bool official, string author) =>
        (official ? (MarketChinese ? "官方插件" : "Official Plugin")
                  : (MarketChinese ? "社区插件" : "Community Plugin")) + " · " + author;

    private string PluginSafety => !MarketChinese
        ? "Even the official repository cannot guarantee plugin safety. Only run plugins you trust. Plugins run with the launcher's permissions."
        : "官方仓库也不保证插件安全，请仅运行可信的插件。插件拥有与启动器相同的权限。";

    private string? MarketLocale => store.Config.Settings.LauncherLanguage;
    private TextBlock? marketStatus;
    private Button? marketCancel;
    private TextBox? marketSearchBox;
    private RadioButton[]? marketTabs;
    private Action? refreshPluginCards;

    private PluginMarket<Microsoft.UI.Xaml.Controls.Control> Market => pluginMarket ??= new(
        new PluginStore(store.Root, LauncherUpdates.CreateClient(store.Config.Settings), PluginEnvironment.Current("winui"), programDirectory: Program.UserDirectory, diagnostic: RuntimeLog.Debug),
        plugin => new PluginHostContext(plugin, Market.Store,
            () => store.Config.Settings.LauncherLanguage ?? "en_us",
            () => lightTheme ? "light" : "dark", ReturnToToolbox, Report, ConfirmPluginAsync,
            () => DispatcherQueue.HasThreadAccess, action => DispatcherQueue.TryEnqueue(() => action()),
            CopyPluginTextAsync, PickPluginFileAsync, store, PickPluginSaveFileAsync));

    // 复用桌面启动器的 Unicode 剪贴板。 Reuses the desktop launcher's Unicode clipboard.
    private Task CopyPluginTextAsync(string text)
    {
        if (!DesktopClipboard.TrySetText(WinRT.Interop.WindowNative.GetWindowHandle(this), text, out var error))
            throw new IOException(error ?? "Could not write to the system clipboard.");
        return Task.CompletedTask;
    }

    // 把文件选择器关联到启动器窗口。 Owns the system file picker with the launcher window.
    private async Task<string?> PickPluginFileAsync()
    {
        var picker = new DesktopFileOpenPicker();
        DesktopPicker.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private Task<string?> PickPluginSaveFileAsync(string suggestedFileName, string extension)
    {
        var picker = new DesktopFileSavePicker { SuggestedFileName = suggestedFileName };
        picker.FileTypeChoices.Add(extension, [extension]);
        DesktopPicker.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return Task.FromResult(picker.PickSavePath());
    }

    private async ValueTask<bool> ConfirmPluginAsync(string title, string message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var dialog = new ContentDialog
        {
            XamlRoot = PageSurface.XamlRoot,
            RequestedTheme = lightTheme ? ElementTheme.Light : ElementTheme.Dark,
            Title = title,
            Content = message.EndsWith(PluginSafety, StringComparison.Ordinal)
                ? new StackPanel { Spacing = 10, Children = { Text(message[..^PluginSafety.Length].TrimEnd()), SafetyText() } }
                : message,
            PrimaryButtonText = Ui("Continue"),
            CloseButtonText = Ui("Cancel"),
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private Button MarketButton(string text, Action action) => Action(text, (_, _) => action(), independent: true);

    private void OpenPluginRoute(string id)
    {
        page = "plugin:" + id;
        Render();
    }

    private void ReturnToToolbox()
    {
        page = "toolbox";
        Render();
    }

    private Button CreateMarketButton()
    {
        var button = MarketButton("Market", () => ToggleMarket());
        var icon = new FontIcon
        {
            Glyph = "\uE7B8",
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var text = Text("Market");
        text.TextWrapping = TextWrapping.NoWrap;
        text.VerticalAlignment = VerticalAlignment.Center;
        var label = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label.Children.Add(icon);
        label.Children.Add(text);
        button.Content = label;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.VerticalAlignment = VerticalAlignment.Stretch;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, Ui("Market"));
        button.Tag = "plugin-market-toggle";
        marketAnchor = button;
        return button;
    }

    private void CloseMarket(bool restoreFocus)
    {
        if (marketLayer is null)
            return;
        if (marketSearchBox is { } search)
            Market.Query = search.Text ?? "";
        if (marketTabs is { } tabs)
        {
            var selected = Array.FindIndex(tabs, tab => tab.IsChecked == true);
            if (selected >= 0)
                Market.Tab = selected;
        }
        marketSearchBox = null;
        marketTabs = null;
        marketOffset = marketScroll?.VerticalOffset ?? 0;
        var old = marketLayer;
        if (restoreFocus && old.Children.LastOrDefault() is Border panel)
        {
            old.IsHitTestVisible = false;
            AnimateMarketPanel(panel, opening: false);
            _ = RemoveMarketLayerAsync(old);
        }
        else
            TaskDrawerContent.Children.Remove(old);
        marketLayer = null;
        SetMarketCaption();
        marketItems = null;
        marketStatus = null;
        marketCancel = null;
        marketScroll = null;
        marketCategory = null;
        if (restoreFocus)
            marketAnchor?.Focus(FocusState.Programmatic);
    }

    private static void AnimateMarketPanel(Border panel, bool opening)
    {
        var transform = new TranslateTransform();
        panel.RenderTransform = transform;
        var animation = new DoubleAnimation
        {
            From = opening ? 28 : 0, To = opening ? 0 : 28,
            Duration = new Duration(TimeSpan.FromMilliseconds(150)),
            EnableDependentAnimation = true, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, transform);
        Storyboard.SetTargetProperty(animation, "X");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    private async Task RemoveMarketLayerAsync(Grid layer)
    {
        await Task.Delay(150);
        TaskDrawerContent.Children.Remove(layer);
    }

    private Brush? normalCaptionBackground;

    private void SetMarketCaption()
    {
        var panel = marketLayer?.Children.LastOrDefault() as Border;
        CustomTitleBar.Background = panel?.Background ?? normalCaptionBackground;
        TitleBrandBackground.Visibility = panel is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ToggleMarket(bool loadCatalog = true)
    {
        if (marketLayer is not null)
        {
            CloseMarket(true);
            return;
        }

        var overlay = new Grid();
        var outside = new Border { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(153, 0, 0, 0)) };
        outside.PointerPressed += (_, e) => { e.Handled = true; CloseMarket(true); };
        overlay.Children.Add(outside);
        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition());
        var top = new StackPanel { Spacing = 12 };
        var heading = new Grid { ColumnSpacing = 8 };
        heading.ColumnDefinitions.Add(new ColumnDefinition());
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.Children.Add(Text("Market", 18, true));
        var refresh = MarketButton("Refresh", () => RunMarketAsync(token => Market.RefreshAsync(token)));
        Grid.SetColumn(refresh, 1);
        heading.Children.Add(refresh);
        var close = MarketButton("Close", () => CloseMarket(true));
        Grid.SetColumn(close, 2);
        heading.Children.Add(close);
        top.Children.Add(heading);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var labels = new[] { "Plugin market", "Installed", "Updates" };
        var tabButtons = new RadioButton[labels.Length];
        for (var index = 0; index < labels.Length; index++)
        {
            var selectedTab = index;
            var tab = new RadioButton { Content = Ui(labels[index]), GroupName = "PluginMarket",
                IsChecked = index == Market.Tab, Tag = $"plugin-tab:{index}" };
            tab.Checked += (_, _) => { Market.Tab = selectedTab; Market.Selected = null; DrawMarket(); };
            tabButtons[index] = tab;
            tabs.Children.Add(tab);
        }
        marketTabs = tabButtons;
        top.Children.Add(tabs);
        var filters = new Grid { ColumnSpacing = 8 };
        filters.ColumnDefinitions.Add(new ColumnDefinition());
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var channels = new[] { "stable", "beta", "alpha", "all" };
        var channel = new ComboBox { ItemsSource = new[] { "Stable", "Beta", "Alpha", "All" }.Select(Ui).ToArray(),
            SelectedIndex = Array.IndexOf(channels, Market.Channel) };
        channel.SelectionChanged += (_, _) => { Market.Channel = channels[Math.Max(0, channel.SelectedIndex)]; DrawMarket(); };
        Grid.SetColumn(channel, 1);
        filters.Children.Add(channel);
        var search = new TextBox { Text = Market.Query, PlaceholderText = Ui("Search plugins") };
        search.Tag = "plugin-market-search";
        marketSearchBox = search;
        search.TextChanged += (_, _) =>
        {
            if (ReferenceEquals(search, marketSearchBox))
            {
                Market.Query = search.Text ?? "";
                DrawMarket();
            }
        };
        filters.Children.Add(search);
        top.Children.Add(filters);
        var incompatible = new CheckBox { Content = Ui("Show incompatible plugins"), IsChecked = Market.ShowIncompatible };
        incompatible.Checked += (_, _) => { Market.ShowIncompatible = true; DrawMarket(); };
        incompatible.Unchecked += (_, _) => { Market.ShowIncompatible = false; DrawMarket(); };
        var categories = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        marketCategory = new ComboBox();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(marketCategory, Ui("Category"));
        categories.Children.Add(marketCategory);
        categories.Children.Add(incompatible);
        top.Children.Add(SafetyText());
        top.Children.Add(categories);
        marketStatus = Text("", 13);
        marketCancel = MarketButton("Cancel", () => Market.Operation?.Cancel());
        top.Children.Add(marketStatus);
        top.Children.Add(marketCancel);
        content.Children.Add(top);
        marketItems = new StackPanel { Spacing = 9 };
        marketScroll = new ScrollViewer
        {
            Content = marketItems, Margin = new Thickness(0, 12, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled
        };
        Grid.SetRow(marketScroll, 1);
        content.Children.Add(marketScroll);
        var panel = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(20),
            Background = DrawerBackground(lightTheme ? ThemeTokens.LightSurface : ThemeTokens.DarkSurface), Child = content
        };
        overlay.Children.Add(panel);
        AnimateMarketPanel(panel, opening: true);
        panel.Width = Math.Min(TaskDrawer.OpenPaneLength, TaskDrawerContent.ActualWidth);
        overlay.SizeChanged += (_, e) =>
        {
            panel.Width = Math.Min(TaskDrawer.OpenPaneLength, e.NewSize.Width);
        };
        overlay.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                e.Handled = true;
                CloseMarket(true);
            }
        };
        marketLayer = overlay;
        SetMarketCaption();
        Grid.SetColumnSpan(overlay, TaskDrawerContent.ColumnDefinitions.Count);
        TaskDrawerContent.Children.Add(overlay);
        DrawMarket();
        marketScroll.Loaded += (_, _) => marketScroll?.ChangeView(null, marketOffset, null, true);
        close.Focus(FocusState.Programmatic);
        if (loadCatalog && !Market.HasCatalog && Market.Operation is null)
            await RunMarketCoreAsync(token => Market.RefreshAsync(token));
    }

    private void UpdateMarketStatus()
    {
        if (marketStatus is not null)
            marketStatus.Text = Market.Status ?? Market.Store.ReadError ??
                (Market.Store.SafeMode ? Ui("Plugins are disabled") : Market.Offline ? Ui("Showing cached registry") : "");
        if (marketCancel is not null)
            marketCancel.Visibility = Market.Operation is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void RunMarketAsync(Func<CancellationToken, Task> action) => await RunMarketCoreAsync(action);

    private async Task RunMarketCoreAsync(Func<CancellationToken, Task> action)
    {
        if (Market.Operation is not null)
            return;
        using var request = new CancellationTokenSource();
        Market.Operation = request;
        Market.Status = Ui("Loading…");
        UpdateMarketStatus();
        try
        {
            await Market.InitializeAsync(request.Token);
            await action(request.Token);
            Market.Status = null;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { Market.Status = Ui("Canceled"); }
        // 安装流程已中止。确认按钮仅关闭提示，不会再次执行安装。
        // Installation has stopped. Acknowledging the warning only dismisses it.
        catch (PluginIntegrityException error)
        {
            var title = MarketChinese ? "插件校验失败，已阻止安装" : "Plugin verification failed. Installation blocked.";
            Market.Status = title;
            var message = MarketChinese
                ? "下载的 DLL 未通过完整性校验。文件可能被修改或下载不完整，也可能是作者更新了 DLL，却没有同步更新校验信息。请联系作者核对后再下载。"
                : "The DLL failed verification. It may have been modified or downloaded incompletely, or the author may have updated it without updating the checksum. Check with the author before downloading again.";
            await ShowPluginIntegrityWarning(title, $"{error.PluginId}\n\n{message}\n\n{error.Reason}");
        }
        catch (Exception error) { Market.Status = error.Message; }
        finally
        {
            Market.Operation = null;
            DrawMarket();
            refreshPluginCards?.Invoke();
            if (store.Config.Settings.DeveloperMode) RebuildNavigation();
        }
    }

    private void DrawMarket()
    {
        UpdateMarketStatus();
        if (marketItems is not { } list)
            return;
        SyncMarketCategories();
        list.Children.Clear();
        if (Market.Selected is { } id && Market.Catalog.FirstOrDefault(p => p.Id == id) is { } selected)
        {
            list.Children.Add(MarketButton("Back", () => { Market.Selected = null; DrawMarket(); }));
            list.Children.Add(PluginMarketTitle(selected, Market.Store.Installed.Any(p => p.Manifest.Id == selected.Id)));
            var overview = new StackPanel { Spacing = 6 };
            overview.Children.Add(Text(selected.DescriptionFor(MarketLocale), 13));
            overview.Children.Add(Text(selected.License, 12));
            list.Children.Add(CreateCard(overview, new Thickness(12), 8));
            var installedVersion = Market.Store.Installed.FirstOrDefault(p => p.Manifest.Id == selected.Id)?.Manifest.Version;
            list.Children.Add(new HyperlinkButton { Content = Ui("Source repository"), NavigateUri = PluginRegistry.OfficialRepository });
            foreach (var release in selected.Versions.OrderByDescending(r => new SemVersion(r.Version)))
            {
                var reason = Market.Store.Environment.Incompatibility(release);
                var releaseCard = new StackPanel { Spacing = 6 };
                releaseCard.Children.Add(Text($"{release.Version} · {Ui(release.Channel switch { "alpha" => "Alpha", "beta" => "Beta", _ => "Stable" })}", 14, true));
                if (reason is not null)
                    releaseCard.Children.Add(Text(reason, 12));
                var package = release.Packages.FirstOrDefault(p => Market.Store.Environment.Matches(p.UiFramework, p.Platforms, p.Architectures));
                if (package is not null)
                {
                    var platforms = string.Join(", ", package.Platforms);
                    var architectures = string.Join(", ", package.Architectures);
                    releaseCard.Children.Add(Text($"{package.UiFramework} · {platforms} · {architectures} · {package.Size:N0} B", 12));
                }
                if (reason is null && !selected.Delisted && release.Version != installedVersion &&
                    (Market.Channel == "all" || release.Channel == Market.Channel || release.Channel == "stable") &&
                    (Market.Channel != "stable" || (!release.Preview && !new SemVersion(release.Version).IsPrerelease)))
                {
                    var rollback = installedVersion is not null && new SemVersion(release.Version).CompareTo(new(installedVersion)) < 0;
                    releaseCard.Children.Add(PluginInstallButton(selected, release, rollback ? "Roll back" : "Install version"));
                }
                var changelog = PluginChangelog.ForRelease(selected, release, installedVersion);
                if (!string.IsNullOrWhiteSpace(changelog))
                    releaseCard.Children.Add(RenderMarkdown(changelog));
                list.Children.Add(CreateCard(releaseCard, new Thickness(12), 8));
            }
            return;
        }

        var installed = Market.Store.Installed;
        if (Market.Tab == 1)
        {
            if (installed.Count > 0)
                list.Children.Add(MarketButton("Check for updates", () => RunMarketAsync(async token =>
                {
                    await Market.RefreshAsync(token);
                    if (marketTabs is { } tabs)
                        tabs[2].IsChecked = true;
                    Market.Tab = 2;
                })));
            foreach (var plugin in installed.Where(p => (Market.Category is null || Market.Category == p.Manifest.Category) && ToolboxFilter.Matches(0, 0,
                ToolboxFilter.SearchTerms(Market.Query), $"{Market.NameFor(p, MarketLocale)} {Market.DescriptionFor(p, MarketLocale)} {p.Manifest.Name} {p.Manifest.Author} {p.Manifest.Category}")))
            {
                var row = new StackPanel { Spacing = 5 };
                row.Children.Add(Text($"{Market.NameFor(plugin, MarketLocale)} · {plugin.Manifest.Version}", 15, true));
                var verification = Text("…", 12);
                row.Children.Add(verification);
                _ = ShowTrustAsync();
                async Task ShowTrustAsync()
                {
                    var badge = await Market.Store.IsOfficialAsync(plugin);
                    verification.Text = PluginLabel(badge, plugin.Manifest.Author);
                }
                if (plugin.Error is { } error)
                    row.Children.Add(Text(error));
                if (Market.Blocked(plugin))
                    row.Children.Add(Text("Blocked plugin version"));
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                if (plugin.RemoveOnRestart || Market.NeedsRestart(plugin.Manifest.Id))
                {
                    row.Children.Add(Text("Restart to complete the pending operation"));
                    if (Market.CanOpenPendingVersion(plugin))
                        actions.Children.Add(MarketButton("Open", () => OpenPluginRoute(plugin.Manifest.Id)));
                }
                else
                {
                    if (plugin.Enabled && !Market.Blocked(plugin) && !Market.Store.SafeMode && plugin.Manifest.Id != PluginId("memory"))
                        actions.Children.Add(MarketButton(plugin.Error is null ? "Open" : "Retry", () => OpenPluginRoute(plugin.Manifest.Id)));
                    actions.Children.Add(MarketButton(plugin.Enabled ? "Disable" : "Enable",
                        () => RunMarketAsync(async token =>
                        {
                            await Market.SetEnabledAsync(plugin, !plugin.Enabled, token);
                            // 安装记录更新成功后再释放已停用的工具，避免操作失败时丢失当前实例。
                            // Release a disabled tool only after the installation record is updated so a failed change preserves the instance.
                            if (plugin.Enabled && ToolId(plugin.Manifest.Id) is { } id)
                                await ReleaseTool(id);
                        })));
                    actions.Children.Add(PluginRemoveButton(plugin));
                }
                if (Market.Catalog.Any(p => p.Id == plugin.Manifest.Id))
                    actions.Children.Add(MarketButton("View details", () => { Market.Selected = plugin.Manifest.Id; DrawMarket(); }));
                if (actions.Children.Count > 0)
                    row.Children.Add(actions);
                list.Children.Add(CreateCard(row, new Thickness(12), 8));
            }
        }
        else
        {
            var updates = new List<(PluginDetails Detail, PluginRelease Release)>();
            foreach (var detail in Market.Catalog.Where(detail => Market.Matches(detail, MarketLocale)).Where(p => !p.Delisted))
            {
                var target = Market.Target(detail);
                var local = installed.FirstOrDefault(p => p.Manifest.Id == detail.Id);
                if (Market.Tab == 2 && (target is null || local is null || local.RemoveOnRestart ||
                    Market.NeedsRestart(detail.Id) || new SemVersion(target.Version).CompareTo(new(local.Manifest.Version)) <= 0))
                    continue;
                if (target is null && !Market.ShowIncompatible)
                    continue;
                var row = new StackPanel { Spacing = 7 };
                row.Children.Add(PluginMarketTitle(detail, local is not null && Market.Tab == 0));
                row.Children.Add(Text(detail.DescriptionFor(MarketLocale), 13));
                if (detail.Deprecated)
                    row.Children.Add(Text("Deprecated", 12));
                if (target is null)
                    row.Children.Add(Text(Market.Store.Environment.Incompatibility(
                        detail.Versions.OrderByDescending(r => new SemVersion(r.Version)).First()) ??
                        "No compatible release on this channel", 12));

                var footer = new Grid { ColumnSpacing = 8 };
                footer.ColumnDefinitions.Add(new ColumnDefinition());
                footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var version = Market.Tab == 2 && target is not null && local is not null
                    ? $"{local.Manifest.Version} → {target.Version}"
                    : local?.Manifest.Version ?? target?.Version;
                if (version is not null)
                {
                    var versionLabel = Text(version, 12);
                    versionLabel.Opacity = 0.8;
                    versionLabel.VerticalAlignment = VerticalAlignment.Center;
                    footer.Children.Add(versionLabel);
                }

                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                actions.Children.Add(MarketButton("View details", () => { Market.Selected = detail.Id; DrawMarket(); }));
                if (target is not null && local is null)
                    actions.Children.Add(PluginInstallButton(detail, target, "Install"));
                if (local is not null && Market.Tab == 0 && !local.RemoveOnRestart)
                    actions.Children.Add(PluginRemoveButton(local));
                if (Market.Tab == 2 && target is not null)
                {
                    updates.Add((detail, target));
                    var changelog = PluginChangelog.ForRelease(detail, target, local?.Manifest.Version);
                    if (!string.IsNullOrWhiteSpace(changelog))
                        row.Children.Add(RenderMarkdown(changelog));
                    actions.Children.Add(PluginInstallButton(detail, target, "Update"));
                }
                Grid.SetColumn(actions, 1);
                footer.Children.Add(actions);
                row.Children.Add(footer);
                list.Children.Add(new Border
                {
                    Child = row, Padding = new Thickness(12), CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Brush(lightTheme ? ThemeTokens.LightBorder : ThemeTokens.DarkBorder),
                    Background = DrawerBackground(lightTheme ? ThemeTokens.LightSurface : ThemeTokens.DarkSurface)
                });
            }
            if (updates.Count > 0)
                list.Children.Insert(0, MarketButton("Update all", () => RunMarketAsync(async token =>
                {
                    if (!await ConfirmPluginAsync(Ui("Update all"), PluginSafety, token))
                        return;
                    foreach (var (detail, release) in updates)
                        await InstallFromMarketAsync(detail, release, token);
                })));
        }
        if (list.Children.Count == 0)
            list.Children.Add(Text("No plugins to display."));
    }

    private string[] marketCategories = Array.Empty<string>();
    private bool syncingMarketCategories;

    private void SyncMarketCategories()
    {
        if (marketCategory is not { } picker)
            return;
        var options = Market.Catalog.Select(plugin => plugin.Category)
            .Concat(Market.Store.Installed.Select(plugin => plugin.Manifest.Category))
            .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
        if (picker.ItemsSource is not null && options.SequenceEqual(marketCategories))
            return;
        var firstFill = picker.ItemsSource is null;
        marketCategories = options;
        var selected = Array.IndexOf(options, Market.Category);
        if (selected < 0)
            Market.Category = null;
        syncingMarketCategories = true;
        try
        {
            picker.ItemsSource = new[] { Ui("All") }.Concat(options.Select(Ui)).ToArray();
            picker.SelectedIndex = selected + 1;
        }
        finally { syncingMarketCategories = false; }
        if (firstFill)
            picker.SelectionChanged += (_, _) =>
            {
                if (syncingMarketCategories || picker.SelectedIndex < 0)
                    return;
                Market.Category = picker.SelectedIndex == 0 ? null : marketCategories[picker.SelectedIndex - 1];
                DrawMarket();
            };
    }

    private Button PluginRemoveButton(InstalledPlugin plugin) => MarketButton("Uninstall", () =>
        RunMarketAsync(async token =>
        {
            if (await ConfirmPluginAsync(Ui("Uninstall"), Market.NameFor(plugin, MarketLocale), token))
            {
                await Market.RemoveAsync(plugin, token);
                if (ToolId(plugin.Manifest.Id) is { } id)
                    await ReleaseTool(id);
            }
        }));

    private Button PluginInstallButton(PluginDetails detail, PluginRelease release, string label) =>
        MarketButton(label, () => RunMarketAsync(async token =>
        {
            if (await ConfirmPluginAsync(Ui(label),
                $"{detail.Name} · {(PluginLabel(detail.IsOfficial, detail.Author))}\n{PluginRegistry.OfficialIndex.Host}\n{PluginSafety}", token))
                await InstallFromMarketAsync(detail, release, token);
        }));

    private Grid PluginMarketTitle(PluginDetails detail, bool installed)
    {
        var row = new Grid { ColumnSpacing = 9 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new Grid { Width = 32, Height = 32, CornerRadius = new CornerRadius(6),
            Background = Brush(lightTheme ? ThemeTokens.LightBg : ThemeTokens.DarkBg) };
        icon.Children.Add(new FontIcon { Glyph = "\uE7B8", FontSize = 16, Foreground = Brush(PrimaryColor) });
        row.Children.Add(icon);
        var identity = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        identity.Children.Add(Text(detail.NameFor(MarketLocale), 15, true));
        var author = Text(PluginLabel(detail.IsOfficial, detail.Author), 12);
        author.Opacity = 0.8;
        identity.Children.Add(author);
        Grid.SetColumn(identity, 1);
        row.Children.Add(identity);
        if (installed)
        {
            var badge = new Border
            {
                Child = Text("Installed", 11),
                Background = Brush(lightTheme ? ThemeTokens.LightBg : ThemeTokens.DarkBg),
                CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 3, 7, 3),
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetColumn(badge, 2);
            row.Children.Add(badge);
        }
        if (detail.Logo is { Kind: "font", Glyph: { } glyph } && !string.IsNullOrWhiteSpace(glyph) && glyph.Length <= 16)
        {
            var logo = new TextBlock { Text = glyph, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center };
            if (detail.Logo.FontFamily is { Length: > 0 and <= 128 } font && !font.Contains(':') && !font.Contains('#'))
                logo.FontFamily = new FontFamily(font);
            icon.Children.Clear();
            icon.Children.Add(logo);
        }
        else if (detail.LogoUri is not null || Path.GetExtension(detail.Icon).Equals(".png", StringComparison.OrdinalIgnoreCase))
            _ = LoadIconAsync();
        return row;

        async Task LoadIconAsync()
        {
            try
            {
                var bytes = detail.LogoUri is { } logoUri ? await Market.Store.Registry.ReadLogoAsync(logoUri) : null;
                if (bytes is null && Path.GetExtension(detail.Icon).Equals(".png", StringComparison.OrdinalIgnoreCase))
                    bytes = await Market.Store.Registry.ReadIconAsync(detail.Icon);
                if (bytes is null)
                    return;
                using var stream = new MemoryStream(bytes).AsRandomAccessStream();
                var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 22 };
                await bitmap.SetSourceAsync(stream);
                icon.Children.Clear();
                icon.Children.Add(new Image { Source = bitmap });
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // 图标解码失败时保留框架提供的默认图标。
                // Keep the framework icon if decoding fails.
            }
        }
    }

    // 从提示窗口打开时开始计时，倒计时结束前禁止关闭。
    // Start timing when the notice opens and prevent dismissal until the countdown ends.
    private async Task ShowPluginIntegrityWarning(string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = PageSurface.XamlRoot,
            RequestedTheme = lightTheme ? ElementTheme.Light : ElementTheme.Dark,
            Title = title,
            Content = Text(message, 14, selectable: true),
            PrimaryButtonText = UiFormat("I understand ({0}s)", PluginIntegrityException.NoticeSeconds),
            IsPrimaryButtonEnabled = false,
        };
        dialog.Closing += (_, e) => e.Cancel = !dialog.IsPrimaryButtonEnabled;
        dialog.Opened += async (_, _) =>
        {
            for (var seconds = PluginIntegrityException.NoticeSeconds; seconds > 0; seconds--)
            {
                dialog.PrimaryButtonText = UiFormat("I understand ({0}s)", seconds);
                await Task.Delay(1000);
            }
            dialog.PrimaryButtonText = Ui("I understand");
            dialog.IsPrimaryButtonEnabled = true;
        };
        await dialog.ShowAsync();
    }

    private Task InstallFromMarketAsync(PluginDetails detail, PluginRelease release, CancellationToken token)
    {
        var package = release.Packages.First(p => Market.Store.Environment.Matches(p.UiFramework, p.Platforms, p.Architectures));
        var progress = new Progress<long>(bytes =>
        {
            Market.Status = $"{detail.Name} · {bytes * 100 / package.Size}%";
            UpdateMarketStatus();
        });
        return Market.InstallAsync(detail, release, progress, token);
    }

    private async Task InitializePluginsAsync()
    {
        try
        {
            await Market.InitializeAsync(CancellationToken.None);
            refreshPluginCards?.Invoke();
            if (store.Config.Settings.DeveloperMode) RebuildNavigation();
        }
        catch (Exception error)
        {
            Market.Status = error.Message;
        }
    }

    private async Task LeavePluginPageAsync()
    {
        if (pluginPage is not { } previous)
            return;
        pluginPage = null;
        if (previous.Control?.Parent is Panel parent) parent.Children.Remove(previous.Control);
        await previous.DisposeAsync();
    }

    private async Task<Microsoft.UI.Xaml.Controls.Control> CreatePluginPageAsync(string id, CancellationToken token, string? crashLog)
    {
        var lease = await Market.OpenAsync(id, token);
        if (token.IsCancellationRequested)
        {
            await lease.DisposeAsync();
            token.ThrowIfCancellationRequested();
        }
        if (crashLog is not null && lease.Control is IPluginCrashLogPage analysis)
        {
            try { analysis.LoadCrashLog(crashLog); }
            catch
            {
                await lease.DisposeAsync();
                throw;
            }
        }
        pluginPage = lease;
        return lease.Control!;
    }
}