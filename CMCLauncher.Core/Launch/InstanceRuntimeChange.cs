using System.Text.RegularExpressions;

namespace CMCLauncher;

public sealed partial class LauncherCore
{
    readonly SemaphoreSlim instanceRuntimeChangeGate = new(1, 1);

    public static bool CanEditInstance(Instance instance) =>
        instance.ImportRoot == null && instance.Loader is "vanilla" or "fabric" or "forge" or "neoforge";

    public static string LoaderBuildLabel(string gameVersion, string loader, string build)
    {
        var prefix = gameVersion + "-";
        return loader == "forge" && build.StartsWith(prefix, StringComparison.Ordinal)
            ? build[prefix.Length..]
            : build;
    }

    static bool IsRuntimeVersion(string value) => Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9._+\-]{0,127}\z");

    static (string GameVersion, string Loader, string? LoaderVersion, string? VersionId, bool Transferred, bool Pending)
        ReadRuntime(Instance instance) => (instance.GameVersion, instance.Loader, instance.LoaderVersion,
            instance.VersionId, instance.HasTransferredRuntime, instance.PendingTransferredLoaderSetup);

    static void DeleteLoaderBackup(string? path)
    {
        if (path == null)
            return;
        try { File.Delete(path); }
        catch (IOException ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
        catch (UnauthorizedAccessException ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
    }

    public async Task ChangeInstanceRuntime(Instance instance, string gameVersion, string loader, string build, CancellationToken ct)
    {
        await instanceRuntimeChangeGate.WaitAsync(ct);
        try
        {
            if (!CanEditInstance(instance) || !store.Config.Instances.Contains(instance))
                throw new InvalidOperationException("This instance does not support changing its game runtime.");
            if (!IsRuntimeVersion(gameVersion) || loader is not ("vanilla" or "fabric" or "forge" or "neoforge"))
                throw new ArgumentException("Invalid Minecraft version or loader.");
            var prefix = LoaderBuildPrefix(gameVersion, loader);
            if (loader == "vanilla" ? build.Length != 0 : !IsRuntimeVersion(build)
                || (loader is "forge" or "neoforge") && (!build.StartsWith(prefix, StringComparison.Ordinal) || build.Length <= prefix.Length))
                throw new ArgumentException("Invalid loader build for this Minecraft version.", nameof(build));

            var version = loader == "vanilla" ? null : LoaderBuildLabel(gameVersion, loader, build);
            if (instance.GameVersion == gameVersion && instance.Loader == loader
                && (version ?? "") == LoaderBuildLabel(instance.GameVersion, instance.Loader, instance.LoaderVersion ?? ""))
                return;

            var previous = ReadRuntime(instance);
            var game = Path.GetFullPath(store.GameDirectory(instance));
            var storage = Path.GetFullPath(store.StorageDirectory(instance));
            var candidate = new Instance
            {
                Id = instance.Id,
                GameVersion = gameVersion,
                Loader = loader,
                LoaderVersion = version,
                Directory = game,
                StorageRoot = storage,
            };

            if (loader is "forge" or "neoforge")
            {
                if (!File.Exists(PendingLoaderInstall(storage, loader, build)))
                    candidate.VersionId = await FindLoaderProfile(storage, loader, gameVersion, ct, build);
                if (candidate.VersionId == null)
                    await InstallLoader(candidate, build, ct);
            }
            Status?.Invoke("Checking game files for the new configuration…");
            var profile = await VersionFor(candidate, ct);
            await PrepareGameFiles(candidate, profile, storage, null, ct);
            ct.ThrowIfCancellationRequested();

            if (!store.Config.Instances.Contains(instance) || !CanEditInstance(instance)
                || previous != ReadRuntime(instance)
                || !JavaManager.PathComparer.Equals(game, Path.GetFullPath(store.GameDirectory(instance)))
                || !JavaManager.PathComparer.Equals(storage, Path.GetFullPath(store.StorageDirectory(instance))))
                throw new InvalidOperationException("The instance changed while preparing its new loader version.");

            var id = Path.GetFileName(game);
            var profilePath = Store.SafePath(game, id + ".json");
            var sharedProfile = store.Config.Instances.Any(other => other != instance
                && (JavaManager.PathComparer.Equals(game, Path.GetFullPath(store.GameDirectory(other)))
                    || JavaManager.PathComparer.Equals(id, other.VersionId)
                        && JavaManager.PathComparer.Equals(storage, Path.GetFullPath(store.StorageDirectory(other)))));
            var writeProfile = !sharedProfile && !JavaManager.PathComparer.Equals(id, candidate.VersionId)
                && !JavaManager.PathComparer.Equals(id, previous.VersionId)
                && JavaManager.PathComparer.Equals(Path.GetDirectoryName(game), Path.Combine(storage, "versions"));
            var backup = writeProfile && File.Exists(profilePath) ? profilePath + ".loader-" + Guid.NewGuid().ToString("N") : null;
            var published = false;
            if (backup != null)
                File.Copy(profilePath, backup);
            try
            {
                if (writeProfile)
                {
                    await Store.AtomicJson(profilePath, IsolatedProfile(candidate, profile, id));
                    published = true;
                }
                instance.GameVersion = candidate.GameVersion;
                instance.Loader = candidate.Loader;
                instance.LoaderVersion = candidate.LoaderVersion;
                instance.VersionId = candidate.VersionId;
                instance.HasTransferredRuntime = false;
                instance.PendingTransferredLoaderSetup = false;
                await store.Save();
            }
            catch
            {
                (instance.GameVersion, instance.Loader, instance.LoaderVersion, instance.VersionId,
                    instance.HasTransferredRuntime, instance.PendingTransferredLoaderSetup) = previous;
                if (published)
                {
                    if (backup != null)
                        File.Move(backup, profilePath, overwrite: true);
                    else
                        File.Delete(profilePath);
                }
                else
                    DeleteLoaderBackup(backup);
                throw;
            }
            DeleteLoaderBackup(backup);
        }
        finally
        {
            instanceRuntimeChangeGate.Release();
        }
    }
}
