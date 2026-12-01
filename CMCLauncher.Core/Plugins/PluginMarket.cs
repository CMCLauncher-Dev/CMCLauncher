using CMCLauncher.Plugin;

namespace CMCLauncher.Plugins;

public sealed class PluginHostContext(
    InstalledPlugin plugin, PluginStore store, Func<string> language, Func<string> theme,
    Action back, Action<string> notify, Func<string, string, CancellationToken, ValueTask<bool>> confirm,
    Func<bool>? hasUiThreadAccess = null, Func<Action, bool>? queueUi = null,
    Func<string, Task>? copyText = null, Func<Task<string?>>? pickFile = null, Store? launcherStore = null)
    : IPluginHost, IPluginPlatform, IPluginStorage, IPluginLogger, IPluginUiDispatcher,
        IPluginClipboard, IPluginFilePicker, IPluginInstances
{
    public string PluginId => plugin.Manifest.Id;
    public string PluginVersion => plugin.Manifest.Version;
    public string DataDirectory => store.DataDirectory(PluginId);
    public string LauncherVersion => store.Environment.LauncherVersion;
    public string Language => language();
    public string Theme => theme();
    public event EventHandler? AppearanceChanged;
    public void RaiseAppearanceChanged()
    {
        try { AppearanceChanged?.Invoke(this, EventArgs.Empty); }
        catch (Exception error) { Log(error.ToString()); }
    }
    public void GoBack() => back();
    public void Notify(string message) => notify(message);
    public ValueTask<bool> ConfirmAsync(string title, string message, CancellationToken cancellationToken) =>
        confirm(title, message, cancellationToken);

    /// <inheritdoc />
    public string ApiVersion => PluginEnvironment.ApiVersion;
    /// <inheritdoc />
    public string OperatingSystem => store.Environment.Platform;
    /// <inheritdoc />
    public string ProcessArchitecture => store.Environment.Architecture;
    /// <inheritdoc />
    public string UiFramework => store.Environment.Framework;
    /// <inheritdoc />
    public string ConfigurationDirectory => Directory.CreateDirectory(Path.Combine(DataDirectory, "config")).FullName;
    /// <inheritdoc />
    public string CacheDirectory => Directory.CreateDirectory(Path.Combine(DataDirectory, "cache")).FullName;
    /// <inheritdoc />
    public void WriteLog(PluginLogLevel level, string message, Exception? exception = null) =>
        Log(exception is null ? $"[{level}] {message}" : $"[{level}] {message}{System.Environment.NewLine}{exception}");
    /// <inheritdoc />
    public bool HasUiThreadAccess => hasUiThreadAccess?.Invoke() ?? false;

    /// <inheritdoc />
    public async ValueTask CopyTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var copy = copyText ?? throw new InvalidOperationException("The host clipboard is unavailable.");
        Task? operation = null;
        await InvokeOnUiThreadAsync(() => operation = copy(text), cancellationToken).ConfigureAwait(false);
        await operation!.ConfigureAwait(false);
    }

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

public sealed class PluginMarket<TControl>(PluginStore store, Func<InstalledPlugin, PluginHostContext> host)
    where TControl : class
{
    private readonly PluginRuntime<TControl> runtime = new(store);
    private readonly HashSet<string> pendingRestart = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim startup = new(1);
    private bool initialized;
    public PluginStore Store => store;
    public PluginDetails[] Catalog { get; private set; } = Array.Empty<PluginDetails>();
    public bool Offline { get; private set; }
    public bool HasCatalog { get; private set; }
    public int Tab { get; set; }
    public string Query { get; set; } = "";
    public string Channel { get; set; } = "stable";
    public string? Category { get; set; }
    public bool ShowIncompatible { get; set; }
    public string? Selected { get; set; }
    public string? Status { get; set; }
    public CancellationTokenSource? Operation { get; set; }

    public bool NeedsRestart(string id) => pendingRestart.Contains(id);
    public bool Blocked(InstalledPlugin installed) => PluginRuntime<TControl>.IsBlocked(Catalog, installed);
    public IEnumerable<InstalledPlugin> Tools => store.Installed.Where(p =>
        !store.SafeMode && p.Enabled && !p.RemoveOnRestart && !Blocked(p) && p.Error is null && !NeedsRestart(p.Manifest.Id) &&
        (!p.Manifest.Preview || p.DirectoryName is not null) &&
        store.Environment.Supports(p.Manifest.ApiVersion, p.Manifest.MinLauncherVersion, p.Manifest.MaxLauncherVersion) &&
        p.Manifest.EntryPoints.Any(entry => store.Environment.Matches(entry.UiFramework, entry.Platforms, entry.Architectures)));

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

    public async Task RefreshAsync(CancellationToken token)
    {
        var snapshot = await store.Registry.ReadAsync(token, store.Installed.Select(p => p.Manifest.Id));
        Catalog = snapshot.Plugins;
        Offline = snapshot.Offline;
        HasCatalog = true;
    }

    public PluginRelease? Target(PluginDetails detail) => store.Environment.Select(detail, Channel);
    public string NameFor(InstalledPlugin plugin, string? locale) =>
        Catalog.FirstOrDefault(detail => detail.Id == plugin.Manifest.Id)?.NameFor(locale) ?? plugin.Manifest.NameFor(locale);
    public string DescriptionFor(InstalledPlugin plugin, string? locale) =>
        Catalog.FirstOrDefault(detail => detail.Id == plugin.Manifest.Id)?.DescriptionFor(locale) ?? plugin.Manifest.DescriptionFor(locale);
    public bool Matches(PluginDetails detail, string? locale) =>
        (Category is null || Category == detail.Category) &&
        ToolboxFilter.Matches(0, 0, ToolboxFilter.SearchTerms(Query),
            $"{detail.NameFor(locale)} {detail.DescriptionFor(locale)} {detail.Name} {detail.Description} {detail.Author} {detail.Category}");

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

    public async Task<PluginRuntime<TControl>.PageLease> OpenAsync(string id, CancellationToken token)
    {
        await InitializeAsync(token);
        if (!HasCatalog)
        {
            try { await RefreshAsync(token); }
            catch (IOException error) { Status = error.Message; }
        }
        if (NeedsRestart(id))
            throw new InvalidOperationException("Restart to complete the pending operation");
        return await LoadAsync(store.Installed.Single(p => p.Manifest.Id == id), token);
    }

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
                // A failed entry point might still hold its files. Keep the isolated directory.
            }
            else
                await store.ChangeAsync(id, current => current with { Error = error.Message }, CancellationToken.None);
            throw;
        }
    }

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

    private async Task RemoveNowAsync(InstalledPlugin plugin, CancellationToken token)
    {
        await store.ChangeAsync(plugin.Manifest.Id, _ => null, token);
        PluginStore.TryDelete(store.InstallDirectory(plugin));
        if (plugin.Previous is { } previous)
            PluginStore.TryDelete(store.InstallDirectory(previous));
    }
}
