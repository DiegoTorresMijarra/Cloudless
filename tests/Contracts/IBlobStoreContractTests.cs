using System.Collections.Concurrent;
using DeviceCloud.Contract.Tests.Support;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Contract.Tests;

/// <summary>
/// Contract suite of the <see cref="IBlobStore"/> port (ADR-0005, ADR-0017, issue 0001). Every adapter inherits it and passes it.
/// Decisions of question Q46: a missing Blob in OpenReadAsync is a <see cref="BlobNotFoundException"/>, DeleteAsync is idempotent
/// and ListAsync has no pagination in the port.
/// </summary>
public abstract class IBlobStoreContractTests : IAsyncLifetime
{
    private const long DefaultLargeBytes = 256L * 1024 * 1024;
    private const int ManyBlobs = 1_500; // above the 1,000 keys per page of S3
    private const long HeapLimitBytes = 64L * 1024 * 1024;

    /// <summary>Size of the "large Blob" test. Default 256 MiB; set DEVICECLOUD_CONTRACT_LARGE_BYTES (for example 4294967296) for multi-GB runs.</summary>
    protected static long LargeBlobBytes { get; } =
        long.TryParse(Environment.GetEnvironmentVariable("DEVICECLOUD_CONTRACT_LARGE_BYTES"), out var bytes) && bytes > 0 ? bytes : DefaultLargeBytes;

    /// <summary>A store over an empty, isolated space: no Blob from another test is visible in it.</summary>
    protected abstract Task<IBlobStore> CreateStoreAsync();

    protected IBlobStore Store { get; private set; } = null!;

    public async Task InitializeAsync() => Store = await CreateStoreAsync();

    public Task DisposeAsync() => Store is IDisposable d ? Task.Run(d.Dispose) : Task.CompletedTask;

    private static readonly CancellationToken Ct = CancellationToken.None;

    private static (BlobHash Hash, byte[] Content) Small(int seed, int size = 1000)
    {
        var content = new byte[size];
        new Random(seed).NextBytes(content);
        return (GeneratedContent.HashOf(content), content);
    }

    private async Task PutAsync(BlobHash hash, byte[] content) =>
        await Store.PutAsync(hash, new MemoryStream(content), content.Length, Ct);

    private async Task<byte[]> ReadAllAsync(BlobHash hash, ByteRange? range = null)
    {
        await using var stream = await Store.OpenReadAsync(hash, range, Ct);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, Ct);
        return buffer.ToArray();
    }

    private async Task<List<BlobHash>> ListAllAsync()
    {
        var all = new List<BlobHash>();
        await foreach (var hash in Store.ListAsync(Ct))
            all.Add(hash);
        return all;
    }

    [Fact]
    public async Task Exists_is_false_for_a_blob_that_was_never_stored_and_true_after_put()
    {
        var (hash, content) = Small(1);

        Assert.False(await Store.ExistsAsync(hash, Ct));
        await PutAsync(hash, content);
        Assert.True(await Store.ExistsAsync(hash, Ct));
    }

    [Fact]
    public async Task Put_then_read_returns_the_exact_content()
    {
        var (hash, content) = Small(2, 300_000);

        await PutAsync(hash, content);

        Assert.Equal(content, await ReadAllAsync(hash));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(100, 250)]
    [InlineData(999, 1)]
    public async Task Range_read_returns_exactly_the_requested_bytes(long offset, long length)
    {
        var (hash, content) = Small(3, 1000);
        await PutAsync(hash, content);

        var bytes = await ReadAllAsync(hash, new ByteRange(offset, length));

        Assert.Equal(content.AsSpan((int)offset, (int)length).ToArray(), bytes);
    }

    [Fact]
    public async Task Range_read_that_goes_past_the_end_is_clamped_to_the_end()
    {
        var (hash, content) = Small(4, 1000);
        await PutAsync(hash, content);

        var bytes = await ReadAllAsync(hash, new ByteRange(900, 5000));

        Assert.Equal(content.AsSpan(900).ToArray(), bytes);
    }

    [Fact]
    public async Task Put_of_the_same_hash_twice_is_idempotent()
    {
        var (hash, content) = Small(5);

        await PutAsync(hash, content);
        await PutAsync(hash, content);

        Assert.Equal(content, await ReadAllAsync(hash));
        Assert.Equal([hash], await ListAllAsync());
    }

    [Fact]
    public async Task Delete_of_a_blob_that_does_not_exist_does_not_fail()
    {
        var (hash, _) = Small(6);

        await Store.DeleteAsync(hash, Ct);

        Assert.False(await Store.ExistsAsync(hash, Ct));
    }

    [Fact]
    public async Task Delete_removes_an_existing_blob_and_a_second_delete_is_a_no_op()
    {
        var (hash, content) = Small(7);
        await PutAsync(hash, content);

        await Store.DeleteAsync(hash, Ct);
        await Store.DeleteAsync(hash, Ct);

        Assert.False(await Store.ExistsAsync(hash, Ct));
        Assert.Empty(await ListAllAsync());
    }

    [Fact]
    public async Task Open_read_of_a_missing_blob_throws_BlobNotFoundException()
    {
        var (hash, _) = Small(8);

        // The single shared assertion of "Blob not found" (P1): every adapter produces this exception, with and without a range.
        var whole = await Assert.ThrowsAsync<BlobNotFoundException>(() => Store.OpenReadAsync(hash, null, Ct));
        var ranged = await Assert.ThrowsAsync<BlobNotFoundException>(() => Store.OpenReadAsync(hash, new ByteRange(0, 10), Ct));

        Assert.Equal(hash, whole.Hash);
        Assert.Equal(hash, ranged.Hash);
    }

    [Fact]
    public async Task Open_read_after_delete_throws_BlobNotFoundException()
    {
        var (hash, content) = Small(9);
        await PutAsync(hash, content);
        await Store.DeleteAsync(hash, Ct);

        await Assert.ThrowsAsync<BlobNotFoundException>(() => Store.OpenReadAsync(hash, null, Ct));
    }

    [Fact]
    public async Task List_of_an_empty_store_is_empty()
    {
        Assert.Empty(await ListAllAsync());
    }

    [Fact]
    public async Task List_returns_every_blob_exactly_once_beyond_the_native_page_size_of_the_engine()
    {
        var expected = new ConcurrentBag<BlobHash>();
        await Parallel.ForEachAsync(Enumerable.Range(0, ManyBlobs), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (i, _) =>
        {
            var (hash, content) = Small(10_000 + i, 64);
            await PutAsync(hash, content);
            expected.Add(hash);
        });

        var listed = await ListAllAsync();

        Assert.Equal(ManyBlobs, listed.Count);
        Assert.Equal(ManyBlobs, listed.Distinct().Count());
        Assert.Equal(expected.OrderBy(h => h.Value), listed.OrderBy(h => h.Value));
    }

    [Fact]
    public async Task Blob_of_zero_bytes_can_be_stored_and_read()
    {
        var hash = GeneratedContent.HashOf([]);

        await PutAsync(hash, []);

        Assert.True(await Store.ExistsAsync(hash, Ct));
        Assert.Empty(await ReadAllAsync(hash));
        Assert.Equal([hash], await ListAllAsync());
    }

    [Fact]
    public async Task Range_that_starts_at_the_end_of_the_blob_is_empty()
    {
        var (hash, content) = Small(11, 1000);
        await PutAsync(hash, content);

        Assert.Empty(await ReadAllAsync(hash, new ByteRange(1000, 10)));
    }

    [Fact]
    public async Task Range_that_starts_after_the_end_of_the_blob_is_empty()
    {
        var (hash, content) = Small(12, 1000);
        await PutAsync(hash, content);

        Assert.Empty(await ReadAllAsync(hash, new ByteRange(5000, 10)));
        Assert.Empty(await ReadAllAsync(hash, new ByteRange(long.MaxValue, long.MaxValue)));
    }

    [Fact]
    public async Task Range_over_a_blob_of_zero_bytes_is_empty()
    {
        var hash = GeneratedContent.HashOf([]);
        await PutAsync(hash, []);

        Assert.Empty(await ReadAllAsync(hash, new ByteRange(0, 10)));
        Assert.Empty(await ReadAllAsync(hash, new ByteRange(7, long.MaxValue)));
    }

    [Fact]
    public async Task Range_with_the_maximum_length_reads_from_the_offset_to_the_end()
    {
        var (hash, content) = Small(13, 1000);
        await PutAsync(hash, content);

        Assert.Equal(content.AsSpan(100).ToArray(), await ReadAllAsync(hash, new ByteRange(100, long.MaxValue)));
        Assert.Equal(content, await ReadAllAsync(hash, new ByteRange(0, long.MaxValue)));
    }

    [Theory]
    [InlineData(500, 1000)]
    [InlineData(20L * 1024 * 1024 - 1000, 20L * 1024 * 1024)] // above the single-request limit of S3 (multipart)
    public async Task Put_with_a_stream_shorter_than_the_declared_size_fails_and_stores_nothing(long actual, long declared)
    {
        var content = new GeneratedContent(actual, seed: 77);
        var hash = content.Hash;

        await using (var source = content.Open())
            await Assert.ThrowsAnyAsync<Exception>(() => Store.PutAsync(hash, source, declared, Ct));

        Assert.False(await Store.ExistsAsync(hash, Ct));
        Assert.Empty(await ListAllAsync());
    }

    [Fact]
    public async Task Large_blob_is_stored_and_read_in_streaming_without_corruption()
    {
        var content = new GeneratedContent(LargeBlobBytes, seed: 42);
        var hash = content.Hash;

        // Memory bound (streaming): the managed heap must not grow by 64 MiB or more while the Blob is written, nor while it is read.
        GC.Collect();
        long putGrowth;
        using (var putSampler = new HeapSampler())
        {
            await using var source = content.Open();
            await Store.PutAsync(hash, source, content.Size, Ct);
            putGrowth = putSampler.Stop();
        }

        Assert.True(await Store.ExistsAsync(hash, Ct));
        long readGrowth;
        using (var readSampler = new HeapSampler())
        {
            await using var stored = await Store.OpenReadAsync(hash, null, Ct);
            var (readHash, length) = await GeneratedContent.HashAsync(stored, Ct);
            Assert.Equal(content.Size, length);
            Assert.Equal(hash, readHash);
            readGrowth = readSampler.Stop();
        }

        Assert.True(putGrowth < HeapLimitBytes, $"The managed heap grew {putGrowth / (1024 * 1024)} MiB during Put (limit {HeapLimitBytes / (1024 * 1024)} MiB).");
        Assert.True(readGrowth < HeapLimitBytes, $"The managed heap grew {readGrowth / (1024 * 1024)} MiB during the read (limit {HeapLimitBytes / (1024 * 1024)} MiB).");

        // Ranges that cross a part boundary (16 MiB) of the multipart upload, checked by content and not only by length.
        const long part = 16L * 1024 * 1024;
        const long rangeLength = 1_000_000;
        var k = Math.Max(1, content.Size / 2 / part);
        var offset = Math.Min(k * part - 500_000, Math.Max(0, content.Size - rangeLength));
        await using (var ranged = await Store.OpenReadAsync(hash, new ByteRange(offset, rangeLength), Ct))
        {
            var (rangedHash, rangedLength) = await GeneratedContent.HashAsync(ranged, Ct);
            var expected = await content.HashRangeAsync(offset, rangeLength, Ct);
            Assert.Equal(expected.Length, rangedLength);
            Assert.Equal(expected.Hash, rangedHash);
        }

        // The tail, with a length that overflows if added to the offset.
        var tail = Math.Max(0, content.Size - 700_000);
        await using (var tailStream = await Store.OpenReadAsync(hash, new ByteRange(tail, long.MaxValue), Ct))
        {
            var (tailHash, tailLength) = await GeneratedContent.HashAsync(tailStream, Ct);
            var expected = await content.HashRangeAsync(tail, long.MaxValue, Ct);
            Assert.Equal(expected.Length, tailLength);
            Assert.Equal(expected.Hash, tailHash);
        }
    }
}
