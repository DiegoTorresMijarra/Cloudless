using System.Net;
using System.Text;
using DeviceCloud.Client;
using DeviceCloud.Client.Tus;
using Xunit;

namespace DeviceCloud.Unit.Tests.Client;

/// <summary>Issue 0190: metadata, chunks, limiter and the cancellation of a PATCH without progress.</summary>
public class TusUploaderTests
{
    private const string Id = "abcdefghijklmnopqrstuv";

    private sealed class BytesSource(byte[] data) : IUploadSource
    {
        public Task<Stream> OpenAsync(long offset, CancellationToken ct) =>
            Task.FromResult<Stream>(new MemoryStream(data, (int)offset, data.Length - (int)offset, false));
    }

    private static TusUploadRequest Request(long size, long maxPatch = 1000, long chunkMax = 4, Uri? location = null) =>
        new(Id, Guid.Parse("11111111-2222-3333-4444-555555555555"), "/Fotos/año 1.jpg", "sha256:" + new string('a', 64), size,
            new DateTimeOffset(2026, 11, 30, 13, 5, 6, 7, TimeSpan.FromHours(1)), maxPatch, chunkMax, location);

    /// <summary>A minimal tus server over one resource.</summary>
    private sealed class Tus(long size)
    {
        public long Offset;

        public HttpResponseMessage Respond(SentRequest r)
        {
            if (r.Method == HttpMethod.Post && r.Uri.AbsolutePath == "/uploads")
            {
                var created = new HttpResponseMessage(HttpStatusCode.Created);
                created.Headers.Location = new Uri("/uploads/res1", UriKind.Relative);
                return created;
            }
            var response = new HttpResponseMessage(r.Method == HttpMethod.Head ? HttpStatusCode.OK : HttpStatusCode.NoContent);
            if (r.Method == HttpMethod.Patch) Offset += long.Parse(r.Header("Content-Length")!);
            response.Headers.Add("Upload-Offset", Offset.ToString());
            if (r.Method == HttpMethod.Patch && Offset == size) response.Headers.Add("DeviceCloud-Upload-Result", "created");
            return response;
        }
    }

    private static Task<TusUploadOutcome> UploadAsync(DeviceCloudChannel channel, TusUploadRequest request, IUploadSource source,
        CancellationToken ct = default) =>
        new TusUploader(channel).UploadAsync(request, source, new BandwidthLimiter(null), null, ct);

    [Fact]
    public async Task Creation_sends_the_metadata_of_adr_0012_and_the_upload_id_in_base64()
    {
        var tus = new Tus(3);
        var server = new FakeServer(tus.Respond);
        using var channel = ClientTestKit.Channel(server);

        await UploadAsync(channel, Request(3), new BytesSource([1, 2, 3]));

        var post = server.Requests.FirstOrDefault(r => r.Method == HttpMethod.Post);
        Assert.NotNull(post);
        Assert.Equal("1.0.0", post.Header("Tus-Resumable"));
        Assert.Equal("3", post.Header("Upload-Length"));
        var metadata = post.Header("Upload-Metadata")!.Split(',').Select(p => p.Split(' '))
            .ToDictionary(p => p[0], p => Encoding.UTF8.GetString(Convert.FromBase64String(p[1])));
        Assert.Equal(new Dictionary<string, string>
        {
            ["uploadId"] = Id,
            ["runId"] = "11111111-2222-3333-4444-555555555555",
            ["nodePath"] = "/Fotos/año 1.jpg",
            ["sha256"] = "sha256:" + new string('a', 64),
            ["size"] = "3",
            ["mtime"] = "2026-11-30T12:05:06.007Z",
        }, metadata);
        Assert.DoesNotContain("\n", post.Header("Upload-Metadata"));
    }

    [Theory]
    [InlineData(1000, 4, new[] { "0:4", "4:4", "8:2" })]
    [InlineData(5, 4096, new[] { "0:5", "5:5" })]
    public async Task Chunks_are_the_minimum_of_the_server_limit_and_the_agent_limit(long maxPatch, long chunkMax, string[] expected)
    {
        var tus = new Tus(10);
        var server = new FakeServer(tus.Respond);
        using var channel = ClientTestKit.Channel(server);

        var outcome = await UploadAsync(channel, Request(10, maxPatch, chunkMax), new BytesSource("0123456789"u8.ToArray()));

        var patches = server.Requests.Where(r => r.Method == HttpMethod.Patch).ToList();
        Assert.Equal(expected, patches.Select(p => $"{p.Header("Upload-Offset")}:{p.Body.Length}"));
        Assert.Equal("0123456789", string.Concat(patches.Select(p => p.Body)));
        Assert.All(patches, p => Assert.Equal("application/offset+octet-stream", p.Header("Content-Type")));
        Assert.Equal(TusUploadResult.Created, outcome.Result);
    }

    [Fact]
    public async Task Five_mebibytes_at_one_mebibyte_per_second_take_at_least_four_seconds()
    {
        var time = new ManualTimeProvider();
        var limiter = new BandwidthLimiter(1 << 20, time);
        var started = time.GetUtcNow();
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            var sending = SendAsync();
            for (var i = 0; i < 100 && !sending.IsCompleted; i++) time.Advance(TimeSpan.FromMilliseconds(100));
            Assert.True(sending.IsCompleted);
            var took = await sending;
            Assert.InRange(took, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4.2));
        }
        finally { SynchronizationContext.SetSynchronizationContext(context); }

        async Task<TimeSpan> SendAsync()
        {
            for (var sent = 0; sent < 5 << 20; sent += 64 * 1024)
                await limiter.WaitAsync(64 * 1024, default);
            return time.GetUtcNow() - started;
        }
    }

    [Fact]
    public async Task A_patch_without_progress_for_60_seconds_is_cancelled_and_resumed()
    {
        var time = new ManualTimeProvider();
        var tus = new Tus(6);
        var stuck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = false;
        var server = new FakeServer(async (r, ct) =>
        {
            if (r.Method != HttpMethod.Patch || stuck.Task.IsCompleted) return tus.Respond(r);
            stuck.SetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { cancelled = true; throw; }
            return null!;
        });
        using var channel = ClientTestKit.Channel(server, time);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var upload = UploadAsync(channel, Request(6), new BytesSource([1, 2, 3, 4, 5, 6]), limit.Token);
        await Task.WhenAny(stuck.Task, upload);
        Assert.True(stuck.Task.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.False(cancelled);
        time.Advance(TimeSpan.FromSeconds(1));
        // Slow virtual steps: a fast pump would also expire the watchdog of the resumed requests.
        while (!upload.IsCompleted) { time.Advance(TimeSpan.FromMilliseconds(100)); await Task.Delay(10); }

        Assert.Equal(TusUploadResult.Created, (await upload).Result);
        Assert.True(cancelled);
        Assert.Equal(["POST", "PATCH", "HEAD", "PATCH", "PATCH"], server.Requests.Select(r => r.Method.Method));
    }

    [Fact]
    public async Task A_location_on_another_server_is_not_followed_and_receives_no_token()
    {
        var server = new FakeServer(r =>
        {
            var conflict = FakeServer.Problem(HttpStatusCode.Conflict, "upload_in_progress");
            conflict.Headers.Location = new Uri("https://evil.example.org/uploads/res1");
            return conflict;
        });
        using var channel = ClientTestKit.Channel(server);

        await Assert.ThrowsAsync<InvalidDataException>(() => UploadAsync(channel, Request(3), new BytesSource([1, 2, 3])));

        Assert.All(server.Requests, r => Assert.Equal(ClientTestKit.Primary.Host, r.Uri.Host));
    }

    [Fact]
    public async Task A_complete_upload_without_a_result_header_is_only_reported_as_the_server_status_says()
    {
        var tus = new Tus(3);
        var server = new FakeServer(r =>
        {
            if (r.Method == HttpMethod.Get)
                return FakeServer.Json(HttpStatusCode.OK, $$"""{"uploadId":"{{Id}}","state":"hash_mismatch","offset":3,"size":3}""");
            var response = tus.Respond(r);
            response.Headers.Remove("DeviceCloud-Upload-Result");
            return response;
        });
        using var channel = ClientTestKit.Channel(server);

        var outcome = await UploadAsync(channel, Request(3), new BytesSource([1, 2, 3]));

        Assert.Equal(TusUploadResult.HashMismatch, outcome.Result);
        Assert.Equal("/api/uploads/" + Id, server.Requests[^1].Uri.AbsolutePath);
    }

    private sealed class BrokenSource : IUploadSource
    {
        public int Opened;

        public Task<Stream> OpenAsync(long offset, CancellationToken ct)
        {
            Opened++;
            throw new FileNotFoundException("gone");
        }
    }

    [Fact]
    public async Task A_failure_of_the_source_reaches_the_caller_and_is_not_retried()
    {
        var server = new FakeServer(new Tus(3).Respond);
        using var channel = ClientTestKit.Channel(server);
        var source = new BrokenSource();

        // A retry would wait on the manual clock: the token turns that into a failure instead of a hang.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await Assert.ThrowsAsync<FileNotFoundException>(() => UploadAsync(channel, Request(3), source, limit.Token));

        Assert.Equal(1, source.Opened);
    }
}
