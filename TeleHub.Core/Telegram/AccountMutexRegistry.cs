using System.Collections.Concurrent;

namespace TeleHub.Core.Telegram;

public sealed class AccountMutexRegistry
{
    private readonly ConcurrentDictionary<long, SemaphoreSlim> _gates = new();

    public async Task<IAsyncDisposable> AcquireAsync(long accountId, CancellationToken ct)
    {
        var semaphore = _gates.GetOrAdd(accountId, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(ct).ConfigureAwait(false);
        return new Releaser(semaphore);
    }

    private sealed class Releaser(SemaphoreSlim semaphore) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }

            return ValueTask.CompletedTask;
        }
    }
}
