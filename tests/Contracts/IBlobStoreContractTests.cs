using System.Collections.Concurrent;
using DeviceCloud.Contract.Tests.Support;
using DeviceCloud.Storage.Application;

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
    public async Task Large_blob_is_stored_and_read_in_streaming_without_corruption()
    {
        var content = new GeneratedContent(LargeBlobBytes, seed: 42);
        var hash = content.Hash;

        await using (var source = content.Open())
            await Store.PutAsync(hash, source, content.Size, Ct);

        Assert.True(await Store.ExistsAsync(hash, Ct));
        await using var stored = await Store.OpenReadAsync(hash, null, Ct);
        var (readHash, length) = await GeneratedContent.HashAsync(stored, Ct);
        Assert.Equal(content.Size, length);
        Assert.Equal(hash, readHash);

        // A range in the middle of the large Blob (crossing the multipart boundary of S3 engines).
        var offset = content.Size / 2 + 12_345;
        await using var ranged = await Store.OpenReadAsync(hash, new ByteRange(offset, 1_000_000), Ct);
        var (_, rangedLength) = await GeneratedContent.HashAsync(ranged, Ct);
        Assert.Equal(1_000_000, rangedLength);
    }
}
