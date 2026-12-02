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

public sealed class Entry : IPluginPageFactory<object>
{
    private string file = "";
    public ValueTask InitializeAsync(IPluginHost host, CancellationToken token)
    {
        Directory.CreateDirectory(host.DataDirectory);
        file = Path.Combine(host.DataDirectory, "lifecycle.txt");
        Write("initialize");
        if (host.PluginVersion == "1.1.0")
            throw new InvalidOperationException("Fixture update initialization failed");
        return default;
    }
    public ValueTask EnableAsync(CancellationToken token) { Write("enable"); return default; }
    public ValueTask DisableAsync(CancellationToken token) { Write("disable"); return default; }
    public ValueTask DisposeAsync() { Write("dispose"); return default; }
    public object CreatePage(CancellationToken token)
    {
        Write("create");
        return new Page(Write, PrivateState.NextTitle());
    }
    private void Write(string text) => File.AppendAllText(file, text + Environment.NewLine);

    private sealed class Page(Action<string> write, string title) : IPluginPage
    {
        public ValueTask EnterAsync(CancellationToken token) { write("enter"); return default; }
        public ValueTask LeaveAsync(CancellationToken token) { write("leave"); return default; }
        public ValueTask DisposeAsync() { write("dispose-page"); return default; }
        public override string ToString() => title;
    }
}