// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件测试夹具依赖私有状态：用于测试插件依赖关系的私有状态类型。
//
// Plugin  test  fixture  dependency  private  state:  a  private  state  type 
// used  to  test  plugin  dependencies.
// ============================================================================

namespace PluginFixtureDependency;

public static class PrivateState
{
    private static int pages;
    public static string NextTitle() => Interlocked.Increment(ref pages) == 1
        ? "Fixture page"
        : "Shared private dependency";
}