// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 崩溃日志分析集成：定义 AI 日志分析插件（Avalonia 与 WinUI 两个变体）的
// 插件标识，并判断游戏崩溃后是否应提示用户调用该插件分析日志。
//
// Crash log analysis integration: defines the plugin identifiers for the AI
// log analysis plugins (Avalonia and WinUI variants) and determines whether
// the user should be prompted to invoke the plugin to analyze logs after a
// game crash.
// ============================================================================

namespace CMCLauncher.Plugins;

public static class CrashAnalysis
{
    // Avalonia 变体的 AI 日志分析插件标识。
    // Plugin identifier for the Avalonia variant of the AI log analysis plugin.
    public const string AvaloniaPluginId = "ai-log-analysis";

    // WinUI 变体的 AI 日志分析插件标识。
    // Plugin identifier for the WinUI variant of the AI log analysis plugin.
    public const string WinUIPluginId = "ai-log-analysis-winui";

    // 判断游戏崩溃后是否应提示用户调用日志分析插件：
    // 需同时满足插件已安装（市场中存在对应 Id 的工具）且用户开启了"崩溃时提示"配置标记文件。
    // Determines whether to prompt the user to invoke the log analysis plugin after a game crash:
    // requires both that the plugin is installed (a tool with the matching Id exists in the market)
    // and that the user has enabled the "prompt on crash" config marker file.
    public static bool ShouldPrompt<TControl>(PluginMarket<TControl> market, string pluginId)
        where TControl : class =>
        market.Tools.Any(plugin => plugin.Manifest.Id == pluginId) &&
        File.Exists(Path.Combine(market.Store.DataDirectory(pluginId), "config", "prompt-on-crash"));
}
