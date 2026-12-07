// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件测试夹具入口：用于测试的示例插件入口与页面。
//
// Plugin  test  fixture  entry:  a  sample  plugin  entry  and  page  used 
// for  testing.
// ============================================================================

using CMCLauncher.Plugin;
using PluginFixtureDependency;

namespace PluginFixture;

// 插件测试夹具入口：实现 IPluginPageFactory 接口，记录插件生命周期事件
// （初始化、启用、禁用、释放、创建页面）到 lifecycle.txt 文件，
// 并在版本为 1.1.0 时模拟更新初始化失败。
// Plugin test fixture entry: implements IPluginPageFactory, records plugin
// lifecycle events (initialize, enable, disable, dispose, create page) to
// lifecycle.txt, and simulates an update initialization failure for version 1.1.0.
public sealed class Entry : IPluginPageFactory<object>
{
    // 生命周期日志文件路径，在 InitializeAsync 中初始化。
    // Lifecycle log file path, initialized in InitializeAsync.
    private string file = "";
    // 初始化插件：创建数据目录、设置日志文件路径，
    // 并在版本为 1.1.0 时抛出异常模拟更新失败。
    // Initializes the plugin: creates the data directory, sets the log file path,
    // and throws an exception for version 1.1.0 to simulate an update failure.
    public ValueTask InitializeAsync(IPluginHost host, CancellationToken token)
    {
        Directory.CreateDirectory(host.DataDirectory);
        file = Path.Combine(host.DataDirectory, "lifecycle.txt");
        Write("initialize");
        if (host.PluginVersion == "1.1.0")
            throw new InvalidOperationException("Fixture update initialization failed");
        return default;
    }
    // 启用插件时记录 "enable" 事件。/ Records the "enable" event when the plugin is enabled.
    public ValueTask EnableAsync(CancellationToken token) { Write("enable"); return default; }
    // 禁用插件时记录 "disable" 事件。/ Records the "disable" event when the plugin is disabled.
    public ValueTask DisableAsync(CancellationToken token) { Write("disable"); return default; }
    // 释放插件时记录 "dispose" 事件。/ Records the "dispose" event when the plugin is disposed.
    public ValueTask DisposeAsync() { Write("dispose"); return default; }
    // 创建插件页面：记录 "create" 事件并返回 Page 实例。
    // Creates the plugin page: records the "create" event and returns a Page instance.
    public object CreatePage(CancellationToken token)
    {
        Write("create");
        return new Page(Write, PrivateState.NextTitle());
    }
    // 将文本追加写入生命周期日志文件。
    // Appends text to the lifecycle log file.
    private void Write(string text) => File.AppendAllText(file, text + Environment.NewLine);

    // 插件页面：记录进入、离开和释放事件，标题来自 PrivateState。
    // Plugin page: records enter, leave, and dispose events; title comes from PrivateState.
    private sealed class Page(Action<string> write, string title) : IPluginPage
    {
        // 进入页面时记录 "enter" 事件。/ Records the "enter" event when the page is entered.
        public ValueTask EnterAsync(CancellationToken token) { write("enter"); return default; }
        // 离开页面时记录 "leave" 事件。/ Records the "leave" event when the page is left.
        public ValueTask LeaveAsync(CancellationToken token) { write("leave"); return default; }
        // 释放页面时记录 "dispose-page" 事件。/ Records the "dispose-page" event when the page is disposed.
        public ValueTask DisposeAsync() { write("dispose-page"); return default; }
        // 返回页面标题。/ Returns the page title.
        public override string ToString() => title;
    }
}
