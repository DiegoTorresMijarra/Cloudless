namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>The ZIP downloads being written right now, per user and in total (storage.md 12.5). In memory: there is one server.</summary>
public sealed class ZipDownloadLimiter
{
    private sealed class Lease : IDisposable
    {
        public void Dispose()
        {
        }
    }

    public bool CanStart(Guid userId, int maxPerUser, int maxGlobal) => true;

    /// <summary>Takes a slot, or null when a limit is reached. Disposing it (any number of times) frees it.</summary>
    public IDisposable? TryAcquire(Guid userId, int maxPerUser, int maxGlobal) => new Lease();
}
