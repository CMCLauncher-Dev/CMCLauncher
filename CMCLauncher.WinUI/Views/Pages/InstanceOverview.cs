using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    bool updatingModpack;

    async Task UpdateInstanceModpack(Instance instance, FrameworkElement anchor)
    {
        EnsureGameFilesIdle();
        var picker = new DesktopFileOpenPicker();
        DesktopPicker.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add(".mrpack");
        picker.FileTypeFilter.Add(".zip");
        var file = await picker.PickSingleFileAsync();
        if (file == null || !await ConfirmPop(anchor, Ui("Incremental modpack update"),
            Text(Ui("Apply the selected pack to this instance? Saves and personal game settings are kept.")),
            Ui("Incremental modpack update")))
            return;
        EnsureGameFilesIdle();
        if (updatingModpack)
            throw new InvalidOperationException(Ui("Wait for the modpack update to finish."));
        ModpackUpdateResult? result = null;
        updatingModpack = true;
        try
        {
            await Run(async ct =>
            {
                result = await Task.Run(() => modrinth.UpdatePack(instance, file.Path, ct), ct);
            }, Ui("Incremental modpack update"), showSuccessToast: false);
        }
        finally { updatingModpack = false; }
        if (result != null)
        {
            Render();
            Report(UiFormat("Modpack updated. Added {0}, replaced {1}, removed {2}, unchanged {3}.",
                result.Added, result.Replaced, result.Removed, result.Unchanged));
        }
    }

    // Separate identity, file access and destructive actions without adding another navigation layer.
    void InstanceOverview(Instance instance)
    {
        var details = new StackPanel { Spacing = 6 };
        var title = Text(instance.Name, 20, true);
        title.MaxLines = 2;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        details.Children.Add(title);
        details.Children.Add(
            Text($"Minecraft {instance.GameVersion} · {LoaderCategory(instance.Loader)}", 13)
        );
        details.Children.Add(
            Text(
                instance.Description.Length == 0 ? Ui("No description yet.") : instance.Description,
                13
            )
        );
        var identity = new Grid { ColumnSpacing = 14 };
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        identity.ColumnDefinitions.Add(new ColumnDefinition());
        identity.Children.Add(
            new Border
            {
                Width = 56,
                Height = 56,
                VerticalAlignment = VerticalAlignment.Top,
                Child = InstanceIcon(instance),
            }
        );
        Grid.SetColumn(details, 1);
        identity.Children.Add(details);
        var summary = new StackPanel { Spacing = 14 };
        summary.Children.Add(identity);
        summary.Children.Add(
            Buttons(
                Action(Ui("Edit name"), async (_, _) => await EditInstance("name")),
                Action(Ui("Edit description"), async (_, _) => await EditInstance("description")),
                Action(Ui("Edit icon"), async (_, _) => await EditInstance("icon"))
            )
        );
        var summaryCard = Card(summary);
        summaryCard.Tag = "instance-overview";
        PageBody.Children.Add(summaryCard);

        var folder = new StackPanel { Spacing = 10 };
        folder.Children.Add(Text(Ui("Game directory"), 15, true));
        var path = Text(store.GameDirectory(instance), 12);
        path.IsTextSelectionEnabled = true;
        path.TextWrapping = TextWrapping.Wrap;
        folder.Children.Add(path);
        folder.Children.Add(
            Buttons(
                Action(
                    Ui("Open folder [context 293]"),
                    (_, _) => OpenFolder(store.GameDirectory(instance))
                )
            )
        );
        var folderCard = Card(folder);
        folderCard.Tag = "instance-directory";
        PageBody.Children.Add(folderCard);

        var management = new StackPanel { Spacing = 10 };
        management.Children.Add(Text(Ui("Version management"), 15, true));
        var debug = new ToggleSwitch
        {
            Header = Ui("Instance debug mode"),
            IsOn = instance.DebugMode,
            Tag = "instance-debug-mode",
            OnContent = Ui("context.settingspage.on"),
            OffContent = Ui("Off"),
        };
        debug.Toggled += async (_, _) =>
        {
            instance.DebugMode = debug.IsOn;
            try { await store.Save(); }
            catch (Exception ex) { await Error(ex); }
        };
        management.Children.Add(debug);
        if (LauncherPlatform.Current.SupportsMemoryOptimization)
        {
            var memoryOptimization = new ComboBox
            {
                Header = Ui("Optimize memory before launching"),
                ItemsSource = new[] { Ui("Follow launcher settings"), Ui("context.settingspage.on"), Ui("Off") },
                SelectedIndex = instance.OptimizeMemoryBeforeLaunch switch { true => 1, false => 2, _ => 0 },
            };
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
                try { await store.Save(); }
                catch (Exception ex) { await Error(ex); }
            };
            management.Children.Add(memoryOptimization);
        }
        management.Children.Add(
            Buttons(
                Action(Ui("Incremental modpack update"),
                    async (sender, _) => await UpdateInstanceModpack(instance, (FrameworkElement)sender)),
                Action(
                    Ui("Export modpack"),
                    (_, _) =>
                    {
                        page = "modpack-export";
                        Render();
                    }
                ),
                VersionDeleteButton(
                    Action(
                        Ui("Delete version"),
                        async (sender, _) =>
                            await ConfirmDeleteInstance(instance, (FrameworkElement)sender)
                    )
                )
            )
        );
        var managementCard = Card(management);
        managementCard.Tag = "instance-management";
        PageBody.Children.Add(managementCard);
        PageBody.Children.Add(OptionsBackupCard(instance));
        var servers = new StackPanel { Spacing = 10 };
        servers.Children.Add(Text(Ui("Saved servers"), 15, true));
        servers.Children.Add(Action("Show servers", async (_, _) =>
        {
            var list = await Task.Run(() => SavedServers.Read(store.GameDirectory(instance)));
            while (servers.Children.Count > 2) servers.Children.RemoveAt(2);
            if (list.Count == 0) servers.Children.Add(Text(Ui("No saved servers"), 13));
            foreach (var server in list)
            {
                var row = new StackPanel { Spacing = 4 };
                row.Children.Add(Text(server.Name, 14, true));
                row.Children.Add(Text(server.Address, 13));
                row.Children.Add(Action("Copy address", (_, _) =>
                {
                    if (!DesktopClipboard.TrySetText(WinRT.Interop.WindowNative.GetWindowHandle(this), server.Address, out var error))
                        throw new IOException(error);
                }));
                servers.Children.Add(CompactCard(row));
            }
        }));
        PageBody.Children.Add(Card(servers));
    }
}
