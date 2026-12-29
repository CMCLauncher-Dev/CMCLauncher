// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：UI  验证部分，提供界面自动化验证的支撑逻辑。
//
// Main  window  (partial):  the  UI  verification  part,  providing
// supporting  logic  for  automated  UI  verification.
// ============================================================================

using System.Net;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    readonly VerificationHandler verificationTransport = new();

    // The verification window uses an isolated store and rejects every unplanned network request.
    async Task VerifyUi()
    {
        Directory.CreateDirectory(VerificationDirectory!);
        var checks = new List<string>();
        try
        {
            ShowGameCrash(new("Crash window fixture", 7, "Crash log fixture", null));
            var crashWindow = OwnedWindows.Single(window => window.Title == Ui("The game crashed"));
            if (!crashWindow.IsVisible || ReferenceEquals(crashWindow, this))
                throw new IOException("The crash report did not open in its own visible window.");
            crashWindow.Close();
            if (gameCrashWindowsOpen != 0)
                throw new IOException("Closing the crash window left it registered.");
            checks.Add("PASS game crash report opens and closes in a separate native window");

            var icon = IconGlyph("\uE80F", 18);
            if (!FontManager.Current.TryGetGlyphTypeface(new Typeface(icon.FontFamily), out var iconTypeface)
                || iconTypeface.FamilyName != "CMC Launcher Icons" || iconTypeface.GetGlyph('\uE80F') == 0)
                throw new IOException("The bundled WinUI icon font could not be loaded.");
            if (!FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily(BundledTextFont)), out var textTypeface)
                || textTypeface.FamilyName != "Inter" || textTypeface.GetGlyph('A') == 0)
                throw new IOException("The bundled text font fallback could not be loaded.");
            checks.Add("PASS bundled WinUI icon font and Inter fallback");
            if (OperatingSystem.IsLinux())
            {
                foreach (
                    var (text, culture) in new[]
                    {
                        ("设置实例资源存档日本語", "zh-CN"),
                        ("العربية", "ar"),
                    }
                )
                foreach (var character in text.Distinct())
                {
                    if (
                        !FontManager.Current.TryMatchCharacter(
                            character,
                            FontStyle.Normal,
                            FontWeight.Normal,
                            FontStretch.Normal,
                            FontFamily.Default,
                            System.Globalization.CultureInfo.GetCultureInfo(culture),
                            out var matched
                        )
                        || !FontManager.Current.TryGetGlyphTypeface(matched, out var glyphs)
                        || glyphs.GetGlyph(character) == 0
                    )
                        throw new IOException(
                            "Missing interface font glyph: U+"
                                + ((int)character).ToString("X4")
                                + ". Install Noto CJK and Arabic fonts."
                        );
                }
                checks.Add("PASS Linux CJK and Arabic interface font glyphs are available");
            }
            if (
                ConstrainWindowPosition(
                    new PixelPoint(2800, 1800),
                    new PixelRect(0, 0, 3024, 1890),
                    2,
                    new Size(1000, 700)
                ) != new PixelPoint(1024, 490)
                || ConstrainWindowPosition(
                    new PixelPoint(-100, 1300),
                    new PixelRect(-2560, 0, 2560, 1440),
                    1.5,
                    new Size(1000, 700)
                ) != new PixelPoint(-1500, 390)
                || ConstrainWindowPosition(
                    new PixelPoint(1800, 1000),
                    new PixelRect(0, 0, 1920, 1080),
                    1,
                    new Size(1000, 700)
                ) != new PixelPoint(920, 380)
            )
                throw new IOException(
                    "Restored window position does not respect screen scaling or negative monitor coordinates."
                );
            checks.Add("PASS Retina and mixed-DPI window restore stays inside the working area");
            gameCatalog = [new("1.21.1", "release")];
            session.Store.Config.Settings.LauncherLanguage = "en_us";
            BuildNavigation();
            await Navigate("toolbox");
            bool HasDeveloperEntry() => pageContent.GetVisualDescendants().OfType<Button>()
                .Any(button => Equals(button.Tag, "toolbox-open:developer-ui"));
            if (HasDeveloperEntry() || navigationButtons.ContainsKey("developer-ui"))
                throw new IOException("Developer UI should be hidden by default.");
            await Navigate("settings");
            var developerToggle = pageContent.GetVisualDescendants().OfType<ToggleSwitch>()
                .Single(toggle => Equals(toggle.Tag, "developer-mode"));
            developerToggle.IsChecked = true;
            if (navigationButtons.ContainsKey("developer-ui") != HasTool("developer-ui"))
                throw new IOException("Enabling developer mode should immediately add the More menu entry.");
            developerToggle.IsChecked = false;
            if (navigationButtons.ContainsKey("developer-ui"))
                throw new IOException("Disabling developer mode should immediately remove the More menu entry.");
            developerToggle.IsChecked = true;
            await Navigate("toolbox");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            if (HasTool("developer-ui"))
            {
                if (!HasDeveloperEntry())
                    throw new IOException("Developer UI entry is missing when developer mode is enabled.");
                await Navigate("developer-ui");
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                var uiSources = DescribeUi();
                var uiOutput = await WriteUiExport(VerificationDirectory!, uiSources, null, false);
                if (!Directory.EnumerateFiles(Path.Combine(uiOutput, "assets"), "*.svg").Any()
                    || !Directory.EnumerateFiles(Path.Combine(uiOutput, "assets"), "*.png").Any())
                    throw new IOException("Developer UI did not produce independent vector and raster assets.");
                checks.Add("PASS developer mode refreshes the More menu and exports the live visual tree");
                var batch = await CaptureUiBatch(VerificationDirectory!, ["developer-ui", "settings"], CancellationToken.None);
                using (var batchIndex = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(batch.Directory, "batch.json"))))
                {
                    var exported = batchIndex.RootElement.GetProperty("pages");
                    if (batch.Completed != 2 || route != "developer-ui" || exported[1].GetProperty("views").GetArrayLength() < 2)
                        throw new IOException("Batch export should capture both routes and scroll settings, then restore the developer page.");
                }
                checks.Add("PASS batch UI export covers scrolling pages and restores the original route");
            }
            session.Store.Config.Settings.DeveloperMode = false;
            BuildNavigation();
            await Navigate("toolbox");
            if (marketAnchor?.Parent is not Grid toolbar ||
                !toolbar.Children.OfType<TextBox>().Any(box => Equals(box.Tag, "toolbox-search")) ||
                Grid.GetColumn(marketAnchor) != 1)
                throw new IOException("The plugin market button must share the toolbox search row.");
            ToggleMarket(loadCatalog: false);
            await Task.Delay(50);
            var openMarket = marketLayer ?? throw new IOException("The plugin market did not open.");
            var marketSearch = openMarket.GetVisualDescendants().OfType<TextBox>()
                .Single(box => Equals(box.Tag, "plugin-market-search"));
            var updateTab = openMarket.GetVisualDescendants().OfType<RadioButton>()
                .Single(tab => Equals(tab.Tag, "plugin-tab:2"));
            marketSearch.Text = "fixture";
            updateTab.IsChecked = true;
            await Task.Yield();
            ToggleMarket(loadCatalog: false);
            if (marketLayer is not null)
                throw new IOException("The plugin market did not close.");
            ToggleMarket(loadCatalog: false);
            if (Market.Query != "fixture" || Market.Tab != 2 || marketLayer is null)
                throw new IOException("The plugin market must preserve its search query and active tab.");
            CloseMarket(false);
            Market.Query = "";
            Market.Tab = 0;
            checks.Add("PASS plugin market search row, drawer toggle, tabs and retained query");
            if (HasTool("instance-transfer"))
            {
                await Navigate("instance-transfer");
                if (pageBack.Child is not Button transferBack
                    || transferBack.Content is not TextBlock { Text: "\uE72B" }
                    || transferBack.Parent is not Border { Parent: Grid header }
                    || Grid.GetColumn(header.Children[1]) != 1)
                    throw new IOException("Instance transfer needs an arrow beside its page title.");
                transferBack.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                if (route != "toolbox" || pageBack.Child != null)
                    throw new IOException("Instance transfer back should return to the toolbox and clear the arrow.");
                checks.Add("PASS instance transfer header back arrow returns to the toolbox");
            }
            var instance = new Instance
            {
                Id = "ui-fixture",
                Name = "UI fixture",
                GameVersion = "1.21.1",
                Loader = "neoforge",
                Directory = Path.Combine(VerificationDirectory!, "fixture"),
            };
            Directory.CreateDirectory(instance.Directory);
            Directory.CreateDirectory(Path.Combine(instance.Directory, "schematics"));
            Directory.CreateDirectory(Path.Combine(instance.Directory, "mods"));
            using (
                var zip = System.IO.Compression.ZipFile.Open(
                    Path.Combine(instance.Directory, "mods", "fixture.jar"),
                    System.IO.Compression.ZipArchiveMode.Create
                )
            )
            {
                using (var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open()))
                    writer.Write(
                        "{\"schemaVersion\":1,\"id\":\"ui_fixture\",\"name\":\"Fixture mod\",\"version\":\"1.0\",\"icon\":\"icon.png\"}"
                    );
                var logo = Directory
                    .EnumerateFiles(
                        Path.Combine(AppContext.BaseDirectory, "assets", "about"),
                        "*.png"
                    )
                    .First();
                using var input = File.OpenRead(logo);
                using var output = zip.CreateEntry("icon.png").Open();
                input.CopyTo(output);
            }
            Directory.CreateDirectory(Path.Combine(instance.Directory, "saves", "Fixture"));
            await File.WriteAllBytesAsync(
                Path.Combine(instance.Directory, "saves", "Fixture", "level.dat"),
                [1, 2, 3]
            );
            session.Store.Config.Instances.Clear();
            session.Store.Config.Instances.Add(instance);
            session.Selected = instance;
            foreach (
                var page in new[]
                {
                    "home",
                    "instances",
                    "downloads",
                    "mod",
                    "modpack",
                    "resourcepack",
                    "shader",
                    "datapack",
                    "world",
                    "blueprints",
                    "settings",
                    "appearance",
                    "java",
                    "accounts",
                    "logs",
                    "toolbox",
                    "datapack-generator",
                    "terracotta",
                    "frpc",
                    "pfp",
                    "stats",
                    "tasks",
                    "about",
                }
            )
            {
                if (page is "datapack-generator" or "frpc" or "pfp" && !HasTool(page))
                    continue;
                var errors = session.Logs.Count(line => line.Contains("ERROR"));
                await Navigate(page);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                if (
                    pageContent.Content is not Control
                    || session.Logs.Count(line => line.Contains("ERROR")) != errors
                )
                    throw new IOException("Page failed: " + page);
                checks.Add("PASS " + page);
            }
            await Navigate("appearance");
            var scrollToggle = pageContent
                .GetVisualDescendants()
                .OfType<ToggleSwitch>()
                .Single(toggle => toggle.Tag?.ToString() == "show-scrollbars");
            if (
                scrollToggle.Parent is not Grid glassRow
                || glassRow.Children.FirstOrDefault() != scrollToggle
                || glassRow.Parent is not StackPanel controls
                || controls.Children.FirstOrDefault() != glassRow
            )
                throw new IOException("Scrollbar toggle is not at the top of the controls card.");
            scrollToggle.IsChecked = true;
            global::Avalonia.Controls.Primitives.ScrollBar? scrollBar = null;
            // Saving the preference and measuring a newly navigated page complete asynchronously.
            // Wait for the actual state instead of assuming a runner can finish both within 120 ms.
            for (var attempt = 0; attempt < 100; attempt++)
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                scrollBar = this.GetVisualDescendants()
                    .OfType<global::Avalonia.Controls.Primitives.ScrollBar>()
                    .FirstOrDefault(bar =>
                        bar.Orientation == global::Avalonia.Layout.Orientation.Vertical
                        && bar.Maximum > 0
                        && bar.Opacity == 1
                    );
                if (
                    scrollBar != null
                    && new Store(session.Store.Root).Config.Settings.ShowScrollBars
                )
                    break;
                await Task.Delay(50);
            }
            if (scrollBar == null)
                throw new IOException(
                    "Enabled scrollbar did not complete layout within five seconds."
                );
            if (
                !scrollBar.IsHitTestVisible
                || !new Store(session.Store.Root).Config.Settings.ShowScrollBars
            )
                throw new IOException("Scrollbar visibility did not update or persist.");
            var scrollThumb = scrollBar
                .GetVisualDescendants()
                .OfType<global::Avalonia.Controls.Primitives.Thumb>()
                .First();
            if (Math.Abs(scrollThumb.Bounds.Width - 4) > .1)
                throw new IOException(
                    "Scrollbar thumb is not four pixels wide: " + scrollThumb.Bounds.Width
                );
            scrollToggle.IsChecked = false;
            for (
                var attempt = 0;
                attempt < 100 && (scrollBar.Opacity != 0 || scrollBar.IsHitTestVisible);
                attempt++
            )
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                await Task.Delay(50);
            }
            if (scrollBar.Opacity != 0 || scrollBar.IsHitTestVisible)
                throw new IOException("Disabled scrollbars remained visible or intercepted input.");
            checks.Add("PASS scrollbar preference position, live visibility and persistence");
            var savedLayout = session.Store.Config.Settings.InstanceView;
            session.Store.Config.Settings.InstanceView = "tile";
            await Navigate("instances");
            var instanceLayout = pageContent
                .GetVisualDescendants()
                .OfType<ComboBox>()
                .Single(combo => combo.Name == "InstanceLayout");
            if (instanceLayout.SelectedIndex != 1)
                throw new IOException("WinUI tile layout was not restored by Avalonia.");
            async Task WaitForSavedInstanceLayout(string expected)
            {
                // Wait for the selection handler to replace settings.json before opening it on Windows.
                await instanceLayoutSave.WaitAsync(TimeSpan.FromSeconds(5));
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                string actual;
                do
                {
                    // 构造 Store 可能迁移并重写配置。测试只读快照，避免覆盖正在等待的保存结果。
                    // Loading a Store also migrates and rewrites settings. Poll a read-only
                    // snapshot so verification cannot overwrite the save it is waiting for.
                    await using (var snapshot = new FileStream(
                        Path.Combine(session.Store.Root, "settings.json"), FileMode.Open,
                        FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, useAsync: true))
                    {
                        var config = await System.Text.Json.JsonSerializer.DeserializeAsync<Configuration>(
                            snapshot, Store.JsonOptions);
                        actual = config!.Settings.InstanceView;
                    }
                    if (actual == expected)
                        return;
                    await Task.Delay(25);
                } while (elapsed.Elapsed < TimeSpan.FromSeconds(5));

                throw new IOException(
                    $"Avalonia instance layout did not persist as '{expected}'; saved value was '{actual}'."
                );
            }
            instanceLayout.SelectedIndex = 0;
            await WaitForSavedInstanceLayout("list");
            instanceLayout.SelectedIndex = 1;
            await WaitForSavedInstanceLayout("tile");
            session.Store.Config.Settings.InstanceView = savedLayout;
            checks.Add("PASS instance layout reads and writes the shared WinUI tile setting");
            await VerifyGameDownloadSteps(checks);
            await VerifyHomeDashboard(checks);
            await VerifyAccountAvatar(checks);
            await VerifyAccountSelection(checks);
            await VerifyNavigationLocales(checks);
            VerifyLiveTheme(checks);
            await VerifyAppearanceSelection(checks);
            await Navigate("mod");
            foreach (var input in pageContent.GetVisualDescendants().OfType<TextBox>())
                input.Text = "typing must not search";
            await Task.Delay(150);
            if (verificationTransport.Requests != 0)
                throw new IOException("Navigation or input unexpectedly issued a request.");
            checks.Add("PASS input and navigation do not search");
            if (session.Terracotta.Installed != null || session.Terracotta.Connected)
                throw new IOException(
                    "Toolbox navigation unexpectedly installed or started Terracotta."
                );
            checks.Add("PASS toolbox does not install or start Terracotta");
            var search = pageContent
                .GetVisualDescendants()
                .OfType<Button>()
                .Single(b => b.Content?.ToString() == "Search");
            search.RaiseEvent(
                new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)
            );
            search.RaiseEvent(
                new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)
            );
            await Task.Delay(250);
            if (verificationTransport.Requests != 1)
                throw new IOException("Repeated search clicks were not coalesced.");
            checks.Add("PASS explicit search and duplicate-click suppression");
            await CommunityDetails(
                new SearchResult("ui-project", "Detail fixture", "Fixture", "mod", ""),
                "mod"
            );
            var showDependencies = pageContent
                .GetVisualDescendants()
                .OfType<Button>()
                .Single(button => button.Content?.ToString() == Ui("Show dependencies"));
            showDependencies.RaiseEvent(
                new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)
            );
            for (
                var i = 0;
                i < 40
                    && !pageContent
                        .GetVisualDescendants()
                        .OfType<TextBlock>()
                        .Any(text => text.Text == Ui("No dependencies declared."));
                i++
            )
                await Task.Delay(25);
            if (
                !pageContent
                    .GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Any(text => text.Text == Ui("No dependencies declared."))
            )
                throw new IOException(
                    "Dependencies were not expanded inline on the resource detail page."
                );
            checks.Add("PASS community details expand dependency declarations inline");
            await Navigate("mod");
            var operation = new ViewModels.OperationState("Fixture task");
            if (operation.HasReceived)
                throw new IOException("Local task displayed network bytes.");
            operation.AddReceived(4096);
            operation.Progress = 42;
            if (!operation.HasReceived || operation.Percent != 42)
                throw new IOException("Task progress did not update.");
            operation.Finish();
            if (operation.IsRunning || operation.IsIndeterminate)
                throw new IOException("Completed task remained active.");
            session.Operations.Insert(0, operation);
            checks.Add("PASS task progress and terminal state");
            await InstanceSettings();
            if (
                pageContent
                    .GetVisualDescendants()
                    .OfType<WrapPanel>()
                    .Single(p => p.Name == "InstanceTabs")
                    .Children.Count != 7
            )
                throw new IOException(
                    "Instance settings omit the shared tabs or compatible schematics."
                );
            checks.Add("PASS instance settings and conditional schematic tab");
            await ContentPage(instance, "mod");
            for (
                var i = 0;
                i < 40
                    && !pageContent
                        .GetVisualDescendants()
                        .OfType<Image>()
                        .Any(image => image.Source != null);
                i++
            )
                await Task.Delay(25);
            if (
                !pageContent
                    .GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Any(text => text.Text == "Fixture mod")
                || !pageContent
                    .GetVisualDescendants()
                    .OfType<Image>()
                    .Any(image => image.Source != null)
            )
                throw new IOException(
                    "Visible installed mods did not load shared metadata and icons."
                );
            var modSearch = pageContent
                .GetVisualDescendants()
                .OfType<TextBox>()
                .Single(input => input.Name == "InstalledModSearch");
            modSearch.Text = "does-not-match";
            var modFind = pageContent
                .GetVisualDescendants()
                .OfType<Button>()
                .Single(button => button.Name == "InstalledModSearchButton");
            modFind.RaiseEvent(
                new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)
            );
            await Task.Delay(150);
            if (pageContent.GetVisualDescendants().OfType<ListBox>().Single().ItemCount != 0)
                throw new IOException("Installed-mod search failed to filter by metadata.");
            modSearch.Text = "Fixture mod";
            modFind.RaiseEvent(
                new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)
            );
            await Task.Delay(150);
            if (pageContent.GetVisualDescendants().OfType<ListBox>().Single().ItemCount != 1)
                throw new IOException("Installed-mod search only matched filenames.");
            installedModQuery = "";
            checks.Add("PASS virtualized mod management, cached icons and metadata search");
            await WorldsPage(instance);
            checks.Add("PASS world management");
            await WorldBackupsPage(instance);
            checks.Add("PASS world backups");
            await SchematicsPage(instance);
            checks.Add("PASS schematic tree");
            await ExportPackPage(instance);
            checks.Add("PASS modpack export");
            await VerifyTaskShell(checks);
            await VerifyStatsParity(checks);
            if (HasTool("frpc")) await VerifyFrpcParity(checks);
            if (HasTool("pfp")) await VerifyPfpParity(checks);
            if (HasTool("datapack-generator")) await VerifyDataPackParity(checks);
            await VerifyCommunityFilterParity(checks);

            foreach (var theme in new[] { "light", "dark" })
            {
                session.Store.Config.Settings.Theme = theme;
                ApplyTheme();
                await Navigate("settings");
                await Task.Delay(120);
                using var bitmap = new RenderTargetBitmap(new PixelSize((int)Width, (int)Height));
                bitmap.Render(this);
                bitmap.Save(Path.Combine(VerificationDirectory!, theme + ".png"));
                checks.Add("PASS " + theme + " rendering");
            }
            await File.WriteAllLinesAsync(
                Path.Combine(VerificationDirectory!, "passed.txt"),
                checks
            );
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(
                Path.Combine(VerificationDirectory!, "failure.txt"),
                ex.ToString()
            );
            Environment.ExitCode = 1;
        }
        Close();
    }

    async Task VerifyAppearanceSelection(List<string> checks)
    {
        var settings = session.Store.Config.Settings;
        var previousLanguage = settings.LauncherLanguage;
        var previousPreset = settings.ColorPreset;
        try
        {
            settings.LauncherLanguage = "zh_cn";
            settings.ColorPreset = "native";
            await Navigate("settings");
            var toggles = pageContent.GetVisualDescendants().OfType<ToggleSwitch>().ToArray();
            var memory = toggles.Single(t => t.Content?.ToString() == Ui("Automatic memory allocation"));
            if (memory.OnContent?.ToString() != "自动分配" || memory.OffContent?.ToString() != "手动设置"
                || toggles.Any(t => t.OnContent?.ToString() == "On" || t.OffContent?.ToString() == "Off"))
                throw new IOException("Settings switches lost their localized state labels.");
            checks.Add("PASS localized switch labels and automatic/manual memory states");
            await Navigate("appearance");
            var controls = pageContent.GetVisualDescendants().ToArray();
            var presets = controls.OfType<ComboBox>().Single(c => c.SelectedItem is ThemePreset);
            var items = presets.Items.OfType<ThemePreset>().ToDictionary(p => p.Id);
            if (pageTitle.Text != "个性化" || Ui(items["cream"].DisplayName) != "奶油白"
                || controls.OfType<ToggleSwitch>().Any(toggle =>
                    toggle.OnContent?.ToString() != Ui("context.settingspage.on")
                    || toggle.OffContent?.ToString() != Ui("Off")))
                throw new IOException("The Chinese appearance page has untranslated controls.");
            presets.SelectedItem = items["cream"];
            if (settings.ColorPreset != "cream" || !Classes.Contains("custom-appearance"))
                throw new IOException("Selecting a theme preset did not apply immediately.");
            presets.SelectedItem = items["custom"];
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            if (!pageContent.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text == Ui("Edit colors") && text.IsEffectivelyVisible))
                throw new IOException("The custom palette editor did not open.");
            presets.SelectedItem = items["native"];
            for (var attempt = 0; attempt < 100; attempt++)
            {
                if (new Store(session.Store.Root).Config.Settings.ColorPreset == "native")
                    break;
                await Task.Delay(25);
            }
            if (new Store(session.Store.Root).Config.Settings.ColorPreset != "native"
                || pageContent.GetVisualDescendants().OfType<TextBlock>()
                    .Any(text => text.Text == Ui("Edit colors") && text.IsEffectivelyVisible))
                throw new IOException("The native theme did not persist or hide the custom palette.");
            checks.Add("PASS live localized appearance selection and persistence");
        }
        finally
        {
            settings.LauncherLanguage = previousLanguage;
            settings.ColorPreset = previousPreset;
            await session.Save();
            ApplyTheme();
        }
    }

    void VerifyLiveTheme(List<string> checks)
    {
        var settings = session.Store.Config.Settings;
        var preset = settings.ColorPreset;
        var mode = settings.Theme;
        var light = settings.CustomLightColors;
        var dark = settings.CustomDarkColors;
        var input = Input("Theme fixture");
        var choice = Choice(new[] { "Theme fixture" });
        var number = Number(1, 0, 10);
        var card = Card(Stack(input, choice, number));
        var previousContent = pageContent.Content;
        pageContent.Content = card;
        var background = card.Background;
        var icon = NavigationIcon(LauncherNavigation.BoxIcon);
        var stroke = icon.Stroke;
        try
        {
            settings.ColorPreset = "custom";
            settings.CustomLightColors = new()
            {
                ["surface"] = "#F0FFF1",
                ["border"] = "#557755",
                ["accent"] = "#228833",
                ["text"] = "#112211",
            };
            settings.CustomDarkColors = new()
            {
                ["surface"] = "#112211",
                ["border"] = "#668866",
                ["accent"] = "#77CC88",
                ["text"] = "#DDF6DD",
            };
            settings.Theme = "light";
            ApplyTheme();
            if (
                ((SolidColorBrush)card.Background!).Color != Color.Parse("#F0FFF1")
                || ((SolidColorBrush)Accent).Color != Color.Parse("#228833")
            )
                throw new IOException("Light custom theme did not reach existing controls.");
            settings.Theme = "dark";
            ApplyTheme();
            if (
                !ReferenceEquals(background, card.Background)
                || ((SolidColorBrush)card.Background!).Color != Color.Parse("#112211")
                || !ReferenceEquals(stroke, icon.Stroke)
                || ((SolidColorBrush)icon.Stroke!).Color != Color.Parse("#DDF6DD")
            )
                throw new IOException("Theme changes required rebuilding cards or icons.");
            checks.Add(
                "PASS existing cards, borders, accents and icons update without page reconstruction"
            );
            card.UpdateLayout();
            if (
                !ReferenceEquals(choice.Background, controlSurfaceBrush)
                || !ReferenceEquals(input.BorderBrush, borderBrush)
                || !ReferenceEquals(number.Foreground, textBrush)
                || choice.CornerRadius != new CornerRadius(6)
                || ((SolidColorBrush)choice.BorderBrush!).Color != Color.Parse("#668866")
            )
                throw new IOException("Custom theme does not reach editable controls.");
            settings.ColorPreset = "native";
            ApplyTheme();
            if (ReferenceEquals(choice.Background, controlSurfaceBrush))
                throw new IOException("Native preset retained custom control styling.");
            checks.Add(
                "PASS text, combo and numeric controls follow live theme colors and release native styling"
            );
        }
        finally
        {
            pageContent.Content = previousContent;
            settings.ColorPreset = preset;
            settings.Theme = mode;
            settings.CustomLightColors = light;
            settings.CustomDarkColors = dark;
            ApplyTheme();
        }
    }

    async Task VerifyAccountSelection(List<string> checks)
    {
        var saved = session.Store.Config.Accounts.ToArray();
        var selected = session.Account;
        var unverified = new Account
        {
            Type = "microsoft",
            Name = "Unverified fixture",
            Uuid = Guid.NewGuid().ToString("N"),
        };
        try
        {
            session.Store.Config.Accounts.Clear();
            session.Store.Config.Accounts.Add(unverified);
            await Navigate("accounts");
            var use = pageContent
                .GetVisualDescendants()
                .OfType<Button>()
                .FirstOrDefault(b => b.Tag?.ToString() == "use-account:" + unverified.Key);
            if (use != null)
                throw new IOException("An unverified Microsoft identity was visible.");
            session.Account = unverified;
            await session.RemoveAccount(unverified);
            if (session.Account != null)
                throw new IOException("Removed identity remained selected.");
            checks.Add("PASS account selection and removal retain the shared ownership gate");
        }
        finally
        {
            session.Store.Config.Accounts.Clear();
            session.Store.Config.Accounts.AddRange(saved);
            session.Account = selected;
            await session.Save();
        }
        await Navigate("home");
    }

    async Task VerifyAccountAvatar(List<string> checks)
    {
        var id = Guid.NewGuid().ToString("N");
        var cache = Path.Combine(session.Store.Root, "skin-cache");
        Directory.CreateDirectory(cache);
        using (
            var skin = new WriteableBitmap(
                new PixelSize(64, 64),
                new Vector(96, 96),
                global::Avalonia.Platform.PixelFormats.Bgra8888,
                global::Avalonia.Platform.AlphaFormat.Unpremul
            )
        )
        {
            using (var frame = skin.Lock())
            {
                var pixels = Enumerable
                    .Repeat(new byte[] { 0, 0, 255, 255 }, 64 * 64)
                    .SelectMany(p => p)
                    .ToArray();
                for (var y = 0; y < 64; y++)
                    System.Runtime.InteropServices.Marshal.Copy(
                        pixels,
                        y * 64 * 4,
                        IntPtr.Add(frame.Address, y * frame.RowBytes),
                        64 * 4
                    );
            }
            skin.Save(Path.Combine(cache, id + ".png"));
        }
        var avatar = AccountAvatar(
            new Account
            {
                Type = "microsoft",
                Uuid = id,
                Name = "Avatar fixture",
            },
            32
        );
        pageContent.Content = Stack(avatar);
        for (
            var i = 0;
            i < 40
                && !avatar
                    .GetVisualDescendants()
                    .OfType<Image>()
                    .Any(image => image.Source != null);
            i++
        )
            await Task.Delay(25);
        if (!avatar.GetVisualDescendants().OfType<Image>().Any(image => image.Source != null))
            throw new IOException("Cached Minecraft account avatar was not rendered.");
        checks.Add(
            "PASS account avatar renders cached skin without creating a task or network request"
        );
        await Navigate("home");
    }

    async Task VerifyGameDownloadSteps(List<string> checks)
    {
        var saved = gameCatalog;
        var category = gameReleaseCategory;
        var query = gameVersionQuery;
        try
        {
            await Navigate("home");
            gameCatalog = null;
            var loading = Navigate("downloads");
            if (loading.IsCompleted
                || pageContent.Content is not Border { Child: StackPanel loadingPanel }
                || !loadingPanel.Children.OfType<TextBlock>().Any(
                    label => label.Text == Ui("Fetching official version list…")))
                throw new IOException("Cold download navigation must immediately display catalog loading.");
            await loading;
            if (gameCatalog is not [{ Id: "1.21.1" }]
                || !pageContent.GetVisualDescendants().OfType<ListBox>().Any(
                    list => list.Name == "GameVersionList"))
                throw new IOException("The loaded game catalog did not replace the loading state.");
            checks.Add("PASS cold game download navigation replaces the previous page while loading");
            gameCatalog = Enumerable
                .Range(0, 151)
                .Select(i => new GameRelease("1.22." + i, "release"))
                .Concat(
                    new[]
                    {
                        new GameRelease("25w01a", "snapshot"),
                        new GameRelease("25w14craftmine", "snapshot"),
                    }
                )
                .ToArray();
            gameReleaseCategory = "正式版";
            gameVersionQuery = "";
            await Navigate("downloads");
            var list = pageContent
                .GetVisualDescendants()
                .OfType<ListBox>()
                .Single(l => l.Name == "GameVersionList");
            if (
                list.ItemCount != 151
                || pageContent.GetVisualDescendants().OfType<RadioButton>().Count() != 4
            )
                throw new IOException(
                    "Game downloads still truncate the catalog or lack release categories."
                );
            var snapshot = pageContent
                .GetVisualDescendants()
                .OfType<RadioButton>()
                .Single(r => r.Content?.ToString() == Ui("快照版"));
            snapshot.IsChecked = true;
            if (list.ItemCount != 1 || list.Items[0]?.ToString() != "25w01a")
                throw new IOException("April Fools releases leaked into the snapshot category.");
            list.SelectedIndex = 0;
            await Task.Delay(100);
            if (
                pageContent
                    .GetVisualDescendants()
                    .OfType<ListBox>()
                    .Any(l => l.Name == "GameVersionList")
                || !pageContent
                    .GetVisualDescendants()
                    .OfType<Button>()
                    .Any(b => b.Content?.ToString() == Ui("Install"))
            )
                throw new IOException("Selecting a version did not advance to install options.");
            checks.Add(
                "PASS uncapped virtual game catalog, separate release categories and two-step install flow"
            );
            await OpenLauncherLinkAsync(new LauncherLink(LauncherLinkAction.Download, "1.22.150"));
            if (pageTitle.Text?.EndsWith("Minecraft 1.22.150", StringComparison.Ordinal) != true
                || !pageContent.GetVisualDescendants().OfType<Button>()
                    .Any(button => button.Content?.ToString() == Ui("Install")))
                throw new IOException("A download link did not open the requested version's install options.");
            checks.Add("PASS launcher download link opens the requested install options");

        }
        finally
        {
            gameCatalog = saved;
            gameReleaseCategory = category;
            gameVersionQuery = query;
        }
        await Navigate("home");
    }

    async Task VerifyHomeDashboard(List<string> checks)
    {
        var settings = session.Store.Config.Settings;
        var saved = settings
            .HomeCards.Select(p => new HomeCardPlacement
            {
                Id = p.Id,
                Width = p.Width,
                Height = p.Height,
            })
            .ToList();
        var menuScale = settings.UiMenuScale;
        var oldWidth = Width;
        try
        {
            homeCustomizeMode = true;
            settings.HomeCards =
            [
                new()
                {
                    Id = "account",
                    Width = 1,
                    Height = 2,
                },
                new() { Id = "game" },
            ];
            await Navigate("home");
            await Task.Delay(100);
            var actions = pageContent
                .GetVisualDescendants()
                .OfType<Grid>()
                .Single(g => g.Name == "HomeAccountActions");
            if (
                actions.Children.Count != 6
                || actions.ColumnDefinitions.Count != 6
                || actions.Children.OfType<Button>().Any(b => b.Height != 34)
            )
                throw new IOException(
                    "Home account shortcuts do not match the compact six-column layout."
                );
            await OpenHomeCardDrawer();
            await Task.Delay(100);
            var performance = ((Control)drawer.Pane!)
                .GetVisualDescendants()
                .OfType<Button>()
                .Single(b => b.Tag?.ToString() == "home-add:performance");
            performance.RaiseEvent(
                new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)
            );
            await Task.Delay(150);
            if (!settings.HomeCards.Any(p => p.Id == "performance") || drawer.IsPaneOpen)
                throw new IOException("The home card catalog did not add and persist a card.");
            settings.HomeCards.Add(new() { Id = "note", Width = 1 });
            settings.HomeCards.Add(new() { Id = "news" });
            await Navigate("home");
            await MoveHomeCard("news", "account", false);
            if (new Store(session.Store.Root).Config.Settings.HomeCards[0].Id != "news")
                throw new IOException("Home card reorder did not persist.");
            await Task.Delay(100);
            var dashboard = pageContent
                .GetVisualDescendants()
                .OfType<Grid>()
                .Single(g => g.Name == "HomeDashboard");
            if (
                pageContent
                    .GetVisualDescendants()
                    .OfType<Grid>()
                    .Where(g => g.Name == "HomeCardTools")
                    .Any(g =>
                        g.Children.Count(c => Grid.GetColumn(c) == 3) != 1
                        || g.Children.Count(c => Grid.GetColumn(c) == 4) != 1
                    )
            )
                throw new IOException("Home card size fields overlap the drag handle.");
            if (
                dashboard.Children.Count != 5
                || !pageContent
                    .GetVisualDescendants()
                    .OfType<TextBox>()
                    .Any(t => t.Watermark?.ToString() == Ui("Write a note…"))
            )
                throw new IOException("Home optional cards were not migrated.");
            Width = 850;
            settings.UiMenuScale = 1.6;
            ApplyNavigationMetrics();
            await Task.Delay(150);
            if (dashboard.Children.Any(c => Grid.GetColumnSpan(c) != 2))
                throw new IOException("Home edit controls overflow at narrow widths.");
            checks.Add(
                "PASS home card catalog, six account actions, persisted order and responsive dashboard"
            );
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)Width, (int)Height));
            bitmap.Render(this);
            bitmap.Save(Path.Combine(VerificationDirectory!, "home-customize.png"));
        }
        finally
        {
            settings.HomeCards = saved;
            settings.UiMenuScale = menuScale;
            homeCustomizeMode = false;
            Width = oldWidth;
            ApplyNavigationMetrics();
            await session.Save();
        }
        await Navigate("home");
    }

    async Task VerifyNavigationLocales(List<string> checks)
    {
        expandedGroups.Clear();
        BuildNavigation();
        if (
            navigationGroups.Count != 3
            || navigationParents.Count != 15
            || navigation.Children.OfType<Button>().Count() != 5
        )
            throw new IOException(
                "Sidebar must keep downloads, settings and more in nested groups."
            );
        await Navigate("mod");
        if (
            !navigationGroups["downloads"].IsExpanded
            || navigationGroups.Values.Count(g => g.IsExpanded) != 1
        )
            throw new IOException("Resource navigation did not expand its parent group.");
        navigationButtons["root:settings"]
            .RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (IsLoaded && !navigationTweens.ContainsKey(navigationGroups["settings"].View))
            throw new IOException("Submenu expansion is missing its transition.");
        await Task.Delay(250);
        if (route != "mod" || !navigationGroups["downloads"].IsExpanded || !navigationGroups["settings"].IsExpanded)
            throw new IOException("Opening settings changed the route or closed downloads.");
        navigationButtons["root:settings"]
            .RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (!navigationGroups["downloads"].IsExpanded || navigationGroups["settings"].IsExpanded)
            throw new IOException("Closing settings should leave downloads open.");
        await Navigate("logs");
        if (navigationVisuals.Values.Any(v => v.Selected))
            throw new IOException("Runtime logs selected a sidebar page.");
        checks.Add("PASS nested menus, independent expansion and logs selection");
        await Navigate("mod");
        await Task.Delay(50);
        await Navigate("settings");
        await Task.Delay(50);
        await Navigate("about");
        for (var attempt = 0; attempt < 80 && navigationTweens.Count != 0; attempt++)
            await Task.Delay(25);
        if (
            navigationGroups.Values.Any(group => !group.View.IsVisible)
            || navigationVisuals.Values.Count(v => v.Selected && v.Indicator.Opacity == 1) != 2
            || navigationVisuals.Values.Any(v => !v.Selected && v.Indicator.Opacity != 0)
        )
            throw new IOException(
                "Interrupted navigation left stale submenus or selection indicators."
            );
        checks.Add(
            "PASS rapid navigation settles root and child indicators without stale animations"
        );

        var pending = new ViewModels.OperationState("Badge fixture");
        session.Operations.Insert(0, pending);
        if (taskCountBadge?.IsVisible != true || taskCountText?.Text != "1")
            throw new IOException("Active task count is missing from the sidebar.");
        pending.Finish();
        if (taskCountBadge.IsVisible)
            throw new IOException("Completed task remained in the sidebar badge.");
        session.Operations.Remove(pending);
        checks.Add("PASS sidebar task badge follows active tasks and hides after completion");
        var originalMenuScale = session.Store.Config.Settings.UiMenuScale;
        session.Store.Config.Settings.UiMenuScale = 1.3;
        ApplyNavigationMetrics();
        if (
            scaling.Child is not Grid shell
            || Math.Abs(shell.ColumnDefinitions[0].Width.Value - 265.2) > .01
            || Math.Abs(navigationButtons["root:home"].Height - 41.6) > .01
        )
            throw new IOException("Sidebar width and menu row heights do not scale together.");
        session.Store.Config.Settings.UiMenuScale = originalMenuScale;
        ApplyNavigationMetrics();
        checks.Add("PASS menu scaling preserves WinUI sidebar and row proportions");
        var collapseClick = new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent);
        sidebarToggle.RaiseEvent(collapseClick);
        if (!session.Store.Config.Settings.SidebarCollapsed
            || navigationGroups.Values.Any(group => group.IsExpanded)
            || navigationVisuals["root:settings"].Label.IsVisible
            || navigationVisuals["root:home"].Label.IsVisible)
            throw new IOException("Collapsed sidebar must leave only the aligned navigation icons.");
        navigationButtons["root:settings"].RaiseEvent(
            new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (collapsedNavigationMenu is not { IsOpen: true, Placement: PlacementMode.Right } menu
            || menu.Items.Count != LauncherNavigation.Groups.Single(group => group.Key == "settings").Entries.Count)
            throw new IOException("Collapsed settings did not open its submenu on the right.");
        menu.Hide();
        await Navigate("appearance");
        var sidebarVisibility = pageContent.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(control => Equals(control.Tag, "show-sidebar-toggle"));
        sidebarVisibility.IsChecked = false;
        if (sidebarToggle.IsVisible || !session.Store.Config.Settings.SidebarCollapsed)
            throw new IOException("Hiding the sidebar button changed the collapse state.");
        sidebarVisibility.IsChecked = true;
        for (var attempt = 0; attempt < 40 && !sidebarToggle.IsEnabled; attempt++)
            await Task.Delay(25);
        sidebarToggle.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (session.Store.Config.Settings.SidebarCollapsed || !navigationVisuals["root:home"].Label.IsVisible)
            throw new IOException("Re-enabling the sidebar button did not restore access to expansion.");
        await session.Save();
        checks.Add("PASS collapsed sidebar, right-aligned submenus and visibility settings");
        var opacityControls = pageContent.GetVisualDescendants().OfType<Slider>().ToArray();
        var cardOpacity = opacityControls.Single(control => Equals(control.Tag, "card-opacity"));
        var selectionOpacity = opacityControls.Single(control => Equals(control.Tag, "selected-item-opacity"));
        var previousCardOpacity = cardOpacity.Value;
        var previousSelectionOpacity = selectionOpacity.Value;
        cardOpacity.Value = 65;
        selectionOpacity.Value = 70;
        if (Math.Abs(cardSurfaceBrush.Opacity - .65) > .001
            || navigationVisuals.Values.Where(visual => visual.Selected)
                .Any(visual => Math.Abs(visual.Background.Opacity - .70) > .001))
            throw new IOException("Opacity controls did not update the current page and navigation.");
        cardOpacity.Value = previousCardOpacity;
        selectionOpacity.Value = previousSelectionOpacity;
        checks.Add("PASS card and selection opacity preview");
        await Navigate("settings");
        var headings = pageContent
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(t => t.Text)
            .ToArray();
        if (
            new[]
            {
                "Language and interface",
                "Game launch",
                "Memory and Java",
                "Downloads and network",
                "Launcher updates",
                "Manage third-party applications",
            }.Any(title => !headings.Contains(Ui(title)))
            || pageContent
                .GetVisualDescendants()
                .OfType<Button>()
                .Any(b => b.Content?.ToString() == Ui("Save"))
        )
            throw new IOException("Settings sections or immediate persistence differ from WinUI.");
        var automatic = pageContent
            .GetVisualDescendants()
            .OfType<global::Avalonia.Controls.Primitives.ToggleButton>()
            .Single(c => c.Content?.ToString() == Ui("Automatic memory allocation"));
        automatic.IsChecked = false;
        var allocation = pageContent.GetVisualDescendants().OfType<Slider>().Single();
        allocation.Value = Math.Min(4608, allocation.Maximum);
        var threadCount = pageContent.GetVisualDescendants().OfType<NumericUpDown>().Single();
        threadCount.Value = 24;
        var expectedMemory = (int)Math.Round(allocation.Value);
        bool SettingsPersisted()
        {
            var saved = new Store(session.Store.Root).Config.Settings;
            return !saved.AutoMemory && saved.MemoryMb == expectedMemory && saved.DownloadThreads == 24;
        }
        // Each control queues an asynchronous save. Check the persisted values
        // rather than assuming all queued writes finish within a fixed delay.
        var saveDeadline = System.Diagnostics.Stopwatch.StartNew();
        while (!SettingsPersisted())
        {
            if (saveDeadline.Elapsed >= TimeSpan.FromSeconds(5))
                throw new IOException("Settings changes did not persist without a Save button.");
            await Task.Delay(25);
        }
        automatic.IsChecked = true;
        await Task.Delay(100);
        checks.Add("PASS WinUI settings sections and immediate memory/download persistence");
        var language = pageContent
            .GetVisualDescendants()
            .OfType<ComboBox>()
            .Single(c => c.SelectedItem is InterfaceLanguage);
        language.SelectedItem = session.Locales.Languages.Single(l => l.Code == "zh_cn");
        bool ChineseUiReady() =>
            session.Store.Config.Settings.LauncherLanguage == "zh_cn"
            && navigationVisuals["root:downloads"].Label.Text == "下载"
            && navigationVisuals["root:home"].Label.Text == "主页"
            && pageTitle.Text == Ui("Launcher settings")
            && pageContent.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == Ui("Launcher language"));
        for (var i = 0; i < 120 && !ChineseUiReady(); i++)
            await Task.Delay(25);
        if (!ChineseUiReady())
            throw new IOException("Changing language did not rebuild the menus and settings.");
        checks.Add("PASS live Chinese localization of navigation and settings");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        using (var bitmap = new RenderTargetBitmap(new PixelSize((int)Width, (int)Height)))
        {
            bitmap.Render(this);
            bitmap.Save(Path.Combine(VerificationDirectory!, "navigation-zh-cn.png"));
        }
        foreach (var pack in session.Locales.Languages)
        {
            session.Store.Config.Settings.LauncherLanguage = pack.Code;
            BuildNavigation();
            await Navigate("settings");
            if (
                navigationVisuals["root:more"].Label.Text != Ui("更多")
                || pageTitle.Text != Ui("Launcher settings")
            )
                throw new IOException("Sidebar locale mismatch: " + pack.Code);
        }
        checks.Add("PASS shipped language packs share the same navigation and page titles");
        session.Store.Config.Settings.LauncherLanguage = "en_us";
        BuildNavigation();
    }

    sealed class VerificationHandler : HttpMessageHandler
    {
        public int Requests;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            if (request.RequestUri?.AbsolutePath == "/mc/game/version_manifest_v2.json")
            {
                await Task.Delay(100, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"versions":[{"id":"1.21.1","type":"release"}]}"""),
                };
            }
            Interlocked.Increment(ref Requests);
            await Task.Delay(100, cancellationToken);
            const string version =
                """{"id":"ui-version","project_id":"ui-project","name":"Fixture version","version_number":"1.0","version_type":"release","game_versions":["1.21.1"],"loaders":["neoforge"],"dependencies":[]}""";
            var payload = request.RequestUri?.AbsolutePath switch
            {
                "/v2/search" => """{"hits":[],"total_hits":0,"offset":0,"limit":16}""",
                "/v2/project/ui-project" =>
                    """{"title":"Detail fixture","description":"Fixture","body":"Fixture body","icon_url":"","categories":[]}""",
                "/v2/project/ui-project/version" => "[" + version + "]",
                "/v2/version/ui-version" => version,
                _ => null,
            };
            return payload == null
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload),
                };
        }
    }
}
