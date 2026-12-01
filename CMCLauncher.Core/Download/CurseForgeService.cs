// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// CurseForge API 服务 — 整合包导入、文件解析、下载链接获取。
// 将 manifest.json 转换为内部统一格式，InstallPack 复用现有安装流程。
//
// CurseForge API service — modpack import, file resolution, and download
// link retrieval. Converts manifest.json to the internal unified format;
// InstallPack reuses the existing installation flow.
// ============================================================================

using System.IO.Compression;
using System.Text.Json.Nodes;

namespace CMCLauncher;

/// <summary>
/// CurseForge API 服务 — 整合包导入、文件解析、下载链接获取。
/// manifest.json → 内部统一格式 → InstallPack 复用现有安装流程。
/// </summary>
/// <summary>
/// CurseForge API service — modpack import, file resolution, and download
/// link retrieval. manifest.json → internal unified format → InstallPack
/// reuses the existing installation flow.
/// </summary>
public sealed class CurseForgeService(LauncherCore core)
{
    /// <summary>
    /// 将 CurseForge manifest.json 转换为内部统一格式（与 Modrinth index.json 一致）。
    /// 返回值与 ReadPack 相同，可直接传给 InstallPack。
    /// </summary>
    /// <summary>
    /// Converts a CurseForge manifest.json to the internal unified format
    /// (consistent with Modrinth index.json). The return value is the same as
    /// ReadPack and can be passed directly to InstallPack.
    /// </summary>
    /// <param name="source">manifest.json 的 JSON 节点。/ The manifest.json JSON node.</param>
    /// <param name="fallbackName">包名称回退值。/ The fallback pack name.</param>
    /// <returns>统一格式清单与内容前缀。/ The unified format manifest and content prefixes.</returns>
    public static (JsonNode Manifest, string[] ContentPrefixes) ParseManifest(
        JsonNode source,
        string fallbackName
    )
    {
        if (source.S("manifestType") != "minecraftModpack")
            throw new Exception("不支持的 CurseForge 整合包类型");
        if (source.Int("manifestVersion") != 1)
            throw new Exception("不支持的 CurseForge 整合包清单版本");

        var dependencies = new JsonObject { ["minecraft"] = source["minecraft"]!.S("version") };

        // modLoaders 字段结构：[{id: "fabric-0.14.22", primary: true}, ...]
        // 取 primary=true 的加载器，没有则取第一个
        //
        // modLoaders field structure: [{id: "fabric-0.14.22", primary: true}, ...]
        // Takes the loader with primary=true; falls back to the first one if
        // none is marked primary.
        var modLoaders = source["minecraft"]!["modLoaders"]!.Items().ToList();
        var primary =
            modLoaders.FirstOrDefault(l => l["primary"]?.GetValue<bool>() == true)
            ?? modLoaders.FirstOrDefault();

        if (primary != null)
        {
            var id = primary.S("id");
            var dash = id.IndexOf('-');
            if (dash > 0)
            {
                var loader = id[..dash];
                var version = id[(dash + 1)..];
                switch (loader)
                {
                    case "fabric":
                        dependencies["fabric-loader"] = version;
                        break;
                    case "forge":
                        dependencies["forge"] = version;
                        break;
                    case "neoforge":
                        dependencies["neoforge"] = version;
                        break;
                }
            }
        }

        // files 字段结构：[{projectID: 123, fileID: 456, required: true}, ...]
        // 保留 CurseForge 特有字段，InstallPack 中统一解析下载链接
        //
        // files field structure: [{projectID: 123, fileID: 456, required: true}, ...]
        // Preserves CurseForge-specific fields; download links are resolved
        // uniformly in InstallPack.
        var files = new JsonArray();
        foreach (var f in source["files"]!.Items())
        {
            files.Add(
                new JsonObject
                {
                    ["projectID"] = f["projectID"]?.GetValue<int>(),
                    ["fileID"] = f["fileID"]?.GetValue<int>(),
                    ["required"] = f["required"]?.GetValue<bool>() ?? true,
                }
            );
        }

        var overrides = source.S("overrides", "overrides");

        return (
            new JsonObject
            {
                ["formatVersion"] = 1,
                ["game"] = "minecraft",
                ["name"] = source.S("name", fallbackName),
                ["dependencies"] = dependencies,
                ["files"] = files,
                ["_source"] = "curseforge",
            },
            new[] { overrides + "/" }
        );
    }

    /// <summary>
    /// 批量解析 CurseForge 文件的下载链接和文件名，填充到 files 数组中。
    /// 每个文件补充 path / downloads / hashes / fileSize 字段。
    /// </summary>
    /// <summary>
    /// Batch-resolves CurseForge file download links and file names, filling
    /// them into the files array. Each file is augmented with path /
    /// downloads / hashes / fileSize fields.
    /// </summary>
    /// <param name="files">文件 JSON 数组。/ The files JSON array.</param>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    public async Task ResolveFiles(JsonArray files, CancellationToken ct)
    {
        var pending = files
            .Items()
            .Where(f =>
                f["projectID"] != null
                && f["fileID"] != null
                && f.S("path").Length == 0
                && (f["downloads"] == null || f["downloads"]!.AsArray().Count == 0)
            )
            .ToList();

        if (pending.Count == 0)
            return;

        CurseForgeCredentials.RequireApiKey();
        using var api = new CurseForgeClient(
            () => CurseForgeCredentials.ConfiguredApiKey,
            applicationAccessApproved: true
        );
        // 解析元数据时不通过共享 HTTP 传输通道转发凭据。
        //
        // Does not forward credentials through the shared HTTP transport
        // channel when resolving metadata.
        foreach (var f in pending)
        {
            ct.ThrowIfCancellationRequested();
            var projectId = f["projectID"]!.GetValue<int>();
            var fileId = f["fileID"]!.GetValue<int>();

            // 获取文件元数据（文件名、哈希、大小）
            //
            // Gets file metadata (file name, hash, size).
            var project = (await api.Query($"mods/{projectId}", ct))["data"];
            if (
                project.Int("id") != projectId
                || project.Int("gameId") != 432
                || project.S("allowModDistribution") != "true"
            )
                throw new InvalidOperationException(
                    "The author does not allow third-party distribution."
                );
            var fileInfo =
                (await api.Query($"mods/{projectId}/files/{fileId}", ct))["data"]
                ?? throw new InvalidDataException("CurseForge returned no file.");
            if (
                fileInfo.Int("modId") != projectId
                || fileInfo.Int("id") != fileId
                || fileInfo.Int("gameId") != 432
                || fileInfo.S("isAvailable") != "true"
                || fileInfo.S("isEarlyAccessContent") == "true"
            )
                throw new InvalidDataException("The CurseForge file is unavailable.");

            // 缺少 URL 属于分发限制，而非凭空构造 CDN 路径的理由。
            //
            // A missing URL is a distribution restriction, not a reason to
            // fabricate a CDN path out of thin air.
            var url = fileInfo.S("downloadUrl");

            if (url.Length == 0)
                throw new Exception(
                    $"无法获取 CurseForge 文件下载链接: project={projectId}, file={fileId}"
                );

            var fileName = fileInfo.S("fileName");
            if (fileName.Length == 0 || Path.GetFileName(fileName) != fileName)
                throw new Exception(
                    $"CurseForge 文件缺少文件名: project={projectId}, file={fileId}"
                );

            f["path"] = $"mods/{fileName}";
            f["downloads"] = new JsonArray(url);
            f["hashes"] = new JsonObject
            {
                ["sha1"] =
                    fileInfo["hashes"]
                        ?.AsArray()
                        .FirstOrDefault(h => h!.S("algo") == "1")
                        ?.S("value") ?? "",
                ["sha512"] = "",
            };
            f["fileSize"] = fileInfo["fileLength"]?.GetValue<long>();
        }
    }
}
