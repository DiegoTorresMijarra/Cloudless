using DeviceCloud.Ingest.Application.Ports;

namespace DeviceCloud.Contract.Tests.Ingest;

/// <summary>Contract of <see cref="IUploadStagingStore"/> (ADR-0017): every adapter and the fake pass it.</summary>
public abstract class UploadStagingStoreContract
{
    private const int MiB = 1024 * 1024;

    protected abstract IUploadStagingStore CreateStore();

    private static byte[] Bytes(int length, byte seed)
    {
        var b = new byte[length];
        for (var i = 0; i < length; i++) b[i] = unchecked((byte)(seed + i * 31));
        return b;
    }

    private static string NewKey() => Guid.NewGuid().ToString("N");

    private static async Task<byte[]> ReadAllAsync(IUploadStagingStore store, string key)
    {
        await using var s = await store.OpenReadAsync(key, CancellationToken.None);
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms);
        return ms.ToArray();
    }

    [Fact]
    public async Task Capacity_of_the_staging_volume_is_reported_even_before_the_first_entry()
    {
        var capacity = await CreateStore().GetCapacityAsync(default);
        Assert.InRange(capacity.TotalBytes, 1, long.MaxValue);
        Assert.InRange(capacity.FreeBytes, 0, capacity.TotalBytes);
    }

    [Fact]
    public async Task Create_makes_an_empty_entry_and_is_idempotent()
    {
        var store = CreateStore(); var key = NewKey();
        await store.CreateAsync(key, default);
        await store.AppendAsync(key, 0, new MemoryStream(Bytes(10, 1)), long.MaxValue, default);
        await store.CreateAsync(key, default);
        Assert.Equal(10, await store.GetLengthAsync(key, default));
    }

    [Fact]
    public async Task New_entry_has_length_zero()
    {
        var store = CreateStore(); var key = NewKey();
        await store.CreateAsync(key, default);
        Assert.Equal(0, await store.GetLengthAsync(key, default));
    }

    [Fact]
    public async Task Chunked_write_resumes_at_the_current_length()
    {
        var store = CreateStore(); var key = NewKey();
        var first = Bytes(10 * MiB, 3); var second = Bytes(5 * MiB, 9);
        await store.CreateAsync(key, default);
        Assert.Equal(10 * MiB, await store.AppendAsync(key, 0, new MemoryStream(first), long.MaxValue, default));
        Assert.Equal(15 * MiB, await store.AppendAsync(key, 10 * MiB, new MemoryStream(second), long.MaxValue, default));
        Assert.Equal(15 * MiB, await store.GetLengthAsync(key, default));
        Assert.Equal(first.Concat(second).ToArray(), await ReadAllAsync(store, key));
    }

    [Theory]
    [InlineData(8 * MiB)]
    [InlineData(12 * MiB)]
    public async Task Offset_mismatch_is_rejected_and_the_file_is_untouched(long offset)
    {
        var store = CreateStore(); var key = NewKey();
        await store.CreateAsync(key, default);
        await store.AppendAsync(key, 0, new MemoryStream(Bytes(10 * MiB, 1)), long.MaxValue, default);
        var ex = await Assert.ThrowsAsync<StagingOffsetMismatchException>(() =>
            store.AppendAsync(key, offset, new MemoryStream(Bytes(MiB, 2)), long.MaxValue, default));
        Assert.Equal(10 * MiB, ex.ActualLength);
        Assert.Equal(10 * MiB, await store.GetLengthAsync(key, default));
    }

    [Fact]
    public async Task Append_writes_at_most_maxBytes()
    {
        var store = CreateStore(); var key = NewKey();
        await store.CreateAsync(key, default);
        var length = await store.AppendAsync(key, 0, new MemoryStream(Bytes(1000, 1)), 600, default);
        Assert.Equal(600, length);
        Assert.Equal(600, await store.GetLengthAsync(key, default));
    }

    [Fact]
    public async Task Cancelled_write_keeps_what_was_written()
    {
        var store = CreateStore(); var key = NewKey();
        await store.CreateAsync(key, default);
        using var cts = new CancellationTokenSource();
        var data = Bytes(7 * MiB, 5);
        await using var source = new CancelAfterStream(data, 20 * MiB, 7 * MiB, cts);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.AppendAsync(key, 0, source, long.MaxValue, cts.Token));
        Assert.Equal(7 * MiB, await store.GetLengthAsync(key, default));
        Assert.Equal(data, await ReadAllAsync(store, key));
    }

    [Fact]
    public async Task Missing_entry_raises_not_found()
    {
        var store = CreateStore(); var key = NewKey();
        await Assert.ThrowsAsync<StagingNotFoundException>(() => store.GetLengthAsync(key, default));
        await Assert.ThrowsAsync<StagingNotFoundException>(() => store.OpenReadAsync(key, default));
        await Assert.ThrowsAsync<StagingNotFoundException>(() => store.AppendAsync(key, 0, new MemoryStream(Bytes(1, 1)), long.MaxValue, default));
    }

    [Fact]
    public async Task Delete_is_idempotent()
    {
        var store = CreateStore(); var key = NewKey();
        await store.CreateAsync(key, default);
        await store.DeleteAsync(key, default);
        await store.DeleteAsync(key, default);
        await store.DeleteAsync(NewKey(), default);
        await Assert.ThrowsAsync<StagingNotFoundException>(() => store.GetLengthAsync(key, default));
    }

    [Fact]
    public async Task List_returns_key_length_and_last_write()
    {
        var store = CreateStore(); var a = NewKey(); var b = NewKey();
        await store.CreateAsync(a, default); await store.CreateAsync(b, default);
        var before = DateTimeOffset.UtcNow.AddMinutes(-1);
        await store.AppendAsync(a, 0, new MemoryStream(Bytes(42, 1)), long.MaxValue, default);
        var list = await store.ListAsync(default);
        Assert.Equal(2, list.Count);
        var ea = Assert.Single(list, e => e.Key == a);
        Assert.Equal(42, ea.Length);
        Assert.True(ea.LastWriteAt > before);
        Assert.Equal(0, Assert.Single(list, e => e.Key == b).Length);
    }

    [Fact]
    public async Task Available_bytes_is_positive()
    {
        var store = CreateStore();
        Assert.True(await store.GetAvailableBytesAsync(default) > 0);
    }

    /// <summary>Delivers <paramref name="data"/> in 1 MiB reads and cancels the token once <paramref name="cancelAt"/> bytes were handed out.</summary>
    private sealed class CancelAfterStream(byte[] data, long declaredLength, long cancelAt, CancellationTokenSource cts) : Stream
    {
        private long _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => declaredLength;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (_pos >= cancelAt) { cts.Cancel(); ct.ThrowIfCancellationRequested(); }
            var n = (int)Math.Min(Math.Min(buffer.Length, MiB), cancelAt - _pos);
            data.AsMemory((int)_pos, n).CopyTo(buffer);
            _pos += n;
            return ValueTask.FromResult(n);
        }
    }
}
