// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件  API  核心接口：定义  IPlugin、IPluginPageFactory、IPluginPage  与  IPluginHost 
// 等插件基础契约。
//
// Core  plugin  API  interfaces:  defines  the  basic  plugin  contracts  such 
// as  IPlugin,  IPluginPageFactory,  IPluginPage,  and  IPluginHost.
// ============================================================================

namespace CMCLauncher.Plugin;

public interface IPlugin
{
    ValueTask InitializeAsync(IPluginHost host, CancellationToken cancellationToken);
    ValueTask EnableAsync(CancellationToken cancellationToken);
    ValueTask DisableAsync(CancellationToken cancellationToken);
    ValueTask DisposeAsync();
}

public interface IPluginPageFactory<out TControl> : IPlugin
{
    TControl CreatePage(CancellationToken cancellationToken);
}

public interface IPluginPage : IAsyncDisposable
{
    ValueTask EnterAsync(CancellationToken cancellationToken);
    ValueTask LeaveAsync(CancellationToken cancellationToken);
}

public interface IPluginHost
{
    string PluginId { get; }
    string PluginVersion { get; }
    string DataDirectory { get; }
    string LauncherVersion { get; }
    string Language { get; }
    string Theme { get; }
    event EventHandler? AppearanceChanged;
    void Log(string message);
    void GoBack();
    void Notify(string message);
    ValueTask<bool> ConfirmAsync(string title, string message, CancellationToken cancellationToken);
}