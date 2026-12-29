// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：工具箱的  UI  验证部分。
//
// Main  window  (partial):  UI  verification  for  the  toolbox.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    async Task VerifyToolboxFilters(Action<bool, string> check, bool canOptimize, string? captureDirectory = null)
    {
        var search = Descendants(PageBody).OfType<TextBox>().Single(box => Equals(box.Tag, "toolbox-search"));
        var category = Descendants(PageBody).OfType<ComboBox>().Single(box => Equals(box.Tag, "toolbox-category"));
        check(ReferenceEquals(PageBody.Children[canOptimize ? 1 : 0], search.Parent),
            "toolbox search and category sit directly below the small tools card");
        var toolGrid = PageBody.Children.OfType<Grid>().Last();
        int VisibleTools() => toolGrid.Children.OfType<Border>().Count(card => card.Visibility == Visibility.Visible);
        var initialCount = VisibleTools();
        category.SelectedIndex = ToolboxFilter.Category("frpc");
        check(VisibleTools() == (HasTool("frpc") ? 2 : 1), "toolbox category filters the visible cards");
        search.Text = "terracotta";
        for (var attempt = 0; attempt < 40 && VisibleTools() != 1; attempt++)
            await Task.Delay(25);
        check(VisibleTools() == 1, "toolbox search combines with the category filter");
        category.SelectedIndex = ToolboxFilter.Category("seed-map");
        check(VisibleTools() == 0, "toolbox presents an empty result for conflicting filters");
        search.Text = "";
        category.SelectedIndex = 0;
        check(VisibleTools() == initialCount, "clearing toolbox filters restores all cards");
        check(marketAnchor?.Parent == search.Parent && Grid.GetColumn(marketAnchor) == 1,
            "plugin market button shares the toolbox search row");
        ToggleMarket(loadCatalog: false);
        TaskDrawerContent.UpdateLayout();
        check(marketLayer?.Children.LastOrDefault() is Border marketPanel
            && ReferenceEquals(CustomTitleBar.Background, marketPanel.Background)
            && TitleBrandBackground.Visibility == Visibility.Collapsed,
            "the full title bar uses the market drawer brush");
        if (captureDirectory is not null)
        {
            await Task.Delay(180);
            await Capture(Path.Combine(captureDirectory, "plugin-market-titlebar.png"));
        }
        var marketSearch = Descendants(marketLayer!).OfType<TextBox>()
            .Single(box => Equals(box.Tag, "plugin-market-search"));
        var updates = Descendants(marketLayer!).OfType<RadioButton>()
            .Single(tab => Equals(tab.Tag, "plugin-tab:2"));
        marketSearch.Text = "fixture";
        updates.IsChecked = true;
        ToggleMarket(loadCatalog: false);
        check(marketLayer is null, "plugin market drawer closes");
        ToggleMarket(loadCatalog: false);
        check(marketLayer is not null && Market.Tab == 2 && Market.Query == "fixture",
            "plugin market preserves its active tab and search query");
        CloseMarket(false);
        check(ReferenceEquals(CustomTitleBar.Background, normalCaptionBackground)
            && TitleBrandBackground.Visibility == Visibility.Visible,
            "closing the market restores the title bar background");
        Market.Tab = 0;
        Market.Query = "";
    }

    async Task VerifyToolboxUi(Action<bool, string> check, string directory)
    {
        page = "toolbox";
        expandedGroups.Add("more");
        var previous = Environment.GetEnvironmentVariable("CMCLAUNCHER_DISABLE_PLUGINS");
        try
        {
            Environment.SetEnvironmentVariable("CMCLAUNCHER_DISABLE_PLUGINS", "1");
            await RenderAsync();
            var entries = Descendants(PageBody).OfType<Button>()
                .Where(button => button.Tag is string tag && tag.StartsWith("toolbox-open:", StringComparison.Ordinal));
            check(entries.Single().Tag as string == "toolbox-open:terracotta" &&
                !Descendants(PageBody).OfType<Button>().Any(button => Equals(button.Tag, "toolbox-optimize-memory")),
                "safe mode leaves only Terracotta in the toolbox");
        }
        finally
        {
            Environment.SetEnvironmentVariable("CMCLAUNCHER_DISABLE_PLUGINS", previous);
        }
        await RenderAsync();
        var canOptimize = LauncherPlatform.Current.SupportsMemoryOptimization && HasTool("memory");
        // 内存优化使用独立操作栏，开发者工具在开发者模式下显示于“更多”菜单，陶瓦联机始终内置。
        // Memory optimization has its own row. Developer mode adds the developer tool to More. Terracotta is built in.
        var tools = Market.Tools.Select(plugin => plugin.Manifest.ApiVersion == "0.2"
            ? ToolRoute(ToolId(plugin.Manifest.Id)!) : "plugin:" + plugin.Manifest.Id)
            .Where(route => route is not ("memory" or "developer-ui")).Append("terracotta").ToArray();
        check(
            themeCards.Count == tools.Length + (canOptimize ? 1 : 0),
            "toolbox presents independent tool cards"
        );
        if (canOptimize)
            check(
                PageBody.Children.FirstOrDefault() is Border { Tag: "toolbox-small-tools" } utilities
                    && Descendants(utilities).OfType<Button>()
                        .Any(button =>
                            Equals(button.Tag, "toolbox-optimize-memory")
                            && Grid.GetColumn(button) == 1
                            && Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button)
                                == Ui("Memory optimization")
                        ),
                "memory optimization appears in the top small tools card"
            );
        await VerifyToolboxFilters(check, canOptimize);
        check(
            navigationButtons.ContainsKey("page:toolbox")
                && !navigationButtons.ContainsKey("page:frpc")
                && !navigationButtons.ContainsKey("page:minecraft-pfp"),
            "tools share one sidebar entry"
        );
        var pending = Run(
            ct => Task.Delay(Timeout.InfiniteTimeSpan, ct),
            "Background verification",
            backgroundKey: "verification"
        );
        var background = backgroundWork["verification"];
        try
        {
            check(task == null && activeWork == null, "background tasks do not occupy the foreground slot");
            await Run(_ =>
            {
                background.Cancellation.Cancel();
                return Task.CompletedTask;
            }, "Foreground verification");
            try
            {
                await pending;
                throw new IOException("The background task ignored cancellation.");
            }
            catch (OperationCanceledException) when (background.Work.State == "已取消") { }
            check(task == null && backgroundWork.Count == 0, "individual cancellation clears only the intended task");
        }
        finally
        {
            if (backgroundWork.TryGetValue("verification", out var remaining))
                remaining.Cancellation.Cancel();
            try { await pending; }
            catch (OperationCanceledException) { }
        }
        var target = WorkTargets.Files(Path.Combine(directory, "first"));
        var first = Run(ct => Task.Delay(Timeout.Infinite, ct), "First", backgroundKey: "first", targets: target);
        try
        {
            var targetRejected = false;
            try { await Run(_ => Task.CompletedTask, "Duplicate", targets: target); }
            catch (InvalidOperationException) { targetRejected = true; }
            await Run(async ct =>
            {
                await Task.Yield();
                Report("Second task stage");
                RefreshTaskMetrics();
                check(targetRejected && backgroundWork.Count == 2 && CurrentWork?.Stage == "Second task stage"
                    && backgroundWork["first"].Work.Stage != "Second task stage",
                    "independent targets isolate status and reject duplicates");
                backgroundWork["first"].Cancellation.Cancel();
                ct.ThrowIfCancellationRequested();
            }, "Second", targets: WorkTargets.Files(Path.Combine(directory, "second")));
        }
        finally
        {
            if (backgroundWork.TryGetValue("first", out var remaining))
                remaining.Cancellation.Cancel();
            try { await first; }
            catch (OperationCanceledException) { }
        }
        await Run(_ => Task.CompletedTask, "Retry", targets: target);
        check(!reservations.Any, "cancelled targets can be reused");
        await Capture(Path.Combine(directory, "toolbox.png"));
        var open = Descendants(PageBody)
            .OfType<Button>()
            .Where(b => b.Tag is string tag && tag.StartsWith("toolbox-open:", StringComparison.Ordinal))
            .ToArray();
        check(
            open.Length == tools.Length
                && tools.All(route =>
                    open.Count(button => Equals(button.Tag, "toolbox-open:" + route)) == 1
                ),
            "each tool card is a single navigation button"
        );
        (
            (IInvokeProvider)new ButtonAutomationPeer(open.Single(b => Equals(b.Tag, "toolbox-open:terracotta"))).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        for (var i = 0; i < 100 && page != "terracotta"; i++)
            await Task.Delay(30);
        check(
            page == "terracotta" && PageBackButton.Visibility == Visibility.Visible,
            "Terracotta card opens its own page with back navigation"
        );
        check(
            terracotta.Installed == null && !terracotta.Connected,
            "opening Terracotta does not install or start the component"
        );
        check(
            terracottaStatus == null && !Descendants(PageBody).OfType<TextBox>().Any(),
            "Terracotta hides all multiplayer controls before download"
        );
        await Capture(Path.Combine(directory, "terracotta-download.png"));
        Directory.CreateDirectory(terracotta.Root);
        await File.WriteAllTextAsync(
            Path.Combine(terracotta.Root, "fixture"),
            "UI fixture; never executed"
        );
        await File.WriteAllTextAsync(
            Path.Combine(terracotta.Root, "current.json"),
            "{\"Version\":\"0.4.2\",\"Executable\":\"fixture\",\"Files\":{\"fixture\":\"unused\"}}"
        );
        await RenderAsync();
        check(
            Descendants(PageBody).OfType<Button>().Count(b => b.Tag is "host" or "guest") == 2
                && !Descendants(PageBody).OfType<TextBox>().Any(t => !t.IsReadOnly),
            "downloaded component shows host and guest lobby entries without forms"
        );
        check(
            Descendants(PageBody)
                .OfType<HyperlinkButton>()
                .Any(b => b.NavigateUri?.AbsoluteUri == TerracottaManager.SourceUrl),
            "lobby displays upstream attribution and source link"
        );
        await Capture(Path.Combine(directory, "terracotta-lobby.png"));
        // Local snapshots and delegates exercise the UI without launching the component.
        var portField = typeof(TerracottaManager).GetField(
            "port",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
        )!;
        var stateProperty = typeof(TerracottaManager).GetProperty(nameof(TerracottaManager.State))!;
        var savedHost = startTerracottaHost;
        var savedInvite = showTerracottaInviteDialog;
        var hostCalls = 0;
        startTerracottaHost = async (_, _) =>
        {
            hostCalls++;
            await Task.Delay(80);
            portField.SetValue(terracotta, 1);
            stateProperty.SetValue(
                terracotta,
                System.Text.Json.Nodes.JsonNode.Parse("{\"state\":\"host-scanning\",\"index\":1}")
            );
        };
        var host = Descendants(PageBody).OfType<Button>().Single(b => b.Tag?.ToString() == "host");
        (
            (IInvokeProvider)new ButtonAutomationPeer(host).GetPattern(PatternInterface.Invoke)
        ).Invoke();
        check(
            terracottaProgress!.IsIndeterminate
                && terracottaChoices!.Visibility == Visibility.Collapsed,
            "host click immediately enters progress without a second form"
        );
        var duplicate = false;
        await TerracottaOperation(
            "Starting Terracotta…",
            () =>
            {
                duplicate = true;
                return Task.CompletedTask;
            }
        );
        check(!duplicate, "room actions cannot overlap while starting");
        for (var i = 0; i < 100 && terracottaBusy; i++)
            await Task.Delay(20);
        check(
            hostCalls == 1
                && terracotta.Connected
                && !Descendants(PageBody).OfType<TextBox>().Any(t => !t.IsReadOnly),
            "host entry directly starts one room operation"
        );
        try
        {
            portField.SetValue(terracotta, 1);
            stateProperty.SetValue(
                terracotta,
                System.Text.Json.Nodes.JsonNode.Parse("{\"state\":\"host-scanning\",\"index\":1}")
            );
            await RenderAsync();
            check(
                terracottaProgress!.IsIndeterminate
                    && terracottaChoices!.Visibility == Visibility.Collapsed
                    && terracottaScanHint!.Visibility == Visibility.Visible,
                "scanning shows animated progress and instructions instead of duplicate forms"
            );
            var leave = Descendants(PageBody)
                .OfType<Button>()
                .Single(b => b.Content?.ToString() == Ui("Leave room"));
            var stop = Descendants(PageBody)
                .OfType<Button>()
                .Single(b => b.Content?.ToString() == Ui("Stop Terracotta"));
            check(
                leave.Parent == stop.Parent
                    && leave.Parent is StackPanel { Orientation: Orientation.Horizontal },
                "leave and stop remain on one horizontal row"
            );
            await Task.Delay(800);
            check(
                terracottaProgress.ActualHeight >= 4 && terracottaProgress.Background != null,
                "waiting progress has a visible themed track"
            );
            await Capture(Path.Combine(directory, "terracotta-scanning.png"));
            stateProperty.SetValue(
                terracotta,
                System.Text.Json.Nodes.JsonNode.Parse(
                    "{\"state\":\"host-ok\",\"index\":2,\"profile_index\":1,\"room\":\"U/fixture\",\"profiles\":[{\"name\":\"Host\"},{\"name\":\"Player Two\"},{\"name\":\"A very long player display name for ellipsis\"},{\"name\":\"Fourth player\"}]}"
                )
            );
            UpdateTerracotta();
            await Task.Delay(100);
            check(
                terracottaMembersCard!.Parent == PageBody
                    && terracottaMembersCard.Visibility == Visibility.Visible
                    && terracottaMembers!.ColumnDefinitions.Count == 3
                    && terracottaMembers.RowDefinitions.Count == 2
                    && terracottaMembers.Children.Count == 4,
                "players use a separate card with three equal columns and additional rows"
            );
            var playerCards = (terracottaMembers ?? throw new IOException("Missing Terracotta players panel."))
                .Children.OfType<Border>().ToArray();
            check(
                Grid.GetColumn(playerCards[3]) == 0
                    && Grid.GetRow(playerCards[3]) == 1
                    && Math.Abs(playerCards[0].ActualWidth - playerCards[1].ActualWidth) < 1,
                "player cards stay one third width including the last row"
            );
            var trackedCards = themeCards.Count;
            UpdateTerracotta();
            check(
                themeCards.Count == trackedCards,
                "unchanged player updates do not accumulate themed cards"
            );
            await Capture(Path.Combine(directory, "terracotta-players.png"));
            stateProperty.SetValue(
                terracotta,
                System.Text.Json.Nodes.JsonNode.Parse("{\"state\":\"waiting\",\"index\":2}")
            );
            UpdateTerracotta();
            check(
                terracottaActions!.Visibility == Visibility.Collapsed
                    && terracottaChoices?.Visibility == Visibility.Visible
                    && terracottaProgress?.IsIndeterminate == false,
                "leaving a room hides both actions and returns to lobby"
            );
            check(
                terracottaMembersCard.Visibility == Visibility.Collapsed
                    && terracottaMembers.Children.Count == 0,
                "leaving clears and hides the separate players card"
            );
            var inviteCalls = 0;
            showTerracottaInviteDialog = async dialog =>
            {
                inviteCalls++;
                check(
                    !dialog.IsPrimaryButtonEnabled && dialog.Content is TextBox,
                    "join opens an invitation-only modal with confirmation disabled"
                );
                Exception? failure = null;
                dialog.Opened += async (_, _) =>
                {
                    try
                    {
                        check(
                            dialog.RequestedTheme
                                == (lightTheme ? ElementTheme.Light : ElementTheme.Dark)
                                && dialog.ActualTheme
                                    == (lightTheme ? ElementTheme.Light : ElementTheme.Dark),
                            "invitation modal uses the current light or dark theme"
                        );
                        if (store.Config.Settings.ColorPreset != "native")
                            check(
                                ReferenceEquals(dialog.Background, ComboSurfaceBrush)
                                    && ReferenceEquals(dialog.Foreground, ComboTextBrush),
                                "invitation modal uses the custom theme palette"
                            );
                        var input = (TextBox)dialog.Content;
                        input.Text = "   ";
                        await Task.Delay(80);
                        check(
                            !dialog.IsPrimaryButtonEnabled,
                            "blank invitation cannot be submitted"
                        );
                        input.Text = "U/fixture";
                        for (var i = 0; i < 100 && !dialog.IsPrimaryButtonEnabled; i++)
                            await Task.Delay(20);
                        check(
                            dialog.IsPrimaryButtonEnabled,
                            "valid invitation enables confirmation"
                        );
                        await Capture(Path.Combine(directory, "terracotta-invitation.png"));
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                    finally
                    {
                        dialog.Hide();
                    }
                };
                await dialog.ShowAsync();
                if (failure != null)
                    throw failure;
                return ContentDialogResult.None;
            };
            await JoinTerracottaDialog();
            check(
                inviteCalls == 1
                    && !terracottaInviteOpen
                    && !terracottaBusy
                    && terracotta.State?["state"]?.ToString() == "waiting",
                "cancelling invitation leaves lobby and core unchanged"
            );
            portField.SetValue(terracotta, 0);
            UpdateTerracotta();
            check(
                terracottaProgress?.IsIndeterminate == false
                    && terracottaChoices?.Visibility == Visibility.Visible,
                "disconnect stops waiting animation and restores the room form"
            );
        }
        finally
        {
            portField.SetValue(terracotta, 0);
            stateProperty.SetValue(terracotta, null);
            startTerracottaHost = savedHost;
            showTerracottaInviteDialog = savedInvite;
        }
        page = "settings";
        await RenderAsync();
        check(
            Descendants(PageBody)
                .OfType<Button>()
                .Any(b => b.Content?.ToString() == Ui("Remove Terracotta")),
            "settings provides component removal"
        );
        await terracotta.Remove();
        page = "terracotta";
        await RenderAsync();
        check(
            terracottaStatus == null && !Descendants(PageBody).OfType<TextBox>().Any(),
            "removing component restores download-only page"
        );
        PageBack_Click(PageBackButton, new RoutedEventArgs());
        for (var i = 0; i < 100 && terracotta.Active; i++)
            await Task.Delay(30);
        check(
            page == "toolbox" && !terracotta.Active,
            "back returns to toolbox and disables foreground polling"
        );
    }
}
