using System.Runtime.CompilerServices;

namespace CMCLauncher;

// Keep synchronous filesystem and parsing work off the caller's UI context.
// Nested operations already on a pool thread need no additional dispatch.
internal readonly struct BackgroundWork(CancellationToken cancellation = default) : INotifyCompletion
{
    public BackgroundWork GetAwaiter() => this;

    public bool IsCompleted =>
        cancellation.IsCancellationRequested ||
        (Thread.CurrentThread.IsThreadPoolThread && SynchronizationContext.Current == null
            && TaskScheduler.Current == TaskScheduler.Default);

    public void OnCompleted(Action continuation) =>
        ThreadPool.QueueUserWorkItem(static action => action(), continuation, preferLocal: false);

    public void GetResult() => cancellation.ThrowIfCancellationRequested();
}
