// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件宿主上下文与插件市场：PluginHostContext 实现插件 API 的宿主侧
// （IPluginHost/IPluginPlatform/IPluginStorage/IPluginLogger 等），
// 提供 UI 线程调度、剪贴板、文件选择器与实例列表访问；
// PluginMarket 管理插件目录、安装/启用/禁用/移除、加载与回滚逻辑。
//
// Plugin host context and plugin market: PluginHostContext implements the
// host side of the plugin API (IPluginHost/IPluginPlatform/IPluginStorage/
// IPluginLogger, etc.), providing UI thread dispatching, clipboard, file
// picker, and instance list access; PluginMarket manages the plugin
// catalog, install/enable/disable/remove, loading, and rollback logic.
// ============================================================================

using CMCLauncher.Plugin;

namespace CMCLauncher.Plugins;

// 插件宿主上下文：实现插件 API 的宿主侧接口，
// 将宿主能力（语言、主题、通知、确认、UI 调度、剪贴板、文件选择、实例列表）
// 暴露给插件。
// Plugin host context: implements the host-side interfaces of the plugin
// API, exposing host capabilities (language, theme, notifications,
// confirmation, UI dispatch, clipboard, file picker, instance list) to
// plugins.
public sealed class PluginHostContext(
    InstalledPlugin plugin, PluginStore store, Func<string> language, Func<string> theme,
    Action back, Action<string> notify, Func<string, string, CancellationToken, ValueTask<bool>> confirm,
    Func<bool>? hasUiThreadAccess = null, Func<Action, bool>? queueUi = null,
    Func<string, Task>? copyText = null, Func<Task<string?>>? pickFile = null, Store? launcherStore = null,
    Func<string, string, Task<string?>>? pickSaveFile = null)
    : IPluginHost, IPluginPlatform, IPluginStorage, IPluginLogger, IPluginUiDispatcher,
        IPluginClipboard, IPluginFilePicker, IPluginInstances, IPluginSaveFilePicker, IPluginGameLogs, IPluginConfiguration
{
    // 插件 ID。/ The plugin ID.
    public string PluginId => plugin.Manifest.Id;
    // 插件版本。/ The plugin version.
    public string PluginVersion => plugin.Manifest.Version;
    // 插件数据目录。/ The plugin data directory.
    public string DataDirectory => store.DataDirectory(PluginId);
    // 启动器版本。/ The launcher version.
    public string LauncherVersion => store.Environment.LauncherVersion;
    // 当前语言。/ The current language.
    public string Language => language();
    // 当前主题。/ The current theme.
    public string Theme => theme();
    // 外观（语言/主题）变化事件。/ Appearance (language/theme) changed event.
    public event EventHandler? AppearanceChanged;

    // 触发外观变化事件；订阅者异常仅记录日志，不向外传播。
    // Raises the appearance-changed event; subscriber exceptions are only
    // logged and never propagated.
    public void RaiseAppearanceChanged()
    {
        try { AppearanceChanged?.Invoke(this, EventArgs.Empty); }
        catch (Exception error) { Log(error.ToString()); }
    }

    // 返回上一页。/ Navigates back.
    public void GoBack() => back();
    // 向用户显示通知。/ Shows a notification to the user.
    public void Notify(string message) => notify(message);
    // 向用户显示确认对话框。/ Shows a confirmation dialog to the user.
    public ValueTask<bool> ConfirmAsync(string title, string message, CancellationToken cancellationToken) =>
        confirm(title, message, cancellationToken);

    /// <inheritdoc />
    public string ApiVersion => plugin.Manifest.ApiVersion;
    /// <inheritdoc />
    public string OperatingSystem => store.Environment.Platform;
    /// <inheritdoc />
    public string ProcessArchitecture => store.Environment.Architecture;
    /// <inheritdoc />
    public string UiFramework => store.Environment.Framework;
    // 配置目录（不存在时自动创建）。
    // Configuration directory (created if it does not exist).
    /// <inheritdoc />
    public string ConfigurationDirectory => Directory.CreateDirectory(Path.Combine(DataDirectory, "config")).FullName;
    /// <inheritdoc />
    public string ConfigurationFilePath => store.ConfigurationFilePath(plugin);

    // 缓存目录（不存在时自动创建）。
    // Cache directory (created if it does not exist).
    /// <inheritdoc />
    public string CacheDirectory => Directory.CreateDirectory(Path.Combine(DataDirectory, "cache")).FullName;
    // 写入日志：带级别前缀，异常时附加完整堆栈。
    // Writes a log entry: prefixed with the level, with the full stack
    // trace appended when an exception is present.
    /// <inheritdoc />
    public void WriteLog(PluginLogLevel level, string message, Exception? exception = null) =>
        Log(exception is null ? $"[{level}] {message}" : $"[{level}] {message}{System.Environment.NewLine}{exception}");
    // 当前线程是否已处于 UI 线程。
    // Whether the current thread is already the UI thread.
    /// <inheritdoc />
    public bool HasUiThreadAccess => hasUiThreadAccess?.Invoke() ?? false;

    // 复制文本到剪贴板：必须在 UI 线程上调用宿主剪贴板，
    // 因此先调度到 UI 线程再等待复制完成。
    // Copies text to the clipboard: the host clipboard must be invoked on
    // the UI thread, so it is dispatched to the UI thread first and then
    // awaited until the copy completes.
    /// <inheritdoc />
    public async ValueTask CopyTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var copy = copyText ?? throw new InvalidOperationException("The host clipboard is unavailable.");
        Task? operation = null;
        await InvokeOnUiThreadAsync(() => operation = copy(text), cancellationToken).ConfigureAwait(false);
        await operation!.ConfigureAwait(false);
    }

    // 打开文件选择器：必须在 UI 线程上调用，
    // 等待系统对话框关闭后再检查取消。
    // Opens the file picker: must be invoked on the UI thread; waits for
    // the system dialog to close before checking cancellation.
    /// <inheritdoc />
    public async ValueTask<string?> PickFileAsync(CancellationToken cancellationToken = default)
    {
        var pick = pickFile ?? throw new InvalidOperationException("The host file picker is unavailable.");
        Task<string?>? operation = null;
        await InvokeOnUiThreadAsync(() => operation = pick(), cancellationToken).ConfigureAwait(false);
        // 等待系统对话框关闭，再检查取消。 Wait for the system dialog to close before checking cancellation.
        var path = await operation!.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return path;
    }

    /// <inheritdoc />
    public async ValueTask<string?> PickSaveFileAsync(string suggestedFileName, string extension,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(suggestedFileName))
            throw new ArgumentException("Expected a non-blank file name.", nameof(suggestedFileName));
        if (suggestedFileName is "." or ".." || suggestedFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            suggestedFileName.IndexOfAny(['/', '\\']) >= 0 || suggestedFileName.Any(char.IsControl))
            throw new ArgumentException("Expected a file name without directory components.", nameof(suggestedFileName));
        if (string.IsNullOrEmpty(extension) || extension.Length < 2 || extension[0] != '.' ||
            extension.Skip(1).Any(character => !(character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9')))
            throw new ArgumentException("Expected a dot followed by ASCII letters or digits.", nameof(extension));
        var pick = pickSaveFile ?? throw new InvalidOperationException("The host save file picker is unavailable.");
        Task<string?>? operation = null;
        await InvokeOnUiThreadAsync(() => operation = pick(suggestedFileName, extension), cancellationToken).ConfigureAwait(false);
        var path = await operation!.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return path;
    }

    /// <inheritdoc />
    public async ValueTask<string?> ReadLatestGameLogAsync(string instanceId, int maxCharacters = 32_000,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            throw new ArgumentException("Expected a non-blank instance ID.", nameof(instanceId));
        if (maxCharacters is < 1 or > 32_000)
            throw new ArgumentOutOfRangeException(nameof(maxCharacters));
        var instances = launcherStore ?? throw new InvalidOperationException("The host instance list is unavailable.");
        string? path = null;
        await InvokeOnUiThreadAsync(() =>
        {
            var instance = instances.Config.Instances.FirstOrDefault(item => item.Id == instanceId);
            if (instance is not null)
                path = Path.Combine(instances.GameDirectory(instance), "logs", "latest.log");
        }, cancellationToken).ConfigureAwait(false);
        if (path is null)
            return null;

        return await Task.Run(() =>
        {
            try
            {
                // Keep context before the requested tail so redaction can see the credential field name.
                const int readLimit = 40_192;
                var tail = LogTail.Read(path, readLimit);
                if (tail.Length >= readLimit - 1)
                {
                    var firstBreak = tail.IndexOf('\n');
                    tail = firstBreak < 0 ? "" : tail[(firstBreak + 1)..];
                }
                var text = LogRedactor.Redact(tail);
                cancellationToken.ThrowIfCancellationRequested();
                var start = Math.Max(0, text.Length - maxCharacters);
                if (start > 0 && char.IsLowSurrogate(text[start]))
                    start++;
                return text[start..];
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }, cancellationToken).ConfigureAwait(false);
    }

    // 获取实例列表快照：在 UI 线程上读取启动器配置，
    // 返回只读快照以避免并发修改。
    // Gets a snapshot of the instance list: reads the launcher config on
    // the UI thread and returns a read-only snapshot to avoid concurrent
    // modification.
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<PluginInstanceInfo>> GetInstancesAsync(CancellationToken cancellationToken = default)
    {
        var config = launcherStore?.Config ?? throw new InvalidOperationException("The host instance list is unavailable.");
        IReadOnlyList<PluginInstanceInfo> snapshot = Array.Empty<PluginInstanceInfo>();
        await InvokeOnUiThreadAsync(() =>
            snapshot = Array.AsReadOnly(config.Instances.Select(instance => new PluginInstanceInfo(
                instance.Id, instance.Name, instance.GameVersion, instance.Loader,
                instance.Id == config.SelectedInstanceId)).ToArray()), cancellationToken).ConfigureAwait(false);
        return snapshot;
    }

    // 在 UI 线程上执行操作：若当前已在 UI 线程则直接执行；
    // 否则通过宿主调度器排队，取消只影响尚未开始的操作。
    // Invokes an action on the UI thread: executes directly when already
    // on the UI thread; otherwise queues it through the host dispatcher,
    // where cancellation only affects work that has not started.
    /// <inheritdoc />
    public async ValueTask InvokeOnUiThreadAsync(Action action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        cancellationToken.ThrowIfCancellationRequested();
        if (HasUiThreadAccess)
        {
            action();
            return;
        }

        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // 取消只影响尚未开始的操作。 Cancellation only affects work that has not started.
        var started = 0;
        using var registration = cancellationToken.Register(() =>
        {
            if (Interlocked.CompareExchange(ref started, 1, 0) == 0)
                pending.TrySetCanceled(cancellationToken);
        });
        if (queueUi?.Invoke(() =>
        {
            if (Interlocked.CompareExchange(ref started, 1, 0) != 0)
                return;
            try
            {
                action();
                pending.TrySetResult();
            }
            catch (Exception error) { pending.TrySetException(error); }
        }) != true)
            pending.TrySetException(new InvalidOperationException("The plugin host UI dispatcher is unavailable."));
        await pending.Task.ConfigureAwait(false);
    }

    // 追加写入插件日志文件（logs/plugin.log）；
    // 磁盘/权限错误静默忽略，避免影响插件运行。
    // Appends to the plugin log file (logs/plugin.log); disk/permission
    // errors are silently ignored so they never affect plugin execution.
    public void Log(string message)
    {
        try
        {
            var logs = Directory.CreateDirectory(Path.Combine(DataDirectory, "logs"));
            File.AppendAllText(Path.Combine(logs.FullName, "plugin.log"), $"[{DateTimeOffset.UtcNow:O}] {message}{System.Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

// 插件市场：管理插件目录（catalog）、安装/启用/禁用/移除、
// 页面加载（PageLease）与失败回滚。
// Plugin market: manages the plugin catalog, install/enable/disable/
// remove, page loading (PageLease), and rollback on failure.
public sealed class PluginMarket<TControl>(PluginStore store, Func<InstalledPlugin, PluginHostContext> host)
    where TControl : class
{
    // 插件运行时（负责实际加载插件程序集与页面）。
    // The plugin runtime (responsible for actually loading plugin
    // assemblies and pages).
    private readonly PluginRuntime<TControl> runtime = new(store);
    // 待重启后生效的插件 ID 集合（已加载的插件无法立即卸载）。
    // Set of plugin IDs whose changes take effect after a restart
    // (already-loaded plugins cannot be unloaded immediately).
    private readonly HashSet<string> pendingRestart = new(StringComparer.Ordinal);
    // 初始化互斥锁，保证 InitializeAsync 只执行一次。
    // Initialization mutex ensuring InitializeAsync runs only once.
    private readonly SemaphoreSlim startup = new(1);
    private bool initialized;
    // 插件商店。/ The plugin store.
    public PluginStore Store => store;
    // 插件目录（来自注册表快照）。/ The plugin catalog (from the registry snapshot).
    public PluginDetails[] Catalog { get; private set; } = Array.Empty<PluginDetails>();
    // 目录是否处于离线状态。/ Whether the catalog is offline.
    public bool Offline { get; private set; }
    // 是否已加载过目录。/ Whether the catalog has been loaded.
    public bool HasCatalog { get; private set; }
    // 当前选中的标签页。/ The currently selected tab.
    public int Tab { get; set; }
    // 搜索关键字。/ The search query.
    public string Query { get; set; } = "";
    // 发布渠道（stable/beta）。/ The release channel (stable/beta).
    public string Channel { get; set; } = "stable";
    // 分类过滤。/ The category filter.
    public string? Category { get; set; }
    // 是否显示不兼容插件。/ Whether to show incompatible plugins.
    public bool ShowIncompatible { get; set; }
    // 当前选中的插件 ID。/ The currently selected plugin ID.
    public string? Selected { get; set; }
    // 状态消息。/ The status message.
    public string? Status { get; set; }
    // 当前进行中的操作（用于取消）。/ The in-flight operation (for cancellation).
    public CancellationTokenSource? Operation { get; set; }

    // 插件是否等待重启后生效。/ Whether the plugin awaits a restart to take effect.
    public bool NeedsRestart(string id) => pendingRestart.Contains(id);
    // 插件版本是否被目录标记为阻止（blocked）。
    // Whether the plugin version is marked as blocked by the catalog.
    public bool Blocked(InstalledPlugin installed) => PluginRuntime<TControl>.IsBlocked(Catalog, installed);
    // Keep using the previous version until the staged update is validated on restart.
    private InstalledPlugin? ActiveVersion(InstalledPlugin installed) =>
        !NeedsRestart(installed.Manifest.Id) ? installed :
        installed.Previous is { } previous && installed.Enabled && !installed.RemoveOnRestart ? previous : null;

    private bool CanRun(InstalledPlugin plugin) =>
        !store.SafeMode && plugin.Enabled && !plugin.RemoveOnRestart && !Blocked(plugin) && plugin.Error is null &&
        (!plugin.Manifest.Preview || plugin.DirectoryName is not null) &&
        store.Environment.Supports(plugin.Manifest.ApiVersion, plugin.Manifest.MinLauncherVersion, plugin.Manifest.MaxLauncherVersion) &&
        plugin.Manifest.EntryPoints.Any(entry => store.Environment.Matches(entry.UiFramework, entry.Platforms, entry.Architectures) &&
            (plugin.Manifest.ApiVersion != "0.2" || File.Exists(Path.Combine(store.InstallDirectory(plugin), entry.Assembly))));

    public bool CanOpenPendingVersion(InstalledPlugin installed) =>
        NeedsRestart(installed.Manifest.Id) && ActiveVersion(installed) is { } active && CanRun(active);

    public IEnumerable<InstalledPlugin> Tools => store.Installed.Select(ActiveVersion).OfType<InstalledPlugin>().Where(CanRun);

    // 初始化市场：先移除标记为 RemoveOnRestart 的插件，
    // 然后刷新目录并试加载所有已启用的插件（验证可用性）。
    // Initializes the market: first removes plugins marked
    // RemoveOnRestart, then refreshes the catalog and trial-loads all
    // enabled plugins (to verify availability).
    public async Task InitializeAsync(CancellationToken token)
    {
        await startup.WaitAsync(token);
        try
        {
            if (initialized)
                return;
            foreach (var plugin in store.Installed.Where(p => p.RemoveOnRestart).ToArray())
                await RemoveNowAsync(plugin, token);
            if (!store.SafeMode && store.Installed.Any(p => p.Enabled))
            {
                try { await RefreshAsync(token); }
                catch (IOException error) { Status = error.Message; }
                foreach (var plugin in store.Installed.Where(p => p.Enabled && p.Previous is not null).ToArray())
                {
                    try { await using var trial = await LoadAsync(plugin, token); }
                    catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
                    {
                        Status = error.Message;
                    }
                }
            }
            initialized = true;
        }
        finally { startup.Release(); }
    }

    // 刷新插件目录：从注册表读取最新快照。
    // Refreshes the plugin catalog: reads the latest snapshot from the
    // registry.
    public async Task RefreshAsync(CancellationToken token)
    {
        var snapshot = await store.Registry.ReadAsync(token, store.Installed.Select(p => p.Manifest.Id));
        Catalog = snapshot.Plugins;
        Offline = snapshot.Offline;
        HasCatalog = true;
    }

    // 外部链接不携带版本。优先选择兼容的稳定版，并在确认前拦截重复安装和降级。
    // Links carry no version. Prefer compatible stable releases and reject reinstalls or downgrades before confirmation.
    public async Task<(PluginDetails Detail, PluginRelease Release)> ResolveInstallLinkAsync(
        string id, bool zh, CancellationToken token)
    {
        PluginFiles.Id(id);
        await RefreshAsync(token);
        if (Offline)
            throw new IOException(zh ? "请联网刷新插件市场后重试。" : "Reconnect to the plugin market and try again.");
        var detail = Catalog.SingleOrDefault(p => p.Id == id && !p.Delisted && !p.Deprecated)
            ?? throw new InvalidOperationException(zh ? "插件不存在或已下架。" : "Plugin not found or delisted.");
        var release = store.Environment.Select(detail, "stable") ?? store.Environment.Select(detail, "all")
            ?? throw new InvalidOperationException(zh ? "没有适合当前平台和界面框架的版本。" : "No compatible release for this platform and UI framework.");
        var current = store.Installed.FirstOrDefault(p => p.Manifest.Id == id);
        if (current != null && new SemVersion(current.Manifest.Version).CompareTo(new(release.Version)) >= 0)
            throw new InvalidOperationException(zh ? "已安装相同或更新版本。" : "This version or a newer one is already installed.");
        return (detail, release);
    }

    // 根据渠道选择插件的发布版本。
    // Selects the plugin release for the given channel.
    public PluginRelease? Target(PluginDetails detail) => store.Environment.Select(detail, Channel);
    // 获取插件名称（优先目录本地化，回退到清单）。
    // Gets the plugin name (prefers catalog localization, falls back to
    // the manifest).
    public string NameFor(InstalledPlugin plugin, string? locale) =>
        Catalog.FirstOrDefault(detail => detail.Id == plugin.Manifest.Id)?.NameFor(locale) ?? plugin.Manifest.NameFor(locale);
    // 获取插件描述（优先目录本地化，回退到清单）。
    // Gets the plugin description (prefers catalog localization, falls
    // back to the manifest).
    public string DescriptionFor(InstalledPlugin plugin, string? locale) =>
        Catalog.FirstOrDefault(detail => detail.Id == plugin.Manifest.Id)?.DescriptionFor(locale) ?? plugin.Manifest.DescriptionFor(locale);
    // 判断插件是否匹配当前分类与搜索条件。
    // Determines whether the plugin matches the current category and
    // search query.
    public bool Matches(PluginDetails detail, string? locale) =>
        (Category is null || Category == detail.Category) &&
        ToolboxFilter.Matches(0, 0, ToolboxFilter.SearchTerms(Query),
            $"{detail.NameFor(locale)} {detail.DescriptionFor(locale)} {detail.Name} {detail.Description} {detail.Author} {detail.Category}");

    // 安装插件：下载并安装后，若插件已加载则标记待重启；
    // 否则立即试加载验证可用性。
    // Installs a plugin: after downloading and installing, marks it for
    // restart if it is already loaded; otherwise trial-loads it
    // immediately to verify availability.
    public async Task InstallAsync(PluginDetails detail, PluginRelease release, IProgress<long>? progress, CancellationToken token)
    {
        await store.InstallAsync(detail, release, progress, token);
        var installed = store.Installed.Single(p => p.Manifest.Id == detail.Id);
        if (installed.Previous is not null && runtime.WasLoaded(detail.Id))
        {
            pendingRestart.Add(detail.Id);
            return;
        }
        if (!store.SafeMode && installed.Enabled)
        {
            await using var test = await OpenAsync(detail.Id, CancellationToken.None);
        }
    }

    // 打开插件页面：确保已初始化且目录可用，
    // 返回页面租约（PageLease，释放时卸载页面）。
    // Opens a plugin page: ensures initialization and catalog
    // availability, and returns a page lease (PageLease, which unloads
    // the page on disposal).
    public async Task<PluginRuntime<TControl>.PageLease> OpenAsync(string id, CancellationToken token)
    {
        await InitializeAsync(token);
        // 本地工具打开时可直接使用安装记录，无需因缺少目录快照而再次请求市场。
        // Installed tools can open from local records without an extra market request when a catalog snapshot is unavailable.
        if (!HasCatalog && !store.Installed.Any(p => p.Manifest.Id == id && p.Manifest.ApiVersion == "0.2"))
        {
            try { await RefreshAsync(token); }
            catch (IOException error) { Status = error.Message; }
        }
        var installed = store.Installed.Single(p => p.Manifest.Id == id);
        if (!NeedsRestart(id))
            return await LoadAsync(installed, token);
        if (ActiveVersion(installed) is not { } active || !CanRun(active))
            throw new InvalidOperationException("Restart to complete the pending operation");
        return await runtime.OpenAsync(active, host(active), Catalog, token);
    }

    // 加载插件页面：成功后清除 Previous/Error 状态并清理旧目录；
    // 失败时回滚到 Previous 版本（若存在且未被阻止），
    // 否则记录错误信息。
    // Loads a plugin page: on success clears the Previous/Error state and
    // cleans up the old directory; on failure rolls back to the Previous
    // version (if present and not blocked), otherwise records the error.
    private async Task<PluginRuntime<TControl>.PageLease> LoadAsync(InstalledPlugin plugin, CancellationToken token)
    {
        var id = plugin.Manifest.Id;
        if (store.SafeMode || !plugin.Enabled || plugin.RemoveOnRestart)
            throw new InvalidOperationException("Plugin is disabled");
        var context = host(plugin);
        PluginRuntime<TControl>.PageLease? lease = null;
        try
        {
            lease = await runtime.OpenAsync(plugin, context, Catalog, token);
            if (plugin.Previous is not null || plugin.Error is not null)
            {
                await store.ChangeAsync(id, current => current with { Previous = null, Error = null }, CancellationToken.None);
                if (plugin.Previous is { } previous)
                    PluginStore.TryDelete(store.InstallDirectory(previous));
            }
            return lease;
        }
        catch (Exception error)
        {
            if (lease is not null)
                await lease.DisposeAsync();
            if (error is OperationCanceledException && token.IsCancellationRequested)
                throw;
            context.Log(error.ToString());
            if (plugin.Previous is { } previous && !Blocked(previous))
            {
                await store.ChangeAsync(id, current => previous with { Enabled = current.Enabled }, CancellationToken.None);
                // 失败的入口点可能仍占用文件，保留隔离目录。
                // A failed entry point might still hold its files. Keep the
                // isolated directory.
            }
            else
                await store.ChangeAsync(id, current => current with { Error = error.Message }, CancellationToken.None);
            throw;
        }
    }

    // 启用/禁用插件：启用被阻止的版本会抛出异常；
    // 启用后立即试加载验证。
    // Enables/disables a plugin: enabling a blocked version throws;
    // after enabling, trial-loads immediately to verify.
    public async Task SetEnabledAsync(InstalledPlugin plugin, bool enabled, CancellationToken token)
    {
        if (enabled && Blocked(plugin))
            throw new InvalidOperationException("Blocked plugin version");
        await store.ChangeAsync(plugin.Manifest.Id, current => current with { Enabled = enabled }, token);
        if (enabled && !store.SafeMode)
        {
            await using var test = await OpenAsync(plugin.Manifest.Id, token);
        }
    }

    // 移除插件：若插件已加载则标记为重启后移除；
    // 否则立即移除。
    // Removes a plugin: if the plugin is already loaded, marks it for
    // removal after restart; otherwise removes it immediately.
    public async Task RemoveAsync(InstalledPlugin plugin, CancellationToken token)
    {
        if (runtime.WasLoaded(plugin.Manifest.Id) && plugin.DirectoryName is null)
        {
            await store.ChangeAsync(plugin.Manifest.Id, current => current with { Enabled = false, RemoveOnRestart = true }, token);
            pendingRestart.Add(plugin.Manifest.Id);
        }
        else
            await RemoveNowAsync(plugin, token);
    }

    // 立即移除插件：从存储中删除记录并清理安装目录
    // （包括回滚版本目录）。
    // Removes a plugin immediately: deletes the record from the store and
    // cleans up the install directory (including the rollback version
    // directory).
    private async Task RemoveNowAsync(InstalledPlugin plugin, CancellationToken token)
    {
        await store.ChangeAsync(plugin.Manifest.Id, _ => null, token);
        PluginStore.TryDelete(store.InstallDirectory(plugin));
        if (plugin.Previous is { } previous)
            PluginStore.TryDelete(store.InstallDirectory(previous));
    }
}
