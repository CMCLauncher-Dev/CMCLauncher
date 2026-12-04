// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件桌面能力：定义剪贴板、文件选择器与实例访问等桌面能力接口及实例信息记录。
//
// Plugin  desktop  capabilities:  defines  desktop  capability  interfaces 
// such  as  clipboard,  file  picker,  and  instance  access,  plus  the 
// instance  info  record.
// ============================================================================

namespace CMCLauncher.Plugin;

/// <summary>向系统剪贴板复制文本。 Copies text to the system clipboard.</summary>
public interface IPluginClipboard
{
    /// <summary>在宿主 UI 线程写入文本。 Writes text on the host UI thread.</summary>
    ValueTask CopyTextAsync(string text, CancellationToken cancellationToken = default);
}

/// <summary>通过宿主的系统文件选择器访问用户选中的文件。 Uses the host's system picker to select a file.</summary>
public interface IPluginFilePicker
{
    /// <summary>获取用户选中的本地路径，取消时返回 null。 Returns the selected local path, or null when dismissed.</summary>
    ValueTask<string?> PickFileAsync(CancellationToken cancellationToken = default);
}

/// <summary>查询启动器中的 Minecraft 实例。 Queries Minecraft instances known to the launcher.</summary>
public interface IPluginInstances
{
    /// <summary>获取只读实例摘要快照。 Gets a read-only snapshot of instance summaries.</summary>
    ValueTask<IReadOnlyList<PluginInstanceInfo>> GetInstancesAsync(CancellationToken cancellationToken = default);
}

/// <summary>实例标识、名称、游戏版本、加载器和选中状态。 Instance ID, name, game version, loader and selection state.</summary>
public sealed record PluginInstanceInfo(string Id, string Name, string GameVersion, string Loader, bool IsSelected);

/// <summary>Receives a local crash log after the user chooses to open its analysis page.</summary>
public interface IPluginCrashLogPage
{
    void LoadCrashLog(string text);
}

/// <summary>Lets a plugin ask the user where to save an export.</summary>
public interface IPluginSaveFilePicker
{
    /// <summary>Returns the approved local path, or null on dismissal. The plugin writes the contents.</summary>
    /// <param name="suggestedFileName">A file name without directory components.</param>
    /// <param name="extension">A dot followed by ASCII letters or digits, such as .txt.</param>
    /// <param name="cancellationToken">Cancels pending work. An open system dialog must be dismissed first.</param>
    ValueTask<string?> PickSaveFileAsync(string suggestedFileName, string extension,
        CancellationToken cancellationToken = default);
}

/// <summary>Provides a bounded, credential-redacted snapshot of a Minecraft instance's latest game log.</summary>
public interface IPluginGameLogs
{
    /// <summary>
    /// Returns the tail of latest.log, or null if the instance or log is missing.
    /// The character limit applies to UTF-16 code units and must be between 1 and 32,000.
    /// </summary>
    ValueTask<string?> ReadLatestGameLogAsync(string instanceId, int maxCharacters = 32_000,
        CancellationToken cancellationToken = default);
}
