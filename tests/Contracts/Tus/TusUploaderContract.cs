using DeviceCloud.Client;
using DeviceCloud.Client.Tus;
using Xunit;

namespace DeviceCloud.Tests.Tus;

/// <summary>A source over generated content that records the positions it was opened at.</summary>
internal sealed class GeneratedSource(TusGeneratedData data) : IUploadSource
{
    public List<long> Opened { get; } = [];

    public Task<Stream> OpenAsync(long offset, CancellationToken ct)
    {
        Opened.Add(offset);
        return Task.FromResult<Stream>(data.OpenAt(offset));
    }
}

/// <summary>The contract of <see cref="TusServerContract"/> exercised with the uploader of DeviceCloud.Client (issue 0190).</summary>
public abstract class TusUploaderContract : IAsyncLifetime
{
    private const int Size = 300_000;
    private const int Chunk = 128 * 1024;

    protected DeviceCloudChannel Channel { get; private set; } = null!;

    /// <summary>Starts the server and returns a channel towards it.</summary>
    protected abstract Task<DeviceCloudChannel> StartAsync();

    /// <summary>Declares an upload of <paramref name="size"/> bytes that the server will accept.</summary>
    protected abstract Task<(TusUploadRequest Request, TusGeneratedData Data)> PrepareAsync(long size, long chunk);

    protected abstract Task StopAsync();

    public async Task InitializeAsync() => Channel = await StartAsync();

    public async Task DisposeAsync()
    {
        Channel?.Dispose();
        await StopAsync();
    }

    private Task<TusUploadOutcome> UploadAsync(TusUploadRequest request, IUploadSource source) =>
        new TusUploader(Channel).UploadAsync(request, source, new BandwidthLimiter(null), null, new CancellationTokenSource(60_000).Token);

    [Fact]
    public async Task Upload_in_several_chunks_is_confirmed()
    {
        var (request, data) = await PrepareAsync(Size, Chunk);
        var source = new GeneratedSource(data);

        var outcome = await UploadAsync(request, source);

        Assert.Equal(TusUploadResult.Created, outcome.Result);
        Assert.Equal([0L, Chunk, 2L * Chunk], source.Opened);
    }

    [Fact]
    public async Task Upload_resumes_at_the_offset_of_a_resource_that_already_has_content()
    {
        var (request, data) = await PrepareAsync(Size, Chunk);
        Uri? location = null;
        using var stop = new CancellationTokenSource();
        var first = new StoppingSource(data, stopAt: Chunk, stop);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new TusUploader(Channel).UploadAsync(
            request with { LocationCreated = (l, _) => { location = l; return Task.CompletedTask; } },
            first, new BandwidthLimiter(null), null, stop.Token));
        var source = new GeneratedSource(data);

        var outcome = await UploadAsync(request with { Location = location }, source);

        Assert.Equal(TusUploadResult.Created, outcome.Result);
        Assert.Equal([Chunk, 2L * Chunk], source.Opened);
    }

    private sealed class StoppingSource(TusGeneratedData data, long stopAt, CancellationTokenSource stop) : IUploadSource
    {
        public Task<Stream> OpenAsync(long offset, CancellationToken ct)
        {
            if (offset >= stopAt)
            {
                stop.Cancel();
                ct.ThrowIfCancellationRequested();
                stop.Token.ThrowIfCancellationRequested();
            }
            return Task.FromResult<Stream>(data.OpenAt(offset));
        }
    }
}
