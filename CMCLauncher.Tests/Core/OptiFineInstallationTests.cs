using CMCLauncher;

internal static class OptiFineInstallationTests
{
    public static void Run(Action<bool, string> check)
    {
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
