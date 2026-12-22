using CMCLauncher.Plugins;
#if TOOL_WINUI
using Microsoft.UI.Xaml.Controls;
namespace CMCLauncher.WinUI;
#else
using Avalonia.Controls;
namespace CMCLauncher.Avalonia.Views;
#endif

internal interface IToolPlugin
{
#if TOOL_WINUI
    Task Open(byte[]? skin);
#else
    Task<Control> Open(CancellationToken token);
#endif
}

#if TOOL_WINUI
internal interface IFrpcPlugin : IToolPlugin
{
    bool Running { get; }
    Microsoft.UI.Xaml.UIElement SettingsPanel();
    void UpdateFrpcStatus();
    void RefreshFrpcPalette();
    void RecordFrpcOutput(string output);
}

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

    IFrpcPlugin? ActiveFrpc => toolInstances.GetValueOrDefault("frpc") as IFrpcPlugin;

    static string PluginId(string id) => "tool-" + id + ToolSuffix;

    static string? ToolId(string pluginId) =>
        pluginId.StartsWith("tool-", StringComparison.Ordinal) && pluginId.EndsWith(ToolSuffix, StringComparison.Ordinal)
            && pluginId.Length > 5 + ToolSuffix.Length ? pluginId[5..^ToolSuffix.Length] : null;

    static string ToolRoute(string id) =>
#if TOOL_WINUI
        id == "pfp" ? "minecraft-pfp" :
#endif
        id;

    bool HasTool(string id) => Market.Tools.Any(p =>
        p.Manifest.ApiVersion == "0.2" && p.Manifest.Id == PluginId(id));

    string ResolveToolRoute(string route)
    {
        if (route.StartsWith("plugin:", StringComparison.Ordinal) &&
            ToolId(route[7..]) is { } id && HasTool(id))
            return ToolRoute(id);
        return route;
    }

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
            if (!ReferenceEquals(toolLeases.GetValueOrDefault(id), lease))
                await lease.DisposeAsync();
        }
    }

    async Task ReleaseTools()
    {
        foreach (var id in toolInstances.Keys.ToArray())
            await ReleaseTool(id);
    }

    async Task ReleaseTool(string id)
    {
        toolInstances.Remove(id);
        if (toolLeases.Remove(id, out var lease))
            await lease.DisposeAsync();
    }
}
