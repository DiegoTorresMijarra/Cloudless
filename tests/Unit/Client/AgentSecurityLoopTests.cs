using System.Net;
using System.Net.Http.Headers;
using DeviceCloud.Client;
using DeviceCloud.Client.Tus;
using Xunit;
using static DeviceCloud.Unit.Tests.Client.ClientTestKit;

namespace DeviceCloud.Unit.Tests.Client;

/// <summary>Issue 0215: the wait loops of the upload and of the restoration do not spin against a defective server.</summary>
public sealed class AgentSecurityLoopTests
{
    private const int Seconds = 20;

    [Fact]
    public async Task An_upload_refused_for_ever_with_no_wait_asks_at_most_once_a_second()
    {
        var time = new ManualTimeProvider();
        var server = new FakeServer(_ => Refused("too_many_uploads"));
        using var channel = Channel(server, time);

        await AssertPacedAsync(server, time, ct => new TusUploader(channel).UploadAsync(
            Request(), new Source(), new BandwidthLimiter(null), null, ct));
    }

    [Fact]
    public async Task A_download_refused_for_ever_with_no_wait_asks_at_most_once_a_second()
    {
        var time = new ManualTimeProvider();
        var server = new FakeServer(_ => Refused("too_many_downloads"));
        using var channel = Channel(server, time);
        var download = new DeviceCloud.Agent.Pc.Core.Restore.RestoreDownload(
            new RestoreClient(channel), time, TimeSpan.Zero, () => { });

        await AssertPacedAsync(server, time, ct => download.RunAsync(Guid.NewGuid(), 1, new string('a', 64), new MemoryStream(), ct));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Created)] // A success with nothing usable in it.
    public async Task An_upload_against_a_broken_server_is_abandoned_after_a_few_requests(HttpStatusCode status)
    {
        var time = new ManualTimeProvider();
        var server = new FakeServer(_ => new HttpResponseMessage(status) { Content = new StringContent("<<< not json") });
        using var channel = Channel(server, time);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var upload = new TusUploader(channel).UploadAsync(Request(), new Source(), new BandwidthLimiter(null), null, limit.Token);
        while (!upload.IsCompleted && !limit.IsCancellationRequested)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5);
        }

        var failure = await Record.ExceptionAsync(() => upload);
        Assert.NotNull(failure);
        Assert.IsNotAssignableFrom<OperationCanceledException>(failure);
        Assert.InRange(server.Requests.Count, 1, 20);
    }

    private static async Task AssertPacedAsync(FakeServer server, ManualTimeProvider time, Func<CancellationToken, Task> work)
    {
        using var stop = new CancellationTokenSource();
        var running = work(stop.Token);
        for (var step = 0; step < Seconds * 4; step++)
        {
            time.Advance(TimeSpan.FromSeconds(0.25));
            await Task.Delay(5);
        }

        Assert.False(running.IsCompleted);
        // Still asking, so that the limit is not met by having stopped, and never more than once a second.
        Assert.InRange(server.Requests.Count, Seconds / 2, Seconds + 1);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    private static HttpResponseMessage Refused(string code)
    {
        var response = FakeServer.Problem(HttpStatusCode.TooManyRequests, code);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
        return response;
    }

    private static TusUploadRequest Request() => new(
        Guid.NewGuid().ToString(), Guid.NewGuid(), "/a.txt", "sha256:" + new string('a', 64), 3,
        new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), 1000, 4, null);

    private sealed class Source : IUploadSource
    {
        public Task<Stream> OpenAsync(long offset, CancellationToken ct) =>
            Task.FromResult<Stream>(new MemoryStream([1, 2, 3], (int)offset, 3 - (int)offset, false));
    }
}
