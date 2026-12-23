namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>
/// The ZIP downloads in progress, per user and in total (storage.md 12.5). In memory: there is one Host, and a download does not survive it.
/// Preparing a list holds a slot too; pending tickets do not, the ticket store caps them.
/// </summary>
public sealed class ZipDownloadLimiter
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, int> _perUser = [];
    private int _total;

    /// <summary>Reserves a slot atomically, or returns null. Disposing the result frees it, once.</summary>
    public IDisposable? TryAcquire(Guid userId, int maxPerUser, int maxGlobal)
    {
        lock (_gate)
        {
            if (_total >= maxGlobal || _perUser.GetValueOrDefault(userId) >= maxPerUser)
                return null;
            _total++;
            _perUser[userId] = _perUser.GetValueOrDefault(userId) + 1;
            return new Lease(this, userId);
        }
    }

    private void Release(Guid userId)
    {
        lock (_gate)
        {
            _total--;
            if (--_perUser[userId] == 0)
                _perUser.Remove(userId);
        }
    }

    private sealed class Lease(ZipDownloadLimiter owner, Guid userId) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                owner.Release(userId);
        }
    }
}
