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
    private sealed class LoadScope(string path) : AssemblyLoadContext(isCollectible: true)
    {
        private readonly AssemblyDependencyResolver resolver = new(path);

        protected override Assembly? Load(AssemblyName name)
        {
            var simple = name.Name!;
            // 从默认上下文共享宿主和界面程序集，确保插件与宿主使用相同的窗口及接口类型。
            // Share host and UI assemblies from the default context so both sides see the same window and interface types.
            if (simple == typeof(PluginStore).Assembly.GetName().Name || simple == Assembly.GetEntryAssembly()?.GetName().Name ||
                simple == typeof(IPlugin).Assembly.GetName().Name || simple == typeof(TControl).Assembly.GetName().Name ||
                simple == "Avalonia" || simple.StartsWith("Avalonia.", StringComparison.Ordinal) ||
                simple is "WinRT.Runtime" or "Microsoft.WinUI" || simple.StartsWith("Microsoft.Windows", StringComparison.Ordinal))
                return Default.LoadFromAssemblyName(name);
            var resolved = resolver.ResolveAssemblyToPath(name);
            if (resolved is not null)
                return LoadFromAssemblyPath(resolved);
            foreach (var directory in new[] { Path.GetDirectoryName(path)!, Path.Combine(Path.GetDirectoryName(path)!, "dependencies") })
            {
                var candidate = Path.Combine(directory, simple + ".dll");
                if (File.Exists(candidate))
                    return LoadFromAssemblyPath(candidate);
            }
            return null;
        }

        protected override IntPtr LoadUnmanagedDll(string name) =>
            resolver.ResolveUnmanagedDllToPath(name) is { } library ? LoadUnmanagedDllFromPath(library) : IntPtr.Zero;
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
        var manifest = await store.ReadManifestAsync(directory, token);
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
        var scope = new LoadScope(path);
        var lease = new PageLease(scope, host);
        try
        {
            touched.Add(manifest.Id);
            Assembly assembly;
            if (manifest is DirectPluginInfo)
            {
                // Direct entries contain only one DLL. Loading its bytes leaves the installed file movable.
                using var stream = File.OpenRead(path);
                assembly = scope.LoadFromStream(stream);
            }
            else
                assembly = scope.LoadFromAssemblyPath(path);
            var type = assembly.GetType(entry.Type, throwOnError: true)!;
            lease.Instance = Activator.CreateInstance(type);
            // 工具工厂在这里完成初始化。窗口首次打开工具时才创建实例，安装验证不会打开页面。
            // Initialize the tool factory here. The window creates the tool on first use, so installation checks do not open a page.
            if (manifest.ApiVersion == "0.2")
            {
                if (lease.Instance is not ILauncherToolFactory tool)
                    throw new InvalidDataException("Expected a desktop tool factory");
                lease.Plugin = tool;
                await tool.InitializeAsync(host, token);
                await tool.EnableAsync(token);
                return lease;
            }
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
        /// <summary>
        /// 仅桌面工具租约提供工厂，普通页面插件通过 Control 返回页面。
        /// Only desktop tool leases expose a factory. Page plugins return their view through Control.
        /// </summary>
        public ILauncherToolFactory? ToolFactory => Plugin as ILauncherToolFactory;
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