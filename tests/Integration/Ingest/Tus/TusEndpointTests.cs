using System.Net;
using System.Text.Json;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Tests.Tus;
using Xunit;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>Issue 0115 (ingest.md 6.2, 6.3, 7.1), integration layer (ADR-0017): the tus endpoint over PostgreSQL, the disk staging and real Sessions.</summary>
public sealed class TusEndpointTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const long MiB = 1024 * 1024;
    private const long GiB = 1024 * MiB;

    private static Uri Absolute(TusTestClient client, HttpResponseMessage response) => new(client.Http.BaseAddress!, response.Headers.Location!);

    [Fact]
    public async Task A_100_MiB_upload_resumes_after_the_connection_is_cut_and_ends_Committed()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var size = 100 * MiB;
        var (location, upload) = await w.CreateAsync(client, w.Movil, size);
        Assert.Equal("Receiving", await w.StateAsync(upload.UploadId));

        using (var first = await client.PatchAsync(location, 0, new TusLimitedStream(upload.Data.OpenAt(0), 64 * MiB), 64 * MiB))
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        await w.Gate.Left.WaitAsync(TimeSpan.FromSeconds(30));
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var cut = await client.PatchAsync(location, 64 * MiB, new TusCutStream(upload.Data.OpenAt(64 * MiB), 20 * MiB), 36 * MiB);
        });
        await w.Gate.Left.WaitAsync(TimeSpan.FromSeconds(30)); // the handler that saw the cut is over

        var offset = await client.OffsetAsync(location);
        Assert.True(offset >= 64 * MiB && offset < size, $"The offset after the cut was {offset}.");

        var final = await client.UploadAsync(location, size, 64 * MiB, upload.Data.OpenAt);

        Assert.Equal(size, final);
        Assert.Equal("Committed", await w.StateAsync(upload.UploadId));
        Assert.Equal(size, await w.OffsetOfAsync(upload.UploadId));
        Assert.Empty(Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_metadata_that_does_not_match_the_grant_is_400_and_audited()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 1000);
        var metadata = TusWorld.Metadata(upload);
        metadata["sha256"] = "sha256:" + new string('b', 64);

        using var response = await client.CreateAsync("/uploads", 1000, metadata);

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.BadRequest, "upload_metadata_mismatch");
        var audit = await w.AuditAsync();
        var entry = Assert.Single(audit, a => a.Action == "ingest.upload.metadata_mismatch");
        Assert.Contains("sha256", entry.Details);
        Assert.Equal("Ready", await w.StateAsync(upload.UploadId));
    }

    [Fact]
    public async Task A_missing_mtime_is_400_upload_metadata_missing()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 1000);
        var metadata = TusWorld.Metadata(upload);
        metadata.Remove("mtime");

        using var response = await client.CreateAsync("/uploads", 1000, metadata);

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.BadRequest, "upload_metadata_missing");
    }

    [Fact]
    public async Task An_upload_that_is_still_Waiting_is_409_upload_not_ready()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 1000, ready: false);

        using var response = await client.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.Conflict, "upload_not_ready");
        Assert.Equal("Waiting", await w.StateAsync(upload.UploadId));
    }

    [Fact]
    public async Task A_second_creation_is_409_upload_in_progress_with_the_Location_of_the_live_resource()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 1000);
        using var first = await client.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        using var second = await client.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("upload_in_progress", (await IdentityHttp.JsonAsync(second)).GetProperty("code").GetString());
        Assert.Equal(Absolute(client, first), Absolute(client, second));
    }

    // ---- an expired resource that the sweep has not reached yet (ingest.md 6.2, I17) ---------------------------------

    private static Task ExpireAsync(TusWorld w, string uploadId) =>
        w.ScalarAsync($"UPDATE ingest.uploads SET \"LastActivityAt\" = now() - interval '25 hours' WHERE \"Id\" = '{uploadId}'");

    private static string[] StagingFiles(TusWorld w) => Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories);

    [Fact]
    public async Task Creating_over_an_expired_resource_that_was_not_swept_starts_a_new_one_and_drops_the_old_staging()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var (old, upload) = await w.CreateAsync(client, w.Movil, 1000);
        using (var patch = await client.PatchAsync(old, 0, upload.Data.OpenAt(0).Limit(100), 100)) Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        var oldFile = Assert.Single(StagingFiles(w));
        await ExpireAsync(w, upload.UploadId);
        using (var head = await client.HeadAsync(old)) Assert.Equal(HttpStatusCode.NotFound, head.StatusCode);

        using var response = await client.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = Absolute(client, response);
        Assert.NotEqual(Absolute(client, response), new Uri(client.Http.BaseAddress!, old));
        Assert.Equal("Receiving", await w.StateAsync(upload.UploadId));
        Assert.Equal(0, await client.OffsetAsync(created));
        Assert.NotEqual(oldFile, Assert.Single(StagingFiles(w)));
        using (var head = await client.HeadAsync(old)) Assert.Equal(HttpStatusCode.NotFound, head.StatusCode);
    }

    [Fact]
    public async Task An_expired_resource_is_released_even_when_the_new_creation_is_refused()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var (_, upload) = await w.CreateAsync(client, w.Movil, 1000);
        await ExpireAsync(w, upload.UploadId);
        var metadata = TusWorld.Metadata(upload);
        metadata["sha256"] = "sha256:" + new string('b', 64);

        using var response = await client.CreateAsync("/uploads", 1000, metadata);

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.BadRequest, "upload_metadata_mismatch");
        Assert.Equal("Ready", await w.StateAsync(upload.UploadId));
        Assert.Empty(StagingFiles(w));
    }

    /// <summary>I6: the PATCH touches LastActivityAt under the row lock; a creation that waits for that lock sees the fresh value.</summary>
    [Fact]
    public async Task A_creation_that_waits_for_the_row_while_the_resource_is_renewed_is_still_409()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var (_, upload) = await w.CreateAsync(client, w.Movil, 1000);
        await ExpireAsync(w, upload.UploadId);
        await using var connection = new Npgsql.NpgsqlConnection(w.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var renew = new Npgsql.NpgsqlCommand($"UPDATE ingest.uploads SET \"LastActivityAt\" = now() WHERE \"Id\" = '{upload.UploadId}'", connection, transaction))
            await renew.ExecuteNonQueryAsync();

        var creating = client.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));
        await w.WaitForBlockedBackendAsync();
        await transaction.CommitAsync();
        using var response = await creating;

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.Conflict, "upload_in_progress");
        Assert.Single(StagingFiles(w));
    }

    [Fact]
    public async Task The_fifth_simultaneous_PATCH_of_a_Device_is_429_too_many_uploads_with_Retry_After()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var resources = new List<Uri>();
        for (var i = 0; i < 5; i++) resources.Add((await w.CreateAsync(client, w.Movil, 1000)).Location);
        var release = new TaskCompletionSource();
        var blocked = resources.Take(4).Select(r => client.PatchAsync(r, 0, new GatedStream(10, release.Task), 10)).ToList();
        for (var i = 0; i < 4; i++) Assert.True(await w.Gate.Entered.WaitAsync(TimeSpan.FromSeconds(30)));

        using var fifth = await client.PatchAsync(resources[4], 0, new MemoryStream(new byte[10]), 10);

        await TusWorld.AssertProblemAsync(fifth, HttpStatusCode.TooManyRequests, "too_many_uploads");
        Assert.Equal("1", fifth.Headers.GetValues("Retry-After").Single());
        release.SetResult();
        foreach (var task in blocked)
        {
            using var done = await task;
            Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);
        }
    }

    [Fact]
    public async Task A_65_MiB_PATCH_is_413_patch_too_large_and_writes_nothing()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var (location, upload) = await w.CreateAsync(client, w.Movil, 200 * MiB);

        using var response = await client.PatchAsync(location, 0, upload.Data.OpenAt(0), 65 * MiB);

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.RequestEntityTooLarge, "patch_too_large");
        Assert.Equal(0, await client.OffsetAsync(location));
    }

    [Fact]
    public async Task A_PATCH_that_exceeds_the_limit_without_Content_Length_is_cut_off_and_the_bytes_before_the_cut_are_kept()
    {
        await using var w = await TusWorld.StartAsync(fixture, new() { ["Ingest:MaxPatchBytes"] = MiB.ToString() });
        var client = w.Client(w.MovilToken);
        var (location, upload) = await w.CreateAsync(client, w.Movil, 5 * MiB);

        using var response = await client.PatchAsync(location, 0, new TusLimitedStream(upload.Data.OpenAt(0), 2 * MiB));

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.RequestEntityTooLarge, "patch_too_large");
        Assert.Equal(MiB, await client.OffsetAsync(location));
        Assert.Equal(MiB, await w.OffsetOfAsync(upload.UploadId));
    }

    [Fact]
    public async Task With_the_staging_volume_nearly_full_a_creation_is_503_staging_full_with_Retry_After()
    {
        await using var w = await TusWorld.StartAsync(fixture, freeBytes: 4 * GiB);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 1000);

        using var response = await client.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "staging_full");
        Assert.True(response.Headers.TryGetValues("Retry-After", out var retry) && int.Parse(retry.Single()) > 0);
        Assert.Equal("Ready", await w.StateAsync(upload.UploadId));
    }

    [Fact]
    public async Task The_uploadId_of_another_Device_is_404_upload_not_found_and_audited()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var pc = w.Client(w.PcToken);
        var upload = await w.RegisterAsync(w.Movil, 1000);

        using var response = await pc.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.NotFound, "upload_not_found");
        Assert.Single(await w.AuditAsync(), a => a.Action == "ingest.access.denied");
        Assert.Equal("Ready", await w.StateAsync(upload.UploadId));
    }

    [Fact]
    public async Task A_Pwa_Session_on_POST_uploads_of_a_backup_is_404_upload_not_found_and_audited()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var pwa = w.Client(w.LuciaPwa, protocol: null);
        var upload = await w.RegisterAsync(w.Movil, 1000);

        using var response = await pwa.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.NotFound, "upload_not_found");
        var entry = Assert.Single(await w.AuditAsync(), a => a.Action == "ingest.access.denied");
        Assert.Contains("upload_not_owned", entry.Details);
    }

    [Fact]
    public async Task OPTIONS_is_anonymous_and_does_not_advertise_concatenation_or_checksum()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var anonymous = new TusTestClient(w.Host.SecureClient());

        using var response = await anonymous.OptionsAsync("/uploads");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var extensions = string.Join(',', response.Headers.GetValues("Tus-Extension")).Split(',', StringSplitOptions.TrimEntries);
        Assert.Contains("creation-with-upload", extensions);
        Assert.DoesNotContain("concatenation", extensions);
        Assert.DoesNotContain("checksum", extensions);
        Assert.Equal((10 * GiB).ToString(), response.Headers.GetValues("Tus-Max-Size").Single());
    }

    [Fact]
    public async Task A_Device_without_the_protocol_header_gets_426()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken, protocol: null);
        var upload = await w.RegisterAsync(w.Movil, 1000);

        using var response = await client.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));

        Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
    }

    [Fact]
    public async Task A_Size_longer_than_the_maximum_file_is_413_file_too_large_and_an_Upload_Length_that_differs_is_400()
    {
        await using var w = await TusWorld.StartAsync(fixture, new() { ["Ingest:MaxFileBytes"] = MiB.ToString(), ["Ingest:MaxPatchBytes"] = MiB.ToString() });
        var client = w.Client(w.MovilToken);
        var big = await w.RegisterAsync(w.Movil, 2 * MiB);
        var small = await w.RegisterAsync(w.Movil, 1000);

        using var tooBig = await client.CreateAsync("/uploads", 2 * MiB, TusWorld.Metadata(big));
        using var differs = await client.CreateAsync("/uploads", 999, TusWorld.Metadata(small));

        await TusWorld.AssertProblemAsync(tooBig, HttpStatusCode.RequestEntityTooLarge, "file_too_large");
        await TusWorld.AssertProblemAsync(differs, HttpStatusCode.BadRequest, "upload_length_mismatch");
        Assert.Equal("Ready", await w.StateAsync(small.UploadId));
    }

    [Fact]
    public async Task Beyond_the_open_uploads_of_a_Device_a_creation_is_429_too_many_open_uploads()
    {
        await using var w = await TusWorld.StartAsync(fixture, new() { ["Ingest:MaxOpenUploadsPerDevice"] = "1" });
        var client = w.Client(w.MovilToken);
        await w.CreateAsync(client, w.Movil, 1000);
        var second = await w.RegisterAsync(w.Movil, 1000);

        using var response = await client.CreateAsync("/uploads", 1000, TusWorld.Metadata(second));

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.TooManyRequests, "too_many_open_uploads");
        Assert.Equal("Ready", await w.StateAsync(second.UploadId));
    }

    [Fact]
    public async Task Two_concurrent_2_GiB_creations_with_3_GiB_of_margin_admit_one_and_refuse_the_other()
    {
        // N11. The first creation holds the admission lock (hook "admission") until the second waits on it in PostgreSQL.
        await using var w = await TusWorld.StartAsync(fixture, freeBytes: 5 * GiB + 3 * GiB);
        var client = w.Client(w.MovilToken);
        var a = await w.RegisterAsync(w.Movil, 2 * GiB, name: "big-a");
        var b = await w.RegisterAsync(w.Movil, 2 * GiB, name: "big-b");
        var inside = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var first = 0;
        w.Hook.OnLock = async (point, _, _) =>
        {
            if (point != "admission" || Interlocked.Exchange(ref first, 1) != 0) return;
            inside.SetResult();
            await release.Task;
        };

        var creationA = client.CreateAsync("/uploads", 2 * GiB, TusWorld.Metadata(a));
        await inside.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var creationB = client.CreateAsync("/uploads", 2 * GiB, TusWorld.Metadata(b));
        await w.WaitForBlockedBackendAsync();
        release.SetResult();

        using var responseA = await creationA;
        using var responseB = await creationB;

        Assert.Equal(HttpStatusCode.Created, responseA.StatusCode);
        await TusWorld.AssertProblemAsync(responseB, HttpStatusCode.ServiceUnavailable, "staging_full");
        Assert.Equal("Receiving", await w.StateAsync(a.UploadId));
        Assert.Equal("Ready", await w.StateAsync(b.UploadId));
    }

    [Fact]
    public async Task Termination_returns_the_upload_to_Ready_deletes_the_staging_and_allows_a_new_creation()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var (location, upload) = await w.CreateAsync(client, w.Movil, 1000);
        using (var patch = await client.PatchAsync(location, 0, upload.Data.OpenAt(0).Limit(100), 100))
            Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);

        using var delete = await client.DeleteAsync(location);

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal("Ready", await w.StateAsync(upload.UploadId));
        Assert.Empty(Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories));
        using var again = await client.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
    }

    [Fact]
    public async Task A_zero_byte_file_and_a_creation_with_upload_that_completes_the_file_end_Committed()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var empty = await w.RegisterAsync(w.Movil, 0);
        var small = await w.RegisterAsync(w.Movil, 5000);

        using var zero = await client.CreateAsync("/uploads", 0, TusWorld.Metadata(empty));
        using var complete = await client.CreateAsync("/uploads", 5000, TusWorld.Metadata(small), small.Data.OpenAt(0), 5000);

        Assert.Equal(HttpStatusCode.Created, zero.StatusCode);
        Assert.Equal("Committed", await w.StateAsync(empty.UploadId));
        Assert.Equal(HttpStatusCode.Created, complete.StatusCode);
        Assert.Equal("Committed", await w.StateAsync(small.UploadId));
        Assert.Equal(5000, await w.OffsetOfAsync(small.UploadId));
    }

    private sealed class GatedStream(int count, Task gate) : Stream
    {
        private int remaining = count;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await gate.WaitAsync(cancellationToken);
            var n = Math.Min(buffer.Length, remaining);
            buffer.Span[..n].Clear();
            remaining -= n;
            return n;
        }
    }
}

internal static class TusStreamExtensions
{
    public static Stream Limit(this Stream source, long count) => new TusLimitedStream(source, count);
}

/// <summary>The contract of tus (0115) against the Device Cloud endpoint, with the same suite as the tusdotnet reference.</summary>
public sealed class DeviceCloudTusServerContractTests(IdentityDatabaseFixture fixture) : DeviceCloud.Contract.Tests.Tus.TusServerContract, IClassFixture<IdentityDatabaseFixture>
{
    private TusWorld? _world;

    protected override string CollectionPath => "/uploads";

    protected override async Task<TusTestClient> StartAsync()
    {
        _world = await TusWorld.StartAsync(fixture);
        return _world.Client(_world.MovilToken);
    }

    protected override async Task<(Uri Location, TusGeneratedData Data)> CreateResourceAsync(long size)
    {
        var (location, upload) = await _world!.CreateAsync(Client, _world.Movil, size);
        return (location, upload.Data);
    }

    protected override async Task StopAsync()
    {
        if (_world is not null) await _world.DisposeAsync();
    }
}
