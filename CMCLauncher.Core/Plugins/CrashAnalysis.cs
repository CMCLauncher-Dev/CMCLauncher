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
    public const string AvaloniaPluginId = "ai-log-analysis";
    public const string WinUIPluginId = "ai-log-analysis-winui";

    public static bool ShouldPrompt<TControl>(PluginMarket<TControl> market, string pluginId)
        where TControl : class =>
        market.Tools.Any(plugin => plugin.Manifest.Id == pluginId) &&
        File.Exists(Path.Combine(market.Store.DataDirectory(pluginId), "config", "prompt-on-crash"));
}
