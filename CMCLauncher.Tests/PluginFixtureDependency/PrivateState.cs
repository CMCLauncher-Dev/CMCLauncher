// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件测试夹具依赖私有状态：用于测试插件依赖关系的私有状态类型。
//
// Plugin  test  fixture  dependency  private  state:  a  private  state  type 
// used  to  test  plugin  dependencies.
// ============================================================================

namespace PluginFixtureDependency;

// 插件依赖测试夹具：通过线程安全的计数器模拟共享私有状态，
// 首次调用返回 "Fixture page"，后续返回 "Shared private dependency"。
// Plugin dependency test fixture: simulates shared private state via a
// thread-safe counter; returns "Fixture page" on the first call and
// "Shared private dependency" thereafter.
public static class PrivateState
{
    // 页面调用计数器，用于区分首次与后续调用。
    // Page call counter used to distinguish the first call from subsequent ones.
    private static int pages;
    // 返回下一个标题：首次调用返回 "Fixture page"，之后返回 "Shared private dependency"。
    // Returns the next title: "Fixture page" on the first call, "Shared private dependency" after.
    public static string NextTitle() => Interlocked.Increment(ref pages) == 1
        ? "Fixture page"
        : "Shared private dependency";
}
