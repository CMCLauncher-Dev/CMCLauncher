// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：数据包的  UI  验证部分。
//
// Main  window  (partial):  UI  verification  for  data  packs.
// ============================================================================

using System.IO.Compression;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    async Task VerifyModManagement(Action<bool, string> check, string directory)
    {
        var previousInstance = selected;
        var instance = new Instance { Name = "Mod fixture", GameVersion = "1.21.1", Loader = "fabric" };
        var game = store.GameDirectory(instance);
        var mods = Path.Combine(game, "mods");
        Directory.CreateDirectory(mods);
        foreach (var id in new[] { "alpha", "beta" })
        {
            using var zip = ZipFile.Open(Path.Combine(mods, id + ".jar"), ZipArchiveMode.Create);
            using var metadata = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
            await metadata.WriteAsync($$"""{"id":"{{id}}","name":"{{id}}","version":"1"}""");
        }
        selected = instance;
        store.Config.Instances.Add(instance);
        try
        {
            page = "mods";
            await RenderAsync();
            await contentLoad;
            var recognized = ContentInspectionCache.InspectionCount;
            page = "home";
            await RenderAsync();
            page = "mods";
            await RenderAsync();
            await contentLoad;
            check(ContentInspectionCache.InspectionCount == recognized, "reopening Mods reuses identification");

            var status = AppearanceElements(PageBody).OfType<ComboBox>()
                .Single(combo => combo.Items.Contains(Ui("Has updates")));
            var selections = AppearanceElements(PageBody).OfType<ToggleButton>()
                .ToArray();
            var updateButtons = AppearanceElements(PageBody).OfType<Button>()
                .Where(button => AutomationProperties.GetName(button) == Ui("Update"))
                .ToArray();
            check(selections.Length == 2 && !AppearanceElements(PageBody).OfType<CheckBox>().Any()
                && updateButtons.Length == 2
                && updateButtons.All(b => b.Visibility == Visibility.Collapsed),
                "mod cards have no checkboxes and update icons are hidden before a compatible update is found");
            var info = new FileInfo(Path.Combine(mods, "alpha.jar"));
            modUpdatesByDirectory[game][info.Name] = new(
                info.Name, "fixture", "2", "Fixture 2", info.Length, info.LastWriteTimeUtc);
            status.SelectedIndex = (int)ModStatusFilter.Updates;
            var alpha = selections.Single(
                card => AutomationProperties.GetName(card) == UiFormat("Select {0}", "alpha")
            );
            ((IToggleProvider)new ToggleButtonAutomationPeer(alpha).GetPattern(PatternInterface.Toggle)).Toggle();
            var footer = (Border)ModSelectionFooter.Content;
            Button FooterAction(string name) => AppearanceElements(footer).OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == Ui(name));
            check(updateButtons.Count(b => b.Visibility == Visibility.Visible) == 1
                && ModSelectionFooter.Visibility == Visibility.Visible
                && AppearanceElements(PageBody).OfType<Border>().Any(outline =>
                    ReferenceEquals(outline.BorderBrush, ComboAccentBrush)
                    && !outline.IsHitTestVisible && outline.Visibility == Visibility.Visible)
                && FooterAction("Select all").Content is Viewbox { Child: SymbolIcon { Symbol: Symbol.SelectAll } }
                && FooterAction("Clear selection").Content is Viewbox { Child: SymbolIcon { Symbol: Symbol.ClearSelection } }
                && FooterAction("Update selected").Visibility == Visibility.Visible,
                "selected cards show a highlight and the footer exposes system icons and the available update");

            status.SelectedIndex = (int)ModStatusFilter.All;
            StopPageTransition();
            PageSurface.UpdateLayout();
            await Capture(Path.Combine(directory, "mods-selection.png"), PageSurface);

            status.SelectedIndex = (int)ModStatusFilter.Disabled;
            check(ModSelectionFooter.Visibility == Visibility.Collapsed && selections.All(box => box.IsChecked == false),
                "filtering out a selected mod clears the selection footer");

            status.SelectedIndex = (int)ModStatusFilter.All;
            foreach (var box in selections)
                box.IsChecked = true;
            ((IInvokeProvider)new ButtonAutomationPeer(FooterAction("Disable selected"))
                .GetPattern(PatternInterface.Invoke)).Invoke();
            for (var attempt = 0; attempt < 40 && ModSelectionFooter.Visibility == Visibility.Visible; attempt++)
                await Task.Delay(25);
            check(ContentManager.ListFiles(game, "mod").Count(item => !item.Enabled) == 2,
                "batch disable moves both selected mod files");
        }
        finally
        {
            modStatusFilter = ModStatusFilter.All;
            modUpdatesByDirectory.Remove(game);
            store.Config.Instances.Remove(instance);
            selected = previousInstance;
        }
    }

    internal async Task VerifyDataPackUi(string directory)
    {
        void Check(bool value, string message)
        {
            if (!value)
                throw new Exception(message);
            File.AppendAllText(
                Path.Combine(directory, "passed.txt"),
                message + Environment.NewLine
            );
        }
        await VerifyWindowClientFrame(Check, directory);
        var previousSidebarCollapsed = sidebarCollapsed;
        sidebarCollapsed = false;
        SyncSidebarCollapse(false);
        ApplyPersonalization();
        ((FrameworkElement)Content).UpdateLayout();
        var expandedLogoOrigin = TitleIcon.TransformToVisual(CustomTitleBar)
            .TransformPoint(new Windows.Foundation.Point(0, 0));
        sidebarCollapsed = true;
        ApplySidebarVisuals(true);
        ((FrameworkElement)Content).UpdateLayout();
        var collapseStartLogoOrigin = TitleIcon.TransformToVisual(CustomTitleBar)
            .TransformPoint(new Windows.Foundation.Point(0, 0));
        SyncSidebarCollapse(false);
        ApplyPersonalization();
        ((FrameworkElement)Content).UpdateLayout();
        var collapsedLogoOrigin = TitleIcon.TransformToVisual(CustomTitleBar)
            .TransformPoint(new Windows.Foundation.Point(0, 0));
        var collapsedToggleOrigin = SidebarToggleIcon.TransformToVisual(CustomTitleBar)
            .TransformPoint(new Windows.Foundation.Point(0, 0));
        SetSidebarColumnWidth(
            (SidebarScaledWidth(SidebarCollapsedWidth) + SidebarScaledWidth(SidebarExpandedWidth)) / 2
        );
        ((FrameworkElement)Content).UpdateLayout();
        var midExpandLogoOrigin = TitleIcon.TransformToVisual(CustomTitleBar)
            .TransformPoint(new Windows.Foundation.Point(0, 0));
        SyncSidebarCollapse(false);
        ((FrameworkElement)Content).UpdateLayout();
        Check(TaskManagerButton.Padding.Left == 0 && TaskManagerButton.Padding.Right == 0 &&
            TaskManagerIcon.ActualWidth >= TaskManagerIcon.FontSize &&
            SidebarToggle.Padding.Left == 0 && SidebarToggle.Padding.Right == 0,
            "Collapsed sidebar keeps its icons unclipped after personalization");
        Check(TitleBrandContent.HorizontalAlignment == HorizontalAlignment.Left &&
            Math.Abs(collapseStartLogoOrigin.X - expandedLogoOrigin.X) < 0.5 &&
            Math.Abs(collapseStartLogoOrigin.Y - expandedLogoOrigin.Y) < 0.5 &&
            Math.Abs(collapsedLogoOrigin.Y - expandedLogoOrigin.Y) < 0.5 &&
            Math.Abs(
                (collapsedLogoOrigin.X + TitleIcon.ActualWidth / 2)
                - (collapsedToggleOrigin.X + SidebarToggleIcon.ActualWidth / 2)
            ) <= 1.0 &&
            midExpandLogoOrigin.X >= Math.Min(expandedLogoOrigin.X, collapsedLogoOrigin.X) - 0.5 &&
            midExpandLogoOrigin.X <= Math.Max(expandedLogoOrigin.X, collapsedLogoOrigin.X) + 0.5,
            "Title logo stays aligned without shifting during sidebar collapse and expand");
        sidebarCollapsed = previousSidebarCollapsed;
        SyncSidebarCollapse(false);

        await CaptureTaskbarPreviewAsync((FrameworkElement)Content);
        Check(taskbarPreview is { Width: > 0, Height: > 0 } captured &&
            captured.Pixels.Length == captured.Width * captured.Height * 4,
            "Taskbar preview captures the real launcher window");
        await VerifyOptionsRecoveryUi(Check, directory);
        await VerifySurfaceOpacity(Check);
        await VerifyModManagement(Check, directory);
        page = "toolbox";
        expandedNavigation = "more";
        await RenderAsync();
        await VerifyToolboxFilters(Check, LauncherPlatform.Current.SupportsMemoryOptimization, directory);
        await VerifySeedMapUi(Check, directory);
        foreach (var theme in new[] { "light", "dark" })
        {
            store.Config.Settings.Theme = theme;
            await SwitchLanguage("zh_cn");
            ApplyTheme();
            dataPackBasicDraft = new("", "", Namespace: "my_pack");
            dataPackEntryDraft = CMCLauncher
                .Core.Minecraft.DataPacks.DataPackEntryEditor.StarterEntries()
                .ToList();
            page = "datapack-generator";
            expandedNavigation = "more";
            await RenderAsync();
            T Find<T>(string tag)
                where T : FrameworkElement =>
                Descendants(PageBody).OfType<T>().SingleOrDefault(c => Equals(c.Tag, tag)) ?? throw new InvalidOperationException("Missing control: " + tag);
            void Click(string tag) =>
                (
                    (IInvokeProvider)
                        new ButtonAutomationPeer(Find<Button>(tag)).GetPattern(
                            PatternInterface.Invoke
                        )
                ).Invoke();
            Check(
                !Find<Button>("datapack-previous").IsEnabled
                    && Find<Button>("datapack-export").Visibility == Visibility.Collapsed,
                theme + ": wizard starts on basic information"
            );
            Click("datapack-next");
            Check(
                Descendants(PageBody)
                    .OfType<InfoBar>()
                    .Any(i => i.IsOpen && i.Severity == InfoBarSeverity.Error),
                theme + ": incomplete input produces an inline error"
            );
            Find<TextBox>("datapack-name").Text = "UI fixture";
            Find<ComboBox>("datapack-version").SelectedItem = "1.21.2";
            Click("datapack-next");
            Check(
                Find<Button>("datapack-previous").IsEnabled
                    && Find<Button>("datapack-next").Visibility == Visibility.Visible,
                theme + ": template step is reachable"
            );
            await Task.Delay(100);
            await Capture(Path.Combine(directory, "datapack-" + theme + "-editor.png"));

            Find<TextBox>("datapack-entry-id").Text = "tools/custom";
            Find<TextBox>("datapack-field-result").Text = "minecraft:diamond";
            Find<TextBox>("datapack-field-count").Text = "2";
            Click("datapack-entry-duplicate");
            Check(
                Find<ComboBox>("datapack-entries").Items.Count == 6,
                theme + ": entry can be duplicated"
            );
            Click("datapack-entry-remove");
            Click("datapack-entry-add");
            Click("datapack-entry-remove");
            Find<ComboBox>("datapack-entries").SelectedIndex = 0;
            Find<CheckBox>("datapack-entry-raw").IsChecked = true;
            Check(
                Find<TextBox>("datapack-entry-source").Visibility == Visibility.Visible,
                theme + ": complete source editor expands"
            );
            Find<TextBox>("datapack-entry-source").Text = "{broken";
            Click("datapack-next");
            Check(
                Find<Button>("datapack-export").Visibility == Visibility.Collapsed,
                theme + ": invalid JSON cannot advance"
            );
            Find<TextBox>("datapack-entry-source").Text =
                "{\"type\":\"minecraft:crafting_shapeless\",\"ingredients\":[\"minecraft:dirt\"],\"result\":{\"id\":\"minecraft:diamond\",\"count\":2}}";
            Click("datapack-next");
            Check(
                Find<Button>("datapack-export").Visibility == Visibility.Visible
                    && Find<ComboBox>("datapack-files").Items.Count == 8,
                theme + ": review contains all eight actual generated files"
            );
            await Capture(Path.Combine(directory, "datapack-" + theme + "-preview.png"));
            Click("datapack-previous");
            Click("datapack-previous");
            Check(
                Find<TextBox>("datapack-name").Text == "UI fixture"
                    && Find<Button>("datapack-previous").Visibility == Visibility.Collapsed,
                theme + ": going back preserves inputs"
            );
            Find<TextBox>("datapack-namespace").Text = "../bad";
            Click("datapack-next");
            Check(
                Find<Button>("datapack-export").Visibility == Visibility.Collapsed
                    && Descendants(PageBody).OfType<InfoBar>().Any(i => i.IsOpen),
                theme + ": invalid namespace cannot advance"
            );
            await Capture(Path.Combine(directory, "datapack-" + theme + "-validation.png"));
        }
    }

    async Task VerifySeedMapUi(Action<bool, string> check, string directory)
    {
        page = "seed-map";
        expandedNavigation = "more";
        await RenderAsync();
        T Find<T>(string tag) where T : FrameworkElement =>
            Descendants(PageBody).OfType<T>().Single(control => Equals(control.Tag, tag));
        void Click(string tag) =>
            ((IInvokeProvider)new ButtonAutomationPeer(Find<Button>(tag)).GetPattern(PatternInterface.Invoke)).Invoke();

        var reference = new SeedMap(42, SeedMap.Versions.Count - 1, 2, new(0, 0), SeedMap.DefaultScale);
        check(SeedMap.ParseSeed("abc") == 96354 && SeedMap.ParseSeed(long.MinValue.ToString()) == long.MinValue,
            "seed map parses Java text seeds and signed 64-bit numeric seeds");
        check(reference.Structures.Count > 0 && reference.BiomeAt(.5, .5).Length > 0,
            "seed map engine finds biomes and villages around the origin");
        var marker = reference.Structures[0];
        var mapX = (marker.X - reference.Origin.X) / (double)(SeedMap.Size * reference.Scale);
        var mapZ = (marker.Z - reference.Origin.Z) / (double)(SeedMap.Size * reference.Scale);
        check(reference.StructureAt(mapX, mapZ) == marker, "map marker exposes the predicted structure coordinates");
        var teleportTarget = new SeedMapStructure(-24, 96, 2);
        check(SeedMap.TeleportCommand(teleportTarget, SeedMapDimension.Overworld) == "/execute in minecraft:overworld run tp @s -24 ~ 96"
            && SeedMap.TeleportCommand(teleportTarget, SeedMapDimension.Nether) == "/execute in minecraft:the_nether run tp @s -24 ~ 96"
            && SeedMap.TeleportCommand(teleportTarget, SeedMapDimension.End) == "/execute in minecraft:the_end run tp @s -24 ~ 96",
            "structure TP commands use the map dimension and preserve the player's Y coordinate");

        Find<TextBox>("seed-map-seed").Text = "42";
        Click("seed-map-show");
        var image = Find<Image>("seed-map-image");
        for (var attempt = 0; attempt < 100 && image.Source == null; attempt++)
            await Task.Delay(50);
        var locations = Find<ComboBox>("seed-map-structures");
        var raster = image.Source as Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap;
        check(raster != null && raster.PixelWidth > raster.PixelHeight,
            "seed map renders a wide viewport");
        check(raster!.PixelHeight >= 256, "seed map renders at doubled sample resolution");
        reference = new SeedMap(42, SeedMap.Versions.Count - 1, 2, new(0, 0), SeedMap.DefaultScale,
            raster!.PixelWidth / SeedMap.DisplayDetail, raster.PixelHeight / SeedMap.DisplayDetail);
        marker = reference.Structures[0];
        check(locations.Items.Count == reference.Structures.Count,
            "seed map displays the raster and lists predicted village positions");
        locations.SelectedIndex = 0;
        check(locations.SelectedItem?.ToString()?.Contains($"X {marker.X} · Z {marker.Z}") == true,
            "the structure list shows precise X and Z coordinates");
        var firstImage = image.Source;
        Click("seed-map-Zoom in");
        for (var attempt = 0; attempt < 100 && ReferenceEquals(firstImage, image.Source); attempt++)
            await Task.Delay(50);
        check(!ReferenceEquals(firstImage, image.Source), "zoom redraws the seed map");
        var zoomedImage = image.Source;
        Find<ComboBox>("seed-map-filter").SelectedIndex = SeedMap.AllStructures;
        for (var attempt = 0; attempt < 150 && ReferenceEquals(zoomedImage, image.Source); attempt++)
            await Task.Delay(50);
        var allCount = locations.Items.Count;
        check(!ReferenceEquals(zoomedImage, image.Source) && allCount > 1,
            "all structures draws multiple predicted locations");
        Find<TextBox>("seed-map-search").Text = locations.Items[0].ToString()!.Split(" · ")[0];
        for (var attempt = 0; attempt < 40 && locations.Items.Count == allCount; attempt++)
            await Task.Delay(25);
        check(locations.Items.Count > 0 && locations.Items.Count < allCount,
            "structure search narrows the results by name");
        await Capture(Path.Combine(directory, "seed-map.png"));

        Find<TextBox>("seed-map-search").Text = "";
        var dimension = Find<ComboBox>("seed-map-dimension");
        var filter = Find<ComboBox>("seed-map-filter");
        var overworldImage = image.Source;
        dimension.SelectedIndex = 1;
        for (var attempt = 0; attempt < 150 && ReferenceEquals(overworldImage, image.Source); attempt++)
            await Task.Delay(50);
        check(!ReferenceEquals(overworldImage, image.Source)
            && filter.Items.Contains(Ui("Nether fortress"))
            && !filter.Items.Contains(Ui("Village")),
            "Nether dimension redraws the map and offers Nether structures");
        await Capture(Path.Combine(directory, "seed-map-nether.png"));

        var netherImage = image.Source;
        dimension.SelectedIndex = 2;
        for (var attempt = 0; attempt < 150 && ReferenceEquals(netherImage, image.Source); attempt++)
            await Task.Delay(50);
        check(!ReferenceEquals(netherImage, image.Source)
            && filter.Items.Contains(Ui("End city"))
            && !filter.Items.Contains(Ui("Nether fortress")),
            "End dimension redraws the map and offers End structures");
    }
}
