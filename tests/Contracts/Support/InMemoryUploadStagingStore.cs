using System.Collections.Concurrent;
using DeviceCloud.Ingest.Application.Ports;

namespace DeviceCloud.Contract.Tests.Support;

/// <summary>Fake staging in memory for the tests of the Application layer. It passes the same contract suite as the disk adapter.</summary>
public class InMemoryUploadStagingStore : IUploadStagingStore
{
    private sealed class Entry
    {
        public readonly MemoryStream Data = new();
        public DateTimeOffset LastWriteAt = DateTimeOffset.UtcNow;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    public virtual Task CreateAsync(string key, CancellationToken ct)
    {
        _entries.TryAdd(key, new Entry());
        return Task.CompletedTask;
    }

    public virtual Task<long> GetLengthAsync(string key, CancellationToken ct)
    {
        var e = Get(key);
        lock (e) return Task.FromResult(e.Data.Length);
    }

    public virtual async Task<long> AppendAsync(string key, long expectedOffset, Stream data, long maxBytes, CancellationToken ct)
    {
        var e = Get(key);
        lock (e) { if (e.Data.Length != expectedOffset) throw new StagingOffsetMismatchException(key, expectedOffset, e.Data.Length); }
        var buffer = new byte[64 * 1024];
        long written = 0;
        try
        {
            while (written < maxBytes)
            {
                var read = await data.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, maxBytes - written)), ct);
                if (read == 0) break;
                lock (e) { e.Data.Position = e.Data.Length; e.Data.Write(buffer, 0, read); e.LastWriteAt = DateTimeOffset.UtcNow; }
                written += read;
            }
        }
        finally { }
        lock (e) return e.Data.Length;
    }

    public virtual Task<Stream> OpenReadAsync(string key, CancellationToken ct)
    {
        var e = Get(key);
        lock (e) return Task.FromResult<Stream>(new MemoryStream(e.Data.ToArray(), writable: false));
    }

    public virtual Task DeleteAsync(string key, CancellationToken ct)
    {
        _entries.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public virtual Task<IReadOnlyList<StagingEntryInfo>> ListAsync(CancellationToken ct)
    {
        IReadOnlyList<StagingEntryInfo> list = _entries.Select(kv => { lock (kv.Value) return new StagingEntryInfo(kv.Key, kv.Value.Data.Length, kv.Value.LastWriteAt); }).ToList();
        return Task.FromResult(list);
    }

    public virtual Task<long> GetAvailableBytesAsync(CancellationToken ct) => Task.FromResult(long.MaxValue / 2);
    public virtual Task<StagingCapacity> GetCapacityAsync(CancellationToken ct) => Task.FromResult(new StagingCapacity(long.MaxValue / 2, long.MaxValue / 2));

    private Entry Get(string key) => _entries.TryGetValue(key, out var e) ? e : throw new StagingNotFoundException(key);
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
    public Task<StagingCapacity> GetCapacityAsync(CancellationToken ct) => Task.FromResult(new StagingCapacity(long.MaxValue / 2, long.MaxValue / 2));
}
