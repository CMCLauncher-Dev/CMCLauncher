using CMCLauncher;

internal static class BackgroundWorkTests
{
    internal static async Task Run(string root, Action<bool, string> check)
    {
        var reservations = new WorkReservations();
        var game = Path.Combine(root, "game");
        var output = Path.Combine(root, "pack.zip");
        using (reservations.Acquire(WorkTargets.Files(game, output), "busy"))
        {
            using var second = reservations.Acquire(WorkTargets.Files(game + "-2"), "busy");
            using var java = reservations.Acquire(WorkTargets.Java, "busy");
            check(reservations.Conflicts(WorkTargets.Files(Path.Combine(game, "mods", "..", "saves")))
                && reservations.Conflicts(WorkTargets.Files(root))
                && reservations.Conflicts(WorkTargets.Files(output))
                && reservations.Conflicts(WorkTargets.Launch(game + "-3"))
                && reservations.Conflicts(null)
                && !reservations.Conflicts(WorkTargets.Accounts),
                "Independent tasks overlap while parent paths, output files and Java targets are protected");
            try
            {
                using var duplicate = reservations.Acquire(WorkTargets.Files(game), "busy");
                throw new Exception("Duplicate reservation succeeded");
            }
            catch (InvalidOperationException ex) when (ex.Message == "busy") { }
        }
        using (reservations.Acquire(null, "busy"))
            check(reservations.Conflicts(WorkTargets.Java), "Maintenance excludes targeted work");

        using (reservations.Acquire(WorkTargets.Launch(game), "busy"))
        using (reservations.Acquire(WorkTargets.Launch(game + "-2"), "busy"))
        {
            check(reservations.Conflicts(WorkTargets.Launch(game))
                && reservations.Conflicts(WorkTargets.Java)
                && reservations.Conflicts(WorkTargets.Accounts)
                && reservations.Conflicts(WorkTargets.Community(game, "modrinth", "a"))
                && !reservations.Conflicts(WorkTargets.Community(game + "-3", "modrinth", "a")),
                "Separate game launches coexist while account mutation and overlapping writes stay excluded");
        }
        using (reservations.Acquire(WorkTargets.Community(game, "modrinth", "a"), "busy"))
        using (reservations.Acquire(WorkTargets.Community(game, "modrinth", "b"), "busy"))
        using (reservations.Acquire(WorkTargets.Install("game:one"), "busy"))
        using (reservations.Acquire(WorkTargets.Install("game:two"), "busy"))
        using (reservations.Acquire(WorkTargets.JavaDownload("temurin", 17), "busy"))
        {
            check(reservations.Conflicts(WorkTargets.Community(game, "modrinth", "a"))
                && !reservations.Conflicts(WorkTargets.Community(game, "curseforge", "a"))
                && reservations.Conflicts(WorkTargets.Files(Path.Combine(game, "mods")))
                && reservations.Conflicts(WorkTargets.Install("game:one"))
                && !reservations.Conflicts(WorkTargets.JavaDownload("temurin", 21)),
                "Concurrent projects, packs and Java versions retain duplicate and directory guards");
        }
        var slots = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => reservations.EnterAsync(default)));
        using var cancel = new CancellationTokenSource();
        var cancelled = reservations.EnterAsync(cancel.Token);
        var next = reservations.EnterAsync(default);
        check(!cancelled.IsCompleted && !next.IsCompleted, "Jobs 33 and 34 wait when 32 slots are occupied");
        cancel.Cancel();
        try { await cancelled; throw new Exception("Waiting task ignored cancellation"); }
        catch (OperationCanceledException) { }
        slots[0].Dispose();
        using (await next.WaitAsync(TimeSpan.FromSeconds(3)))
            check(!cancelled.IsCompletedSuccessfully, "Cancelling a queued job releases the next available slot");
        foreach (var slot in slots)
            slot.Dispose();

        // 先挂起首批任务，稳定检查并发上限，再统一放行并确认队列全部执行完毕。
        // Hold the first batch to check the concurrency cap deterministically, then release it and verify the queue drains.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = 0;
        var finished = 0;
        async Task Job()
        {
            using var slot = await reservations.EnterAsync(default);
            if (Interlocked.Increment(ref running) > 32)
                throw new Exception("Parallelism limit exceeded");
            await release.Task;
            Interlocked.Decrement(ref running);
            Interlocked.Increment(ref finished);
        }
        var batch = Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Job()));
        check(running == 32 && finished == 0, "A batch of 64 starts 32 jobs and queues the remaining 32");
        release.SetResult();
        await batch.WaitAsync(TimeSpan.FromSeconds(5));
        check(finished == 64 && running == 0, "All queued jobs drain without exceeding the limit");

        var store = new Store(Path.Combine(root, "pending"));
        var pending = new Instance { Name = "Pending" };
        var path = Path.Combine(store.Library, "versions", pending.Name);
        using (store.ReserveInstall(pending))
        {
            using var other = store.ReserveInstall(new Instance { Name = "Other" });
            check(store.Installing(path) && !store.Installing(path + "-2"),
                "Only the directories being installed are hidden from discovery");
            try
            {
                using var duplicate = store.ReserveInstall(new Instance { Name = "Pending" });
                throw new Exception("Duplicate instance name accepted");
            }
            catch (InvalidOperationException) { }
        }
        check(!store.Installing(path), "Installation names are released on completion");
        var context = SynchronizationContext.Current;
        var owner = new AsyncLocal<string?>();
        async Task Probe(CancellationToken ct)
        {
            await new BackgroundWork(ct);
            if (SynchronizationContext.Current != null || !Thread.CurrentThread.IsThreadPoolThread
                || owner.Value != "probe" || !new BackgroundWork().IsCompleted)
                throw new Exception("Worker context was not isolated");
        }
        Task probe;
        try
        {
            owner.Value = "probe";
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
            probe = Probe(default);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
            owner.Value = null;
        }
        await probe;
        check(owner.Value == null, "Worker leaves the UI context and preserves the task identity");
        try
        {
            using var lease = reservations.Acquire(WorkTargets.Files(game), "busy");
            await Probe(new CancellationToken(true));
            throw new Exception("Cancellation was ignored");
        }
        catch (OperationCanceledException) { }
        check(!reservations.Any, "Cancellation releases targets for retry");
    }
}
