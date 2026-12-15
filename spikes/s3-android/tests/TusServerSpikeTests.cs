using System.Net;
using S3.TusSim;

namespace S3.Spike.Tests;

[CollectionDefinition("tus-server")]
public sealed class TusServerCollection : ICollectionFixture<ServerFixture>;

/// <summary>Scenarios of issue 0005, with the reduced set allowed by its «spike inconcluyente» scenario.</summary>
[Collection("tus-server")]
public sealed class TusServerSpikeTests(ServerFixture server)
{
    private static TestData SmallSet() => TestData.Create(bigMiB: 24, mediumCount: 5, mediumKiB: 1024, smallCount: 20);

    [Fact]
    public async Task Complete_upload_without_cuts_verifies_with_zero_differences()
    {
        await server.ResetAsync();
        using var data = SmallSet();
        var client = new TusSimClient(server.Http, new TusSimOptions(server.BaseUri, ChunkBytes: 4 * 1024 * 1024));

        var metrics = await client.UploadDirectoryAsync(data.Directory);

        Assert.Equal(data.FileCount, metrics.FilesCompleted);
        Assert.Equal(0, metrics.Resumptions);
        Assert.Equal(0, metrics.BytesRetransmitted);
        Assert.True(metrics.ThroughputMiBPerSecond > 0);
        var report = await server.VerifyAsync(data.Manifest);
        Assert.Equal(data.FileCount, report.Ok);
        Assert.Equal(0, report.Different);
        Assert.Equal(0, report.Missing);
        Assert.Equal(0, report.Extra);
    }

    [Fact]
    public async Task Upload_with_connection_cuts_resumes_with_head_and_patch_without_corruption()
    {
        await server.ResetAsync();
        using var data = SmallSet();
        var client = new TusSimClient(server.Http, new TusSimOptions(
            server.BaseUri, ChunkBytes: 4 * 1024 * 1024, CutEveryBytes: 3 * 1024 * 1024 + 12345, RetryDelay: TimeSpan.Zero));

        var metrics = await client.UploadDirectoryAsync(data.Directory);

        Assert.Equal(data.FileCount, metrics.FilesCompleted);
        Assert.True(metrics.Cuts >= 10, $"cuts={metrics.Cuts}");
        Assert.Equal(metrics.Cuts, metrics.Resumptions);
        Assert.Equal(metrics.BytesOnWire - data.TotalBytes, metrics.BytesRetransmitted);
        var report = await server.VerifyAsync(data.Manifest);
        Assert.Equal(data.FileCount, report.Ok);
        Assert.Equal(0, report.Different);
        Assert.Equal(0, report.Missing);
    }

    [Fact]
    public async Task Content_altered_during_upload_is_rejected_with_460_and_not_left_available()
    {
        await server.ResetAsync();
        using var data = TestData.Create(bigMiB: 2, mediumCount: 0, mediumKiB: 0, smallCount: 0);
        var client = new TusSimClient(server.Http, new TusSimOptions(
            server.BaseUri, ChunkBytes: 1024 * 1024, TamperAtOffset: 1500000));

        var metrics = await client.UploadDirectoryAsync(data.Directory);

        Assert.Equal(1, metrics.FilesRejected);
        Assert.Equal(0, metrics.FilesCompleted);
        var stats = await server.StatsAsync();
        Assert.Equal(1, stats.Rejected);
        Assert.Equal(0, stats.Completed);
        var report = await server.VerifyAsync(data.Manifest);
        Assert.Equal(0, report.Ok);
        Assert.Equal(1, report.Missing);
        Assert.Equal(0, report.Extra);
    }

    [Fact]
    public async Task Patch_with_wrong_offset_is_conflict()
    {
        await server.ResetAsync();
        var create = new HttpRequestMessage(HttpMethod.Post, "/files");
        create.Headers.Add("Tus-Resumable", "1.0.0");
        create.Headers.Add("Upload-Length", "10");
        var created = await server.Http.SendAsync(create);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var patch = new HttpRequestMessage(HttpMethod.Patch, created.Headers.Location) { Content = new ByteArrayContent(new byte[5]) };
        patch.Headers.Add("Tus-Resumable", "1.0.0");
        patch.Headers.Add("Upload-Offset", "3");
        patch.Content.Headers.ContentType = new("application/offset+octet-stream");

        var response = await server.Http.SendAsync(patch);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }
}
