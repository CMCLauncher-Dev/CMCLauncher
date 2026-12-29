// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 模组包导出器：将实例的游戏内容（模组、配置、资源包等）导出为  Modrinth  或  CurseForge 
// 格式的模组包归档，支持内嵌与引用两种方式，并对路径做安全校验。
//
// Modpack  exporter:  exports  an  instance's  game  content  (mods,  configs, 
// resource  packs,  etc.)  into  a  Modrinth  or  CurseForge  format  modpack 
// archive,  supporting  both  embedded  and  referenced  files,  with  path 
// security  validation.
// ============================================================================

using System.IO.Compression;
using System.Text.Json.Nodes;

namespace CMCLauncher;

/// <summary>
/// Exports the game content of a Minecraft instance (mods, configs, resource packs,
/// etc.) into a distributable modpack archive in either the <b>Modrinth</b>
/// (<c>modrinth.index.json</c>) or <b>CurseForge</b> (<c>manifest.json</c>) format.
/// <para>
/// Two kinds of files can appear in the resulting archive:
/// <list type="bullet">
/// <item><b>Bundled (embedded)</b> — the file's bytes are copied into the
///     <c>overrides/</c> folder of the zip. This is the default for every file.</item>
/// <item><b>Referenced</b> — instead of embedding the bytes, a metadata entry
///     (e.g. a Modrinth project slug + version) is written into the manifest's
///     <c>files</c> array, and the installer downloads the file from the platform
///     at install time. This keeps the archive small for well-known mods.
///     Only files under <c>mods</c>, <c>resourcepacks</c>, <c>shaderpacks</c>,
///     and <c>tacz</c> are eligible, and only when <c>includeResources</c> is false
///     and a <c>resolveReference</c> callback is supplied.</item>
/// </list>
/// </para>
/// <para>
/// Security: every path is validated against a whitelist, path-traversal sequences
/// (<c>..</c>, <c>.</c>, empty segments) are rejected, and symbolic links / junctions
/// are refused so the exporter can never read outside the instance directory.
/// The zip is written to a temporary <c>.part</c> file first and atomically moved
/// into place, so a cancelled or failed export never leaves a corrupt archive.
/// </para>
/// </summary>
public static class ModpackExporter
{
    /// <summary>
    /// Whitelist of top-level instance directories whose contents may be exported.
    /// Any path whose first segment is not in this list (and is not one of
    /// <see cref="SettingsFiles"/>) is rejected by <see cref="Resolve"/>.
    /// </summary>
    public static readonly string[] Folders =
    [
        "mods",
        "config",
        "defaultconfigs",
        "resourcepacks",
        "shaderpacks",
        "kubejs",
        "scripts",
        "tacz",
        "schematics",
        "saves",
        "screenshots",
    ];

    /// <summary>
    /// Whitelist of top-level settings files that may be exported individually.
    /// These are matched by exact relative path (no subdirectories).
    /// </summary>
    public static readonly string[] SettingsFiles =
    [
        "options.txt",
        "optionsof.txt",
        "optionsshaders.txt",
        "servers.dat",
    ];

    /// <summary>
    /// Resolves a relative path inside the instance root and validates it for safe export.
    /// <para>
    /// Validation steps (all must pass, otherwise an <see cref="IOException"/> is thrown):
    /// <ol>
    /// <li>Backslashes are normalized to forward slashes.</li>
    /// <li>No path segment may be empty, <c>.</c>, or <c>..</c> — this blocks
    ///     path-traversal attacks such as <c>../../etc/passwd</c>.</li>
    /// <li>The first segment must be in <see cref="Folders"/>, or the entire path must
    ///     exactly match one of <see cref="SettingsFiles"/> — anything else is not
    ///     exportable game content.</li>
    /// <li><see cref="Store.SafePath"/> confines the result to the root directory.</li>
    /// <li>Every directory component from the root down to the target is checked for
    ///     the <see cref="FileAttributes.ReparsePoint"/> flag; symbolic links and
    ///     junctions are rejected so the exporter cannot be tricked into reading
    ///     files outside the instance.</li>
    /// </ol>
    /// </para>
    /// </summary>
    /// <param name="root">Absolute path of the instance directory.</param>
    /// <param name="relative">Forward-slash relative path (e.g. <c>mods/example.jar</c>).</param>
    /// <returns>The validated absolute path.</returns>
    static string Resolve(string root, string relative)
    {
        relative = relative.Replace('\\', '/');
        // Reject path-traversal sequences: empty segments, ".", and "..".
        if (relative.Split('/').Any(part => part is "" or "." or ".."))
            throw new IOException("Unsafe modpack file path.");
        // Enforce the whitelist: first segment must be a known folder, or the path
        // must be an exact match for a known settings file.
        if (!Folders.Contains(relative.Split('/')[0]) && !SettingsFiles.Contains(relative))
            throw new IOException("This file is not exportable game content: " + relative);
        var path = Store.SafePath(root, relative);
        // Walk from the root to the target, rejecting any reparse point (symlink/junction)
        // along the way so no component can redirect the read outside the instance.
        var current = Path.GetFullPath(root);
        if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Cannot export symbolic links or junctions.");
        foreach (var part in Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Cannot export symbolic links or junctions: " + relative);
        }
        return path;
    }

    /// <summary>
    /// Recursively enumerates every exportable file in the instance, returning
    /// forward-slash relative paths (e.g. <c>mods/example.jar</c>).
    /// <para>
    /// Only directories/files listed in <see cref="Folders"/> and
    /// <see cref="SettingsFiles"/> that actually exist are visited. Entries are
    /// ordered case-insensitively for deterministic output. A hard cap of
    /// 29 000 files is enforced to keep the resulting zip within practical
    /// limits (zip64 is not used).
    /// </para>
    /// </summary>
    /// <param name="root">Absolute path of the instance directory.</param>
    /// <param name="ct">Cancellation token; checked on every directory entry.</param>
    /// <exception cref="IOException">Thrown when more than 29 000 files are found.</exception>
    public static IReadOnlyList<string> List(string root, CancellationToken ct)
    {
        var files = new List<string>();

        // Depth-first traversal: directories are recursed into, files are collected.
        void Visit(string relative)
        {
            ct.ThrowIfCancellationRequested();
            var full = Resolve(root, relative);
            if (Directory.Exists(full))
            {
                // Enumerate children in a stable (case-insensitive) order so the
                // resulting file list is deterministic across runs.
                foreach (
                    var child in Directory
                        .EnumerateFileSystemEntries(full)
                        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                )
                    Visit(Path.GetRelativePath(root, child).Replace('\\', '/'));
            }
            else
            {
                // Enforce the hard cap to avoid producing an unmanageably large archive.
                if (files.Count >= 29000)
                    throw new IOException("Too many files to export (maximum 29000).");
                files.Add(relative);
            }
        }

        // Seed the traversal with every whitelisted folder and settings file that exists.
        foreach (var relative in Folders.Concat(SettingsFiles))
            if (
                Directory.Exists(Path.Combine(root, relative))
                || File.Exists(Path.Combine(root, relative))
            )
                Visit(relative);
        return files;
    }

    /// <summary>
    /// Exports a modpack archive from the selected files of an instance.
    /// <para>
    /// Pipeline:
    /// <ol>
    /// <li>Validate the pack name, version, Minecraft version, and target format
    ///     (<c>modrinth</c> or <c>curseforge</c>).</li>
    /// <li>Build the dependency map: always includes <c>minecraft</c>; adds the
    ///     loader (fabric-loader / forge / neoforge) and its version when the
    ///     instance is not vanilla.</li>
    /// <li>Classify each selected file as <b>bundled</b> (embedded in
    ///     <c>overrides/</c>) or <b>referenced</b> (metadata only in the manifest).
    ///     A file is eligible for referencing only when <c>includeResources</c> is
    ///     false, the file lives under <c>mods</c>/<c>resourcepacks</c>/
    ///     <c>shaderpacks</c>/<c>tacz</c>, and the <c>resolveReference</c> callback
    ///     returns a non-null metadata node. If the callback returns null the file
    ///     falls back to bundled.</li>
    /// <li>Build the format-specific manifest:
    ///     <list type="bullet">
    ///     <item><b>Modrinth</b> — <c>modrinth.index.json</c> with
    ///         <c>formatVersion: 1</c>, <c>game: "minecraft"</c>, a <c>files</c>
    ///         array of reference entries, and a <c>dependencies</c> object.</item>
    ///     <item><b>CurseForge</b> — <c>manifest.json</c> with
    ///         <c>manifestType: "minecraftModpack"</c>, a <c>minecraft</c> object
    ///         containing <c>version</c> and <c>modLoaders</c>, and an
    ///         <c>overrides</c> pointer.</item>
    ///     </list></li>
    /// <li>Write the zip to a temporary <c>.part</c> file (80 KB buffer, async I/O),
    ///     then atomically move it to the final <paramref name="output"/> path.
    ///     The output must not be inside the instance directory.</li>
    /// </ol>
    /// </para>
    /// </summary>
    /// <param name="root">Absolute path of the instance directory.</param>
    /// <param name="instance">The instance model (provides game version, loader, description).</param>
    /// <param name="name">Display name of the modpack.</param>
    /// <param name="version">Version identifier of the modpack.</param>
    /// <param name="selectedFiles">Relative paths of the files to include.</param>
    /// <param name="output">Destination path for the zip archive.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="progress">Optional callback invoked with each file's relative path as it is written.</param>
    /// <param name="overwrite">If true, replace an existing file at <paramref name="output"/>.</param>
    /// <param name="format">Target manifest format: <c>"modrinth"</c> or <c>"curseforge"</c>.</param>
    /// <param name="includeResources">
    /// If true (default), all files are bundled. If false, files under
    /// mods/resourcepacks/shaderpacks/tacz are attempted as references first.
    /// </param>
    /// <param name="resolveReference">
    /// Optional async callback that maps a relative file path to a platform
    /// reference metadata node (e.g. a Modrinth project + version). Return null
    /// to fall back to bundling.
    /// </param>
    /// <exception cref="IOException">
    /// Thrown for invalid inputs, unsupported loaders, too many files,
    /// output inside the instance, or I/O failures.
    /// </exception>
    public static async Task Export(
        string root,
        Instance instance,
        string name,
        string version,
        IEnumerable<string> selectedFiles,
        string output,
        CancellationToken ct,
        Action<string>? progress = null,
        bool overwrite = false,
        string format = "modrinth",
        bool includeResources = true,
        Func<string, CancellationToken, Task<JsonNode?>>? resolveReference = null
    )
    {
        // --- Input validation ---
        if (
            string.IsNullOrWhiteSpace(name)
            || string.IsNullOrWhiteSpace(version)
            || string.IsNullOrWhiteSpace(instance.GameVersion)
        )
            throw new IOException("Modpack name, version and Minecraft version are required.");
        if (format is not ("modrinth" or "curseforge"))
            throw new IOException("Unknown modpack format.");

        // --- Dependency map ---
        // Always requires the exact Minecraft version. For non-vanilla instances,
        // also pin the mod loader and its version so the installer can set up
        // the correct runtime.
        var dependencies = new JsonObject { ["minecraft"] = instance.GameVersion };
        if (instance.Loader != "vanilla")
        {
            // Map internal loader identifiers to the keys expected by the
            // Modrinth index format.
            var key = instance.Loader switch
            {
                "fabric" => "fabric-loader",
                "forge" => "forge",
                "neoforge" => "neoforge",
                _ => throw new IOException("Unsupported modpack loader: " + instance.Loader),
            };
            if (string.IsNullOrWhiteSpace(instance.LoaderVersion))
                throw new IOException("The instance loader version is missing.");
            dependencies[key] = instance.LoaderVersion;
        }

        // --- Modrinth manifest (default) ---
        // Built first; replaced entirely if the target format is CurseForge.
        var manifest = new JsonObject
        {
            ["formatVersion"] = 1,
            ["game"] = "minecraft",
            ["versionId"] = version.Trim(),
            ["name"] = name.Trim(),
            ["summary"] = instance.Description,
            ["files"] = new JsonArray(),
            ["dependencies"] = dependencies,
        };

        // --- Classify selected files ---
        // De-duplicate (ordinal) and enforce the file-count cap.
        var files = selectedFiles.Distinct(StringComparer.Ordinal).ToArray();
        await new BackgroundWork(ct);
        if (files.Length > 29000)
            throw new IOException("Too many files to export.");
        var bundled = new List<string>();
        var references = new JsonArray();
        foreach (var relative in files)
        {
            ct.ThrowIfCancellationRequested();
            // Validate the path (whitelist + traversal + symlink checks) even if
            // the file ends up as a reference, so no unsafe path is ever accepted.
            Resolve(root, relative);
            // A file is eligible for referencing only when:
            //  - includeResources is false (the user opted into reference mode), AND
            //  - the file lives under one of the four "resource" folders.
            if (
                !includeResources
                && relative.Split('/')[0] is "mods" or "resourcepacks" or "shaderpacks" or "tacz"
            )
            {
                // Ask the callback for platform metadata (e.g. Modrinth slug + version).
                var reference =
                    resolveReference == null ? null : await resolveReference(relative, ct);
                if (reference == null)
                    // No reference available — fall back to embedding the file.
                    bundled.Add(relative);
                else
                {
                    // Modrinth references need the in-archive path so the installer
                    // knows where to place the downloaded file.
                    if (format == "modrinth")
                        reference["path"] = relative;
                    references.Add(reference);
                }
            }
            else
                bundled.Add(relative);
        }
        manifest["files"] = references;

        // --- CurseForge manifest (overrides the Modrinth one) ---
        var indexName = "modrinth.index.json";
        if (format == "curseforge")
        {
            // CurseForge identifies loaders as "loader-version" strings.
            var loaders = new JsonArray();
            if (instance.Loader != "vanilla")
                loaders.Add(
                    new JsonObject
                    {
                        ["id"] = instance.Loader + "-" + instance.LoaderVersion,
                        ["primary"] = true,
                    }
                );
            manifest = new JsonObject
            {
                ["manifestType"] = "minecraftModpack",
                ["manifestVersion"] = 1,
                ["name"] = name.Trim(),
                ["version"] = version.Trim(),
                ["author"] = "",
                ["minecraft"] = new JsonObject
                {
                    ["version"] = instance.GameVersion,
                    ["modLoaders"] = loaders,
                },
                // Deep-clone so the CurseForge manifest owns its copy of the
                // reference array (the Modrinth one is no longer used).
                ["files"] = references.DeepClone(),
                ["overrides"] = "overrides",
            };
            indexName = "manifest.json";
        }

        // --- Output safety ---
        // The archive must be saved outside the instance directory to avoid
        // recursive inclusion or accidental overwrites of instance content.
        output = Path.GetFullPath(output);
        var sourceRoot =
            Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (output.StartsWith(sourceRoot, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Save the modpack outside the instance directory.");

        // --- Write the zip atomically ---
        // A unique .part suffix prevents collisions; the file is moved into
        // place only after the zip is fully written.
        var temporary = output + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            // 80 KB buffer, async I/O, exclusive access while writing.
            await using (
                var stream = new FileStream(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    true
                )
            )
            {
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create, true);

                // Entry 1: the manifest (index) file.
                await using (var index = zip.CreateEntry(indexName).Open())
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(manifest.ToJsonString());
                    await index.WriteAsync(bytes, ct);
                }

                // Entries 2..N: bundled files under overrides/, preserving the
                // instance-relative directory structure.
                foreach (var relative in bundled)
                {
                    ct.ThrowIfCancellationRequested();
                    var full = Resolve(root, relative);
                    progress?.Invoke(relative);
                    await using var input = new FileStream(
                        full,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        81920,
                        true
                    );
                    await using var entry = zip.CreateEntry(
                            "overrides/" + relative.Replace('\\', '/'),
                            CompressionLevel.Optimal
                        )
                        .Open();
                    await input.CopyToAsync(entry, ct);
                }
            }
            // All entries written successfully — atomically move into place.
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, output, overwrite);
        }
        finally
        {
            // Clean up the temporary file on failure or cancellation so no
            // partial archive is left behind.
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}