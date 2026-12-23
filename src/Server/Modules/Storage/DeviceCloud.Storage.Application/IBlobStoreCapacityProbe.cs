namespace DeviceCloud.Storage.Application;

/// <summary>Size and free space of the volume that holds the Blob store.</summary>
public sealed record StorageCapacity(long TotalBytes, long FreeBytes);

/// <summary>Port apart from <see cref="IBlobStore"/> (storage.md 12.7): how much room the store has. Null when the store cannot tell (S3).</summary>
public interface IBlobStoreCapacityProbe
{
    Task<StorageCapacity?> GetAsync(CancellationToken ct);
}

/// <summary>For stores without a capacity of their own to report.</summary>
public sealed class UnknownBlobStoreCapacityProbe : IBlobStoreCapacityProbe
{
    public Task<StorageCapacity?> GetAsync(CancellationToken ct) => Task.FromResult<StorageCapacity?>(null);
}
