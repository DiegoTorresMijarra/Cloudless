using System.Net;
using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application.Maintenance;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Integration.Tests.Ingest.Tus;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Tests.Tus;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>
/// Issue 0134 (ingest.md 6.4, 6.5; backup.md 6.6 to 6.9), integration layer (ADR-0017): the interleavings between the uploads, the finalization,
/// the Run lifecycle and the tree (C7, C8, C14, N13). C6 and C9 live in <c>Backup.MaintenanceTests</c> and <c>Ingest.Tus.FinalizationTests</c>.
/// Every pause is a hook on the Storage port or a gate the test releases: no delays decide an order.
/// </summary>
public sealed class UploadInterleavingTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);
    private static readonly Dictionary<string, string> FastRetries = new() { ["Ingest:StoreRetryBaseDelay"] = "00:00:00.010" };

    private static readonly DateTime Started = DateTime.UtcNow;
    private static string Mtime() => Started.AddHours(-3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    private static string Hex(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    private static object File(string path, string content) => new { source = "DCIM", path, size = Encoding.UTF8.GetByteCount(content), mtime = Mtime(), sha256 = "sha256:" + Hex(content) };

    private static string[] StagingFiles(TusWorld w) => Directory.Exists(w.StagingRoot) ? Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories) : [];
    private static async Task<long> CountAsync(TusWorld w, string sql) => Convert.ToInt64(await w.ScalarAsync(sql));
    private static Task<long> VersionsAsync(TusWorld w, string name) =>
        CountAsync(w, $"SELECT count(*) FROM storage.file_versions v JOIN storage.nodes n ON n.\"Id\" = v.\"NodeId\" WHERE n.\"Name\" = '{name}'");

    private static Task<HttpResponseMessage> DeviceAsync(TusWorld w, string token, HttpMethod method, string path, object? body)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return w.Host.SecureClient().SendAsync(request);
    }

    private static async Task<Guid> OpenRunAsync(TusWorld w, string deleteMode, Guid? job = null)
    {
        if (job is null)
        {
            var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", new
            {
                deviceId = w.Movil, name = "Fotos", targetFolderId = w.PersonalRoot,
                sources = new[] { new { name = "DCIM", clientPath = "/storage/emulated/0/DCIM" } },
                schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
                deleteMode,
            }, w.LuciaPwa);
            Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            job = (await JsonAsync(created)).GetProperty("id").GetGuid();
        }
        var open = await DeviceAsync(w, w.MovilToken, HttpMethod.Post, "/api/backup/runs", new { jobId = job, trigger = "manual" });
        var body = await JsonAsync(open);
        Assert.True(open.StatusCode == HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> JobOfAsync(TusWorld w, Guid run) => (Guid)(await w.ScalarAsync($"SELECT \"JobId\" FROM backup.backup_runs WHERE \"Id\" = '{run}'"))!;

    private static async Task SubmitAsync(TusWorld w, Guid run, object[] files, params string[] deletions)
    {
        var batch = await DeviceAsync(w, w.MovilToken, HttpMethod.Post, $"/api/backup/runs/{run}/manifest",
            new { batchId = Guid.NewGuid(), entries = files, deletions = deletions.Select(d => new { source = "DCIM", path = d }).ToArray() });
        Assert.True(batch.IsSuccessStatusCode, (await JsonAsync(batch)).ToString());
    }

    private static Task<HttpResponseMessage> CloseAsync(TusWorld w, Guid run, int entries, int deletions = 0) =>
        DeviceAsync(w, w.MovilToken, HttpMethod.Post, $"/api/backup/runs/{run}/plan/close", new { batchCount = 1, entryCount = entries, deletionCount = deletions });

    private CurrentPrincipal MovilPrincipal(TusWorld w) => new(PrincipalType.Device, w.Movil, w.Lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    /// <summary>Seeds a File under the Device root of the Run as the Device would have committed it in an earlier Run.</summary>
    private async Task<Guid> SeedFileAsync(TusWorld w, Guid run, string name, string content)
    {
        var root = (Guid)(await w.ScalarAsync($"SELECT \"DeviceRootNodeId\" FROM backup.backup_runs WHERE \"Id\" = '{run}'"))!;
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        var principal = MovilPrincipal(w);
        var folder = Assert.IsType<FolderResult.Ok>(await ingestion.EnsureFolderPathAsync(principal, root, "DCIM", default));
        var bytes = Encoding.UTF8.GetBytes(content);
        Assert.Equal(BlobStoreResult.Stored, await ingestion.StoreBlobAsync(Hex(content), new MemoryStream(bytes), bytes.Length, default));
        Assert.IsType<CommitVersionResult.Created>(await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(folder.FolderNodeId, name, Hex(content), bytes.Length, DateTimeOffset.UtcNow.AddHours(-3), w.Movil), default));
        return Assert.IsType<PathLookup.File>((await ingestion.GetCurrentFilesAsync(folder.FolderNodeId, [name], default))[0]).NodeId;
    }

    private static async Task<Uri> TusCreateAsync(TusWorld w, Guid run, string uploadId, string nodePath, string content)
    {
        var http = w.Host.SecureClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", w.MovilToken);
        http.DefaultRequestHeaders.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        var size = Encoding.UTF8.GetByteCount(content);
        using var created = await new TusTestClient(http).CreateAsync("/uploads", size, new Dictionary<string, string>
        {
            ["uploadId"] = uploadId, ["runId"] = run.ToString(), ["nodePath"] = nodePath,
            ["sha256"] = "sha256:" + Hex(content), ["size"] = size.ToString(), ["mtime"] = Mtime().Replace("Z", ".000Z"),
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return new Uri(http.BaseAddress!, created.Headers.Location!);
    }

    private static Task<HttpResponseMessage> PatchAllAsync(TusWorld w, Uri location, string content) =>
        w.Client(w.MovilToken).PatchAsync(location, 0, new MemoryStream(Encoding.UTF8.GetBytes(content)), Encoding.UTF8.GetByteCount(content));

    private static async Task AbandonAsync(TusWorld w, Guid run)
    {
        await w.ScalarAsync($"UPDATE backup.backup_runs SET \"LastActivityAt\" = now() - interval '7 hours' WHERE \"Id\" = '{run}'");
        await w.ScalarAsync("UPDATE ingest.uploads SET \"LastActivityAt\" = now() - interval '7 hours'");
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        Assert.Equal(1, (await scope.ServiceProvider.GetRequiredService<AbandonInactiveRuns>().ExecuteAsync(default)).Inactive);
    }

    // Escenario C7: Blob en Deleting antes de StoreBlobAsync, reintento con finalize cuando el GC termina
    [Fact]
    public async Task A_Blob_in_Deleting_gives_503_blob_unavailable_keeping_the_staging_and_the_finalize_retry_after_the_GC_creates_the_Version()
    {
        await using var w = await TusWorld.StartAsync(fixture, FastRetries);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "c7");
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
            Assert.Equal(BlobStoreResult.Stored, await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().StoreBlobAsync(upload.Grant.Sha256, upload.Data.OpenAt(0), 4096, default));
        await w.ScalarAsync($"UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = now() WHERE \"Hash\" = '{upload.Grant.Sha256}'");
        using var created = await client.CreateAsync("/uploads", 4096, TusWorld.Metadata(upload));
        var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);

        using var first = await client.PatchAsync(location, 0, upload.Data.OpenAt(0), 4096);

        await TusWorld.AssertProblemAsync(first, HttpStatusCode.ServiceUnavailable, "blob_unavailable");
        Assert.NotNull(first.Headers.RetryAfter);
        Assert.Equal("PendingRetry", await w.StateAsync(upload.UploadId));
        Assert.Single(StagingFiles(w));
        Assert.Equal(0, await VersionsAsync(w, "c7.jpg"));

        // The GC finishes: the Blob row is gone.
        await w.ScalarAsync($"DELETE FROM storage.blobs WHERE \"Hash\" = '{upload.Grant.Sha256}'");
        using var retry = await client.Http.PostAsync($"/api/uploads/{upload.UploadId}/finalize", null);

        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal("Committed", await w.StateAsync(upload.UploadId));
        Assert.Equal(1, await VersionsAsync(w, "c7.jpg"));
        Assert.Empty(StagingFiles(w));
    }

    // Escenario N13: finalizacion que pierde el lease tras el hash
    [Fact]
    public async Task A_finalization_that_lost_its_lease_after_the_hash_registers_nothing_keeps_the_staging_and_exactly_one_Version_exists()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "n13");
        using var created = await client.CreateAsync("/uploads", 4096, TusWorld.Metadata(upload));
        var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);
        var pausedFirst = new TaskCompletionSource();
        var releaseFirst = new TaskCompletionSource();
        var pausedSecond = new TaskCompletionSource();
        var releaseSecond = new TaskCompletionSource();
        w.Storage.Store = async (_, real) =>
        {
            var gate = (pausedFirst.Task.IsCompleted ? (pausedSecond, releaseSecond) : (pausedFirst, releaseFirst));
            gate.Item1.TrySetResult();
            await gate.Item2.Task;
            return await real();
        };

        var firstPatch = client.PatchAsync(location, 0, upload.Data.OpenAt(0), 4096);
        await pausedFirst.Task.WaitAsync(Wait);
        Assert.Equal("Finalizing", await w.StateAsync(upload.UploadId));
        await w.ScalarAsync($"UPDATE ingest.uploads SET \"FinalizeLeaseUntil\" = now() - interval '10 minutes' WHERE \"Id\" = '{upload.UploadId}'");
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ExpireInactiveUploadsPass>().RunAsync(default);
        Assert.Equal("Received", await w.StateAsync(upload.UploadId));
        var takeover = client.Http.PostAsync($"/api/uploads/{upload.UploadId}/finalize", null);
        await pausedSecond.Task.WaitAsync(Wait);

        releaseFirst.SetResult();
        using var firstResponse = await firstPatch.WaitAsync(Wait);

        await TusWorld.AssertProblemAsync(firstResponse, HttpStatusCode.Accepted, "upload_finalizing");
        Assert.Equal("Finalizing", await w.StateAsync(upload.UploadId));
        Assert.Single(StagingFiles(w));
        Assert.Equal(0, await VersionsAsync(w, "n13.jpg"));
        Assert.Equal(0, w.Storage.Commits);

        releaseSecond.SetResult();
        using var second = await takeover.WaitAsync(Wait);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("Committed", await w.StateAsync(upload.UploadId));
        Assert.Equal(1, await VersionsAsync(w, "n13.jpg"));
        Assert.Equal(1, w.Storage.Commits);
        Assert.Empty(StagingFiles(w));
    }

    // Escenario C8: subida tardia de un Run anterior frente al borrado propagado de un Run nuevo
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_late_upload_of_an_earlier_Run_and_a_propagated_deletion_of_a_new_Run_lose_no_Version_in_either_order(bool deletionFirst)
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var run1 = await OpenRunAsync(w, "propagate");
        var node = await SeedFileAsync(w, run1, "a.jpg", "OLD0");
        await SubmitAsync(w, run1, [File("a.jpg", "AAAA")]);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(w, run1, 1)).StatusCode);
        var uploadId = (await w.ScalarAsync($"SELECT \"UploadId\"::text FROM backup.backup_run_entries WHERE \"RunId\" = '{run1}'"))!.ToString()!;
        var location = await TusCreateAsync(w, run1, uploadId, "DCIM/a.jpg", "AAAA");
        var paused = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        w.Storage.Commit = async (_, real) => { paused.TrySetResult(); await release.Task; return await real(); };

        var late = PatchAllAsync(w, location, "AAAA");
        await paused.Task.WaitAsync(Wait);
        await AbandonAsync(w, run1);
        var run2 = await OpenRunAsync(w, "propagate", await JobOfAsync(w, run1));
        await SubmitAsync(w, run2, [], "a.jpg");

        async Task DeleteAsync()
        {
            var close = await CloseAsync(w, run2, 0, 1);
            Assert.True(close.IsSuccessStatusCode, (await JsonAsync(close)).ToString());
        }
        async Task<HttpResponseMessage> LateAsync()
        {
            release.TrySetResult();
            return await late.WaitAsync(Wait);
        }

        HttpResponseMessage response;
        if (deletionFirst) { await DeleteAsync(); response = await LateAsync(); }
        else { response = await LateAsync(); await DeleteAsync(); }
        using var _ = response;

        Assert.True((int)response.StatusCode < 500, response.StatusCode.ToString());
        Assert.Equal(2, await VersionsAsync(w, "a.jpg"));
        // The late Version is not lost: it hangs from an Active or Trashed Node named a.jpg (a trashed Node is not reused, so it may be a new one).
        Assert.Equal(0, await CountAsync(w, "SELECT count(*) FROM storage.nodes WHERE \"Name\" = 'a.jpg' AND \"State\" NOT IN ('Active', 'Trashed')"));
        Assert.Equal(1, await CountAsync(w, $"SELECT count(*) FROM storage.file_versions v JOIN storage.nodes n ON n.\"Id\" = v.\"NodeId\" WHERE n.\"Name\" = 'a.jpg' AND v.\"BlobHash\" = '{Hex("AAAA")}'"));
        Assert.Equal("Trashed", (await w.ScalarAsync($"SELECT \"State\"::text FROM storage.nodes WHERE \"Id\" = '{node}'"))!.ToString());
    }

    // Escenario C14: carpeta origen a la papelera entre dos lotes de la fase de enlaces
    [Fact]
    public async Task Trashing_the_source_folder_between_two_link_batches_ends_the_remaining_entries_in_node_in_trash_and_leaves_no_active_Node_under_it()
    {
        await using var w = await TusWorld.StartAsync(fixture, new Dictionary<string, string> { ["Backup:LinkBatchSize"] = "10" });
        var run = await OpenRunAsync(w, "keep");
        for (var i = 1; i <= 12; i++) await SeedFileAsync(w, run, $"s{i}.jpg", $"L{i}");
        await SubmitAsync(w, run, Enumerable.Range(1, 12).Select(i => File($"c{i}.jpg", $"L{i}")).ToArray());
        var dcim = (await w.ScalarAsync("SELECT \"Id\"::text FROM storage.nodes WHERE \"Name\" = 'DCIM'"))!.ToString()!;
        var calls = 0;
        var paused = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        w.Storage.Commit = async (_, real) =>
        {
            // The 11th commit is the first one of the second internal batch.
            if (Interlocked.Increment(ref calls) == 11) { paused.TrySetResult(); await release.Task; }
            return await real();
        };

        var close = CloseAsync(w, run, 12);
        await paused.Task.WaitAsync(Wait);
        using (var trash = await SendAsync(w.Host, HttpMethod.Delete, $"/api/nodes/{dcim}", null, w.LuciaPwa))
            Assert.True(trash.IsSuccessStatusCode, await trash.Content.ReadAsStringAsync());
        release.SetResult();
        using var response = await close.WaitAsync(Wait);

        Assert.True((int)response.StatusCode < 500, response.StatusCode.ToString());
        Assert.Equal(2, await CountAsync(w, $"SELECT count(*) FROM backup.backup_run_entries WHERE \"RunId\" = '{run}' AND \"State\" = 'Failed' AND \"ErrorCode\" = 'node_in_trash'"));
        Assert.Equal(0, await CountAsync(w, $"SELECT count(*) FROM storage.nodes WHERE \"ParentId\" = '{dcim}' AND \"State\" = 'Active'"));
    }
}
