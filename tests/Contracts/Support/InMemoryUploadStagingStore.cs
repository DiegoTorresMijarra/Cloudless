using DeviceCloud.Ingest.Application.Ports;

namespace DeviceCloud.Contract.Tests.Support;

/// <summary>Fake staging in memory for the tests of the Application layer. It passes the same contract suite as the disk adapter.</summary>
public class InMemoryUploadStagingStore : IUploadStagingStore
{
    public virtual Task CreateAsync(string key, CancellationToken ct) => Task.CompletedTask;
    public virtual Task<long> GetLengthAsync(string key, CancellationToken ct) => Task.FromResult(0L);
    public virtual Task<long> AppendAsync(string key, long expectedOffset, Stream data, long maxBytes, CancellationToken ct) => Task.FromResult(0L);
    public virtual Task<Stream> OpenReadAsync(string key, CancellationToken ct) => Task.FromResult<Stream>(new MemoryStream());
    public virtual Task DeleteAsync(string key, CancellationToken ct) => Task.CompletedTask;
    public virtual Task<IReadOnlyList<StagingEntryInfo>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<StagingEntryInfo>>([]);
    public virtual Task<long> GetAvailableBytesAsync(CancellationToken ct) => Task.FromResult(0L);
}

/// <summary>Staging that reports little free space, to test <c>staging_full</c> without filling the disk.</summary>
public sealed class LowFreeSpaceStagingStore(IUploadStagingStore inner, long availableBytes) : IUploadStagingStore
{
    public Task CreateAsync(string key, CancellationToken ct) => inner.CreateAsync(key, ct);
    public Task<long> GetLengthAsync(string key, CancellationToken ct) => inner.GetLengthAsync(key, ct);
    public Task<long> AppendAsync(string key, long expectedOffset, Stream data, long maxBytes, CancellationToken ct) => inner.AppendAsync(key, expectedOffset, data, maxBytes, ct);
    public Task<Stream> OpenReadAsync(string key, CancellationToken ct) => inner.OpenReadAsync(key, ct);
    public Task DeleteAsync(string key, CancellationToken ct) => inner.DeleteAsync(key, ct);
    public Task<IReadOnlyList<StagingEntryInfo>> ListAsync(CancellationToken ct) => inner.ListAsync(ct);
    public Task<long> GetAvailableBytesAsync(CancellationToken ct) => Task.FromResult(availableBytes);
}
