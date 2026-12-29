// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：蓝图（Blueprint）页面部分，提供蓝图的浏览与安装界面。
//
// Main  window  (partial):  the  blueprint  pages,  providing  blueprint 
// browsing  and  installation  UI.
// ============================================================================

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    // 蓝图浏览结果快照：记录查询词、页码、结果项、是否有下一页、
    // 总条数与可选的状态消息（如缓存过期提示）。
    // Blueprint browse result snapshot: records the query, page, result items,
    // whether a next page exists, the total count and an optional status message
    // (e.g. a stale-cache notice).
    sealed record BlueprintBrowse(
        string Query,
        int Page,
        IReadOnlyList<Blueprint> Items,
        bool Next,
        int? Total,
        string Message = ""
    );

    // 蓝图结果缓存：按（来源、查询词、页码）三元组缓存浏览结果，避免重复请求。
    // Blueprint result cache: caches browse results by the (source, query, page) tuple to avoid duplicate requests.
    readonly Dictionary<(string Source, string Query, int Page), BlueprintBrowse> blueprintCache =
        new();
    // 每个来源最近一次的浏览状态，用于切换来源时快速恢复界面。
    // The most recent browse state per source, used to quickly restore the UI when switching sources.
    readonly Dictionary<string, BlueprintBrowse> lastBlueprintState = new();
    // 当前选中的蓝图来源（默认 Schematicraft）。
    // The currently selected blueprint source (defaults to Schematicraft).
    string blueprintSource = "schematicraft";
    // 是否已接受 CMS 访问须知（CMS 无公开 API，需用户确认后才可搜索）。
    // Whether the CMS access notice has been accepted (CMS has no public API; searching requires user confirmation).
    bool cmsAccepted;

    // 构建蓝图浏览页面：来源选择、安装目标选择、搜索框、
    // 结果卡片列表与分页控件（上一页/下一页/跳页）。
    // Builds the blueprint browse page: source picker, install target picker, search box,
    // result card list and pagination controls (previous/next/jump to page).
    async Task<Control> BlueprintsPage()
    {
        Button previous = null!,
            next = null!;
        var loading = false;
        BlueprintBrowse? current = null;
        var source = Choice(new[] { "schematicraft", "mcschematic", "cms" }, blueprintSource);
        var query = Input("", "Search blueprints");
        var results = Stack();
        var status = T("");
        var pageLabel = T("");
        var jump = Input("1");
        jump.Width = 70;
        // 安装目标候选：后台枚举支持 schematics 目录的实例。
        // Install target candidates: enumerates instances with a schematics directory (in the background).
        var target = Choice(
            await Task.Run(() =>
                session
                    .Store.Config.Instances.ToArray()
                    .Where(i => SchematicManager.EnsureDirectory(session.Store, i, false) != null)
                    .ToArray()
            ),
            session.Selected
        );
        var body = Stack(Field("Source", source), Field("Install to", target));
        // 搜索按钮：以当前查询词从第 1 页开始加载。
        // Search button: loads from page 1 with the current query text.
        var search = Btn("Search", () => Load(query.Text?.Trim() ?? "", 1), true);
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 10,
        };
        row.Children.Add(query);
        Grid.SetColumn(search, 1);
        row.Children.Add(search);
        body.Children.Add(row);
        body.Children.Add(status);
        body.Children.Add(results);
        // 上一页/下一页按钮：基于当前状态页码加载相邻页。
        // Previous/next buttons: load the adjacent page based on the current state's page number.
        previous = Btn("Previous", () => Load(current?.Query ?? "", (current?.Page ?? 1) - 1));
        next = Btn("Next", () => Load(current?.Query ?? "", (current?.Page ?? 1) + 1));
        body.Children.Add(
            Row(
                previous,
                pageLabel,
                jump,
                // 跳页按钮：解析页码输入，非法输入抛出异常。
                // Jump-to-page button: parses the page input; invalid input throws.
                Btn(
                    "Go",
                    () =>
                        int.TryParse(jump.Text, out var value) && value > 0
                            ? Load(current?.Query ?? "", value)
                            : throw new IOException("Enter a valid page number.")
                ),
                next
            )
        );
        // 将浏览状态渲染到界面：同步查询词/页码/状态文本，
        // 为每个蓝图生成带封面图与元信息的卡片，并更新分页按钮状态。
        // Renders a browse state to the UI: syncs the query/page/status text,
        // generates a card with cover image and metadata for each blueprint,
        // and updates the pagination button states.
        void Draw(BlueprintBrowse state)
        {
            current = state;
            results.Children.Clear();
            query.Text = state.Query;
            jump.Text = state.Page.ToString();
            status.Text = state.Message;
            foreach (var entry in state.Items)
            {
                // 卡片标签区：标题 + 作者/下载量/版本/大小等元信息 + 单行截断的描述。
                // Card label area: title + author/downloads/versions/size metadata + a single-line trimmed description.
                var labels = Stack(T(entry.Title, 15, true));
                labels.Spacing = 5;
                foreach (
                    var value in new[]
                    {
                        entry.Author,
                        entry.Downloads.Length > 0 ? Ui("Downloads: ") + entry.Downloads : "",
                        entry.Versions,
                        entry.Size,
                    }
                )
                    if (value.Length > 0)
                        labels.Children.Add(T(value, 12));
                if (entry.Description.Length > 0)
                {
                    // 描述文本：换行替换为空格，最多显示一行并以省略号截断。
                    // Description text: newlines replaced with spaces, at most one line with ellipsis trimming.
                    var description = T(
                        entry.Description.Replace('\r', ' ').Replace('\n', ' '),
                        12
                    );
                    description.MaxLines = 1;
                    description.TextTrimming = TextTrimming.CharacterEllipsis;
                    labels.Children.Add(description);
                }
                // “查看详情”按钮：导航到蓝图详情页。
                // "View details" button: navigates to the blueprint details page.
                labels.Children.Add(
                    Btn(
                        "View blueprint details",
                        () =>
                            BlueprintDetails(
                                entry,
                                blueprintSource,
                                target.SelectedItem as Instance
                            )
                    )
                );
                // 卡片布局：左列封面图（120x90），右列标签区。
                // Card layout: cover image (120x90) in the left column, label area in the right.
                var card = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("120,*"),
                    ColumnSpacing = 12,
                };
                var picture = Preview(entry.ImageUrl, blueprintSource == "cms");
                picture.Width = 120;
                picture.Height = 90;
                picture.VerticalAlignment = VerticalAlignment.Top;
                card.Children.Add(picture);
                Grid.SetColumn(labels, 1);
                card.Children.Add(labels);
                var container = Card(card);
                container.Padding = new Thickness(11, 7);
                results.Children.Add(container);
            }
            // 分页按钮可用性：第 1 页禁用上一页，无下一页时禁用下一页。
            // Pagination button availability: previous is disabled on page 1, next when there is no next page.
            previous.IsEnabled = state.Page > 1;
            next.IsEnabled = state.Next;
            // 页码标签：有总数时显示“当前页/总页数”（CMS 每页 20 条、其余每页 16 条）。
            // Page label: shows "current/total pages" when a total is known (CMS uses 20 per page, others 16).
            pageLabel.Text = state.Total is int total
                ? $"{state.Page}/{Math.Max(1, (total + (blueprintSource == "cms" ? 19 : 15)) / (blueprintSource == "cms" ? 20 : 16))}"
                : state.Page.ToString();
        }
        // 加载指定查询词与页码的蓝图列表：优先读缓存，未命中则按来源
        // （CMS 或通用蓝图服务）发起搜索请求并写入缓存，最后渲染结果。
        // Loads the blueprint list for the given query and page: reads the cache first,
        // otherwise issues a search request via the CMS or generic blueprint service
        // and stores it in the cache, then renders the results.
        async Task Load(string text, int page)
        {
            // 防止并发加载与非法页码。
            // Guards against concurrent loads and invalid page numbers.
            if (loading || page < 1)
                return;
            var provider = source.SelectedItem?.ToString() ?? "schematicraft";
            // CMS 来源需先接受访问须知。
            // The CMS source requires accepting the access notice first.
            if (provider == "cms" && !cmsAccepted)
            {
                if (!await CmsNotice())
                    return;
                cmsAccepted = true;
            }
            loading = true;
            source.IsEnabled = false;
            status.Text = Ui("Loading…");
            try
            {
                // 缓存未命中时发起网络请求。
                // Issues a network request when the cache misses.
                if (!blueprintCache.TryGetValue((provider, text, page), out var state))
                {
                    var ct = navigationRequest?.Token ?? default;
                    if (provider == "cms")
                    {
                        // CMS 搜索：恢复用户请求标记，结果可能来自缓存（附过期提示）。
                        // CMS search: resumes the user-request marker; results may come from the cache (with a stale notice).
                        session.Cms.ResumeUserRequest();
                        var response = await session.Cms.Search(text, "download", page, ct);
                        state = new(
                            text,
                            page,
                            response.Items,
                            page < response.Pages,
                            response.Total,
                            response.Stale
                                ? Ui("Showing cached results. They may be out of date.")
                                : ""
                        );
                    }
                    else
                    {
                        // 通用蓝图服务搜索（Schematicraft / MCSchematic）。
                        // Generic blueprint service search (Schematicraft / MCSchematic).
                        var response = await session.Blueprints.Search(text, page, ct, provider);
                        state = new(text, page, response.Items, response.HasNext, response.Total);
                    }
                    blueprintCache[(provider, text, page)] = state;
                }
                // 记录当前来源与该来源的最近状态，供来源切换时恢复。
                // Records the current source and its latest state for restoration on source switch.
                blueprintSource = provider;
                lastBlueprintState[provider] = state;
                Draw(state);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                // 加载失败时在状态栏显示错误消息。
                // Shows the error message in the status bar on load failure.
                status.Text = ex.Message;
            }
            finally
            {
                loading = false;
                source.IsEnabled = true;
            }
        }
        // 来源切换：CMS 需重新确认须知；非 CMS 来源若有缓存状态则直接恢复，否则重新加载。
        // Source switch: CMS requires re-accepting the notice; non-CMS sources restore their cached
        // state when available, otherwise reload.
        source.SelectionChanged += async (_, _) =>
        {
            var provider = source.SelectedItem?.ToString() ?? "schematicraft";
            if (provider == "cms")
                cmsAccepted = false;
            if (lastBlueprintState.TryGetValue(provider, out var cached) && provider != "cms")
            {
                blueprintSource = provider;
                Draw(cached);
            }
            else
                await Load("", 1);
        };
        // 搜索框回车触发搜索。
        // Pressing Enter in the search box triggers a search.
        query.KeyDown += async (_, e) =>
        {
            if (e.Key == global::Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                await Load(query.Text?.Trim() ?? "", 1);
            }
        };
        // 初始状态：优先恢复当前来源的缓存状态；校验模式下不自动加载。
        // Initial state: restores the cached state of the current source when available;
        // does not auto-load in verification mode.
        if (lastBlueprintState.TryGetValue(blueprintSource, out var cached))
            Draw(cached);
        else if (!Verifying)
            _ = Load("", 1);
        return body;
    }

    // 弹出 CMS 访问须知对话框：说明 CMS 无公开 API、频繁请求可能触发
    // 403/429 错误；确认按钮带 3 秒倒计时，倒计时结束前不可点击。
    // Shows the CMS access notice dialog: explains that CMS has no public API and frequent
    // requests may trigger 403/429 errors; the confirm button has a 3-second countdown
    // and is disabled until it finishes.
    Task<bool> CmsNotice() => ShowTimedNotice("Access notice",
        "CMS does not currently provide a public API. Frequent requests may cause HTTP 403 or 429 errors. Please use search responsibly and avoid repeated requests in a short period.", 3);

    // CMS 须知与插件校验警告共用此窗口，由调用方指定最短阅读秒数。
    // CMS notices and plugin verification warnings share this dialog. The caller sets the minimum reading time in seconds.
    async Task<bool> ShowTimedNotice(string title, string message, int seconds)
    {
        var window = new Window
        {
            Title = Ui(title),
            Width = 540,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
        };
        PrepareDialog(window);
        var accepted = Btn(
            string.Format(Ui("I understand ({0}s)"), seconds),
            () =>
            {
                window.Close(true);
                return Task.CompletedTask;
            },
            true
        );
        accepted.IsEnabled = false;
        window.Content = new Border
        {
            Padding = new Thickness(24),
            Child = Stack(
                T(title, 20, true),
                T(message, selectable: true),
                accepted
            ),
        };
        // 倒计时结束前禁止关闭窗口。
        // Prevents closing the window before the countdown finishes.
        var ready = false;
        window.Closing += (_, e) =>
        {
            if (!ready)
                e.Cancel = true;
        };
        // 窗口打开后执行倒计时，结束后启用确认按钮。
        // Runs the countdown after the window opens, then enables the confirm button.
        window.Opened += async (_, _) =>
        {
            for (var remaining = seconds; remaining > 0; remaining--)
            {
                accepted.Content = Ui("I understand") + $" ({remaining}s)";
                await Task.Delay(1000);
            }
            ready = true;
            accepted.Content = Ui("I understand");
            accepted.IsEnabled = true;
        };
        return await window.ShowDialog<bool>(this);
    }

    // 打开蓝图详情页：显示封面、标题、作者、统计信息、描述（Markdown）、
    // 安装目标选择与文件列表（每个文件可单独下载或安装到实例）。
    // Opens the blueprint details page: shows the cover, title, author, statistics,
    // description (Markdown), install target picker and the file list (each file can be
    // downloaded individually or installed into an instance).
    async Task BlueprintDetails(Blueprint entry, string source, Instance? selected)
    {
        // 页面代际标记：导航离开后丢弃过期的异步结果。
        // Page generation marker: discards stale async results after navigating away.
        var revision = ++generation;
        pageTitle.Text = entry.Title;
        SetPageBack(() => Navigate("blueprints"));
        var host = Stack(T("Loading…"));
        pageContent.Content = host;
        var ct = navigationRequest?.Token ?? default;
        if (source == "cms")
            session.Cms.ResumeUserRequest();
        // 按来源获取蓝图详情（CMS 或通用蓝图服务）。
        // Fetches the blueprint details via the CMS or generic blueprint service.
        var detail =
            source == "cms"
                ? (await session.Cms.Detail(entry, ct)).Detail
                : await session.Blueprints.Details(entry, source, ct);
        // 页面已过期（用户已导航离开）时不再更新界面。
        // Does not update the UI when the page is stale (the user has navigated away).
        if (revision != generation)
            return;
        host.Children.Clear();
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("140,*"),
            ColumnSpacing = 14,
        };
        header.Children.Add(Preview(entry.ImageUrl, source == "cms"));
        var labels = Stack(
            T(entry.Title, 23, true),
            T(entry.Author),
            T(entry.Downloads + " · " + entry.Versions + " · " + entry.Size),
            Btn(
                "Open website",
                () =>
                {
                    Open(entry.Website);
                    return Task.CompletedTask;
                }
            )
        );
        Grid.SetColumn(labels, 1);
        header.Children.Add(labels);
        host.Children.Add(Card(header));
        host.Children.Add(
            new Expander
            {
                Header = Ui("Description"),
                Content = MarkdownContent(detail.Entry.Description + "\n" + detail.Note),
                IsExpanded = session.Store.Config.Settings.ExpandProjectIntroduction,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            }
        );
        // 后台枚举支持蓝图（schematics）目录的实例，作为安装目标候选。
        // Enumerates instances with a schematics directory (in the background) as install target candidates.
        var targets = await Task.Run(() =>
            session
                .Store.Config.Instances.ToArray()
                .Where(i => SchematicManager.EnsureDirectory(session.Store, i, false) != null)
                .ToArray()
        );
        var picker = Choice(targets, selected);
        host.Children.Add(Field("Install to", picker));
        // 为每个蓝图文件生成卡片：文件名、大小，以及“下载文件”与“安装蓝图”按钮。
        // Generates a card for each blueprint file: name, size, and "Download file" / "Install blueprint" buttons.
        foreach (var file in detail.Files)
        {
            // 安装按钮：将文件安装到所选实例；无可用实例时禁用。
            // Install button: installs the file into the selected instance; disabled when no instance is available.
            var install = Btn(
                "Install blueprint",
                () => SaveBlueprint(file, entry, source, picker.SelectedItem as Instance),
                true
            );
            install.IsEnabled = targets.Length > 0;
            host.Children.Add(
                Card(
                    Stack(
                        T(file.Name, 15, true),
                        T(file.Size, 12),
                        Row(
                            Btn("Download file", () => SaveBlueprint(file, entry, source, null)),
                            install
                        )
                    )
                )
            );
        }
    }

    // 下载蓝图文件：先下载到临时暂存目录，然后要么导入到目标实例的
    // schematics 目录，要么通过“另存为”对话框保存到用户指定位置；
    // 无论成功与否最终都会清理暂存目录。
    // Downloads a blueprint file: first downloads it into a temporary staging directory,
    // then either imports it into the target instance's schematics directory or saves it
    // to a user-chosen location via a "Save As" dialog; the staging directory is always
    // cleaned up afterwards.
    async Task SaveBlueprint(CmsFile file, Blueprint entry, string source, Instance? target)
    {
        // 安装到实例前确保没有其他文件操作正在进行。
        // Ensures no other file operations are in progress before installing into an instance.
        if (target != null)
            session.EnsureFilesIdle();
        await session.Run(
            "Download blueprint",
            async ct =>
            {
                // 临时暂存目录（随机 GUID 命名，避免冲突）。
                // Temporary staging directory (named with a random GUID to avoid conflicts).
                var stage = Path.Combine(
                    session.Store.Root,
                    "blueprint-downloads",
                    Guid.NewGuid().ToString("N")
                );
                Directory.CreateDirectory(stage);
                try
                {
                    if (source == "cms")
                        session.Cms.ResumeUserRequest();
                    // 按来源下载文件到暂存目录。
                    // Downloads the file into the staging directory via the appropriate source.
                    var downloaded =
                        source == "cms"
                            ? await session.Cms.Download(file, stage, ct)
                            : await session.Blueprints.Download(
                                entry.Id,
                                stage,
                                ct,
                                source,
                                entry.Version
                            );
                    if (target != null)
                    {
                        // 安装路径：导入到实例的 schematics 目录。
                        // Install path: imports into the instance's schematics directory.
                        var directory =
                            SchematicManager.EnsureDirectory(session.Store, target)
                            ?? throw new IOException("The instance no longer supports schematics.");
                        await SchematicManager.Import(directory, [downloaded], ct);
                    }
                    else
                    {
                        // 下载路径：通过“另存为”对话框保存；用户取消则中止任务。
                        // Download path: saves via a "Save As" dialog; aborts the task if the user cancels.
                        var destination = await SaveFile(
                            Path.GetFileName(downloaded),
                            Path.GetExtension(downloaded)
                        );
                        if (destination == null)
                            session.Cancel();
                        ct.ThrowIfCancellationRequested();
                        using (session.Reserve(WorkTargets.Files(destination!)))
                            await Task.Run(() => File.Copy(downloaded, destination!, true), ct);
                    }
                }
                finally
                {
                    // 清理暂存目录。
                    // Cleans up the staging directory.
                    if (Directory.Exists(stage))
                        Directory.Delete(stage, true);
                }
            },
            targets: target == null ? WorkTargets.Download(file.Id) : WorkTargets.Files(session.Store.GameDirectory(target))
        );
    }

    // 封面图并发门控：最多同时下载 2 张封面图，避免列表滚动时发起过多请求。
    // Cover image concurrency gate: at most 2 covers are downloaded simultaneously,
    // avoiding excessive requests while the list scrolls.
    readonly SemaphoreSlim imageGate = new(2);

    // 创建懒加载的封面图控件：仅在控件可见（有效视口非零）时下载图片，
    // 下载受并发门控限制；控件卸载时释放位图。
    // Creates a lazily-loaded cover image control: the image is downloaded only when the
    // control is visible (non-zero effective viewport), downloads are limited by the
    // concurrency gate; the bitmap is released when the control detaches.
    Image Preview(string url, bool cms = false)
    {
        var image = new Image
        {
            Width = 96,
            Height = 72,
            Stretch = Stretch.UniformToFill,
        };
        var started = false;
        var attached = false;
        image.AttachedToVisualTree += (_, _) => attached = true;
        // 卸载时释放位图，防止内存泄漏。
        // Releases the bitmap on detach to prevent memory leaks.
        image.DetachedFromVisualTree += (_, _) =>
        {
            attached = false;
            if (image.Source is IDisposable bitmap)
                bitmap.Dispose();
            image.Source = null;
        };
        // 有效视口变化（控件变为可见）时触发一次下载。
        // Triggers a one-time download when the effective viewport changes (control becomes visible).
        image.EffectiveViewportChanged += async (_, e) =>
        {
            if (
                started
                || string.IsNullOrWhiteSpace(url)
                || e.EffectiveViewport.Width <= 0
                || e.EffectiveViewport.Height <= 0
            )
                return;
            started = true;
            try
            {
                await imageGate.WaitAsync();
                byte[] bytes;
                try
                {
                    // CMS 来源走 CMS 封面接口，其余走通用封面下载（带白名单与缓存）。
                    // CMS sources use the CMS cover endpoint; others use the generic cover download (with allowlist and cache).
                    bytes = cms
                        ? await session.Cms.Cover(url, navigationRequest?.Token ?? default)
                        : await CoverBytes(url);
                }
                finally
                {
                    imageGate.Release();
                }
                // 控件仍挂载时才设置图片源。
                // Sets the image source only if the control is still attached.
                if (attached)
                    image.Source = new Bitmap(new MemoryStream(bytes));
            }
            catch { }
        };
        return image;
    }

    // 下载封面图字节：仅允许 HTTPS 白名单主机（Modrinth/Forge/Schematicraft 等），
    // 结果按 URL 的 SHA256 缓存 24 小时，单张限制 4MB，缓存目录总量超过
    // 64MB 时按最旧写入时间淘汰。
    // Downloads cover image bytes: only HTTPS allowlisted hosts (Modrinth/Forge/Schematicraft,
    // etc.) are permitted; results are cached by the URL's SHA256 for 24 hours, a single
    // image is limited to 4MB, and the cache directory is trimmed (oldest first) when its
    // total size exceeds 64MB.
    async Task<byte[]> CoverBytes(string url)
    {
        // 主机白名单校验：非 HTTPS、非默认端口、带用户信息或主机不在白名单内均拒绝。
        // Host allowlist validation: rejects non-HTTPS, non-default ports, user info, or hosts not on the allowlist.
        if (
            !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != "https"
            || !uri.IsDefaultPort
            || uri.UserInfo.Length > 0
            || uri.Host
                is not (
                    "cdn.modrinth.com"
                    or "media.forgecdn.net"
                    or "mediafilez.forgecdn.net"
                    or "api.schematicraft.com"
                    or "schematicraft.com"
                    or "mcschematic.top"
                )
        )
            throw new IOException("Untrusted preview host.");
        // 本地缓存目录与按 URL 哈希命名的缓存文件。
        // Local cache directory and the cache file named by the URL hash.
        var folder = Path.Combine(session.Store.Root, "cache", "avalonia-covers");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(
            folder,
            Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(url)
                )
            ) + ".image"
        );
        // 24 小时内的缓存直接返回。
        // Returns the cache directly when it is less than 24 hours old.
        if (File.Exists(path) && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddHours(-24))
            return await File.ReadAllBytesAsync(path);
        // 25 秒下载超时。
        // 25-second download timeout.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var response = await session.ImageHttp.GetAsync(
            uri,
            System.Net.Http.HttpCompletionOption.ResponseHeadersRead,
            timeout.Token
        );
        response.EnsureSuccessStatusCode();
        // 响应校验：不超过 4MB 且 Content-Type 为 image/*。
        // Response validation: no larger than 4MB and Content-Type must be image/*.
        if (
            response.Content.Headers.ContentLength > 4 * 1024 * 1024
            || response.Content.Headers.ContentType?.MediaType?.StartsWith("image/") != true
        )
            throw new IOException("Invalid preview response.");
        // 流式读取响应体，边读边校验总大小。
        // Streams the response body, validating the total size as it reads.
        await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (output.Length + read > 4 * 1024 * 1024)
                throw new IOException("Preview is too large.");
            output.Write(buffer, 0, read);
        }
        var bytes = output.ToArray();
        // 写入本地缓存。
        // Writes the local cache.
        await File.WriteAllBytesAsync(path, bytes, timeout.Token);
        // 缓存目录总量超过 64MB 时按最旧写入时间逐个删除。
        // Trims the cache directory (oldest first) when its total size exceeds 64MB.
        var total = new DirectoryInfo(folder).EnumerateFiles().Sum(f => f.Length);
        foreach (
            var old in new DirectoryInfo(folder).EnumerateFiles().OrderBy(f => f.LastWriteTimeUtc)
        )
        {
            if (total <= 64L * 1024 * 1024)
                break;
            total -= old.Length;
            old.Delete();
        }
        return bytes;
    }
}
