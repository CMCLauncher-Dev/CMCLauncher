// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件运行时：管理插件的加载作用域与页面租约，控制插件生命周期。
//
// Plugin  runtime:  manages  plugin  load  scopes  and  page  leases, 
// controlling  the  plugin  lifecycle.
// ============================================================================

using System.Reflection;
using System.Runtime.Loader;
using CMCLauncher.Plugin;

namespace CMCLauncher.Plugins;

public sealed class PluginRuntime<TControl>(PluginStore store) where TControl : class
{
    // 此加载上下文用于依赖解析和卸载。插件仍拥有宿主权限，不受安全沙箱隔离。
    // This load context resolves dependencies and supports unloading. Plugins retain host privileges and are not sandboxed.
    private sealed class LoadScope(string path, Func<string, byte[]> verify) : AssemblyLoadContext(isCollectible: true)
    {
        private readonly AssemblyDependencyResolver resolver = new(path);

        protected override Assembly? Load(AssemblyName name)
        {
            // 共享宿主 API 和界面程序集，保证跨加载上下文传递的接口具有相同类型标识。
            // Share host API and UI assemblies to preserve type identity across load contexts.
            var simple = name.Name!;
            if (simple == typeof(IPlugin).Assembly.GetName().Name || simple == typeof(TControl).Assembly.GetName().Name ||
                simple == "Avalonia" || simple.StartsWith("Avalonia.", StringComparison.Ordinal) ||
                simple is "WinRT.Runtime" or "Microsoft.WinUI" || simple.StartsWith("Microsoft.Windows", StringComparison.Ordinal))
                return Default.LoadFromAssemblyName(name);
            var resolved = resolver.ResolveAssemblyToPath(name);
            if (resolved is not null)
                return LoadVerified(resolved);
            foreach (var directory in new[] { Path.GetDirectoryName(path)!, Path.Combine(Path.GetDirectoryName(path)!, "dependencies") })
            {
                var candidate = Path.Combine(directory, simple + ".dll");
                if (File.Exists(candidate))
                    return LoadVerified(candidate);
            }
            return null;
        }

        internal Assembly LoadVerified(string file) => LoadFromStream(new MemoryStream(verify(file), false));

        private IntPtr LoadNative(string file)
        {
            verify(file);
            return LoadUnmanagedDllFromPath(file);
        }

        protected override IntPtr LoadUnmanagedDll(string name) =>
            resolver.ResolveUnmanagedDllToPath(name) is { } library ? LoadNative(library) : IntPtr.Zero;
    }

    private readonly HashSet<string> touched = new(StringComparer.Ordinal);
    public bool WasLoaded(string id) => touched.Contains(id);

    public async Task<PageLease> OpenAsync(InstalledPlugin plugin, IPluginHost host,
        IReadOnlyList<PluginDetails> catalog, CancellationToken token)
    {
        if (store.SafeMode || !plugin.Enabled || plugin.RemoveOnRestart)
            throw new InvalidOperationException("Plugin is disabled");
        if (IsBlocked(catalog, plugin))
            throw new InvalidOperationException("Blocked plugin version");
        var directory = store.InstallDirectory(plugin);
        var trust = store.Registry.Trust;
        // 旧安装记录没有摘要时，以本次首次读取为基准，后续依赖加载沿用该值。
        // For legacy records, pin the first read of this session and reuse it for later dependency loads.
        var pin = plugin.PayloadDigest;
        byte[] Verify(string file) => trust.CheckDirectory(directory, plugin.Manifest.Id, plugin.Manifest.Version,
            PluginFiles.Relative(Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/')), pin, capture: digest => pin ??= digest);
        var metadata = Verify(Path.Combine(directory, File.Exists(Path.Combine(directory, "plugin.json"))
            ? "plugin.json" : "info.json"));
        var manifest = await store.ReadManifestAsync(directory, token, metadata);
        if (manifest.Id != plugin.Manifest.Id || manifest.Version != plugin.Manifest.Version)
            throw new InvalidDataException("Installed plugin manifest disagrees with installation record");
        foreach (var dependency in manifest.Dependencies)
        {
            var installed = store.Installed.FirstOrDefault(p => p.Manifest.Id == dependency.Id && p.Enabled &&
                !p.RemoveOnRestart && p.Error is null);
            if (installed is null || IsBlocked(catalog, installed) ||
                new SemVersion(installed.Manifest.Version).CompareTo(new(dependency.MinVersion)) < 0 ||
                (dependency.MaxVersion is { } max && new SemVersion(installed.Manifest.Version).CompareTo(new(max)) > 0))
                throw new InvalidOperationException($"Missing compatible dependency: {dependency.Id}");
        }
        await store.PrepareConfigurationAsync(plugin, token);
        var entry = store.GetEntry(manifest);
        var path = Path.GetFullPath(Path.Combine(directory, entry.Assembly));
        var scope = new LoadScope(path, Verify);
        var lease = new PageLease(scope, host);
        try
        {
            touched.Add(manifest.Id);
            var assembly = scope.LoadVerified(path);
            var type = assembly.GetType(entry.Type, throwOnError: true)!;
            lease.Instance = Activator.CreateInstance(type);
            if (lease.Instance is not IPluginPageFactory<TControl> factory)
                throw new InvalidDataException("Entry point does not implement the host Plugin API");
            lease.Plugin = factory;
            await factory.InitializeAsync(host, token);
            await factory.EnableAsync(token);
            lease.Control = factory.CreatePage(token) ?? throw new InvalidDataException("Plugin returned an empty page");
            if (lease.Control is IPluginPage page)
                await page.EnterAsync(token);
            return lease;
        }
        catch
        {
            await lease.DisposeAsync();
            throw;
        }
    }

    public static bool IsBlocked(IReadOnlyList<PluginDetails> catalog, InstalledPlugin installed) =>
        catalog.FirstOrDefault(p => p.Id == installed.Manifest.Id)?.Versions
            .Any(r => r.Version == installed.Manifest.Version && r.Blocked) == true;

    public sealed class PageLease : IAsyncDisposable
    {
        private AssemblyLoadContext? scope;
        private readonly IPluginHost host;
        public void AppearanceChanged()
        {
            if (host is PluginHostContext context)
                context.RaiseAppearanceChanged();
        }
        internal object? Instance;
        internal IPlugin? Plugin;
        public TControl? Control { get; internal set; }

        internal PageLease(AssemblyLoadContext scope, IPluginHost host)
        {
            this.scope = scope;
            this.host = host;
        }

        public async ValueTask DisposeAsync()
        {
            if (scope is null)
                return;
            var context = scope;
            scope = null;
            async ValueTask Guard(Func<ValueTask> operation)
            {
                try { await operation(); }
                catch (Exception error) { host.Log(error.ToString()); }
            }
            if (Control is IPluginPage page)
                await Guard(() => page.LeaveAsync(CancellationToken.None));
            if (Control is IAsyncDisposable disposable && !ReferenceEquals(Control, Instance))
                await Guard(disposable.DisposeAsync);
            if (Plugin is { } plugin)
            {
                await Guard(() => plugin.DisableAsync(CancellationToken.None));
                await Guard(plugin.DisposeAsync);
            }
            Control = null;
            Instance = null;
            Plugin = null;
            context.Unload();
        }
    }
}