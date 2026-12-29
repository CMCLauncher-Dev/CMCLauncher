// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：已安装内容页面部分，展示实例已安装的内容。
//
// Main  window  (partial):  the  installed  content  page,  showing  the 
// installed  content  of  an  instance.
// ============================================================================

using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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
    enum ModStatusFilter { All, Updates, Disabled }
    ModStatusFilter modStatusFilter;

    Button ModIconAction(string label, Symbol symbol, Func<object, RoutedEventArgs, Task> click)
    {
        var button = Action(label, click, personalizeOnLoad: false);
        button.Content = new Viewbox
        {
            Width = 16,
            Height = 16,
            Child = new SymbolIcon(symbol),
        };
        button.MinWidth = 34;
        button.MinHeight = 30;
        button.Padding = new Thickness(6, 3, 6, 3);
        AutomationProperties.SetName(button, Ui(label));
        ToolTipService.SetToolTip(button, Ui(label));
        return button;
    }

    // 先建好页面，再逐项识别内容，让较大的 Mod 目录也能逐步显示结果。
    Task Manage(string contentType)
    {
        if (page != "version-settings")
        {
            Header(contentType == "mod" ? "Mod 管理" : "资源与内容包", "");
            PageBody.Children.Add(InstanceSelector());
        }
        if (selected == null)
        {
            PageBody.Children.Add(Text("请先创建或导入实例。"));
            return Task.CompletedTask;
        }
        var instance = selected;
        var gameDir = store.GameDirectory(instance);
        var version = renderVersion;
        var navigationToken = pluginNavigation?.Token ?? CancellationToken.None;
        var isMod = contentType == "mod";
        if (
            contentType == "mod"
            && ContentManager.ModInstallUnsupportedReason(instance) is { } unsupported
        )
        {
            PageBody.Children.Add(Text(unsupported, 13));
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (version != renderVersion || dialogOpen)
                    return;
                dialogOpen = true;
                try
                {
                    await showInstallDialog(
                        new ContentDialog
                        {
                            XamlRoot = Content.XamlRoot,
                            RequestedTheme = lightTheme ? ElementTheme.Light : ElementTheme.Dark,
                            Title = Ui("This instance does not support Mods"),
                            Content = Ui(unsupported),
                            CloseButtonText = Ui("Got it"),
                        }
                    );
                }
                finally
                {
                    dialogOpen = false;
                }
            });
            return Task.CompletedTask;
        }
        ComboBox? modCategory = null;
        TextBox? modSearch = null;
        var modRows = new List<(ContentItem Item, Grid Card, ToggleButton Selection, Button Update)>();
        ItemsRepeater? repeater = null;
        var models = new List<ContentInspectionCache.Result>();
        var selectedFiles = new HashSet<string>(StringComparer.Ordinal);
        var filtered = new List<int>();
        int[] displayed = [];
        var cardButtons = new Dictionary<Grid, Button[]>();
        Action<Border, ContentItem>? bindMod = null;
        var updates = new Dictionary<string, ModUpdate>(StringComparer.OrdinalIgnoreCase);
        if (isMod && !modUpdatesByDirectory.TryAdd(gameDir, updates))
            updates = modUpdatesByDirectory[gameDir];
        var loading = Text(isMod ? "Loading mods…" : "正在加载内容，识别结果将逐步显示…", 12);
        var contentRows = new StackPanel { Spacing = 6 };
        Action refreshSelection = () => { };
        var changingSelection = false;
        if (isMod)
        {
            var filterIds = new[]
            {
                "全部 Mods",
                "已识别",
                "未识别",
                "Fabric",
                "Quilt",
                "Forge",
                "NeoForge",
            };
            var localizedModFilters = new[]
            {
                Ui("All Mods"),
                Ui("Recognized"),
                Ui("context.installedcontent.unrecognized"),
                "Fabric",
                "Quilt",
                "Forge",
                "NeoForge",
            };
            modFilter = modFilter switch
            {
                "All Mods" => "全部 Mods",
                "Recognized" => "已识别",
                "Unrecognized" => "未识别",
                _ => modFilter,
            };
            modCategory = new BelowComboBox
            {
                Header = Ui("Filter"),
                ItemsSource = localizedModFilters,
                SelectedIndex = Array.IndexOf(filterIds, modFilter),
                Width = 190,
            };
            modCategory.SelectionChanged += (_, _) =>
            {
                if (modCategory.SelectedIndex >= 0)
                {
                    modFilter = filterIds[modCategory.SelectedIndex];
                    RefreshModRows();
                }
            };
            modSearch = new TextBox
            {
                PlaceholderText = Ui("Search names, versions, or files"),
                Text = modQuery,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            modSearch.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter)
                {
                    modQuery = modSearch.Text.Trim();
                    RefreshModRows();
                }
            };
            var filters = new Grid { ColumnSpacing = 8 };
            filters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            filters.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
            );
            modCategory.Header = null;
            modCategory.VerticalAlignment = VerticalAlignment.Center;
            modSearch.Header = null;
            modSearch.VerticalAlignment = VerticalAlignment.Center;
            modCategory.Width = 180;
            modCategory.MinWidth = 0;
            modSearch.MinWidth = 0;
            Grid.SetColumn(modCategory, 0);
            filters.Children.Add(modCategory);
            Grid.SetColumn(modSearch, 1);
            filters.Children.Add(modSearch);
            PageBody.Children.Add(filters);
        }
        if (contentType != "mod" && page != "version-settings")
        {
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (
                var (value, label) in new[]
                {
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
                        value == kind
                    )
                );
            PageBody.Children.Add(tabs);
        }
        string? targetWorld = null;
        if (contentType == "datapack")
        {
            var worlds = ContentManager.Worlds(gameDir);
            if (worlds.Count == 0)
            {
                PageBody.Children.Add(Text("此实例还没有存档。请先进入游戏创建世界。"));
                return Task.CompletedTask;
            }
            if (!worlds.Contains(world ?? ""))
                world = worlds[0];
            targetWorld = world;
            var picker = new BelowComboBox
            {
                Header = Ui("Target world"),
                ItemsSource = worlds,
                SelectedItem = world,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is string value && value != world)
                {
                    world = value;
                    Render();
                }
            };
            PageBody.Children.Add(picker);
            PageBody.Children.Add(Text("数据包导入后，请在游戏内确认启用状态。", 12));
        }
        if (contentType == "shader")
            PageBody.Children.Add(
                Text("光影包需要 Iris 或 OptiFine，请在游戏视频设置中选择。", 12)
            );
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        actions.Children.Add(
            Action(
                contentType == "mod" ? "导入 Mod" : "导入 ZIP",
                async (_, _) => await ImportContent(instance, contentType, targetWorld),
                true
            )
        );
        var folder = Action(
            "打开文件夹",
            (_, _) => OpenFolder(ContentManager.Folder(gameDir, contentType, targetWorld))
        );
        folder.MinWidth = 60;
        actions.Children.Add(folder);
        var refresh = Action("刷新", (_, _) => Render());
        refresh.MinWidth = 52;
        actions.Children.Add(refresh);
        if (isMod)
        {
            actions.Children.Add(
                Action("Check mod updates", async (_, _) =>
                {
                    await CheckModUpdates(instance, updates);
                    if (version == renderVersion)
                        RefreshModRows();
                })
            );
            var status = new BelowComboBox
            {
                ItemsSource = new[] { Ui("All"), Ui("Has updates"), Ui("Disabled") },
                SelectedIndex = (int)modStatusFilter,
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 96,
            };
            AutomationProperties.SetName(status, Ui("Filter"));
            status.SelectionChanged += (_, _) =>
            {
                if (status.SelectedIndex < 0)
                    return;
                modStatusFilter = (ModStatusFilter)status.SelectedIndex;
                RefreshModRows();
            };
            actions.Children.Add(status);
            BuildSelectionFooter();
        }
        PageBody.Children.Add(actions);
        PageBody.Children.Add(loading);
        PageBody.Children.Add(contentRows);
        contentLoad = LoadContent();
        return Task.CompletedTask;

        bool MatchesMod(ContentItem item, bool hasUpdate) =>
            (modStatusFilter switch
            {
                ModStatusFilter.Updates => hasUpdate,
                ModStatusFilter.Disabled => !item.Enabled,
                _ => true,
            })
            && (modFilter switch
            {
                "已识别" => item.Recognized,
                "未识别" => !item.Recognized,
                "全部 Mods" => true,
                _ => item.Loader.Equals(modFilter, StringComparison.OrdinalIgnoreCase),
            })
            && (modQuery.Length == 0
                || item.Name.Contains(modQuery, StringComparison.OrdinalIgnoreCase)
                || item.Version.Contains(modQuery, StringComparison.OrdinalIgnoreCase)
                || item.File.Contains(modQuery, StringComparison.OrdinalIgnoreCase));

        ModUpdate? AvailableUpdate(ContentItem item)
        {
            if (!item.Enabled || !updates.TryGetValue(item.File, out var update))
                return null;
            return update.Matches(new FileInfo(ContentManager.Locate(gameDir, "mod", null, item.File)))
                ? update : null;
        }

        void RefreshModRows()
        {
            if (repeater != null)
            {
                filtered.Clear();
                for (int i = 0; i < models.Count; i++)
                {
                    var item = models[i].Item;
                    if (MatchesMod(item, AvailableUpdate(item) != null))
                        filtered.Add(i);
                    else
                        selectedFiles.Remove(item.File);
                }
                // 筛选结果与计数应对应同一批 Mod。
                // Filter results and counts should describe the same set of mods.
                repeater.ItemsSource = displayed = filtered.ToArray();
                var count = filtered.Count(i => models[i].Item.Recognized);
                loading.Text = UiFormat(
                    "Showing {0} mods · Recognized {1} · Unrecognized {2}",
                    filtered.Count,
                    count,
                    filtered.Count - count
                );
                refreshSelection();
                return;
            }
            var visible = 0;
            var recognized = 0;
            changingSelection = true;
            foreach (var (item, card, selection, updateButton) in modRows)
            {
                var update = AvailableUpdate(item);
                ApplyModRowState(item, card, selection, updateButton, update);
                if (card.Visibility == Visibility.Visible)
                {
                    visible++;
                    if (item.Recognized)
                        recognized++;
                }
            }
            changingSelection = false;
            loading.Text = UiFormat("Showing {0} mods · Recognized {1} · Unrecognized {2}",
                visible, recognized, visible - recognized);
            refreshSelection();
        }

        void ApplyModRowState(ContentItem item, Grid card, ToggleButton selection, Button updateButton, ModUpdate? update)
        {
            var visible = MatchesMod(item, update != null);
            card.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            updateButton.Visibility = update != null ? Visibility.Visible : Visibility.Collapsed;
            if (!visible)
                selection.IsChecked = false;
        }

        ContentItem[] SelectedMods() =>
            repeater != null
                ? displayed
                    .Select(i => models[i].Item)
                    .Where(item => selectedFiles.Contains(item.File))
                    .ToArray()
                : modRows
                    .Where(row =>
                        row.Card.Visibility == Visibility.Visible && row.Selection.IsChecked == true
                    )
                    .Select(row => row.Item)
                    .ToArray();

        async Task UpdateMods(IReadOnlyList<ModUpdate> requested)
        {
            try
            {
                await ApplyModUpdates(instance, updates, requested);
            }
            finally
            {
                if (version == renderVersion)
                    Render();
            }
        }

        void BuildSelectionFooter()
        {
            var count = Text("", 13, true);
            count.VerticalAlignment = VerticalAlignment.Center;
            var update = ModIconAction("Update selected", Symbol.Sync, (_, _) => UpdateMods(
                SelectedMods().Select(AvailableUpdate).OfType<ModUpdate>().ToArray()));
            var enable = ModIconAction("Enable selected", Symbol.Accept, (_, _) => ChangeSelected(true));
            var disable = ModIconAction("Disable selected", Symbol.Cancel, (_, _) => ChangeSelected(false));
            var remove = ModIconAction("Remove selected", Symbol.Delete, async (sender, _) =>
            {
                var chosen = SelectedMods();
                if (chosen.Length == 0 || !await ConfirmPop((FrameworkElement)sender,
                    Ui("Move to Recycle Bin?"), UiFormat("{0} mods selected", chosen.Length),
                    Ui("Move to Recycle Bin")))
                    return;
                await ChangeMods(chosen, item => RecyclePath(
                    ContentManager.Locate(gameDir, "mod", null, item.File)), "Remove selected");
            });
            var all = ModIconAction("Select all", Symbol.SelectAll, (_, _) =>
            {
                SetSelection(true);
                return Task.CompletedTask;
            });
            var clear = ModIconAction("Clear selection", Symbol.ClearSelection, (_, _) =>
            {
                SetSelection(false);
                return Task.CompletedTask;
            });
            var toolbar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { count, all, clear, enable, disable, remove, update },
            };
            ModSelectionFooter.Content = CreateCard(toolbar, new Thickness(10, 6, 10, 6), 5);
            refreshSelection = () =>
            {
                if (version != renderVersion)
                    return;
                var chosen = SelectedMods();
                ModSelectionFooter.Visibility = chosen.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                count.Text = UiFormat("{0} mods selected", chosen.Length);
                enable.Visibility = chosen.Any(item => !item.Enabled) ? Visibility.Visible : Visibility.Collapsed;
                disable.Visibility = chosen.Any(item => item.Enabled) ? Visibility.Visible : Visibility.Collapsed;
                update.Visibility = chosen.Any(item => AvailableUpdate(item) != null)
                    ? Visibility.Visible : Visibility.Collapsed;
            };
        }

        void SetSelection(bool value)
        {
            changingSelection = true;
            if (repeater != null)
            {
                selectedFiles.Clear();
                if (value)
                    foreach (var i in displayed)
                        selectedFiles.Add(models[i].Item.File);
            }
            foreach (var row in modRows)
                if (row.Card.Visibility == Visibility.Visible)
                    row.Selection.IsChecked = value;
            changingSelection = false;
            refreshSelection();
        }

        Task ChangeSelected(bool enable) => ChangeMods(
            SelectedMods().Where(item => item.Enabled != enable).ToArray(),
            item => ContentManager.Toggle(gameDir, "mod", null, item.File),
            enable ? "Enable selected" : "Disable selected");

        void ClearRow(Border host)
        {
            if (host.Child is Grid card)
            {
                modRows.RemoveAll(row => ReferenceEquals(row.Card, card));
                // 回收行后，窗口不应再持有旧卡片的按钮。
                // The window must release a card’s buttons when its row is recycled.
                if (cardButtons.Remove(card, out var buttons))
                    foreach (var button in buttons)
                        taskButtons.Remove(button);
            }
            host.Child = null;
        }

        // 切换单个 Mod 后，列表和选中状态应与新的文件名一致。
        // After a toggle, the list and selection must reflect the new filename.
        bool RefreshToggledMod(ContentItem old)
        {
            if (repeater == null || bindMod == null || !contentLoad.IsCompletedSuccessfully)
                return false;
            var index = models.FindIndex(model => model.Item.File == old.File);
            if (index < 0)
                return false;
            var changed = old with
            {
                Enabled = !old.Enabled,
                File = old.Enabled ? old.File + ".disabled" : old.File[..^9],
            };
            models[index] = new(changed, null);
            selectedFiles.Remove(old.File);
            var position = Array.IndexOf(displayed, index);
            if (!MatchesMod(changed, false) || position < 0)
                RefreshModRows();
            else
            {
                if (repeater.TryGetElement(position) is Border host)
                    bindMod(host, changed);
                refreshSelection();
            }
            return true;
        }

        async Task ChangeMods(
            IReadOnlyList<ContentItem> chosen,
            Action<ContentItem> change,
            string name,
            bool toggleOne = false
        )
        {
            if (chosen.Count == 0)
                return;
            var refreshed = false;
            try
            {
                EnsureGameFilesIdle();
                await Run(ct =>
                {
                    var failures = new List<string>();
                    foreach (var item in chosen)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            change(item);
                            updates.Remove(item.File);
                        }
                        catch (Exception ex)
                        {
                            failures.Add(item.File + ": " + ex.Message);
                        }
                    }
                    if (failures.Count > 0)
                        throw new IOException(string.Join(Environment.NewLine, failures));
                    return Task.CompletedTask;
                }, name, targets: WorkTargets.Files(gameDir));
                if (toggleOne && version == renderVersion)
                    refreshed = RefreshToggledMod(chosen.Single());
            }
            finally
            {
                if (version == renderVersion && !refreshed)
                    Render();
            }
        }
        // 整个加载过程记住实例和页面代次，切换页面后停止往旧容器追加。
        async Task LoadContent()
        {
            await Task.Yield();
            try
            {
                var items = await listContent(gameDir, contentType, targetWorld);
                if (version != renderVersion)
                    return;
                var total = items.Count;
                var processed = 0;
                var visible = 0;
                var projectByFile = new Dictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase
                );
                if (
                    contentType == "mod"
                    && File.Exists(Path.Combine(gameDir, ".craft-mods-native.json"))
                )
                {
                    try
                    {
                        foreach (
                            var record in JsonNode
                                .Parse(
                                    await File.ReadAllTextAsync(
                                        Path.Combine(gameDir, ".craft-mods-native.json")
                                    )
                                )!
                                .Items()
                        )
                            if (record.S("file").Length > 0 && record.S("project").Length > 0)
                                projectByFile[record.S("file")] = record.S("project");
                    }
                    catch { }
                }
                if (version != renderVersion)
                    return;
                if (items.Count == 0)
                    contentRows.Children.Add(Text("这里还没有内容，可以导入本地文件。"));
                // 大型列表中的选择状态应在行滚出视口后保留。
                // WinUI 3 的 ItemsRepeater 监听祖先 ScrollViewer（PageViewport）的 EffectiveViewportChanged，
                // 因此即使嵌套在 StackPanel（contentRows -> PageBody）中也能按可视视口虚拟化。
                // Selections in large lists must survive scrolling rows out of view.
                // WinUI 3's ItemsRepeater tracks EffectiveViewportChanged from the ancestor ScrollViewer
                // (PageViewport), so StackLayout still virtualizes inside StackPanel containers.
                if (isMod && total > 60)
                {
                    repeater = new ItemsRepeater
                    {
                        Layout = new StackLayout { Spacing = 6 },
                        ItemTemplate = (DataTemplate)Application.Current.Resources["ModRowHost"],
                        ItemsSource = Array.Empty<int>(),
                    };
                    bindMod = (host, item) =>
                    {
                        ClearRow(host);
                        host.Child = BuildCard(item, null);
                    };
                    repeater.ElementPrepared += (_, args) =>
                        bindMod((Border)args.Element, models[displayed[args.Index]].Item);
                    repeater.ElementClearing += (_, args) => ClearRow((Border)args.Element);
                    contentRows.Children.Add(repeater);
                    var publishing = Stopwatch.StartNew();
                    foreach (var chunk in items.Chunk(64))
                    {
                        var batch = await ContentInspectionCache.ResolveMods(
                            gameDir,
                            chunk,
                            store.Root,
                            navigationToken
                        );
                        if (version != renderVersion)
                            return;
                        foreach (var result in batch)
                        {
                            models.Add(result);
                            if (MatchesMod(result.Item, AvailableUpdate(result.Item) != null))
                                filtered.Add(models.Count - 1);
                        }
                        if (
                            models.Count == total
                            || publishing.ElapsedMilliseconds >= 120
                        )
                        {
                            repeater.ItemsSource = displayed = filtered.ToArray();
                            publishing.Restart();
                        }
                        loading.Text = UiFormat("Recognizing mods {0}/{1}…", models.Count, total);
                    }
                    var recognized = filtered.Count(i => models[i].Item.Recognized);
                    loading.Text = UiFormat(
                        "Showing {0} mods · Recognized {1} · Unrecognized {2}",
                        filtered.Count,
                        recognized,
                        filtered.Count - recognized
                    );
                    return;
                }
                foreach (var pending in items)
                {
                    if (version != renderVersion)
                        return;
                    var path = ContentManager.Locate(
                        gameDir,
                        contentType,
                        targetWorld,
                        pending.File
                    );
                    ContentInspectionCache.Result resolved;
                    try
                    {
                        if (
                            !isMod
                            || !ContentInspectionCache.TryGetMemory(
                                path,
                                contentType,
                                pending.Enabled,
                                out resolved
                            )
                            || resolved.Icon == null
                        )
                        {
                            if (isMod)
                                loading.Text = UiFormat("Recognizing mods {0}/{1}…", processed + 1, total);
                            resolved = await ContentInspectionCache.GetAsync(
                                path, contentType, pending.Enabled, store.Root);
                        }
                    }
                    catch (Exception ex)
                    {
                        resolved = new(
                            pending with
                            {
                                Description = "识别失败：" + ex.Message,
                            },
                            null
                        );
                    }
                    if (version != renderVersion)
                        return;
                    var item = resolved.Item with { File = pending.File };
                    processed++;
                    visible++;
                    contentRows.Children.Add(BuildCard(item, resolved.Icon));
                    // 添加卡片期间，页面仍应响应用户操作。
                    // The page should remain responsive while cards are added.
                    await Task.Yield();
                }
                if (version != renderVersion)
                    return;
                if (isMod)
                    RefreshModRows();
                else
                    loading.Text = $"显示 {visible} 项内容";

                FrameworkElement BuildCard(ContentItem item, byte[]? bytes)
                {
                    var stack = new StackPanel
                    {
                        Spacing = 3,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    var title = Text(item.Name, 14, true);
                    title.TextWrapping = TextWrapping.NoWrap;
                    title.TextTrimming = TextTrimming.CharacterEllipsis;
                    stack.Children.Add(title);
                    var stateLabels = new[]
                    {
                        (
                            contentType == "mod"
                                ? (
                                    item.Recognized
                                        ? Ui("Recognized")
                                        : Ui("context.installedcontent.unrecognized")
                                )
                                : ""
                        ),
                        item.Version,
                        item.Loader,
                        (item.Enabled ? Ui("Enabled") : Ui("Disabled")),
                    };
                    stack.Children.Add(
                        Text(string.Join(" · ", stateLabels.Where(x => x.Length > 0)), 12)
                    );
                    ToolTipService.SetToolTip(stack, item.Description + "\n" + item.File);
                    if (contentType != "mod" && item.Description.Length > 0)
                    {
                        var description = Text(item.Description, 12);
                        description.TextWrapping = TextWrapping.NoWrap;
                        description.TextTrimming = TextTrimming.CharacterEllipsis;
                        stack.Children.Add(description);
                    }
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    Button RowAction(string label, Symbol symbol, Func<object, RoutedEventArgs, Task> click) =>
                        isMod ? ModIconAction(label, symbol, click) : Action(label, click);
                    Button? updateButton = null;
                    if (isMod)
                    {
                        updateButton = ModIconAction("Update", Symbol.Sync, (_, _) =>
                            AvailableUpdate(item) is { } update
                                ? UpdateMods(new[] { update })
                                : Task.CompletedTask);
                        row.Children.Add(updateButton);
                    }
                    row.Children.Add(
                        RowAction(
                            isMod ? (item.Enabled ? "Disable" : "Enable") : (item.Enabled ? "停用" : "恢复"),
                            item.Enabled ? Symbol.Cancel : Symbol.Accept,
                            async (_, _) =>
                            {
                                if (isMod)
                                {
                                    await ChangeMods(
                                        new[] { item },
                                        value =>
                                            ContentManager.Toggle(gameDir, "mod", null, value.File),
                                        item.Enabled ? "Disable" : "Enable",
                                        toggleOne: true
                                    );
                                    return;
                                }
                                if (!item.Enabled && contentType == "resourcepack" &&
                                    !await ConfirmLocalResourcePackAsync(gameDir, instance,
                                        ContentManager.Locate(gameDir, contentType, targetWorld, item.File)))
                                    return;
                                await Run(_ =>
                                {
                                    ContentManager.Toggle(
                                        gameDir,
                                        contentType,
                                        targetWorld,
                                        item.File
                                    );
                                    return Task.CompletedTask;
                                }, targets: WorkTargets.Files(gameDir));
                                Render();
                            }
                        )
                    );
                    row.Children.Add(
                        RowAction(
                            isMod ? "Remove" : "移除",
                            Symbol.Delete,
                            async (sender, _) =>
                            {
                                var path = ContentManager.Locate(
                                    gameDir,
                                    contentType,
                                    targetWorld,
                                    item.File
                                );
                                if (
                                    !await ConfirmPop(
                                        (FrameworkElement)sender,
                                        Ui("Move to Recycle Bin?"),
                                        item.Name,
                                        Ui("Move to Recycle Bin")
                                    )
                                )
                                    return;
                                if (isMod)
                                {
                                    await ChangeMods(new[] { item }, _ => RecyclePath(path), "Remove");
                                    return;
                                }
                                await Run(_ =>
                                {
                                    RecyclePath(path);
                                    return Task.CompletedTask;
                                }, targets: WorkTargets.Files(gameDir));
                                Render();
                            }
                        )
                    );
                    if (contentType == "mod")
                    {
                        row.Children.Add(
                        ModIconAction(
                            "Translate",
                            Symbol.Character,
                            async (sender, _) =>
                            {
                                var anchor = (FrameworkElement)sender;
                                if (!store.Config.Settings.ModTranslationEnabled)
                                {
                                    await ConfirmPop(
                                        anchor,
                                        Ui("Translate"),
                                        Ui("Enable Mod translation in Settings first."),
                                        Ui("Got it")
                                    );
                                    return;
                                }
                                var modPath = ContentManager.Locate(
                                    gameDir,
                                    contentType,
                                    targetWorld,
                                    item.File
                                );
                                var sources = await Task.Run(() => ModTranslation.AvailableLanguages(modPath));
                                if (sources.Length == 0)
                                {
                                    await ConfirmPop(anchor, Ui("Translate"), Ui("No lang file found in this mod."), Ui("Got it"));
                                    return;
                                }

                                var settings = store.Config.Settings;
                                var source = new ComboBox { Header = Ui("Source language"), ItemsSource = sources, SelectedIndex = 0 };
                                var target = new ComboBox
                                {
                                    Header = Ui("Target language"),
                                    ItemsSource = ModTranslation.TargetLanguages.Where(code => code != sources[0]).ToArray(),
                                    SelectedItem = ModTranslation.DefaultTarget(settings.GameLanguage, settings.LauncherLanguage, sources[0]),
                                };
                                source.SelectionChanged += (_, _) =>
                                {
                                    if (source.SelectedItem is not string code)
                                        return;
                                    var selected = target.SelectedItem as string;
                                    target.ItemsSource = ModTranslation.TargetLanguages.Where(language => language != code).ToArray();
                                    target.SelectedItem = selected is not null && selected != code ? selected :
                                        ModTranslation.DefaultTarget(settings.GameLanguage, settings.LauncherLanguage, code);
                                };

                                var dialog = new ContentDialog
                                {
                                    XamlRoot = Content.XamlRoot,
                                    RequestedTheme = lightTheme ? ElementTheme.Light : ElementTheme.Dark,
                                    Title = Ui("Translate"),
                                    Content = new StackPanel { Spacing = 12, Children = { source, target } },
                                    PrimaryButtonText = Ui("Continue"),
                                    CloseButtonText = Ui("Cancel"),
                                };
                                if (await dialog.ShowAsync() != ContentDialogResult.Primary ||
                                    source.SelectedItem is not string sourceCode || target.SelectedItem is not string targetCode)
                                    return;

                                var plan = await Task.Run(() => ModTranslation.Prepare(modPath, sourceCode, targetCode));
                                if (plan.EntryCount == 0)
                                {
                                    await ConfirmPop(anchor, Ui("Translate"), Ui("No lang file found in this mod."), Ui("Got it"));
                                    return;
                                }
                                if (!await ConfirmModTranslationNotice(plan.SendsText))
                                    return;

                                var completed = false;
                                await Run(
                                    async ct =>
                                    {
                                        Report("Translating mod…");
                                        await ModTranslation.TranslateMod(
                                            core.Http, gameDir, store.StorageDirectory(instance),
                                            instance.GameVersion, plan, allowOnline: plan.SendsText, ct
                                        );
                                        completed = true;
                                    },
                                    name: "Mod translation",
                                    targets: WorkTargets.Files(gameDir)
                                );
                                if (completed)
                                    await ConfirmPop(anchor, Ui("Translate"),
                                        Ui("Translation saved. Load the resource pack in-game."), Ui("Got it"));
                            }
                        )
                    );
                    }
                    if (!isMod)
                    foreach (var button in row.Children.OfType<Button>())
                    {
                        button.MinWidth = 48;
                        button.MinHeight = 28;
                        button.Padding = new Thickness(6, 3, 6, 3);
                    }
                    var compact = new Grid { ColumnSpacing = 12, MinHeight = 48 };
                    compact.ColumnDefinitions.Add(
                        new ColumnDefinition { Width = new GridLength(44) }
                    );
                    compact.ColumnDefinitions.Add(
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
                    );
                    compact.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var icon = new Border { Width = 44, Height = 44 };
                    if (isMod)
                        _ = LoadIcon();
                    else
                        icon.Child = RemoteIcon("");

                    // 迟到的图标不能覆盖已复用行中的新内容。
                    // A late icon must not overwrite new content in a reused row.
                    async Task LoadIcon()
                    {
                        try
                        {
                            if (bytes == null && repeater != null)
                            {
                                bytes = await ContentInspectionCache.LoadModIcon(
                                    gameDir,
                                    item,
                                    store.Root,
                                    navigationToken
                                );
                                if (version != renderVersion)
                                    return;
                            }
                            var image = await ContentIcon(
                                projectByFile.GetValueOrDefault(item.File.Replace(".disabled", "")),
                                bytes
                            );
                            if (version == renderVersion)
                                icon.Child = image;
                        }
                        catch (OperationCanceledException)
                            when (navigationToken.IsCancellationRequested) { }
                        catch (Exception ex)
                        {
                            RuntimeLog.Debug("Mod icon unavailable: " + ex.Message);
                        }
                    }
                    ToggleButton? selection = null;
                    if (isMod)
                    {
                        selection = new ToggleButton
                        {
                            Template = (ControlTemplate)Application.Current.Resources["ModCardSelectionTemplate"],
                            MinWidth = 0,
                            MinHeight = 0,
                            Padding = new Thickness(0),
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            VerticalAlignment = VerticalAlignment.Stretch,
                        };
                        AutomationProperties.SetName(selection, UiFormat("Select {0}", item.Name));
                        ToolTipService.SetToolTip(selection, item.Description + "\n" + item.File);
                        Grid.SetColumnSpan(selection, 3);
                        Grid.SetRowSpan(selection, 2);
                        compact.Children.Add(selection);
                        icon.IsHitTestVisible = false;
                        stack.IsHitTestVisible = false;
                    }
                    compact.Children.Add(icon);
                    Grid.SetColumn(stack, 1);
                    compact.Children.Add(stack);
                    Grid.SetColumn(row, 2);
                    row.VerticalAlignment = VerticalAlignment.Center;
                    compact.Children.Add(row);
                    AdaptCard(compact, stack, row);
                    if (contentType == "mod")
                    {
                        compact.MinHeight = 52;
                    }
                    var contentCard = CompactCard(compact);
                    if (selection != null && updateButton != null)
                    {
                        contentCard.Padding = new Thickness(6, 3, 6, 3);
                        contentCard.BorderBrush = Brush(
                            lightTheme ? ThemeTokens.LightBorder : ThemeTokens.DarkBorder
                        );
                        var selector = selection;
                        var outline = new Border
                        {
                            CornerRadius = contentCard.CornerRadius,
                            BorderThickness = contentCard.BorderThickness,
                            BorderBrush = ComboAccentBrush,
                            IsHitTestVisible = false,
                            Visibility = Visibility.Collapsed,
                        };
                        var card = new Grid { Children = { contentCard, outline } };
                        if (repeater != null && selectedFiles.Contains(item.File))
                        {
                            selector.IsChecked = true;
                            outline.Visibility = Visibility.Visible;
                        }
                        selector.Checked += SelectionChanged;
                        selector.Unchecked += SelectionChanged;
                        contentCard.Tapped += (_, args) =>
                        {
                            if (ReferenceEquals(args.OriginalSource, contentCard))
                                selector.IsChecked = selector.IsChecked != true;
                        };
                        if (repeater != null)
                            cardButtons[card] = row.Children.OfType<Button>().ToArray();
                        modRows.Add((item, card, selector, updateButton));
                        ApplyModRowState(item, card, selector, updateButton, AvailableUpdate(item));
                        return card;

                        void SelectionChanged(object sender, RoutedEventArgs args)
                        {
                            outline.Visibility = selector.IsChecked == true
                                ? Visibility.Visible : Visibility.Collapsed;
                            if (repeater != null)
                            {
                                if (selector.IsChecked == true)
                                    selectedFiles.Add(item.File);
                                else
                                    selectedFiles.Remove(item.File);
                            }
                            if (!changingSelection)
                                refreshSelection();
                        }
                    }
                    else
                        return contentCard;
                }
            }
            catch (Exception ex)
            {
                if (version == renderVersion)
                    loading.Text = Ui("Could not load content: ") + ex.Message;
            }
        }
    }

    async Task<bool> ConfirmModTranslationNotice(bool sendsText)
    {
        var body = new StackPanel { Spacing = 10, Children = { Text(ModTranslation.CopyrightNotice) } };
        if (sendsText)
            body.Children.Add(Text(ModTranslation.TranslationServiceNotice));
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = lightTheme ? ElementTheme.Light : ElementTheme.Dark,
            Title = Ui(ModTranslation.NoticeTitle),
            Content = body,
            PrimaryButtonText = UiFormat("I understand ({0}s)", ModTranslation.NoticeSeconds),
            CloseButtonText = Ui("Cancel"),
            IsPrimaryButtonEnabled = false,
            DefaultButton = ContentDialogButton.None,
        };
        var clock = new Stopwatch();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        dialog.Opened += (_, _) =>
        {
            clock.Start();
            timer.Start();
        };
        timer.Tick += (_, _) =>
        {
            var remaining = ModTranslation.NoticeSeconds - (int)clock.Elapsed.TotalSeconds;
            dialog.IsPrimaryButtonEnabled = remaining <= 0;
            dialog.PrimaryButtonText = remaining <= 0
                ? Ui("I understand")
                : UiFormat("I understand ({0}s)", remaining);
            if (remaining <= 0)
                timer.Stop();
        };
        dialog.PrimaryButtonClick += (_, eventArgs) =>
            eventArgs.Cancel = clock.Elapsed.TotalSeconds < ModTranslation.NoticeSeconds;
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary
                && clock.Elapsed.TotalSeconds >= ModTranslation.NoticeSeconds;
        }
        finally
        {
            timer.Stop();
        }
    }
}
