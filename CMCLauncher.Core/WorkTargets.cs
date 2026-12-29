namespace CMCLauncher;

// 一次预留任务涉及的全部目标。目录与其子路径互斥，不同实例也可能共用同一目录。
// A task reserves all its targets together. Nested paths overlap, including
// shared game directories used by instances with different IDs.
public sealed class WorkTargets
{
    readonly string[] paths;
    // 独占访问与任何同组访问互斥。共享访问可并行，例如多个启动任务都需要 Java。
    // Exclusive groups conflict with all access to the same group. Launches can share Java access.
    readonly string[] groups;
    string[] Shared { get; init; } = [];
    string? Project { get; init; }

    WorkTargets(string[] groups, params string[] paths)
    {
        this.groups = groups;
        this.paths = paths.Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))).ToArray();
    }

    public static WorkTargets Files(params string[] paths) => new([], paths);
    public static WorkTargets Java { get; } = new(["java"]);
    public static WorkTargets Accounts { get; } = new(["accounts"]);
    public static WorkTargets Terracotta { get; } = new(["terracotta"]);
    public static WorkTargets Install(string id) => new(["install:" + id]) { Shared = ["java"] };
    public static WorkTargets JavaDownload(string brand, int major) =>
        new([$"runtime:{brand}:{major}"]) { Shared = ["java"] };
    public static WorkTargets Launch(string game) => new([], game) { Shared = ["java", "accounts"] };
    public static WorkTargets Runtime(string game) => new([], game) { Shared = ["java"] };
    public static WorkTargets Community(string game, string source, string project) =>
        new([], game) { Project = source + ":" + project };
    public static WorkTargets Download(string id) => new(["download:" + id]);

    internal bool Conflicts(WorkTargets other)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        if (groups.Intersect(other.groups.Concat(other.Shared), comparer).Any()
            || Shared.Intersect(other.groups, comparer).Any())
            return true;
        // 同一目录下的不同社区项目可以并行下载。操作整个目录或其父目录时仍需独占。
        // Different projects may stage downloads together. A full-directory operation
        // still excludes all projects, and overlapping parent folders stay exclusive.
        if (Project != null && other.Project != null && comparer.Equals(paths[0], other.paths[0]))
            return comparer.Equals(Project, other.Project);
        return paths.Any(a => other.paths.Any(b => Contains(a, b) || Contains(b, a)));
    }

    // 按路径分隔符判断目录边界，避免把 game-2 当作 game 的子目录。
    // Check the separator boundary so game-2 is treated as a sibling of game.
    static bool Contains(string parent, string child) =>
        child.StartsWith(parent, StringComparison.OrdinalIgnoreCase)
        && (child.Length == parent.Length || Path.EndsInDirectorySeparator(parent)
            || child[parent.Length] == Path.DirectorySeparatorChar);
}

// 窗口在界面线程上申请和释放目标，包括取消或异常退出时。未指定目标的维护任务独占执行。
// Owned by the window. Acquire and dispose on its dispatcher, including
// cancellation and exception paths. An unscoped maintenance task is exclusive.
public sealed class WorkReservations
{
    readonly List<Lease> active = new();
    // 每个窗口最多同时执行 32 个受管任务。此上限与下载连接数、运行中的游戏进程数无关。
    // Each window admits up to 32 managed tasks. Download connections and running games are counted separately.
    readonly AsyncGate slots = new(32);

    // 先预留目标，再排队等待名额，防止等待期间目录被移动、删除或同一项目被重复提交。
    // Reserve the targets before waiting so queued operations cannot be invalidated
    // by a directory move, deletion or a second request for the same project.
    public Task<IDisposable> EnterAsync(CancellationToken token) => slots.EnterAsync(token);

    public bool Any => active.Count != 0;

    public bool Conflicts(WorkTargets? targets) =>
        active.Any(lease => targets == null || lease.Targets == null || targets.Conflicts(lease.Targets));

    // 目标冲突立即拒绝；仅执行名额不足时才排队。调用方用 using 覆盖等待和执行两个阶段。
    // Reject conflicting targets immediately. Keep the reservation through both the slot wait and execution.
    public IDisposable Acquire(WorkTargets? targets, string busyMessage)
    {
        if (Conflicts(targets))
            throw new InvalidOperationException(busyMessage);
        var lease = new Lease(this, targets);
        active.Add(lease);
        return lease;
    }

    sealed class Lease(WorkReservations owner, WorkTargets? targets) : IDisposable
    {
        internal WorkTargets? Targets { get; } = targets;
        public void Dispose() => owner.active.Remove(this);
    }
}
