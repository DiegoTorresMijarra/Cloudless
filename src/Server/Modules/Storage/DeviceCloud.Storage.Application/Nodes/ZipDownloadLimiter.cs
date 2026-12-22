namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>
/// The ZIP downloads in progress, per user and in total (storage.md 12.5). In memory: there is one Host, and a download does not survive it.
/// Pending tickets do not count.
/// </summary>
public sealed class ZipDownloadLimiter
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, int> _perUser = [];
    private int _total;

    /// <summary>Whether a download could start now. Only advisory: <see cref="TryAcquire"/> is what reserves the slot.</summary>
    public bool CanStart(Guid userId, int maxPerUser, int maxGlobal)
    {
        lock (_gate)
            return _total < maxGlobal && _perUser.GetValueOrDefault(userId) < maxPerUser;
    }

    /// <summary>Reserves a slot atomically, or returns null. Disposing the result frees it, once.</summary>
    public IDisposable? TryAcquire(Guid userId, int maxPerUser, int maxGlobal)
    {
        lock (_gate)
        {
            if (!CanStart(userId, maxPerUser, maxGlobal))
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
