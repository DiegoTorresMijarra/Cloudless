using System.Net;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Tests.Tus;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>Issue 0116 (ingest.md 6.4, 7.2, 8), integration layer (ADR-0017): the finalization of a complete upload over PostgreSQL, the disk staging, real Storage and the real tus endpoint.</summary>
public sealed class FinalizationTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const long MiB = 1024 * 1024;
    private static readonly Dictionary<string, string> FastRetries = new() { ["Ingest:StoreRetryBaseDelay"] = "00:00:00.010" };

    private static async Task<string?> VersionPathAsync(TusWorld w, string name) =>
        (await w.ScalarAsync($"SELECT count(*) FROM storage.file_versions v JOIN storage.nodes n ON n.\"Id\" = v.\"NodeId\" WHERE n.\"Name\" = '{name}'"))?.ToString();

    private static string? Header(HttpResponseMessage response, string name) => response.Headers.TryGetValues(name, out var v) ? v.Single() : null;

    private static async Task<HttpResponseMessage> UploadAllAsync(TusTestClient client, Uri location, TusWorld.Registered upload)
    {
        // One PATCH with the whole body: the last PATCH is the one that completes the file.
        return await client.PatchAsync(location, 0, upload.Data.OpenAt(0), upload.Grant.Size);
    }

    [Fact]
    public async Task The_last_PATCH_creates_the_Version_and_answers_204_with_the_result()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "c", directory: "DCIM/2026", fileName: "c.jpg");
        using var created = await client.CreateAsync("/uploads", 4096, TusWorld.Metadata(upload));
        var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);

        using var response = await UploadAllAsync(client, location, upload);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("created", Header(response, "DeviceCloud-Upload-Result"));
        Assert.Equal("Committed", await w.StateAsync(upload.UploadId));
        Assert.Equal("1", await VersionPathAsync(w, "c.jpg"));
        Assert.Equal(0, await w.RemainingOfAsync(upload.Grant.QuotaReservationId));
        Assert.Empty(Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories));
        var committed = Assert.IsType<UploadCommitted>(Assert.Single(w.Events.Published));
        Assert.Equal(upload.UploadId, committed.UploadId);
        Assert.Equal("created", committed.Result);
    }

    [Fact]
    public async Task A_zero_byte_file_is_finalized_on_creation_and_creates_an_empty_File()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var empty = await w.RegisterAsync(w.Movil, 0, name: "e", fileName: "e.txt");

        using var response = await client.CreateAsync("/uploads", 0, TusWorld.Metadata(empty));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("created", Header(response, "DeviceCloud-Upload-Result"));
        Assert.Equal("Committed", await w.StateAsync(empty.UploadId));
        Assert.Equal("0", (await w.ScalarAsync("SELECT \"Size\" FROM storage.file_versions v JOIN storage.nodes n ON n.\"Id\" = v.\"NodeId\" WHERE n.\"Name\" = 'e.txt'"))?.ToString());
    }

    [Fact]
    public async Task A_hash_that_differs_is_460_with_Upload_Error_and_the_staging_is_deleted()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "h", sha256: new string('a', 64));
        using var created = await client.CreateAsync("/uploads", 4096, TusWorld.Metadata(upload));
        var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);

        using var response = await UploadAllAsync(client, location, upload);

        await TusWorld.AssertProblemAsync(response, (HttpStatusCode)460, "hash_mismatch");
        Assert.Equal("hash_mismatch", Header(response, "Upload-Error"));
        Assert.Equal("HashMismatch", await w.StateAsync(upload.UploadId));
        Assert.Empty(Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories));
        Assert.Equal("hash_mismatch", Assert.IsType<UploadFailed>(Assert.Single(w.Events.Published)).Code);
        Assert.Contains(await w.AuditAsync(), a => a.Action == IngestAuditActions.HashMismatch);
        Assert.Equal("0", await VersionPathAsync(w, "h.jpg"));
    }

    [Fact]
    public async Task A_Blob_that_the_garbage_collector_is_deleting_is_503_blob_unavailable_and_the_upload_stays_PendingRetry()
    {
        await using var w = await TusWorld.StartAsync(fixture, FastRetries);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "g");
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
            Assert.Equal(BlobStoreResult.Stored, await storage.StoreBlobAsync(upload.Grant.Sha256, upload.Data.OpenAt(0), 4096, default));
        }
        await w.ScalarAsync($"UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = now() WHERE \"Hash\" = '{upload.Grant.Sha256}'");
        using var created = await client.CreateAsync("/uploads", 4096, TusWorld.Metadata(upload));
        var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);

        using var response = await UploadAllAsync(client, location, upload);

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "blob_unavailable");
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Equal("PendingRetry", await w.StateAsync(upload.UploadId));
        Assert.Single(Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories));
        Assert.Equal(0, w.Storage.Commits);
    }

    [Fact]
    public async Task A_cancellation_during_the_finalization_is_410_upload_gone_and_creates_no_Version()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "k");
        using var created = await client.CreateAsync("/uploads", 4096, TusWorld.Metadata(upload));
        var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);
        var paused = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        w.Storage.Store = async (_, real) => { paused.TrySetResult(); await release.Task; return await real(); };

        var patch = UploadAllAsync(client, location, upload);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IIngestUploads>().CancelAsync(upload.Grant.CorrelationId, "run_cancelled", default);
        release.SetResult();
        using var response = await patch;

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.Gone, "upload_gone");
        Assert.Equal("Cancelled", await w.StateAsync(upload.UploadId));
        Assert.Equal("0", await VersionPathAsync(w, "k.jpg"));
        Assert.Equal(0, w.Storage.Commits);
        Assert.Empty(Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_Device_revoked_during_the_finalization_cancels_the_upload_and_its_next_PATCH_is_401()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "r");
        using var created = await client.CreateAsync("/uploads", 4096, TusWorld.Metadata(upload));
        var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);
        var paused = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        w.Storage.Store = async (_, real) => { paused.TrySetResult(); await release.Task; return await real(); };

        var patch = UploadAllAsync(client, location, upload);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
        using (var revoke = await SendAsync(w.Host, HttpMethod.Post, $"/api/devices/{w.Movil}/revoke", null, await LoginAsync(w.Host, "lucia")))
            Assert.True(revoke.IsSuccessStatusCode);
        release.SetResult();
        using var response = await patch;

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.Gone, "upload_gone");
        Assert.Equal("Cancelled", await w.StateAsync(upload.UploadId));
        Assert.Equal("device_not_active", (await w.ScalarAsync($"SELECT \"CancelReason\" FROM ingest.uploads WHERE \"Id\" = '{upload.UploadId}'"))?.ToString());
        Assert.Equal("0", await VersionPathAsync(w, "r.jpg"));
        using var next = await client.PatchAsync(location, 0, upload.Data.OpenAt(0), 4096);
        Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
    }

    [Fact]
    public async Task A_BaseNodeId_outside_the_roots_of_the_Device_is_403_node_action_denied_and_audited()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "d", baseNode: w.PersonalRoot);
        using var created = await client.CreateAsync("/uploads", 4096, TusWorld.Metadata(upload));
        var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);

        using var response = await UploadAllAsync(client, location, upload);

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.Forbidden, "node_action_denied");
        Assert.Equal("Failed", await w.StateAsync(upload.UploadId));
        Assert.Equal("denied", (await w.ScalarAsync($"SELECT \"FailureCode\" FROM ingest.uploads WHERE \"Id\" = '{upload.UploadId}'"))?.ToString());
        Assert.Equal("0", await VersionPathAsync(w, "d.jpg"));
        Assert.Contains(await w.AuditAsync(), a => a.Action == StorageAuditActions.AccessDenied);
        Assert.Equal("denied", Assert.IsType<UploadFailed>(Assert.Single(w.Events.Published)).Code);
    }
}
