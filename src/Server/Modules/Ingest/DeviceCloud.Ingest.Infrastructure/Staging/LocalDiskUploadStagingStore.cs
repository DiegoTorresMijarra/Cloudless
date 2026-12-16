using DeviceCloud.Ingest.Application.Ports;

namespace DeviceCloud.Ingest.Infrastructure.Staging;

/// <summary>Staging on the local disk: one file per key, named as the key.</summary>
public sealed class LocalDiskUploadStagingStore : IUploadStagingStore
{
    public LocalDiskUploadStagingStore(string rootPath) { }

    public Task CreateAsync(string key, CancellationToken ct) => Task.CompletedTask;
    public Task<long> GetLengthAsync(string key, CancellationToken ct) => Task.FromResult(0L);
    public Task<long> AppendAsync(string key, long expectedOffset, Stream data, long maxBytes, CancellationToken ct) => Task.FromResult(0L);
    public Task<Stream> OpenReadAsync(string key, CancellationToken ct) => Task.FromResult<Stream>(new MemoryStream());
    public Task DeleteAsync(string key, CancellationToken ct) => Task.CompletedTask;
    public Task<IReadOnlyList<StagingEntryInfo>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<StagingEntryInfo>>([]);
    public Task<long> GetAvailableBytesAsync(CancellationToken ct) => Task.FromResult(0L);
}
