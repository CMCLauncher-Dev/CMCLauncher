// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// CurseForge  凭据测试：验证  CurseForge  凭据管理逻辑。
//
// CurseForge  credentials  tests:  verify  CurseForge  credential  management 
// logic.
// ============================================================================

using System.Text.Json.Nodes;
using CMCLauncher;

static class CurseForgeCredentialsTests
{
    public static async Task Run(string root)
    {
        if (CurseForgeCredentials.ConfiguredApiKey is { } key)
        {
            if (string.IsNullOrWhiteSpace(key) || key.Contains('\r') || key.Contains('\n'))
                throw new Exception("Invalid build credential");
            return;
        }
        var files = new JsonArray(new JsonObject { ["projectID"] = 1, ["fileID"] = 2 });
        try
        {
            await new CurseForgeService().ResolveFiles(files, CancellationToken.None);
        }
        catch (InvalidOperationException ex)
            when (ex.Message == "CurseForge API key is not configured in this build.")
        {
            return;
        }
        throw new Exception("A missing build key must fail before sending a request");
    }
}