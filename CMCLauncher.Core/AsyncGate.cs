namespace CMCLauncher;

// 默认一次只允许一个操作进入。指定容量后，可同时放行多个操作。
// The default capacity serializes operations. A larger capacity allows concurrent callers.
// 用于凭据刷新、清单提交和安装等需要限制并发的步骤。
// Limit concurrent access during credential refresh, index commits and installation.
// 再次等待同一个门控对象前，先释放已取得的名额，避免自己等待自己。
// Always dispose the lease before awaiting another operation on this gate.
public sealed class AsyncGate(int capacity = 1)
{
    readonly SemaphoreSlim semaphore = new(capacity, capacity);

    public async Task<IDisposable> EnterAsync(CancellationToken token)
    {
        await semaphore.WaitAsync(token).ConfigureAwait(false);
        return new Lease(semaphore);
    }

    sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    {
        SemaphoreSlim? held = semaphore;
        // 取消和清理可能走不同路径，重复释放也只能归还一个名额。
        // Even if cleanup runs twice, return the permit only once.
        public void Dispose() => Interlocked.Exchange(ref held, null)?.Release();
    }
}
