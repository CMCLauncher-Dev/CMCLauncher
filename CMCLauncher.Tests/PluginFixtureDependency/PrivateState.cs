namespace PluginFixtureDependency;

public static class PrivateState
{
    private static int pages;
    public static string NextTitle() => Interlocked.Increment(ref pages) == 1
        ? "Fixture page"
        : "Shared private dependency";
}
