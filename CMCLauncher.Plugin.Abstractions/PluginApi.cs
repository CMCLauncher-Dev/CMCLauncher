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

// 插件基础生命周期契约：所有插件必须实现该接口，
// 由宿主在插件加载、启用、禁用与卸载时依次调用相应方法。
// Base plugin lifecycle contract: every plugin must implement this interface;
// the host invokes the corresponding methods when the plugin is loaded,
// enabled, disabled and unloaded.
public interface IPlugin
{
    // 插件初始化：宿主传入 IPluginHost 供插件获取宿主能力与元数据。
    // Plugin initialization: the host passes an IPluginHost so the plugin can access host capabilities and metadata.
    ValueTask InitializeAsync(IPluginHost host, CancellationToken cancellationToken);

    // 插件启用：在初始化之后调用，插件可在此注册事件、启动后台任务。
    // Plugin enable: called after initialization; the plugin may register events and start background tasks here.
    ValueTask EnableAsync(CancellationToken cancellationToken);

    // 插件禁用：与 EnableAsync 对应，插件应在此释放运行时资源。
    // Plugin disable: counterpart of EnableAsync; the plugin should release runtime resources here.
    ValueTask DisableAsync(CancellationToken cancellationToken);

    // 插件卸载：释放插件持有的所有资源，调用后插件不应再被使用。
    // Plugin disposal: releases all resources held by the plugin; the plugin must not be used afterwards.
    ValueTask DisposeAsync();
}

// 插件页面工厂契约：在 IPlugin 基础上增加创建插件 UI 页面的能力，
// 宿主通过 CreatePage 获取插件页面控件实例。
// Plugin page factory contract: extends IPlugin with the ability to create the plugin's UI page;
// the host obtains the plugin page control instance via CreatePage.
public interface IPluginPageFactory<out TControl> : IPlugin
{
    // 创建插件页面控件实例，每次调用应返回新的页面实例。
    // Creates a plugin page control instance; each call should return a new page instance.
    TControl CreatePage(CancellationToken cancellationToken);
}

// 插件页面契约：表示插件的 UI 页面，支持进入/离开生命周期与异步资源释放。
// Plugin page contract: represents the plugin's UI page, supporting enter/leave lifecycle and async resource disposal.
public interface IPluginPage : IAsyncDisposable
{
    // 页面进入：用户导航到该页面时调用，页面可在此刷新数据。
    // Page enter: called when the user navigates to this page; the page may refresh data here.
    ValueTask EnterAsync(CancellationToken cancellationToken);

    // 页面离开：用户导航离开该页面时调用，页面可在此暂停后台工作。
    // Page leave: called when the user navigates away from this page; the page may pause background work here.
    ValueTask LeaveAsync(CancellationToken cancellationToken);
}

// 插件宿主契约：由启动器实现，向插件提供元数据、日志、导航与用户交互等宿主能力。
// Plugin host contract: implemented by the launcher, providing the plugin with metadata,
// logging, navigation and user interaction capabilities.
public interface IPluginHost
{
    // 插件唯一标识（来自插件清单的 Id）。
    // The plugin's unique identifier (the Id from the plugin manifest).
    string PluginId { get; }

    // 当前加载的插件版本号。
    // The version of the currently loaded plugin.
    string PluginVersion { get; }

    // 插件专属数据目录，插件可在此持久化自己的配置与数据。
    // The plugin's dedicated data directory, where the plugin may persist its own configuration and data.
    string DataDirectory { get; }

    // 启动器当前版本号。
    // The current launcher version.
    string LauncherVersion { get; }

    // 启动器当前界面语言。
    // The launcher's current UI language.
    string Language { get; }

    // 启动器当前主题（如 light/dark）。
    // The launcher's current theme (e.g. light/dark).
    string Theme { get; }

    // 启动器外观（语言或主题）发生变化时触发，插件可据此刷新界面。
    // Raised when the launcher appearance (language or theme) changes; the plugin may refresh its UI accordingly.
    event EventHandler? AppearanceChanged;

    // 向启动器日志系统输出一条日志。
    // Writes a log entry to the launcher's logging system.
    void Log(string message);

    // 请求启动器导航返回上一页。
    // Requests the launcher to navigate back to the previous page.
    void GoBack();

    // 向用户显示一条通知消息（非阻塞提示）。
    // Shows a non-blocking notification message to the user.
    void Notify(string message);

    // 向用户弹出确认对话框，返回用户是否确认。
    // Shows a confirmation dialog to the user and returns whether the user confirmed.
    ValueTask<bool> ConfirmAsync(string title, string message, CancellationToken cancellationToken);
}

/// <summary>
/// 桌面工具 API 0.2 工厂。宿主窗口管理工具实例的生命周期。
/// Desktop tool factory for API 0.2. The host window manages each tool instance throughout its lifetime.
/// </summary>
public interface ILauncherToolFactory : IPlugin
{
    /// <summary>
    /// 为给定的桌面窗口创建工具。使用 object 使公共接口无需引用具体的 UI 框架。
    /// Create a tool for the supplied desktop window. Object parameters and results keep the shared API independent of UI frameworks.
    /// </summary>
    object CreateTool(object window);
}
