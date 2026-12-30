using System.Net;
using System.Text.Json;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Tests.Tus;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>Issue 0117 (ingest.md 3.2, 7.2), integration layer (ADR-0017): <c>GET /api/uploads/{id}</c> and <c>POST /api/uploads/{id}/finalize</c> over PostgreSQL and the real tus endpoint.</summary>
public sealed class UploadStatusEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly Dictionary<string, string> FastRetries = new() { ["Ingest:StoreRetryBaseDelay"] = "00:00:00.010" };

    private static string StatusUrl(string uploadId) => $"/api/uploads/{uploadId}";
    private static string FinalizeUrl(string uploadId) => $"/api/uploads/{uploadId}/finalize";

    private static async Task<Uri> CreateAsync(TusTestClient client, TusWorld.Registered upload)
    {
        using var created = await client.CreateAsync("/uploads", upload.Grant.Size, TusWorld.Metadata(upload));
        return new Uri(client.Http.BaseAddress!, created.Headers.Location!);
    }

    private static Task<HttpResponseMessage> UploadAllAsync(TusTestClient client, Uri location, TusWorld.Registered upload) =>
        client.PatchAsync(location, 0, upload.Data.OpenAt(0), upload.Grant.Size);

    private static async Task<long> VersionsAsync(TusWorld w, string name) =>
        Convert.ToInt64(await w.ScalarAsync($"SELECT count(*) FROM storage.file_versions v JOIN storage.nodes n ON n.\"Id\" = v.\"NodeId\" WHERE n.\"Name\" = '{name}'"));

    private static async Task<List<(string Action, string Details)>> DeniedAsync(TusWorld w) =>
        (await w.AuditAsync()).Where(a => a.Action == IngestAuditActions.AccessDenied).ToList();

    [Fact]
    public async Task Querying_after_losing_the_response_returns_the_committed_result_and_the_Version()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "q", fileName: "q.jpg");
        var location = await CreateAsync(client, upload);
        using (await UploadAllAsync(client, location, upload)) { } // the Device never reads this response

        using var response = await client.Http.GetAsync(StatusUrl(upload.UploadId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(upload.UploadId, body.GetProperty("uploadId").GetString());
        Assert.Equal("committed", body.GetProperty("state").GetString());
        Assert.Equal(4096, body.GetProperty("offset").GetInt64());
        Assert.Equal(4096, body.GetProperty("size").GetInt64());
        Assert.Equal("created", body.GetProperty("result").GetString());
        var versionId = Guid.Parse((await w.ScalarAsync($"SELECT \"VersionId\" FROM ingest.uploads WHERE \"Id\" = '{upload.UploadId}'"))!.ToString()!);
        Assert.Equal(versionId, body.GetProperty("versionId").GetGuid());
        Assert.False(body.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task A_receiving_upload_reports_the_bytes_received()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "r");
        var location = await CreateAsync(client, upload);
        using (var half = await client.PatchAsync(location, 0, new TusLimitedStream(upload.Data.OpenAt(0), 2048), 2048)) Assert.Equal(HttpStatusCode.NoContent, half.StatusCode);

        using var response = await client.Http.GetAsync(StatusUrl(upload.UploadId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("receiving", body.GetProperty("state").GetString());
        Assert.Equal(2048, body.GetProperty("offset").GetInt64());
        Assert.Equal(4096, body.GetProperty("size").GetInt64());
    }

    [Fact]
    public async Task A_PendingRetry_upload_shows_a_retryable_error_and_finalize_completes_it_once_the_Blob_is_gone()
    {
        await using var w = await TusWorld.StartAsync(fixture, FastRetries);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "p", fileName: "p.jpg");
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
            Assert.Equal(BlobStoreResult.Stored, await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().StoreBlobAsync(upload.Grant.Sha256, upload.Data.OpenAt(0), 4096, default));
        await w.ScalarAsync($"UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = now() WHERE \"Hash\" = '{upload.Grant.Sha256}'");
        var location = await CreateAsync(client, upload);
        using (var first = await UploadAllAsync(client, location, upload)) await TusWorld.AssertProblemAsync(first, HttpStatusCode.ServiceUnavailable, "blob_unavailable");

        using (var pending = await client.Http.GetAsync(StatusUrl(upload.UploadId)))
        {
            var body = await JsonAsync(pending);
            Assert.Equal("pending_retry", body.GetProperty("state").GetString());
            Assert.Equal("blob_unavailable", body.GetProperty("error").GetProperty("code").GetString());
            Assert.True(body.GetProperty("error").GetProperty("retryable").GetBoolean());
        }

        // The garbage collector finishes: the Blob row disappears. The staging file is still there, so no new upload is needed.
        await w.ScalarAsync($"DELETE FROM storage.blobs WHERE \"Hash\" = '{upload.Grant.Sha256}'");
        using var retry = await client.Http.PostAsync(FinalizeUrl(upload.UploadId), null);

        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var result = await JsonAsync(retry);
        Assert.Equal("created", result.GetProperty("result").GetString());
        Assert.NotEqual(Guid.Empty, result.GetProperty("versionId").GetGuid());
        Assert.Equal("Committed", await w.StateAsync(upload.UploadId));
        Assert.Equal(1, await VersionsAsync(w, "p.jpg"));
        Assert.Empty(Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Finalizing_a_committed_upload_again_returns_the_same_result_without_a_second_Version()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "c", fileName: "c.jpg");
        var location = await CreateAsync(client, upload);
        using (await UploadAllAsync(client, location, upload)) { }
        var commitsBefore = w.Storage.Commits;

        using var first = await client.Http.PostAsync(FinalizeUrl(upload.UploadId), null);
        using var second = await client.Http.PostAsync(FinalizeUrl(upload.UploadId), null);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var a = await JsonAsync(first);
        var b = await JsonAsync(second);
        Assert.Equal("created", a.GetProperty("result").GetString());
        Assert.Equal(a.GetProperty("versionId").GetGuid(), b.GetProperty("versionId").GetGuid());
        Assert.Equal(1, await VersionsAsync(w, "c.jpg"));
        Assert.Equal(commitsBefore, w.Storage.Commits);
    }

    [Fact]
    public async Task Finalize_while_the_last_PATCH_holds_the_lease_is_202_finalizing_and_only_one_Version_exists()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "x", fileName: "x.jpg");
        var location = await CreateAsync(client, upload);
        var paused = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        w.Storage.Store = async (_, real) => { paused.TrySetResult(); await release.Task; return await real(); };

        var patch = UploadAllAsync(client, location, upload);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
        using var concurrent = await client.Http.PostAsync(FinalizeUrl(upload.UploadId), null);
        using var status = await client.Http.GetAsync(StatusUrl(upload.UploadId));
        release.SetResult();
        using var last = await patch;

        Assert.Equal(HttpStatusCode.Accepted, concurrent.StatusCode);
        Assert.Equal("finalizing", (await JsonAsync(concurrent)).GetProperty("state").GetString());
        Assert.Equal("finalizing", (await JsonAsync(status)).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.NoContent, last.StatusCode);
        Assert.Equal("Committed", await w.StateAsync(upload.UploadId));
        Assert.Equal(1, await VersionsAsync(w, "x.jpg"));
        Assert.Equal(1, w.Storage.Commits);
    }

    [Fact]
    public async Task Two_finalize_calls_on_a_PendingRetry_upload_give_the_lease_to_only_one()
    {
        await using var w = await TusWorld.StartAsync(fixture, FastRetries);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "y", fileName: "y.jpg");
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().StoreBlobAsync(upload.Grant.Sha256, upload.Data.OpenAt(0), 4096, default);
        await w.ScalarAsync($"UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = now() WHERE \"Hash\" = '{upload.Grant.Sha256}'");
        var location = await CreateAsync(client, upload);
        using (var first = await UploadAllAsync(client, location, upload)) Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        await w.ScalarAsync($"DELETE FROM storage.blobs WHERE \"Hash\" = '{upload.Grant.Sha256}'");
        var paused = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        w.Storage.Store = async (_, real) => { paused.TrySetResult(); await release.Task; return await real(); };

        var winner = client.Http.PostAsync(FinalizeUrl(upload.UploadId), null);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
        using var loser = await client.Http.PostAsync(FinalizeUrl(upload.UploadId), null);
        release.SetResult();
        using var won = await winner;

        Assert.Equal(HttpStatusCode.Accepted, loser.StatusCode);
        Assert.Equal("finalizing", (await JsonAsync(loser)).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.OK, won.StatusCode);
        Assert.Equal(1, await VersionsAsync(w, "y.jpg"));
    }

    [Fact]
    public async Task Finalize_on_a_receiving_upload_with_half_the_bytes_is_409_upload_not_received()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "h", fileName: "h.jpg");
        var location = await CreateAsync(client, upload);
        using (await client.PatchAsync(location, 0, new TusLimitedStream(upload.Data.OpenAt(0), 2048), 2048)) { }

        using var response = await client.Http.PostAsync(FinalizeUrl(upload.UploadId), null);

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.Conflict, "upload_not_received");
        Assert.Equal("Receiving", await w.StateAsync(upload.UploadId));
        Assert.Equal(0, await VersionsAsync(w, "h.jpg"));
    }

    [Fact]
    public async Task Finalize_on_a_Ready_upload_is_409_upload_not_received()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "rd");

        using var response = await client.Http.PostAsync(FinalizeUrl(upload.UploadId), null);

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.Conflict, "upload_not_received");
    }

    [Fact]
    public async Task A_failed_upload_returns_its_error_on_status_and_on_finalize()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "d", baseNode: w.PersonalRoot);
        var location = await CreateAsync(client, upload);
        using (var patch = await UploadAllAsync(client, location, upload)) await TusWorld.AssertProblemAsync(patch, HttpStatusCode.Forbidden, "node_action_denied");

        using var status = await client.Http.GetAsync(StatusUrl(upload.UploadId));
        using var retry = await client.Http.PostAsync(FinalizeUrl(upload.UploadId), null);

        var body = await JsonAsync(status);
        Assert.Equal("failed", body.GetProperty("state").GetString());
        Assert.Equal("denied", body.GetProperty("error").GetProperty("code").GetString());
        Assert.False(body.GetProperty("error").GetProperty("retryable").GetBoolean());
        await TusWorld.AssertProblemAsync(retry, HttpStatusCode.Forbidden, "node_action_denied");
    }

    [Fact]
    public async Task A_hash_mismatch_upload_is_not_restarted_by_finalize()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "hm", sha256: new string('a', 64));
        var location = await CreateAsync(client, upload);
        using (await UploadAllAsync(client, location, upload)) { }

        using var retry = await client.Http.PostAsync(FinalizeUrl(upload.UploadId), null);
        using var status = await client.Http.GetAsync(StatusUrl(upload.UploadId));

        await TusWorld.AssertProblemAsync(retry, (HttpStatusCode)460, "hash_mismatch");
        Assert.Equal("hash_mismatch", (await JsonAsync(status)).GetProperty("state").GetString());
        Assert.Equal("HashMismatch", await w.StateAsync(upload.UploadId));
    }

    [Fact]
    public async Task Another_Device_gets_404_upload_not_found_on_status_and_finalize_and_the_denials_are_audited()
    {
        await using var w = await TusWorld.StartAsync(fixture, clock: new MidWindowClock());
        var pcClient = w.Client(w.PcToken);
        var upload = await w.RegisterAsync(w.Pc, 4096, name: "own", fileName: "own.jpg");
        var location = await CreateAsync(pcClient, upload);
        using (var half = await pcClient.PatchAsync(location, 0, new TusLimitedStream(upload.Data.OpenAt(0), 2048), 2048)) Assert.Equal(HttpStatusCode.NoContent, half.StatusCode);
        var movil = w.Client(w.MovilToken);

        using var status = await movil.Http.GetAsync(StatusUrl(upload.UploadId));
        using var retry = await movil.Http.PostAsync(FinalizeUrl(upload.UploadId), null);

        await TusWorld.AssertProblemAsync(status, HttpStatusCode.NotFound, "upload_not_found");
        await TusWorld.AssertProblemAsync(retry, HttpStatusCode.NotFound, "upload_not_found");
        var denied = await DeniedAsync(w);
        // Both denials share the aggregation key (same device, upload and reason): one entry (RepeatCount 2, covered by IngestAuditCoverageTests).
        Assert.Single(denied);
        Assert.All(denied, d =>
        {
            Assert.Contains("upload_not_owned", d.Details);
            Assert.Contains(upload.UploadId, d.Details);
        });
        Assert.Equal("Receiving", await w.StateAsync(upload.UploadId));
    }

    [Fact]
    public async Task An_unknown_upload_is_404_upload_not_found_without_audit()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);

        using var status = await client.Http.GetAsync(StatusUrl("does-not-exist"));
        using var retry = await client.Http.PostAsync(FinalizeUrl("does-not-exist"), null);

        await TusWorld.AssertProblemAsync(status, HttpStatusCode.NotFound, "upload_not_found");
        await TusWorld.AssertProblemAsync(retry, HttpStatusCode.NotFound, "upload_not_found");
        Assert.Empty(await DeniedAsync(w));
    }

    [Fact]
    public async Task A_Pwa_session_on_a_backup_upload_is_404_upload_not_found()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var pwa = w.Client(w.LuciaPwa);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "pw");

        using var status = await pwa.Http.GetAsync(StatusUrl(upload.UploadId));
        using var retry = await pwa.Http.PostAsync(FinalizeUrl(upload.UploadId), null);

        await TusWorld.AssertProblemAsync(status, HttpStatusCode.NotFound, "upload_not_found");
        await TusWorld.AssertProblemAsync(retry, HttpStatusCode.NotFound, "upload_not_found");
    }

    [Fact]
    public async Task Anonymous_calls_are_401_and_a_Device_without_the_protocol_header_is_426()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "an");
        using var anonymous = w.Host.SecureClient();
        anonymous.DefaultRequestHeaders.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        var noHeader = w.Client(w.MovilToken, protocol: null);

        using var denied = await anonymous.GetAsync(StatusUrl(upload.UploadId));
        using var old = await noHeader.Http.GetAsync(StatusUrl(upload.UploadId));

        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal((HttpStatusCode)426, old.StatusCode);
    }
}
