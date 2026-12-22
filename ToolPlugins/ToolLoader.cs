// 桌面工具加载器。两个前端共用市场安装记录，工具实例由各自的主窗口管理。
// Desktop tool loader. Both frontends use the market installation records. Each window manages its own tool instances.
using CMCLauncher.Plugins;
#if TOOL_WINUI
using Microsoft.UI.Xaml.Controls;
namespace CMCLauncher.WinUI;
#else
using Avalonia.Controls;
namespace CMCLauncher.Avalonia.Views;
#endif

/// <summary>
/// WinUI 工具直接构建窗口内容，Avalonia 工具返回可嵌入的页面控件。
/// WinUI tools populate the window directly. Avalonia tools return a control for the page host.
/// </summary>
internal interface IToolPlugin
{
#if TOOL_WINUI
    /// <summary>
    /// 头像工具可接收初始皮肤，其他工具忽略此参数。
    /// The avatar tool accepts an initial skin. Other tools ignore this argument.
    /// </summary>
    Task Open(byte[]? skin);
#else
    /// <summary>
    /// 导航切换时，宿主可取消尚未完成的页面加载。
    /// The host can cancel a pending page load when navigation changes.
    /// </summary>
    Task<Control> Open(CancellationToken token);
#endif
}

// frpc 的工具页和设置面板共享同一个客户端，避免切换页面时重启连接。
// The frpc page and settings panel share one client so navigation preserves the connection.
#if TOOL_WINUI
internal interface IFrpcPlugin : IToolPlugin
{
    bool Running { get; }
    Microsoft.UI.Xaml.UIElement SettingsPanel();
    void UpdateFrpcStatus();
    void RefreshFrpcPalette();
    void RecordFrpcOutput(string output);
}

/// <summary>
/// 由插件提供依赖其内部控件的 WinUI 验证步骤。
/// Plugins supply WinUI checks that depend on their own controls.
/// </summary>
internal interface IToolVerification
{
    Task Verify(Action<bool, string> check, string directory);
}
#else
internal interface IFrpcPlugin : IToolPlugin
{
    Control SettingsPanel();
}
#endif

public sealed partial class MainWindow
{
    // 实例和加载租约按工具 ID 配对保存。租约保留插件的加载上下文，直到窗口释放工具。
    // Each tool ID pairs an instance with a lease that retains its load context until release.
    readonly Dictionary<string, IToolPlugin> toolInstances = new();
    readonly Dictionary<string, IAsyncDisposable> toolLeases = new();

#if TOOL_WINUI
    internal string? FrpcConfigurationRoot { get; private set; }
    internal Button ToolBackButton => PageBackButton;
    internal ScrollViewer ToolViewport => PageViewport;
    internal Func<string, CancellationToken, Task<byte[]>>? fetchPfpSkin;
    const string ToolSuffix = "-winui";
    async Task OpenTool(string id, byte[]? skin = null) => await (await LoadTool(id)).Open(skin);
#else
    const string ToolSuffix = "-avalonia";
    async Task<Control> OpenTool(string id, CancellationToken token) =>
        await (await LoadTool(id, token)).Open(token);
#endif

    // 状态刷新只查询已加载的客户端，避免为更新界面而启动插件。
    // Status updates only query an existing client so they never trigger a plugin load.
    IFrpcPlugin? ActiveFrpc => toolInstances.GetValueOrDefault("frpc") as IFrpcPlugin;

    // 同一工具在两个前端独立发布，市场 ID 包含前端后缀。
    // Each frontend ships a separate package, identified by its market ID suffix.
    static string PluginId(string id) => "tool-" + id + ToolSuffix;

    // 只解析当前前端的工具 ID，并拒绝空工具名。
    // Accept only IDs for this frontend and reject an empty tool name.
    static string? ToolId(string pluginId) =>
        pluginId.StartsWith("tool-", StringComparison.Ordinal) && pluginId.EndsWith(ToolSuffix, StringComparison.Ordinal)
            && pluginId.Length > 5 + ToolSuffix.Length ? pluginId[5..^ToolSuffix.Length] : null;

    // 保留 WinUI 的旧头像页面路由，保证原有导航入口仍可用。
    // Keep the legacy WinUI avatar route so existing navigation links still work.
    static string ToolRoute(string id) =>
#if TOOL_WINUI
        id == "pfp" ? "minecraft-pfp" :
#endif
        id;

    // 仅查询市场筛选出的可运行工具，构建工具箱时无需加载 DLL。
    // Query runnable market entries without loading their DLLs while building the toolbox.
    bool HasTool(string id) => Market.Tools.Any(p =>
        p.Manifest.ApiVersion == "0.2" && p.Manifest.Id == PluginId(id));

    /// <summary>
    /// 将已启用的工具映射到对应页面，普通页面插件沿用原路由。
    /// Map enabled tools to their desktop pages and preserve ordinary page plugin routes.
    /// </summary>
    string ResolveToolRoute(string route)
    {
        if (route.StartsWith("plugin:", StringComparison.Ordinal) &&
            ToolId(route[7..]) is { } id && HasTool(id))
            return ToolRoute(id);
        return route;
    }

    /// <summary>
    /// 首次打开时通过市场加载工具。每次复用前重新检查可用性，确保停用和安全模式生效。
    /// Load a tool through the market on first use. Recheck availability before reuse to honor disabling and safe mode.
    /// </summary>
    async Task<IToolPlugin> LoadTool(string id, CancellationToken token = default)
    {
        if (!HasTool(id))
            throw new InvalidOperationException("Tool plugin unavailable: " + id);
        if (toolInstances.TryGetValue(id, out var cached))
            return cached;
        var lease = await Market.OpenAsync(PluginId(id), token);
        try
        {
            token.ThrowIfCancellationRequested();
            // 等待市场加载期间，另一次导航可能已经创建了该工具。
            // Another navigation may have created the tool while the market request was pending.
            if (toolInstances.TryGetValue(id, out cached))
                return cached;
            if (lease.ToolFactory?.CreateTool(this) is not IToolPlugin plugin)
                throw new InvalidDataException("Incompatible tool plugin: " + id);
            toolInstances.Add(id, plugin);
            toolLeases.Add(id, lease);
            return plugin;
        }
        finally
        {
            // 取消、加载失败或重复打开时，仅释放未被窗口接管的租约。
            // On cancellation, failure or a duplicate open, dispose only the lease the window did not retain.
            if (!ReferenceEquals(toolLeases.GetValueOrDefault(id), lease))
                await lease.DisposeAsync();
        }
    }

    // 关闭窗口时遍历 ID 快照，因为释放操作会修改实例字典。
    // Use a snapshot of IDs at window close because releasing tools modifies the instance dictionary.
    async Task ReleaseTools()
    {
        foreach (var id in toolInstances.Keys.ToArray())
            await ReleaseTool(id);
    }

    // 先移除缓存，再异步释放租约，防止导航复用正在清理的实例。
    // Evict the cached instance before awaiting disposal so navigation cannot reuse it during cleanup.
    async Task ReleaseTool(string id)
    {
        toolInstances.Remove(id);
        if (toolLeases.Remove(id, out var lease))
            await lease.DisposeAsync();
    }
}
