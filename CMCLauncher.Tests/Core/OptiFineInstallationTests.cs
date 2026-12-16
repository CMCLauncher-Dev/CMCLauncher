// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 用本地网页片段检验版本筛选、排序和镜像下载链接解析。
// Use HTML fixtures to test build filtering, ordering and mirror link parsing.
// ============================================================================
using CMCLauncher;

internal static class OptiFineInstallationTests
{
    public static void Run(Action<bool, string> check)
    {
        // 混入相近版本、重复链接和其他域名，确保筛选不依赖简单的前缀匹配。
        // Include similar versions, duplicate links and other hosts to catch overly broad prefix matches.
        const string catalog = """
            <a href="http://optifine.net/adloadx?f=preview_OptiFine_1.8.9_HD_U_M6_pre1.jar">Mirror</a>
            <a href="http://optifine.net/adloadx?f=OptiFine_1.8.9_HD_U_M5.jar">Mirror</a>
            <a href="https://optifine.net/adloadx?f=OptiFine_1.8.9_HD_U_M5.jar">Mirror</a>
            <a href="http://optifine.net/adloadx?f=OptiFine_1.8.9_HD_U_L5.jar">Mirror</a>
            <a href="http://optifine.net/adloadx?f=OptiFine_1.8_HD_U_I7.jar">Mirror</a>
            <a href="https://other.example/adloadx?f=OptiFine_1.8.9_HD_U_M7.jar">Mirror</a>
            """;
        check(
            LauncherCore.OptiFineBuilds(catalog, "1.8.9").SequenceEqual(
                new[] { "OptiFine_1.8.9_HD_U_M5", "OptiFine_1.8.9_HD_U_L5", "preview_OptiFine_1.8.9_HD_U_M6_pre1" }
            ) && LauncherCore.OptiFineBuilds(catalog, "1.8.8").Count == 0,
            "OptiFine catalog matches the exact Minecraft version and prefers stable builds"
        );

        const string mirror = """
            <a href='https://other.example/downloadx?f=OptiFine_1.8.9_HD_U_M5.jar&x=aaaa'>Download</a>
            <a href='downloadx?f=OptiFine_1.8_HD_U_I7.jar&x=bbbb'>Download</a>
            <a href='downloadx?f=OptiFine_1.8.9_HD_U_M5.jar&amp;x=cccc'>Download</a>
            """;
        check(
            LauncherCore.OptiFineDownloadLink(mirror, "OptiFine_1.8.9_HD_U_M5").AbsoluteUri
                == "https://optifine.net/downloadx?f=OptiFine_1.8.9_HD_U_M5.jar&x=cccc",
            "OptiFine downloads use the requested build on the official host"
        );
    }
}
