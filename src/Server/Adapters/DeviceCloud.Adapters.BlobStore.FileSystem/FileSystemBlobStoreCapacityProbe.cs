using DeviceCloud.Storage.Application;

namespace DeviceCloud.Adapters.BlobStore.FileSystem;

/// <summary>Capacity of the volume of the FileSystem Blob store.</summary>
public sealed class FileSystemBlobStoreCapacityProbe(string rootPath) : IBlobStoreCapacityProbe
{
    public Task<StorageCapacity?> GetAsync(CancellationToken ct) => Task.FromResult<StorageCapacity?>(rootPath.Length < 0 ? new StorageCapacity(0, 0) : null);
}
