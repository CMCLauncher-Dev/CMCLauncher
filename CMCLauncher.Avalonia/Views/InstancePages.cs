// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：实例页面部分，提供实例列表与实例详情界面。
//
// Main  window  (partial):  the  instance  pages,  providing  instance  list
// and  instance  detail  UI.
// ============================================================================

using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    Task instanceLayoutSave = Task.CompletedTask;

    Task<Control> InstancesPage()
    {
        // 进入页面时静默重扫本地目录，其他启动器或手动放入的版本无需手动刷新。
        // Silently re-scans local directories on page entry so versions installed
        // by other launchers or by hand appear without a manual refresh.
        _ = RefreshInstanceLibrary();
        var search = Input("", "Search version name, description, or Minecraft version");
        var loader = Choice(
            new[] { "All versions", "Favorites", "Hidden instances", "vanilla", "fabric", "quilt", "forge", "neoforge" }
        );
        var sort = Choice(
            new[] { "Default (by loader)", "Recently played", "Name", "Minecraft version" }
        );
        var view = Choice(
            new[] { "List", "Tiles" },
            session.Store.Config.Settings.InstanceView is "tile" or "tiles" ? "Tiles" : "List"
        );
        view.Name = "InstanceLayout";
        var roots = new MinecraftDirectoryManager(session.Store)
            .List()
            .Select(r => r.Path)
            .ToArray();
        var directory = Choice(new[] { "All directories" }.Concat(roots));
        var results = Stack();
        void Draw()
        {
            results.Children.Clear();
            var entries = session
                .Store.Config.Instances.Where(i =>
                    i.HiddenFromInstanceList == (loader.SelectedIndex == 2)
                    && (
                        string.IsNullOrWhiteSpace(search.Text)
                        || (i.Name + " " + i.Description + " " + i.GameVersion).Contains(
                            search.Text,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    && (loader.SelectedIndex switch
                    {
                        0 or 2 => true,
                        1 => i.Favorite,
                        _ => i.Loader.Equals(
                            loader.SelectedItem?.ToString(),
                            StringComparison.OrdinalIgnoreCase
                        ),
                    })
                    && (
                        directory.SelectedIndex == 0
                        || session.Store.StorageDirectory(i) == directory.SelectedItem?.ToString()
                    )
                )
                .ToArray();
            var ordered = sort.SelectedIndex switch
            {
                1 => entries
                    .OrderByDescending(i => i.LastPlayed)
                    .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
                3 => entries
                    .OrderBy(i => i.GameVersion, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
                _ => entries.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
            };
            void Group(string title, IEnumerable<Instance> items)
            {
                var array = items.ToArray();
                if (array.Length == 0)
                    return;
                if (title.Length > 0)
                    results.Children.Add(T(title, 17, true));
                var tiles = new WrapPanel();
                foreach (var item in array)
                {
                    var titleText = T(item.Name, 16, true);
                    titleText.MaxLines = 1;
                    titleText.TextTrimming = TextTrimming.CharacterEllipsis;
                    var metadata = T($"Minecraft {item.GameVersion} · {item.Loader}", 12);
                    metadata.MaxLines = 1;
                    metadata.TextTrimming = TextTrimming.CharacterEllipsis;
                    var identity = new StackPanel
                    {
                        Spacing = 3,
                        Children = { titleText, metadata },
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    if (item.Description.Length > 0)
                    {
                        var description = T(item.Description, 11);
                        description.MaxLines = 1;
                        description.TextTrimming = TextTrimming.CharacterEllipsis;
                        identity.Children.Add(description);
                    }
                    var favorite = HomeTool(
                        item.Favorite ? "★" : "☆",
                        "Favorites",
                        async () =>
                        {
                            item.Favorite = !item.Favorite;
                            await session.Save();
                            Draw();
                        }
                    );
                    var flyout = new Flyout();
                    var more = HomeTool("⋯", "More", () => Task.CompletedTask);
                    Task LaunchItem() =>
                        session.Busy || session.LaunchOperation(item) != null
                            ? Task.CompletedTask
                            : session.LaunchInstance(item);
                    var launch = HomeTool("▶", "Launch game", LaunchItem);
                    launch.Opacity = 0;
                    launch.IsHitTestVisible = false;
                    var menu = Stack(
                        Btn(
                            "Launch game",
                            () =>
                            {
                                flyout.Hide();
                                return LaunchItem();
                            }
                        ),
                        Btn(
                            "Settings",
                            async () =>
                            {
                                flyout.Hide();
                                session.Selected = item;
                                await session.Save();
                                await InstanceSettings();
                            }
                        ),
                        Btn(
                            "Open folder",
                            () =>
                            {
                                flyout.Hide();
                                Open(session.Store.GameDirectory(item));
                                return Task.CompletedTask;
                            }
                        ),
                        Btn(
                            item.HiddenFromInstanceList ? "Show in list" : "Hide from list",
                            async () =>
                            {
                                flyout.Hide();
                                await session.Store.SetInstanceListHidden(item, !item.HiddenFromInstanceList);
                                Draw();
                            }
                        ),
                        DangerButton(
                            "Delete version",
                            async () =>
                            {
                                flyout.Hide();
                                await DeleteInstance(item);
                            }
                        )
                    );
                    flyout.Content = menu;
                    more.Flyout = flyout;
                    var actions = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Children = { launch, favorite, more },
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    favorite.VerticalAlignment = more.VerticalAlignment = VerticalAlignment.Center;
                    var tile = view.SelectedIndex == 1;
                    var artwork = InstanceArtwork(item, tile ? 64 : 40);
                    var row = tile
                        ? new Grid
                        {
                            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
                            RowSpacing = 10,
                        }
                        : new Grid
                        {
                            ColumnDefinitions = new ColumnDefinitions("40,*,Auto"),
                            ColumnSpacing = 12,
                        };
                    if (tile)
                    {
                        row.Children.Add(actions);
                        artwork.HorizontalAlignment = HorizontalAlignment.Center;
                        artwork.VerticalAlignment = VerticalAlignment.Center;
                        Grid.SetRow(artwork, 1);
                        row.Children.Add(artwork);
                        Grid.SetRow(identity, 2);
                        row.Children.Add(identity);
                        foreach (var label in identity.Children.OfType<TextBlock>())
                            label.TextAlignment = TextAlignment.Center;
                    }
                    else
                    {
                        row.Children.Add(artwork);
                        Grid.SetColumn(identity, 1);
                        row.Children.Add(identity);
                        Grid.SetColumn(actions, 2);
                        row.Children.Add(actions);
                    }
                    launch.VerticalAlignment = VerticalAlignment.Center;
                    var border = Card(row);
                    void UpdateLaunchVisibility()
                    {
                        var visible = border.IsPointerOver || launch.IsFocused;
                        launch.Opacity = visible ? 1 : 0;
                        launch.IsHitTestVisible = visible;
                    }
                    border.PointerEntered += (_, _) => UpdateLaunchVisibility();
                    border.PointerExited += (_, _) => UpdateLaunchVisibility();
                    launch.GotFocus += (_, _) => UpdateLaunchVisibility();
                    launch.LostFocus += (_, _) => UpdateLaunchVisibility();
                    border.Padding = new Thickness(11, 7);
                    border.BorderThickness = new Thickness(1);
                    if (session.Selected?.Id == item.Id)
                        border.BorderBrush = Accent;
                    border.Focusable = true;
                    border.Tag = "instance-card";
                    ToolTip.SetTip(border, session.Store.GameDirectory(item));
                    async Task Choose()
                    {
                        session.Selected = item;
                        await session.Save();
                        await Navigate("home");
                    }
                    border.AddHandler(
                        global::Avalonia.Input.Gestures.TappedEvent,
                        async (_, e) =>
                        {
                            if (
                                e.Source is Button
                                || e.Source is global::Avalonia.Visual visual
                                    && global::Avalonia
                                        .VisualTree.VisualExtensions.GetVisualAncestors(visual)
                                        .TakeWhile(parent => parent != border)
                                        .Any(parent => parent is Button)
                            )
                                return;
                            try
                            {
                                await Choose();
                            }
                            catch (Exception ex)
                            {
                                await Error(ex);
                            }
                        }
                    );
                    border.KeyDown += async (_, e) =>
                    {
                        if (
                            e.Key
                                is global::Avalonia.Input.Key.Enter
                                    or global::Avalonia.Input.Key.Space
                            && e.Source == border
                        )
                        {
                            e.Handled = true;
                            try
                            {
                                await Choose();
                            }
                            catch (Exception ex)
                            {
                                await Error(ex);
                            }
                        }
                    };
                    if (view.SelectedIndex == 1)
                    {
                        border.Width = 260;
                        border.Height = 260;
                        border.Margin = new Thickness(0, 0, 12, 12);
                        tiles.Children.Add(border);
                    }
                    else
                        results.Children.Add(border);
                }
                if (view.SelectedIndex == 1)
                    results.Children.Add(tiles);
            }
            Group("Favorites", ordered.Where(i => i.Favorite).OrderBy(i => i.Name));
            var regular = ordered.Where(i => !i.Favorite);
            if (sort.SelectedIndex == 0)
                foreach (
                    var group in regular.GroupBy(i => i.Loader, StringComparer.OrdinalIgnoreCase)
                )
                    Group(
                        group.Key.ToLowerInvariant() switch
                        {
                            "vanilla" => "Vanilla",
                            "fabric" => "Fabric",
                            "quilt" => "Quilt",
                            "forge" => "Forge",
                            "neoforge" => "NeoForge",
                            _ => group.Key,
                        },
                        group
                    );
            else
                Group("", regular);
            if (entries.Length == 0)
                results.Children.Add(T("No instances found."));
        }
        search.TextChanged += (_, _) => Draw();
        loader.SelectionChanged += (_, _) => Draw();
        directory.SelectionChanged += (_, _) => Draw();
        sort.SelectionChanged += (_, _) => Draw();
        view.SelectionChanged += async (_, _) =>
        {
            session.Store.Config.Settings.InstanceView = view.SelectedIndex == 1 ? "tile" : "list";
            instanceLayoutSave = session.Save();
            await instanceLayoutSave;
            Draw();
        };
        search.MinWidth = loader.MinWidth = sort.MinWidth = view.MinWidth = 0;
        var filterBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("2*,Auto,*,*,*"),
            ColumnSpacing = 8,
        };
        var find = Btn(
            "Search",
            () =>
            {
                Draw();
                return Task.CompletedTask;
            }
        );
        var filters = new Control[] { search, find, loader, view, sort };
        for (var i = 0; i < filters.Length; i++)
        {
            Grid.SetColumn(filters[i], i);
            filterBar.Children.Add(filters[i]);
        }
        Draw();
        return Task.FromResult<Control>(
            Stack(
                Row(
                    directory,
                    Btn("Manage Minecraft directories", () => OpenMinecraftDirectoryDrawer()),
                    Btn("Download game", () => Navigate("downloads")),
                    Btn("Import modpack", ImportPack)
                ),
                filterBar,
                results
            )
        );
    }

    Task ImportLocal() => ImportLocalFrom(null);

    bool instanceLibraryRefreshing;

    // 每次进入列表页都会走到这里，扫描因此限频，避免同一目录被反复全盘遍历。
    // This page is entered often, so scans are rate limited instead of walking
    // the same directories over and over.
    static readonly TimeSpan InstanceLibraryScanInterval = TimeSpan.FromSeconds(5);
    DateTime instanceLibraryScanTime;

    // 自动刷新实例列表：只读扫描已注册的 Minecraft 目录，登记新发现的版本。
    // 发现新实例后重建页面，使列表与其他启动器写入的版本保持同步。
    // Auto-refreshes the instance list with a read-only scan of the registered
    // Minecraft directories. The page is rebuilt when new versions are found so
    // the list follows versions written by other launchers.
    async Task RefreshInstanceLibrary()
    {
        if (
            instanceLibraryRefreshing
            || DateTime.UtcNow - instanceLibraryScanTime < InstanceLibraryScanInterval
        )
            return;
        instanceLibraryScanTime = DateTime.UtcNow;
        instanceLibraryRefreshing = true;
        try
        {
            var result = await session.Core.RefreshLocalInstances(
                diagnostic: message => session.Log("DEBUG", message)
            );
            if (result.SelectionRepaired)
                SyncSelectedInstance();
            if (result.Added > 0)
            {
                ShowToast(
                    string.Format(
                        Ui("{0} new instance(s) found in local Minecraft directories"),
                        result.Added
                    )
                );
                if (route == "instances")
                    await Navigate("instances");
            }
        }
        catch (Exception ex)
        {
            session.Log("WARN", "Local instance refresh failed: " + ex.Message);
        }
        finally
        {
            instanceLibraryRefreshing = false;
        }
    }

    // 启动时检查上次选中的实例是否仍然存在，文件已消失时改选可用的实例。
    // Checks that the instance selected in the previous session still exists and
    // switches to a usable one when its files are gone.
    async Task CheckSelectedInstance()
    {
        if (!session.Core.EnsureSelectedInstance())
            return;
        await session.Save();
        SyncSelectedInstance();
        if (session.Selected is { } replacement)
            ShowToast(
                string.Format(
                    Ui("The selected instance is no longer available. Switched to “{0}”."),
                    replacement.Name
                )
            );
    }

    // 把会话中的选中项同步到配置里被修正后的实例。
    // Syncs the session selection with the instance repaired in the configuration.
    void SyncSelectedInstance()
    {
        var selected = session.Store.Config.Instances.FirstOrDefault(i =>
            i.Id == session.Store.Config.SelectedInstanceId
        );
        if (!ReferenceEquals(selected, session.Selected))
            session.Selected = selected;
    }

    async Task ImportLocalFrom(string? directory, bool fromDirectoryDrawer = false)
    {
        var path = directory ?? await Folder();
        if (path == null)
            return;
        await session.Run(
            "Import local instances",
            ct => session.Core.RegisterLocalInstances(path, selectDefault: false, ct)
        );
        if (fromDirectoryDrawer)
            await RefreshMinecraftDirectoryDrawer();
        else
            await Navigate("instances");
    }

    async Task MigrateForeign()
    {
        var source = new ComboBox
        {
            ItemsSource = new[] { "PCL / HMCL / Minecraft", "Modrinth App", "Prism / MultiMC / PolyMC" },
            PlaceholderText = Ui("Select the source launcher"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        if (!await Dialog("Migrate other launchers", Field("Source launcher", source), true, confirmLabel: "Next"))
            return;
        if (source.SelectedIndex < 0)
        {
            ShowToast(Ui("Select the source launcher"));
            return;
        }
        var path = await Folder();
        if (path == null)
            return;
        if (source.SelectedIndex == 0)
        {
            await ImportLocalFrom(path, fromDirectoryDrawer: true);
            return;
        }
        var format = source.SelectedIndex == 1 ? ForeignLauncherFormat.Modrinth : ForeignLauncherFormat.MultiMC;
        await session.Run(
            "Migrate other launchers",
            async ct =>
            {
                var scan = await Task.Run(() => session.Core.ScanForeignInstances(path, ct, format: format), ct);
                if (scan.Instances.Count == 0)
                    throw new IOException(Ui("No instances match the selected launcher format in this folder."));
                var migrated = await session.Core.MigrateForeignInstances(scan.Instances, ct);
                session.Store.Config.Instances.AddRange(migrated.Migrated);
                foreach (var skipped in migrated.Skipped)
                    session.Log("WARN", skipped);
                await session.Save();
            }
        );
        await RefreshMinecraftDirectoryDrawer();
    }

    async Task ImportPack()
    {
        session.EnsureFilesIdle();
        var path = await OpenFile("*.mrpack", "*.zip");
        if (path == null)
            return;
        await session.Run(
            "Import modpack",
            async ct =>
            {
                var instance = await session.Modrinth.InstallPack(path, ct, ResolvePackName);
                await session.AddInstance(instance);
            },
            targets: WorkTargets.Install(Path.GetFullPath(path))
        );
        await Navigate("instances");
    }

    // 整合包命名和资源包确认共用一个对话框名额，避免多个安装任务同时弹窗。
    // Serialize modpack naming and resource pack confirmations so concurrent installs cannot stack prompts.
    readonly AsyncGate installPrompts = new();

    async Task ResolvePackName(Instance instance, CancellationToken ct)
    {
        using var prompt = await installPrompts.EnterAsync(ct);
        var input = Input(instance.Name);
        if (!await Dialog("Choose a new name for this modpack", Field("Name", input), true))
            throw new OperationCanceledException(ct);
        instance.Name = input.Text?.Trim() ?? "";
        session.Store.EnsureUniqueInstanceName(instance);
    }

    async Task InstanceSettings()
    {
        if (session.Selected is not { } instance)
            throw new IOException(Ui("Select an instance."));
        pageTitle.Text = instance.Name;
        var body = Stack();
        async Task Edit(string title, string current, Action<string> apply, bool multiline = false)
        {
            var value = Input(current, multiline: multiline);
            if (await Dialog(title, value, true))
            {
                apply(value.Text ?? "");
                await session.Save();
                await InstanceSettings();
            }
        }
        body.Children.Add(
            Card(
                Stack(
                    T(instance.Name, 22, true),
                    T(
                        $"Minecraft {instance.GameVersion} · {instance.Loader} {instance.LoaderVersion}"
                    ),
                    T(instance.Description),
                    Row(
                        Btn(
                            "Edit name",
                            () =>
                                Edit(
                                    "Edit name",
                                    instance.Name,
                                    text => instance.Name = text.Trim()
                                )
                        ),
                        Btn(
                            "Edit description",
                            () =>
                                Edit(
                                    "Edit description",
                                    instance.Description,
                                    text => instance.Description = text,
                                    true
                                )
                        ),
                        Btn(
                            "Edit icon",
                            async () =>
                            {
                                var path = await OpenFile("*.png", "*.jpg", "*.webp");
                                if (path != null)
                                {
                                    instance.IconPath = path;
                                    await session.Save();
                                    await InstanceSettings();
                                }
                            }
                        ),
                        Btn(
                            "Open folder",
                            () =>
                            {
                                Directory.CreateDirectory(session.Store.GameDirectory(instance));
                                Open(session.Store.GameDirectory(instance));
                                return Task.CompletedTask;
                            }
                        )
                    )
                )
            )
        );
        var management = Stack(T("Version management", 16, true));
        ComboBox? memoryPicker = null;
        if (LauncherPlatform.Current.SupportsMemoryOptimization)
        {
            var options = new[] { "Follow launcher settings", "context.settingspage.on", "Off" };
            var memoryOptimization = Choice(
                options,
                options[instance.OptimizeMemoryBeforeLaunch switch { true => 1, false => 2, _ => 0 }]
            );
            memoryOptimization.SelectionChanged += async (_, _) =>
            {
                if (memoryOptimization.SelectedIndex < 0)
                    return;
                instance.OptimizeMemoryBeforeLaunch = memoryOptimization.SelectedIndex switch
                {
                    1 => true,
                    2 => false,
                    _ => null,
                };
                try { await session.Save(); }
                catch (Exception ex) { await Error(ex); }
            };
            var memoryLabel = T("Optimize memory before launching", 13);
            global::Avalonia.Automation.AutomationProperties.SetLabeledBy(memoryOptimization, memoryLabel);
            management.Children.Add(memoryLabel);
            memoryPicker = memoryOptimization;
        }
        var managementRow = Row(
            Btn("Incremental modpack update", async () =>
            {
                session.EnsureFilesIdle();
                var path = await OpenFile("*.mrpack", "*.zip");
                if (path != null && await Dialog("Incremental modpack update",
                    T("Apply the selected pack to this instance? Saves and personal game settings are kept."), true)
                    && await session.UpdateInstanceModpack(instance, path))
                    await InstanceSettings();
            }),
            Btn("Export modpack", () => ExportPackPage(instance)),
            DangerButton("Delete version", () => DeleteInstance(instance))
        );
        if (LauncherCore.CanEditInstance(instance))
        {
            var edit = Btn("Edit instance", () => EditInstanceRuntime(instance));
            edit.Margin = new Thickness(0, 0, 10, 8);
            managementRow.Children.Insert(0, edit);
        }
        if (memoryPicker != null)
        {
            memoryPicker.Margin = new Thickness(0, 0, 10, 8);
            managementRow.Children.Insert(0, memoryPicker);
        }
        management.Children.Add(managementRow);
        body.Children.Add(Card(management));
        body.Children.Add(OptionsBackupCard(instance));
        var savedServers = Stack(T("Saved servers", 16, true));
        savedServers.Children.Add(Btn("Show servers", async () =>
        {
            var entries = await Task.Run(() => SavedServers.Read(session.Store.GameDirectory(instance)));
            while (savedServers.Children.Count > 2) savedServers.Children.RemoveAt(2);
            if (entries.Count == 0) savedServers.Children.Add(T("No saved servers"));
            foreach (var server in entries)
                savedServers.Children.Add(Card(Stack(T(server.Name, 14, true), T(server.Address),
                    Btn("Copy address", async () => { if (Clipboard != null) await Clipboard.SetTextAsync(server.Address); }))));
        }));
        body.Children.Add(Card(savedServers));
        if (body.Children[0] is Border { Child: StackPanel summary })
        {
            var details = new StackPanel { Spacing = 6 };
            foreach (var text in summary.Children.OfType<TextBlock>().Take(3).ToArray())
            {
                summary.Children.Remove(text);
                details.Children.Add(text);
            }
            var identity = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("56,*"),
                ColumnSpacing = 14,
            };
            identity.Children.Add(InstanceArtwork(instance, 56));
            Grid.SetColumn(details, 1);
            identity.Children.Add(details);
            summary.Children.Insert(0, identity);
            if (summary.Children.OfType<WrapPanel>().FirstOrDefault() is { } actions)
                foreach (
                    var open in actions
                        .Children.OfType<Button>()
                        .Where(button => button.Content?.ToString() == Ui("Open folder"))
                        .ToArray()
                )
                    actions.Children.Remove(open);
        }
        body.Children.Insert(
            1,
            Card(
                Stack(
                    T("Game directory", 15, true),
                    new SelectableTextBlock
                    {
                        Text = session.Store.GameDirectory(instance),
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    Btn(
                        "Open folder",
                        () =>
                        {
                            Directory.CreateDirectory(session.Store.GameDirectory(instance));
                            Open(session.Store.GameDirectory(instance));
                            return Task.CompletedTask;
                        }
                    )
                )
            )
        );
        await ShowInstancePage(instance, "overview", body);
    }

    async Task DeleteInstance(Instance instance)
    {
        session.EnsureFilesIdle();
        var inspection = session.Store.InspectVersionDeletion(instance);
        // 删除实例必须连文件一起删；文件被其他版本共享或无法安全判定时不提供
        // “只删记录”，否则会在磁盘上留下无人管理的版本目录。
        // Deleting an instance always removes its files as well; when the files
        // are shared or cannot be verified safely there is no "entry only"
        // option, so no unmanaged version folder is left on disk.
        if (inspection.DeletableDirectory == null && Directory.Exists(inspection.Directory))
        {
            var blocked = Stack(T(instance.Name));
            blocked.Children.Add(
                T(Ui("Files are shared with other versions or cannot be verified; nothing was removed."), 12)
            );
            if (inspection.RelatedVersions.Count > 0)
                blocked.Children.Add(T(string.Join(", ", inspection.RelatedVersions), 12));
            await Dialog("Delete version?", blocked, false);
            return;
        }
        var info = Stack(T(instance.Name));
        info.Children.Add(T(Ui("Its files are also moved to the system recycle bin."), 12));
        if (inspection.Directory is { } path)
            info.Children.Add(
                new SelectableTextBlock
                {
                    Text = path,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                }
            );
        if (!await Dialog("Delete version?", info, true, danger: true))
            return;
        session.EnsureFilesIdle();
        using var reservation = session.Reserve(null);
        if (!session.Store.Config.Instances.Contains(instance))
            return;
        if (!session.Store.TryConfirmVersionDeletion(instance, inspection, out var folder))
        {
            ShowToast(Ui("Files are shared with other versions or cannot be verified; nothing was removed."));
            return;
        }
        if (folder != null && Directory.Exists(folder))
            await Trash(folder);
        session.Store.Config.Instances.Remove(instance);
        if (session.Selected == instance)
            session.Selected = session.Store.Config.Instances.FirstOrDefault();
        await session.Save();
        await Navigate("instances");
    }

    Button DangerButton(string text, Func<Task> action)
    {
        var button = Btn(text, action);
        button.Foreground = new SolidColorBrush(Color.Parse("#E85A64"));
        button.BorderBrush = button.Foreground;
        return button;
    }

    internal Task Trash(string path) => LauncherPlatform.Current.MoveToTrash(path);

    async Task<string?> ChooseMinecraftDestination(string title, string? source = null, bool keepSource = false)
    {
        var path = Input("", "Enter a new directory that does not exist yet");
        var fields = Stack();
        if (source != null)
        {
            fields.Children.Add(T(source));
            fields.Children.Add(T(keepSource ? "Copy this directory and use the copy for recognized instances. The source is kept." : "Close other launchers first. Files will be copied and verified before the old directory is removed."));
        }
        fields.Children.Add(Field(source == null ? "New directory path" : "Migration destination", path));
        fields.Children.Add(Btn("Choose parent folder", async () =>
        {
            if (await Folder() is { } parent)
                path.Text = Path.Combine(parent, ".minecraft");
        }));
        if (!await Dialog(title, fields, true, confirmLabel: source == null ? "Create directory" : "Migrate directory"))
            return null;
        if (string.IsNullOrWhiteSpace(path.Text))
        {
            ShowToast(Ui("Enter a new directory that does not exist yet"));
            return null;
        }
        return path.Text.Trim();
    }

    Task OpenMinecraftDirectoryDrawer(ScrollViewer? existingScroll = null)
    {
        var manager = new MinecraftDirectoryManager(session.Store);
        var body = Stack(
            Row(
                Btn(
                    "Create directory",
                    async () =>
                    {
                        session.EnsureFilesIdle();
                        if (await ChooseMinecraftDestination("Create directory") is not { } destination)
                            return;
                        session.EnsureFilesIdle();
                        if (!await session.Run("Create directory", _ => manager.Create(destination)))
                            return;
                        await RefreshMinecraftDirectoryDrawer();
                    }
                ),
                Btn("Migrate other launchers", MigrateForeign)
            )
        );
        foreach (var record in manager.List())
        {
            var current = string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(record.Path)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(session.Store.MinecraftRoot)),
                StringComparison.OrdinalIgnoreCase
            );
            var buttons = Row(
                Btn(
                    "Use for new installations",
                    async () =>
                    {
                        session.EnsureFilesIdle();
                        using (session.Reserve(null))
                            await manager.Select(record.Path);
                        await RefreshMinecraftDirectoryDrawer();
                    }
                ),
                Btn("Scan versions", () => ImportLocalFrom(record.Path, fromDirectoryDrawer: true)),
                Btn(
                    "Open folder",
                    () =>
                    {
                        Open(record.Path);
                        return Task.CompletedTask;
                    }
                )
            );
            var keepSource = !manager.CanMigrate(record);
            if (!keepSource || manager.CanCopyForMigration(record))
            {
                var migrate = Btn(
                        "Migrate directory",
                        async () =>
                        {
                            session.EnsureFilesIdle();
                            if (await ChooseMinecraftDestination("Migrate this Minecraft directory?", record.Path, keepSource) is not { } destination)
                                return;
                            session.EnsureFilesIdle();
                            var cleaned = false;
                            if (!await session.Run("Migrate directory", async ct =>
                                cleaned = await manager.Migrate(record, destination, ct, keepSource)))
                                return;
                            await RefreshMinecraftDirectoryDrawer();
                            if (!cleaned)
                                ShowToast(Ui("Migration finished, but some old files could not be removed. The new directory is active."));
                        }
                    );
                migrate.Margin = buttons.Children[0].Margin;
                buttons.Children.Add(migrate);
            }
            if (manager.CanRemove(record))
                buttons.Children.Add(DangerButton("Remove directory", async () =>
                {
                    session.EnsureFilesIdle();
                    var trash = new CheckBox { Content = Ui("Also move the folder to the recycle bin"), IsVisible = manager.CanTrash(record) };
                    if (!await Dialog("Remove directory", Stack(T(record.Path), trash), true, danger: true, confirmLabel: "Remove"))
                        return;
                    session.EnsureFilesIdle();
                    using (session.Reserve(null))
                        await manager.Remove(record, trash.IsChecked == true);
                    await RefreshMinecraftDirectoryDrawer();
                }));
            buttons.Children[0].IsEnabled = !current && Directory.Exists(record.Path);
            body.Children.Add(Card(Stack(
                T(record.Path, 14, true),
                T(current ? "Default installation directory" : "Registered Minecraft directory", 12),
                buttons
            )));
        }
        if (existingScroll != null)
        {
            var offset = existingScroll.Offset;
            existingScroll.Content = body;
            existingScroll.Offset = offset;
            return Task.CompletedTask;
        }
        var close = Btn("Close", () =>
        {
            drawer.IsPaneOpen = false;
            return Task.CompletedTask;
        });
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        var title = T("Manage Minecraft directories", 20, true);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        Grid.SetColumn(close, 1);
        header.Children.Add(close);

        var pane = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            RowSpacing = 12,
            Margin = new Thickness(16),
        };
        pane.Children.Add(header);
        var scroll = new ScrollViewer { Content = body };
        pane.Tag = scroll;
        Grid.SetRow(scroll, 1);
        pane.Children.Add(scroll);
        drawer.OpenPaneLength = Math.Clamp(ClientSize.Width - 32, 280, 540);
        drawer.Pane = pane;
        drawer.IsPaneOpen = true;
        close.Focus();
        return Task.CompletedTask;
    }

    async Task RefreshMinecraftDirectoryDrawer()
    {
        if (route != "instances")
            return;
        var pane = drawer.IsPaneOpen ? drawer.Pane as Grid : null;
        var scroll = pane?.Tag as ScrollViewer;
        await Navigate("instances", preserveDirectoryDrawer: scroll != null);
        if (scroll != null && drawer.IsPaneOpen && ReferenceEquals(drawer.Pane, pane))
            await OpenMinecraftDirectoryDrawer(scroll);
    }

    async Task FirstRun()
    {
        var choice = Choice(
            new[]
            {
                DesktopUpdateInstaller.PackageManaged
                    ? "User data directory"
                    : "Launcher directory",
                "AppData",
                "Custom directory",
            }
        );
        var custom = Input("", "Minecraft directory");
        var body = Stack(choice, custom);
#if WINDOWS81
        var shortcut = new CheckBox { Content = Ui("Create a desktop shortcut for CMCLauncher") };
        body.Children.Add(shortcut);
#endif
        if (!await Dialog("Choose where to create .minecraft", body, true))
            return;
        var path = choice.SelectedIndex switch
        {
            0 => Path.Combine(
                DesktopUpdateInstaller.PackageManaged ? session.Store.Root : session.UserDirectory,
                ".minecraft"
            ),
            1 => Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                ".minecraft"
            ),
            _ => custom.Text ?? "",
        };
        var manager = new MinecraftDirectoryManager(session.Store);
        if (!Directory.Exists(path))
            await manager.Create(path);
        await manager.Select(path);
        session.Store.Config.Settings.MinecraftDirectorySetupPending = false;
        await session.Save();
#if WINDOWS81
        if (shortcut.IsChecked == true)
        {
            try
            {
                DesktopShortcut.Create();
            }
            catch (Exception ex)
            {
                await Error(ex);
            }
        }
#endif
        if (
            await Confirm(
                "Import existing instances",
                "Do you want to import instances from another launcher?"
            )
        )
            await ImportLocal();
    }
}
