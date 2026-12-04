// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件宿主能力：定义平台、存储、日志与  UI  调度等宿主能力接口及日志级别枚举。
//
// Plugin  host  capabilities:  defines  host  capability  interfaces  such  as 
// platform,  storage,  logging,  and  UI  dispatch,  plus  the  log  level 
// enum.
// ============================================================================

namespace CMCLauncher.Plugin;

/// <summary>宿主平台能力，通过 IPluginHost 转型获取。 Optional platform capability available by casting IPluginHost.</summary>
public interface IPluginPlatform
{
    /// <summary>宿主的插件 API 版本。 Plugin API version supported by the host.</summary>
    string ApiVersion { get; }

    /// <summary>当前进程所在的操作系统标识。 Operating system identifier for the current process.</summary>
    string OperatingSystem { get; }

    /// <summary>宿主进程的 CPU 架构，例如 x64。 Host process architecture, for example x64.</summary>
    string ProcessArchitecture { get; }

    /// <summary>当前宿主的界面框架标识。 UI framework identifier of the current host.</summary>
    string UiFramework { get; }
}

/// <summary>插件专属存储目录。 Storage directories scoped to this plugin.</summary>
public interface IPluginStorage
{
    /// <summary>获取并创建插件的持久配置目录。 Gets and creates the plugin's persistent configuration directory.</summary>
    string ConfigurationDirectory { get; }

    /// <summary>获取并创建插件的缓存目录。 Gets and creates the plugin's cache directory.</summary>
    string CacheDirectory { get; }
}

/// <summary>Access to the JSON configuration stored beside the plugin DLL.</summary>
public interface IPluginConfiguration
{
    /// <summary>The absolute path to config.json for this running version of the plugin.</summary>
    string ConfigurationFilePath { get; }
}

/// <summary>支持严重级别及异常信息的插件日志。 Plugin logging with severity levels and optional exception details.</summary>
public interface IPluginLogger
{
    /// <summary>向当前插件的独立日志写入一条记录。 Writes an entry to the current plugin's log.</summary>
    void WriteLog(PluginLogLevel level, string message, Exception? exception = null);
}

/// <summary>插件日志的严重级别。 Severity of a plugin log entry.</summary>
public enum PluginLogLevel
{
    /// <summary>调试信息。 Diagnostic detail.</summary>
    Debug,
    /// <summary>常规信息。 Routine information.</summary>
    Information,
    /// <summary>可恢复的异常情况。 Recoverable issue.</summary>
    Warning,
    /// <summary>操作失败。 Operation failure.</summary>
    Error,
}

/// <summary>将界面操作调度到宿主 UI 线程。 Dispatches UI work to the host's UI thread.</summary>
public interface IPluginUiDispatcher
{
    /// <summary>当前线程是否为宿主 UI 线程。 Whether the current thread is the host UI thread.</summary>
    bool HasUiThreadAccess { get; }

    /// <summary>在 UI 线程执行操作，支持在执行前取消。 Runs an action on the UI thread and supports cancellation before execution.</summary>
    ValueTask InvokeOnUiThreadAsync(Action action, CancellationToken cancellationToken = default);
}