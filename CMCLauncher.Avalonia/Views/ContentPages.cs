// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：实例"内容"页面部分，实现模组、数据包、世界、投影和模组包导出等页面。各页面以编程方式（无  XAML）构建，使用 
// Stack、Row、Btn、Card、Input、Choice  等辅助方法。
//
// Main  window  (partial):  the  instance  "content"  pages,  implementing 
// mods,  data  packs,  worlds,  schematics,  and  modpack  export.  Each  page 
// is  built  programmatically  (no  XAML)  using  helper  methods  such  as 
// Stack,  Row,  Btn,  Card,  Input,  and  Choice.
// ============================================================================

using System.IO.Compression;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.VisualTree;
using CMCLauncher.Avalonia.ViewModels;

namespace CMCLauncher.Avalonia.Views;

/// <summary>
/// Partial class of <see cref="MainWindow"/> that implements the "content" pages
/// for an instance: mods, data packs, worlds, schematics, and modpack export.
/// Each page is built programmatically (no XAML) using helper methods such as
/// <c>Stack</c>, <c>Row</c>, <c>Btn</c>, <c>Card</c>, <c>Input</c>, and <c>Choice</c>.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// Cached search query for the installed-mods filter, persisted across
    /// page re-renders so the user's filter is not lost on refresh.
    /// </summary>
    string installedModQuery = "";

    /// <summary>
    /// Cached category filter index (0 = All, 1 = Recognized, 2 = Unrecognized,
    /// 3 = Fabric, 4 = Quilt, 5 = Forge, 6 = NeoForge) for the installed-mods page.
    /// </summary>
    int installedModFilter;

    // ─────────────────────────────────────────────────────────────────────────────
    // ContentPage – generic page for listing / importing / managing content files
    // (mods, data packs, resource packs, etc.) inside an instance.
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Builds and displays the content-management page for a given instance.
    /// </summary>
    /// <param name="instance">The game instance to manage content for.</param>
    /// <param name="kind">
    /// The content type: "mod", "datapack", "resourcepack", "shaderpack", etc.
    /// Determines which folder is targeted and which extra UI elements are shown.
    /// </param>
    /// <param name="world">
    /// Optional world (save) name. When set, content is scoped to that world's
    /// <c>datapacks</c> folder rather than the instance-level folder.
    /// </param>
    async Task ContentPage(Instance instance, string kind, string? world = null)
    {
        // Resolve the instance's game directory (e.g. ~/.minecraft or a custom path).
        var root = session.Store.GameDirectory(instance);

        // Top action bar: "Import" and "Open folder" buttons.
        var body = Stack(
            Row(
                Btn(
                    "Import",
                    async () =>
                    {
                        // Ensure no file operations are in progress before starting a new one.
                        session.EnsureFilesIdle();
                        // Let the user pick one or more files via the OS file dialog.
                        var files = await StorageProvider.OpenFilePickerAsync(
                            new() { AllowMultiple = true }
                        );
                        var selectedPaths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
                        if (kind == "resourcepack")
                            foreach (var selectedPath in selectedPaths)
                                if (!await ConfirmLocalResourcePackAsync(root, instance, selectedPath))
                                    return;
                        // Copy the selected files into the instance's content folder.
                        await session.Run(
                            "Import content",
                            ct =>
                                Task.Run(
                                    () =>
                                        ContentManager.Import(
                                            root,
                                            kind,
                                            world,
                                            selectedPaths
                                        ),
                                    ct
                                )
                        );
                        // Re-render the page to reflect the newly imported files.
                        await ContentPage(instance, kind, world);
                    }
                ),
                Btn(
                    "Open folder",
                    () =>
                    {
                        // Resolve (and create if needed) the target directory, then open it
                        // in the platform file manager.
                        var directory = ContentManager.Folder(root, kind, world);
                        Directory.CreateDirectory(directory);
                        Open(directory);
                        return Task.CompletedTask;
                    }
                )
            )
        );

        // ── Data-pack special case: when no world is selected, show a world picker ──
        if (kind == "datapack" && world == null)
        {
            // Dropdown listing all saved worlds in the instance.
            var worlds = Choice(ContentManager.Worlds(root));
            body.Children.Add(Field("World", worlds));
            body.Children.Add(
                Btn(
                    "Manage data packs",
                    async () =>
                    {
                        // Navigate into the selected world's data-pack page.
                        if (worlds.SelectedItem is string selected)
                            await ContentPage(instance, kind, selected);
                    }
                )
            );
            await ShowInstancePage(instance, kind, body);
            return;
        }

        // ── Mod special case: add a "Check for updates" button ──
        if (kind == "mod")
            body.Children.Add(Btn("Check for updates", () => CheckModUpdates(instance)));

        // Show a loading indicator while the file list is being read from disk.
        var loading = T("Loading…", 12);
        body.Children.Add(loading);
        await ShowInstancePage(instance, kind, body);

        // Capture the current view revision so we can detect if the user navigated
        // away while the async file listing was in progress.
        var viewRevision = instanceViewRevision;
        var items = await Task.Run(() => ContentManager.ListFiles(root, kind, world));

        // If the user switched instances or pages during the async read, abort.
        if (viewRevision != instanceViewRevision || route != "instance-settings")
            return;

        body.Children.Remove(loading);
        if (items.Count == 0)
        {
            body.Children.Add(T("No content found."));
            return;
        }

        // ── Build the scrollable list of content items ──
        var list = new ListBox
        {
            ItemsSource = items,
            MaxHeight = 540,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        // Make each list item stretch horizontally so cards fill the width.
        list.Styles.Add(
            new global::Avalonia.Styling.Style(selector => selector.OfType<ListBoxItem>())
            {
                Setters =
                {
                    new Setter(
                        ListBoxItem.HorizontalContentAlignmentProperty,
                        HorizontalAlignment.Stretch
                    ),
                },
            }
        );

        // ── Mod-specific filter bar: category dropdown + search box + search button ──
        if (kind == "mod")
        {
            // Category filter options. Index 2 uses a localization key for "Unrecognized".
            var category = Choice(
                new[]
                {
                    "All Mods",
                    "Recognized",
                    "context.installedcontent.unrecognized",
                    "Fabric",
                    "Quilt",
                    "Forge",
                    "NeoForge",
                }
            );
            // Restore the previously selected filter (clamped to valid range).
            category.SelectedIndex = Math.Clamp(installedModFilter, 0, 6);

            // Search input for filtering by name, version, or file name.
            var search = Input(installedModQuery, "Search names, versions, or files");
            search.Name = "InstalledModSearch";

            // Cancellation token source to invalidate in-flight filter operations
            // when the user types a new query or the view is detached.
            CancellationTokenSource? filterRequest = null;
            body.DetachedFromVisualTree += (_, _) => filterRequest?.Cancel();

            // Status label shown below the filter bar (e.g. "Loading…" or error text).
            var status = T("", 12);

            /// <summary>
            /// Applies the current category + search filter to the mod list.
            /// For each mod, it resolves metadata (name, version, loader, description)
            /// via <see cref="ContentInspectionCache"/> with a concurrency limit of 4,
            /// then filters the results in-memory.
            /// </summary>
            async Task ApplyFilter()
            {
                // Cancel and dispose any previous in-flight filter request.
                filterRequest?.Cancel();
                filterRequest?.Dispose();
                filterRequest = new CancellationTokenSource();
                var token = filterRequest.Token;
                var filter = Math.Clamp(category.SelectedIndex, 0, 6);
                var query = (search.Text ?? "").Trim();

                // Persist filter state so it survives page re-renders.
                installedModQuery = query;
                installedModFilter = filter;

                // Fast path: no filter active → show all items immediately.
                if (query.Length == 0 && filter == 0)
                {
                    list.ItemsSource = items;
                    status.Text = "";
                    return;
                }

                status.Text = Ui("Loading…");
                try
                {
                    // Limit concurrent metadata resolutions to 4 to avoid saturating
                    // the disk / CPU when there are hundreds of mods.
                    using var gate = new SemaphoreSlim(4);
                    var resolved = await Task.WhenAll(
                        items.Select(async item =>
                        {
                            await gate.WaitAsync(token);
                            try
                            {
                                // Resolve full metadata (name, version, loader, description, icon)
                                // from the mod's JAR / file, using a cache to avoid re-parsing.
                                var result = await ContentInspectionCache
                                    .GetAsync(
                                        ContentManager.Locate(root, kind, world, item.File),
                                        kind,
                                        item.Enabled,
                                        session.Store.Root
                                    )
                                    .WaitAsync(token);
                                return result.Item with { File = item.File };
                            }
                            catch (Exception ex) when (ex is IOException or InvalidDataException)
                            {
                                // If the file is locked or corrupt, fall back to the
                                // basic item (file name only) rather than failing the whole filter.
                                return item;
                            }
                            finally
                            {
                                gate.Release();
                            }
                        })
                    );

                    // If the user navigated away or the request was cancelled, discard results.
                    if (token.IsCancellationRequested || viewRevision != instanceViewRevision)
                        return;

                    // Map filter index → loader name for the "contains" check.
                    var loader = new[] { "", "", "", "Fabric", "Quilt", "Forge", "NeoForge" }[
                        filter
                    ];

                    // Apply both the category filter and the text search query.
                    list.ItemsSource = resolved
                        .Where(item =>
                            (
                                filter == 0
                                || filter == 1 && item.Recognized
                                || filter == 2 && !item.Recognized
                                || filter >= 3
                                    && item.Loader.Contains(
                                        loader,
                                        StringComparison.OrdinalIgnoreCase
                                    )
                            )
                            && (
                                item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                                || item.Version.Contains(query, StringComparison.OrdinalIgnoreCase)
                                || item.File.Contains(query, StringComparison.OrdinalIgnoreCase)
                            )
                        )
                        .ToArray();
                    status.Text = "";
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    // Show the error in the status label and log it, unless the
                    // operation was simply cancelled by the user.
                    if (!token.IsCancellationRequested)
                    {
                        status.Text = ex.Message;
                        session.Log("ERROR", ex.ToString());
                    }
                }
            }

            // Re-apply the filter whenever the category dropdown changes.
            category.SelectionChanged += async (_, _) => await ApplyFilter();

            // Re-apply the filter when the user presses Enter in the search box.
            search.KeyDown += async (_, e) =>
            {
                if (e.Key == global::Avalonia.Input.Key.Enter)
                {
                    e.Handled = true;
                    await ApplyFilter();
                }
            };

            // Lay out the filter bar as a 3-column grid: [category | search | button].
            var filters = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("180,*,Auto"),
                ColumnSpacing = 8,
            };
            category.MinWidth = search.MinWidth = 0;
            filters.Children.Add(category);
            Grid.SetColumn(search, 1);
            filters.Children.Add(search);
            var find = Btn("Search", ApplyFilter);
            find.Name = "InstalledModSearchButton";
            Grid.SetColumn(find, 2);
            filters.Children.Add(find);
            body.Children.Add(filters);
            body.Children.Add(status);

            // If a filter was active before the page was re-rendered, re-apply it.
            if (installedModQuery.Length > 0 || installedModFilter != 0)
                await ApplyFilter();
        }

        // ── Item template: renders each content item as a card with icon, metadata,
        //    and action buttons (Enable/Disable, Delete, Translate) ──
        list.ItemTemplate = new FuncDataTemplate<ContentItem>(
            (item, _) =>
            {
                var path = ContentManager.Locate(root, kind, world, item.File);

                // Title: mod / pack name (bold, single line, ellipsis overflow).
                var title = T(item.Name, 16, true);
                title.MaxLines = 1;
                title.TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis;

                // Metadata line: "version · loader" (e.g. "1.20.1 · Fabric").
                var metadata = T(item.Version + " · " + item.Loader, 12);

                // Description: whitespace-normalized, single line with ellipsis.
                var description = T(
                    System.Text.RegularExpressions.Regex.Replace(item.Description, @"\s+", " "),
                    12
                );
                description.MaxLines = 1;
                description.TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis;

                // Icon placeholder (40×40), hidden until the icon is loaded asynchronously.
                var icon = new Image
                {
                    Width = 40,
                    Height = 40,
                    IsVisible = false,
                };

                // Layout: [icon | text-block] in a 2-column grid.
                var summary = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                    ColumnSpacing = 12,
                };
                summary.Children.Add(icon);
                var labels = Stack(title, metadata, description);
                Grid.SetColumn(labels, 1);
                summary.Children.Add(labels);

                // Action row: Enable/Disable toggle, Delete (with confirmation), Translate.
                var row = Card(
                    Stack(
                        summary,
                        Row(
                            Btn(
                                item.Enabled ? "Disable" : "Enable",
                                async () =>
                                {
                                    session.EnsureFilesIdle();
                                    if (!item.Enabled && kind == "resourcepack" &&
                                        !await ConfirmLocalResourcePackAsync(root, instance,
                                            ContentManager.Locate(root, kind, world, item.File)))
                                        return;
                                    session.EnsureFilesIdle();
                                    // Toggle the file's enabled state (rename .jar ↔ .jar.disabled).
                                    ContentManager.Toggle(root, kind, world, item.File);
                                    await ContentPage(instance, kind, world);
                                }
                            ),
                            DeleteFile(path, () => ContentPage(instance, kind, world)),
                            TranslateButton(kind, instance, root, world, item)
                        )
                    )
                );

                // ── Async icon + metadata loading ──
                // The icon and full metadata are loaded lazily when the row is
                // attached to the visual tree (i.e. scrolled into view).
                global::Avalonia.Media.Imaging.Bitmap? bitmap = null;
                var lifetime = 0;
                row.AttachedToVisualTree += async (_, _) =>
                {
                    // Increment a generation counter to detect stale async completions.
                    var revision = ++lifetime;
                    try
                    {
                        // Resolve full metadata (including icon bytes) from the file.
                        var resolved = await ContentInspectionCache.GetAsync(
                            path,
                            kind,
                            item.Enabled,
                            session.Store.Root
                        );
                        // Discard the result if the row was recycled or a newer
                        // load has started (prevents flicker / wrong data).
                        if (revision != lifetime || !row.IsAttachedToVisualTree())
                            return;

                        // Update the text labels with the resolved metadata.
                        title.Text = resolved.Item.Name;
                        metadata.Text = resolved.Item.Version + " · " + resolved.Item.Loader;
                        description.Text = System.Text.RegularExpressions.Regex.Replace(
                            resolved.Item.Description,
                            @"\s+",
                            " "
                        );

                        // Decode and display the icon if one was found in the archive.
                        if (resolved.Icon is { Length: > 0 })
                        {
                            using var data = new MemoryStream(resolved.Icon);
                            bitmap = global::Avalonia.Media.Imaging.Bitmap.DecodeToWidth(data, 80);
                            icon.Source = bitmap;
                            icon.IsVisible = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        // Icon / metadata load failures are non-fatal; log for debugging.
                        session.Log("DEBUG", ex.Message);
                    }
                };

                // Clean up the bitmap when the row is recycled (scrolled out of view).
                row.DetachedFromVisualTree += (_, _) =>
                {
                    lifetime++;
                    icon.Source = null;
                    bitmap?.Dispose();
                    bitmap = null;
                };

                return row;
            }
        );
        body.Children.Add(list);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // DeleteFile – creates a "Delete" button with a confirmation dialog.
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Creates a "Delete" button that shows a confirmation dialog before moving
    /// the file to the trash. After deletion, <paramref name="refresh"/> is called
    /// to re-render the current page.
    /// </summary>
    /// <param name="path">Absolute path of the file to delete.</param>
    /// <param name="refresh">Callback to refresh the UI after deletion.</param>
    Button DeleteFile(string path, Func<Task> refresh) =>
        ConfirmationButton(
            "Delete",
            "Delete this file?",
            async () =>
            {
                session.EnsureFilesIdle();
                // Move the file to the OS trash (not a hard delete).
                await Trash(path);
                await refresh();
            }
        );

    // ─────────────────────────────────────────────────────────────────────────────
    // TranslateMod – translates a mod's language file to the launcher's UI language.
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Translates a mod's <c>en_us</c> language file into the launcher's current
    /// UI language using an external translation service. The translated file is
    /// saved as a resource pack in the instance's storage directory.
    /// </summary>
    /// <param name="instance">The game instance the mod belongs to.</param>
    /// <param name="root">The instance's game directory.</param>
    /// <param name="world">Optional world scope (unused for mods, kept for signature symmetry).</param>
    /// <param name="item">The content item representing the mod to translate.</param>
    Button TranslateButton(string kind, Instance instance, string root, string? world, ContentItem item)
    {
        var button = Btn("Translate", () => TranslateMod(instance, root, world, item));
        button.IsVisible = kind == "mod";
        return button;
    }

    async Task TranslateMod(Instance instance, string root, string? world, ContentItem item)
    {
        var settings = session.Store.Config.Settings;

        // Guard: the user must have enabled mod translation in Settings first.
        if (!settings.ModTranslationEnabled)
        {
            await Confirm("Translate", Ui("Enable Mod translation in Settings first."));
            return;
        }

        var path = ContentManager.Locate(root, "mod", world, item.File);
        var sources = await Task.Run(() => ModTranslation.AvailableLanguages(path));
        if (sources.Length == 0)
        {
            await Confirm("Translate", Ui("No lang file found in this mod."));
            return;
        }

        var source = Choice(sources, sources[0]);
        var target = Choice(ModTranslation.TargetLanguages.Where(code => code != sources[0]),
            ModTranslation.DefaultTarget(settings.GameLanguage, settings.LauncherLanguage, sources[0]));
        source.SelectionChanged += (_, _) =>
        {
            if (source.SelectedItem is not string code)
                return;
            var selected = target.SelectedItem as string;
            target.ItemsSource = ModTranslation.TargetLanguages.Where(language => language != code).ToArray();
            target.SelectedItem = selected is not null && selected != code ? selected :
                ModTranslation.DefaultTarget(settings.GameLanguage, settings.LauncherLanguage, code);
        };

        if (!await Dialog("Translate", Stack(Field("Source language", source), Field("Target language", target)),
                true, confirmLabel: "Continue") ||
            source.SelectedItem is not string sourceCode || target.SelectedItem is not string targetCode)
            return;

        var plan = await Task.Run(() => ModTranslation.Prepare(path, sourceCode, targetCode));
        if (plan.EntryCount == 0)
        {
            await Confirm("Translate", Ui("No lang file found in this mod."));
            return;
        }
        if (!await ConfirmModTranslationNotice(plan.SendsText))
            return;

        // Perform the translation in a background task with progress reporting.
        var completed = await session.Run(
            "Mod translation",
            async ct =>
            {
                session.ReportStatus(Ui("Translating mod…"));
                await ModTranslation.TranslateMod(
                    session.Core.Http, root, session.Store.StorageDirectory(instance),
                    instance.GameVersion, plan, allowOnline: plan.SendsText, ct
                );
                await session.Store.Save();
            }
        );
        if (completed)
            await Confirm("Translate", Ui("Translation saved. Load the resource pack in-game."));
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // ConfirmModTranslationNotice – modal dialog with a countdown timer that
    // forces the user to read the copyright / service-usage notice before
    // proceeding with a translation request.
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Shows a modal notice dialog for mod translation. The "I understand" button
    /// is disabled until a countdown (defined by <see cref="ModTranslation.NoticeSeconds"/>)
    /// elapses, ensuring the user has had time to read the notice.
    /// </summary>
    /// <param name="sendsText">
    /// If true, an additional notice about sending text to an external translation
    /// service is displayed.
    /// </param>
    /// <returns><c>true</c> if the user accepted after the countdown; <c>false</c> otherwise.</returns>
    async Task<bool> ConfirmModTranslationNotice(bool sendsText)
    {
        var window = new Window
        {
            Title = Ui(ModTranslation.NoticeTitle),
            Width = 520,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
        };
        PrepareDialog(window);

        // Stopwatch tracks the countdown; the accept button is disabled until
        // the required number of seconds has elapsed.
        var clock = new System.Diagnostics.Stopwatch();
        var accept = new Button
        {
            Content = string.Format(Ui("I understand ({0}s)"), ModTranslation.NoticeSeconds),
            IsEnabled = false,
        };
        var cancel = new Button { Content = Ui("Cancel") };

        // Only allow closing with "true" (accept) after the countdown completes.
        accept.Click += (_, _) =>
        {
            if (clock.Elapsed.TotalSeconds >= ModTranslation.NoticeSeconds)
                window.Close(true);
        };
        cancel.Click += (_, _) => window.Close(false);

        // Build the notice body: copyright text + (optionally) service-usage text.
        var body = new StackPanel { Spacing = 12, Children = { T(ModTranslation.CopyrightNotice) } };
        if (sendsText)
            body.Children.Add(T(ModTranslation.TranslationServiceNotice));
        body.Children.Add(Row(accept, cancel));
        window.Content = new Border { Padding = new Thickness(20), Child = body };

        // Dispatcher timer ticks every 100 ms to update the countdown label.
        var timer = new global::Avalonia.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100),
        };
        window.Opened += (_, _) =>
        {
            clock.Start();
            timer.Start();
        };
        timer.Tick += (_, _) =>
        {
            var remaining = ModTranslation.NoticeSeconds - (int)clock.Elapsed.TotalSeconds;
            accept.IsEnabled = remaining <= 0;
            accept.Content = remaining <= 0
                ? Ui("I understand")
                : string.Format(Ui("I understand ({0}s)"), remaining);
            if (remaining <= 0)
                timer.Stop();
        };
        try
        {
            // Show the dialog modally; returns true only if the user clicked
            // "I understand" after the countdown finished.
            return await window.ShowDialog<bool>(this)
                && clock.Elapsed.TotalSeconds >= ModTranslation.NoticeSeconds;
        }
        finally
        {
            timer.Stop();
        }
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // CheckModUpdates – scans all enabled mods for available updates via
    // CurseForge (tracked mods) or Modrinth, and presents an update UI.
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Checks all enabled mods in the instance for updates. Mods tracked in
    /// <c>.craft-mods-native.json</c> are checked via CurseForge; all others
    /// are checked via Modrinth. Found updates are displayed as cards with
    /// an "Update" button.
    /// </summary>
    /// <param name="instance">The game instance to check for mod updates.</param>
    async Task CheckModUpdates(Instance instance)
    {
        session.EnsureFilesIdle();
        var updates = Stack();
        var failures = new List<string>();
        var game = session.Store.GameDirectory(instance);

        // Load the set of CurseForge-tracked mod file names from the native
        // launcher's tracking file. These mods are checked via CurseForge API
        // instead of Modrinth.
        var records = Path.Combine(game, ".craft-mods-native.json");
        var curseForgeFiles = File.Exists(records)
            ? JsonNode
                .Parse(await File.ReadAllTextAsync(records))!
                .Items()
                .Where(record => CurseForgeCommunityService.IsProject(record.S("project")))
                .Select(record => record.S("file"))
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var checkedUpdates = await session.Run(
            "Checking mod updates",
            async ct =>
            {
                // List all enabled mods in the instance.
                var files = await Task.Run(
                    () => ContentManager.List(game, "mod").Where(item => item.Enabled).ToArray(),
                    ct
                );
                foreach (var item in files)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        // Route to the appropriate update-check service based on
                        // whether the mod is CurseForge-tracked.
                        var update = curseForgeFiles.Contains(item.File)
                            ? await session.CurseForge.FindTrackedModUpdate(instance, item.File, ct)
                            : await session.Modrinth.FindModUpdate(
                                instance,
                                ContentManager.Locate(game, "mod", null, item.File),
                                ct
                            );
                        if (update == null)
                            continue; // No update available for this mod.

                        var captured = update.Value;
                        var status = T("");
                        var completed = false;

                        // "Update" button: downloads and installs the new version.
                        var button = Btn(
                            "Update",
                            async () =>
                            {
                                if (completed)
                                    return;
                                session.EnsureFilesIdle();
                                await session.Run(
                                    "Update mod",
                                    async token =>
                                    {
                                        // Use Modrinth's UpdateMod as the orchestrator;
                                        // for CurseForge-tracked mods, pass a custom
                                        // installer callback that delegates to CurseForge.
                                        await session.Modrinth.UpdateMod(
                                            instance,
                                            item.File,
                                            captured.Project,
                                            captured.Version,
                                            token,
                                            CurseForgeCommunityService.IsProject(captured.Project)
                                                ? (temporary, retire, inner) =>
                                                    session.CurseForge.InstallContent(
                                                        temporary,
                                                        captured.Project,
                                                        captured.Version,
                                                        "mod",
                                                        null,
                                                        inner,
                                                        retire
                                                    )
                                                : null
                                        );
                                        completed = true;
                                    }
                                );
                                if (completed)
                                    status.Text = Ui("Updated. Old files were moved to the recycle bin.");
                            }
                        );
                        // Disable the button after a successful update.
                        buttonAvailability.Add(button, () => !completed);
                        updates.Children.Add(
                            Card(Stack(T(item.Name, 15, true), T(captured.Name), button, status))
                        );
                    }
                    catch (OperationCanceledException)
                    {
                        throw; // Propagate cancellation to stop the whole check.
                    }
                    catch (Exception ex)
                    {
                        // Log the failure and continue checking remaining mods.
                        failures.Add(item.File + ": " + ex.Message);
                        session.Log("ERROR", ex.ToString());
                    }
                }
            }
        );
        if (!checkedUpdates)
            return;

        // Show a message if no updates were found, and list any failures.
        if (updates.Children.Count == 0)
            updates.Children.Add(T("No compatible updates found."));
        foreach (var failure in failures)
            updates.Children.Add(T(failure, 12));

        // Set the back button to return to the mod list, and display the results.
        SetPageBack(() => ContentPage(instance, "mod"));
        pageContent.Content = updates;
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // WorldsPage – lists all saved worlds with actions: open folder, export,
    // backup, manage data packs, and delete.
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Displays the "Worlds" page for an instance, listing all saved worlds
    /// (from the <c>saves/</c> folder) with management actions.
    /// </summary>
    /// <param name="instance">The game instance whose worlds to list.</param>
    async Task WorldsPage(Instance instance)
    {
        var game = session.Store.GameDirectory(instance);

        // Top action bar: "World backups" and "Import world ZIP" buttons.
        var body = Stack(
            Row(
                Btn("World backups", () => WorldBackupsPage(instance)),
                Btn(
                    "Import world ZIP",
                    async () =>
                    {
                        session.EnsureFilesIdle();
                        // Let the user pick a .zip file containing a world.
                        var file = await OpenFile("*.zip");
                        if (file == null)
                            return;
                        // Prompt for the world name (defaults to the file name).
                        var name = Input(Path.GetFileNameWithoutExtension(file));
                        if (!await Dialog("World name", name, true))
                            return;
                        // Import the ZIP into saves/<name>.
                        var path = Store.SafePath(game, "saves/" + name.Text!.Trim());
                        await session.Run(
                            "Import world",
                            ct => WorldArchive.Import(file, path, WorldArchiveRoot(file), ct)
                        );
                        await WorldsPage(instance);
                    }
                )
            )
        );

        // Render a card for each world in the saves/ folder.
        foreach (var world in ContentManager.Worlds(game))
        {
            var folder = Store.SafePath(game, "saves/" + world);
            body.Children.Add(
                Card(
                    Stack(
                        T(world, 16, true),
                        Row(
                            Btn(
                                "Open folder",
                                () =>
                                {
                                    Open(folder);
                                    return Task.CompletedTask;
                                }
                            ),
                            Btn(
                                "Export",
                                async () =>
                                {
                                    // Zip the world folder for sharing / backup.
                                    session.EnsureFilesIdle();
                                    var target = await SaveFile(world, ".zip");
                                    if (target != null)
                                        await session.Run(
                                            "Export world",
                                            ct => WorldArchive.Export(folder, target, ct)
                                        );
                                }
                            ),
                            Btn(
                                "Back up",
                                async () =>
                                {
                                    session.EnsureFilesIdle();
                                    await BackupWorld(instance, world, folder);
                                }
                            ),
                            // Navigate to this world's data-pack management page.
                            Btn("Data packs", () => ContentPage(instance, "datapack", world)),
                            DeleteFile(folder, () => WorldsPage(instance))
                        )
                    )
                )
            );
        }
        await ShowInstancePage(instance, "worlds", body);
    }

    /// <summary>
    /// Determines the root folder inside a world ZIP archive.
    /// <para>
    /// A valid world ZIP either contains <c>level.dat</c> at the root (root = "")
    /// or has exactly one top-level folder containing <c>level.dat</c>
    /// (root = that folder name). Throws if neither pattern is found.
    /// </para>
    /// </summary>
    /// <param name="file">Path to the world ZIP file.</param>
    /// <returns>The root folder path inside the ZIP ("" if level.dat is at the top).</returns>
    static string WorldArchiveRoot(string file)
    {
        using var archive = ZipFile.OpenRead(file);
        // Case 1: level.dat is at the ZIP root.
        if (archive.GetEntry("level.dat") != null)
            return "";
        // Case 2: level.dat is inside a single top-level folder (e.g. "MyWorld/level.dat").
        var level =
            archive
                .Entries.Where(e =>
                    e.FullName.EndsWith("/level.dat") && e.FullName.Split('/').Length == 2
                )
                .SingleOrDefault()
                ?? throw new IOException("The ZIP must contain a Minecraft world with level.dat.");
        return level.FullName.Split('/')[0];
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // SchematicsPage – manages schematic files (.schem / .litematic) with a
    // folder tree view, search, export, rename, and delete.
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Cached search query for the schematics page, persisted across re-renders.
    /// </summary>
    string schematicQuery = "";

    /// <summary>
    /// Displays the "Schematics" page for an instance. Shows a searchable,
    /// folder-grouped tree of schematic files with export / rename / delete actions.
    /// </summary>
    /// <param name="instance">The game instance whose schematics to manage.</param>
    async Task SchematicsPage(Instance instance)
    {
        // Ensure the schematics directory exists (requires a compatible mod like Create).
        var directory = await Task.Run(() =>
            SchematicManager.EnsureDirectory(session.Store, instance)
        );
        if (directory == null)
        {
            // No compatible mod found – inform the user but still allow file downloads.
            await Dialog(
                "Schematics",
                T(
                    "No compatible instances. Install Create or a schematic mod in a modded instance first. You can still download files."
                ),
                false
            );
            return;
        }

        // Top action bar: "Import" and "Open folder".
        var body = Stack(
            Row(
                Btn(
                    "Import",
                    async () =>
                    {
                        session.EnsureFilesIdle();
                        var files = await StorageProvider.OpenFilePickerAsync(
                            new() { AllowMultiple = true }
                        );
                        await session.Run(
                            "Import schematics",
                            ct =>
                                SchematicManager.Import(
                                    directory,
                                    files
                                        .Select(f => f.TryGetLocalPath())
                                        .OfType<string>()
                                        .ToArray(),
                                    ct
                                )
                        );
                        await SchematicsPage(instance);
                    }
                ),
                Btn(
                    "Open folder",
                    () =>
                    {
                        Open(directory);
                        return Task.CompletedTask;
                    }
                )
            )
        );

        // List all schematic files and their parent folders.
        var folders = new List<string>();
        var files = await Task.Run(() => SchematicManager.List(directory, folders));

        // Search box for filtering by file name.
        var search = Input(schematicQuery, "Search schematic files");
        var tree = Stack();
        body.Children.Add(search);
        body.Children.Add(tree);

        /// <summary>
        /// Re-draws the schematic tree based on the current search query.
        /// Folders are rendered as expandable cards (nested via a parent→child
        /// dictionary), and files are rendered as cards with export/rename/delete.
        /// </summary>
        void Draw()
        {
            tree.Children.Clear();
            var query = (search.Text ?? "").Trim();
            schematicQuery = query;

            // Filter files by the search query (case-insensitive substring match).
            var filtered = files
                .Where(file =>
                    file.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase)
                )
                .ToArray();

            // Map from folder path → the StackPanel that holds its children.
            // The root ("") maps to the main tree panel.
            var groups = new Dictionary<string, StackPanel> { [""] = tree };

            // Render folder expanders, ordered by depth (shallowest first).
            foreach (
                var folder in folders
                    .Where(folder =>
                        query.Length == 0
                        || filtered.Any(file =>
                            file.RelativePath.StartsWith(
                                folder + Path.DirectorySeparatorChar,
                                StringComparison.OrdinalIgnoreCase
                            )
                        )
                    )
                    .OrderBy(f => f.Count(c => c == Path.DirectorySeparatorChar))
            )
            {
                var parent = Path.GetDirectoryName(folder) ?? "";
                var nested = Stack();
                var expander = new Expander
                {
                    Header = Path.GetFileName(folder),
                    Content = nested,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    // Auto-expand folders when a search is active so results are visible.
                    IsExpanded = query.Length > 0,
                };
                var folderCard = Card(expander);
                folderCard.Padding = new Thickness(11, 7);
                folderCard.MinHeight = 64;
                // Nest the folder under its parent (or the root tree).
                groups.GetValueOrDefault(parent, tree).Children.Add(folderCard);
                groups[folder] = nested;
            }

            // Render each file as a card with name, metadata, and action buttons.
            foreach (var file in filtered)
            {
                var relative = file.RelativePath;
                var row = Row(
                    Btn(
                        "Export",
                        async () =>
                        {
                            // Copy the schematic file to a user-chosen location.
                            var target = await SaveFile(
                                Path.GetFileName(relative),
                                Path.GetExtension(relative)
                            );
                            if (target != null)
                                await session.Run(
                                    "Export schematic",
                                    ct => SchematicManager.Export(directory, relative, target, ct)
                                );
                        }
                    ),
                    Btn(
                        "Rename",
                        async () =>
                        {
                            session.EnsureFilesIdle();
                            var name = Input(Path.GetFileNameWithoutExtension(relative));
                            if (await Dialog("Rename", name, true))
                            {
                                SchematicManager.Rename(directory, relative, name.Text!);
                                await SchematicsPage(instance);
                            }
                        }
                    ),
                    DeleteFile(
                        SchematicManager.ExistingFile(directory, relative),
                        () => SchematicsPage(instance)
                    )
                );

                // File name label (bold, single line, ellipsis, tooltip with full path).
                var name = T(Path.GetFileName(relative), 14, true);
                name.MaxLines = 1;
                name.TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(name, relative);

                // Layout: [name + metadata | action buttons] in a 2-column grid.
                var line = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = 12,
                };
                var details = new StackPanel
                {
                    Spacing = 0,
                    Children =
                    {
                        name,
                        T(
                            $"{Path.GetExtension(relative).ToUpperInvariant()} · {file.Size / 1024d:N1} KB · {file.ModifiedUtc.ToLocalTime():yyyy-MM-dd HH:mm}",
                            11
                        ),
                    },
                    VerticalAlignment = VerticalAlignment.Center,
                };
                line.Children.Add(details);
                Grid.SetColumn(row, 1);
                line.Children.Add(row);

                var fileCard = Card(line);
                fileCard.Padding = new Thickness(11, 7);
                fileCard.MinHeight = 64;
                // Place the file card in its parent folder group (or root).
                groups
                    .GetValueOrDefault(Path.GetDirectoryName(relative) ?? "", tree)
                    .Children.Add(fileCard);
            }
        }

        // Re-draw the tree whenever the search text changes.
        search.TextChanged += (_, _) => Draw();
        Draw();
        await ShowInstancePage(instance, "schematics", body);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // ExportPackPage – builds a modpack export UI with a tree of selectable
    // files/folders, format choice (Modrinth .mrpack / CurseForge .zip),
    // and a "Start packaging" button.
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Displays the "Export modpack" page. The user can choose a pack name,
    /// version, format (Modrinth or CurseForge), and which files/folders to
    /// include via a checkbox tree. Clicking "Start packaging" creates the
    /// archive.
    /// </summary>
    /// <param name="instance">The game instance to export as a modpack.</param>
    async Task ExportPackPage(Instance instance)
    {
        session.EnsureFilesIdle();
        // Increment the generation counter to detect stale async completions.
        var revision = ++generation;
        pageTitle.Text = Ui("Export modpack");
        var body = Stack();
        pageContent.Content = body;

        // ── Form fields: name, version, format, include-resources checkbox ──
        var name = Input(instance.Name);
        var version = Input("1.0.0");
        var format = Choice(new[] { "Modrinth (.mrpack)", "CurseForge (.zip)" });
        var resources = new CheckBox { Content = Ui("Include resource files"), IsChecked = true };

        // Back button returns to the instance settings page.
        SetPageBack(InstanceSettings);

        // Identity row: [name | version] in a 2-column grid.
        var identity = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,160"),
            ColumnSpacing = 12,
        };
        identity.Children.Add(Field("Modpack name", name));
        var versionField = Field("Modpack version", version);
        Grid.SetColumn(versionField, 1);
        identity.Children.Add(versionField);
        body.Children.Add(identity);
        body.Children.Add(Field("Modpack format", format));
        body.Children.Add(resources);

        // ── File selection tree ──
        // Each node is a checkbox; the tree mirrors the instance directory structure.
        var tree = new TreeView { MaxHeight = 420 };
        tree.ItemTemplate = new FuncTreeDataTemplate<ExportNode>(
            (node, _) =>
            {
                // Each tree node is rendered as a CheckBox bound to ExportNode.Selected.
                var check = new CheckBox { Content = node.Label };
                check.Bind(
                    ToggleButton.IsCheckedProperty,
                    new Binding(nameof(ExportNode.Selected)) { Mode = BindingMode.TwoWay }
                );
                return check;
            },
            node => node.Children
        );
        body.Children.Add(Card(tree));

        // ── "Start packaging" button ──
        var start = Btn(
            "Start packaging",
            async () =>
            {
                session.EnsureFilesIdle();
                var kind = format.SelectedIndex == 0 ? "modrinth" : "curseforge";
                var bundle = resources.IsChecked == true;

                // Let the user choose the output file location.
                var output = await SaveFile(
                    name.Text + "-" + version.Text,
                    kind == "modrinth" ? ".mrpack" : ".zip"
                );
                if (output == null)
                    return;

                // Collect all leaf files from the selected (checked) tree nodes.
                var selected = tree.ItemsSource!.Cast<ExportNode>()
                    .SelectMany(n => n.Files())
                    .ToArray();

                await session.Run(
                    "Export modpack",
                    ct =>
                        Task.Run(
                            () =>
                                ModpackExporter.Export(
                                    session.Store.GameDirectory(instance),
                                    instance,
                                    name.Text ?? "",
                                    version.Text ?? "",
                                    selected,
                                    output,
                                    ct,
                                    overwrite: true,
                                    format: kind,
                                    includeResources: bundle,
                                    // Callback to resolve external references (e.g. mod
                                    // download URLs) into the pack's manifest.
                                    resolveReference: (relative, token) =>
                                        ModpackExportReferences.Resolve(
                                            session.Core,
                                            session.Store.GameDirectory(instance),
                                            relative,
                                            kind,
                                            token
                                        )
                                ),
                            ct
                        )
                );
            },
            true
        );
        start.HorizontalAlignment = HorizontalAlignment.Right;
        start.MinWidth = 160;
        start.MinHeight = 44;
        // Disabled until the file tree is loaded.
        start.IsEnabled = false;
        body.Children.Add(start);

        // ── Build the file tree from the instance directory ──
        var files = await Task.Run(() =>
            ModpackExporter.List(session.Store.GameDirectory(instance), CancellationToken.None)
        );
        // If the user navigated away while listing, abort.
        if (revision != generation)
            return;

        // Construct a tree of ExportNode objects from the flat file list.
        // Each path segment becomes a node; the first segment determines whether
        // the node is selectable (saves/, screenshots/, servers.dat are excluded).
        var root = new List<ExportNode>();
        var nodes = new Dictionary<string, ExportNode>();
        foreach (var file in files)
        {
            ExportNode? parent = null;
            var path = "";
            foreach (var part in file.Split('/'))
            {
                path = path.Length == 0 ? part : path + "/" + part;
                if (!nodes.TryGetValue(path, out var node))
                {
                    // Use a localized label for well-known top-level folders.
                    var label = parent == null ? ExportLabel(part) : part;
                    node = new ExportNode(
                        path,
                        label,
                        // Top-level "saves", "screenshots", and "servers.dat" are
                        // not included in the modpack by default.
                        file.Split('/')[0] is not ("saves" or "screenshots" or "servers.dat")
                    );
                    nodes.Add(path, node);
                    if (parent == null)
                        root.Add(node);
                    else
                        parent.Children.Add(node);
                }
                parent = node;
            }
            // Mark the leaf node as a file (vs. a folder).
            parent!.IsFile = true;
        }
        tree.ItemsSource = root;
        start.IsEnabled = true;
    }

    /// <summary>
    /// Returns a localized display label for well-known top-level folders
    /// in the modpack export tree. Unknown folders are returned as-is.
    /// </summary>
    /// <param name="part">The folder or file name (e.g. "mods", "config").</param>
    string ExportLabel(string part) =>
        part switch
        {
            "mods"
            or "config"
            or "defaultconfigs"
            or "resourcepacks"
            or "shaderpacks"
            or "saves"
            or "screenshots"
            or "schematics"
            or "tacz" => Ui("export.folder." + part),
            "servers.dat" => Ui("export.folder.servers"),
            "options.txt" => Ui("export.folder.options"),
            _ => part,
        };
}
