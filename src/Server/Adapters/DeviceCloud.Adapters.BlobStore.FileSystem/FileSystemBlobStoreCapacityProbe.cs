using DeviceCloud.Storage.Application;

namespace DeviceCloud.Adapters.BlobStore.FileSystem;

/// <summary>Capacity of the volume of the FileSystem Blob store; <c>null</c> when the volume cannot be read.</summary>
public sealed class FileSystemBlobStoreCapacityProbe(string rootPath) : IBlobStoreCapacityProbe
{
    public Task<StorageCapacity?> GetAsync(CancellationToken ct)
    {
        try
        {
            var drive = new DriveInfo(Path.GetFullPath(rootPath));
            return Task.FromResult<StorageCapacity?>(new StorageCapacity(drive.TotalSize, drive.AvailableFreeSpace));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Task.FromResult<StorageCapacity?>(null);
        }
    }
}
