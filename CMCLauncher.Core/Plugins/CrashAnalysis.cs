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
