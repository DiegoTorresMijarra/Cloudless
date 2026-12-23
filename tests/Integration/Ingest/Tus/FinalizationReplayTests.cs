using System.Net;
using DeviceCloud.Ingest.Application.Maintenance;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Integration.Tests.Storage;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Infrastructure.Persistence;
using DeviceCloud.Tests.Tus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using static DeviceCloud.Integration.Tests.Ingest.Tus.InteractiveTusTests;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>
/// I2 of ingest.md: repeating the finalization is idempotent. The Version is committed in one transaction and the upload recorded as
/// Committed in another; these tests make the second one fail (or run two finalizations) and finalize again.
/// </summary>
public sealed class FinalizationReplayTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData("AddVersion")]
    [InlineData("FailIfExists")]
    [InlineData("CreateWithSuffix")]
    public async Task Replaying_after_the_crash_returns_the_same_Version_once(string policy)
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var t = await RegisterAsync(w, 4_000, "foto.jpg", policy: policy);
        await UploadWithLostRecordAsync(w, t);
        var first = await SingleVersionAsync(w);

        await FinalizeAgainAsync(w, t.UploadId, t.Bearer);

        var status = await StatusAsync(w, t);
        AssertCommitted(status, "foto.jpg");
        Assert.Equal(first, Guid.Parse(Text(status, "versionId")!));
        Assert.True(Flag(status, "isCurrent"));
        Assert.Equal(1, await VersionsAsync(w));
        Assert.Equal(1, await FilesAsync(w));
        await AssertChargedOnceAsync(w, 4_000);
    }

    [Fact]
    public async Task Replaying_a_backup_upload_of_a_trashed_File_does_not_create_it_again()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 2_000, fileName: "a.jpg");
        w.Repository.FailCommitRecords = 1;
        await BackupUploadAsync(client, upload);
        var first = await SingleVersionAsync(w);
        var node = (Guid)(await w.ScalarAsync("SELECT \"Id\" FROM storage.nodes WHERE \"Name\" = 'a.jpg'"))!;
        await OkAsync(w, HttpMethod.Delete, $"/api/nodes/{node}", null);

        await FinalizeAgainAsync(w, upload.UploadId, w.MovilToken);

        Assert.Equal("Committed", await w.StateAsync(upload.UploadId));
        Assert.Equal(first, await SingleVersionAsync(w));
        Assert.Equal(0, await FilesAsync(w));
        await AssertChargedOnceAsync(w, 2_000);
    }

    [Fact]
    public async Task Replaying_AddVersion_after_another_Version_keeps_that_one_current()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var t = await RegisterAsync(w, 2_000, "a.pdf", seed: 1);
        await UploadWithLostRecordAsync(w, t);
        var first = await SingleVersionAsync(w);
        var between = await UploadAsync(w, await RegisterAsync(w, 3_000, "a.pdf", seed: 2));

        await FinalizeAgainAsync(w, t.UploadId, t.Bearer);

        var status = await StatusAsync(w, t);
        AssertCommitted(status, "a.pdf");
        Assert.Equal(first, Guid.Parse(Text(status, "versionId")!));
        Assert.Equal(2, await VersionsAsync(w));
        Assert.Equal(1, await VersionsAsync(w, $"v.\"IsCurrent\" AND v.\"Id\" = '{Text(between, "versionId")}'"));
        Assert.Equal(2, await CreationAuditsAsync(w));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replaying_after_the_user_deleted_the_File_does_not_bring_it_back(bool purged)
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var folder = await FolderAsync(w, w.PersonalRoot, "Fotos");
        var t = await RegisterAsync(w, 2_000, "gone.pdf", parent: folder);
        await UploadWithLostRecordAsync(w, t);
        var first = await SingleVersionAsync(w);
        var node = (Guid)(await w.ScalarAsync("SELECT \"Id\" FROM storage.nodes WHERE \"Name\" = 'gone.pdf'"))!;
        await OkAsync(w, HttpMethod.Delete, $"/api/nodes/{node}", null);
        if (purged)
            await OkAsync(w, HttpMethod.Delete, $"/api/trash/{node}", new { confirm = true });

        await FinalizeAgainAsync(w, t.UploadId, t.Bearer);

        var status = await StatusAsync(w, t);
        AssertCommitted(status, "gone.pdf");
        Assert.Equal(first, Guid.Parse(Text(status, "versionId")!));
        Assert.Equal(purged ? 0 : 1, await VersionsAsync(w));
        Assert.Equal(purged ? 0 : 1, await FilesAsync(w, "true"));
        Assert.Equal(1, await CreationAuditsAsync(w));
    }

    [Theory]
    [InlineData("AddVersion")]
    [InlineData("FailIfExists")]
    [InlineData("CreateWithSuffix")]
    public async Task Two_finalizations_of_the_same_upload_at_once_create_one_Version(string policy)
    {
        var locks = new ScriptedLockHook();
        await using var w = await TusWorld.StartAsync(fixture, configure: s =>
        {
            s.RemoveAll<IStorageLockHook>();
            s.AddSingleton<IStorageLockHook>(locks);
        });
        var results = new System.Collections.Concurrent.ConcurrentQueue<CommitVersionResult>();
        w.Storage.Commit = async (_, real) =>
        {
            var result = await real();
            results.Enqueue(result);
            return result;
        };
        var t = await RegisterAsync(w, 2_000, "race.pdf", policy: policy);
        var (client, location) = await CreateAsync(w, t);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hits = 0;
        // The first commit stops inside its transaction, before it locks the Nodes.
        locks.OnLock = async (p, _, _) =>
        {
            if (p != StorageLockPoints.BeforeOrderedNodes || Interlocked.Exchange(ref hits, 1) != 0) return;
            reached.SetResult();
            await release.Task.WaitAsync(Patience);
        };
        var first = PatchRestAsync(client, location, t);
        Assert.Same(reached.Task, await Task.WhenAny(reached.Task, first));
        await RecoverAsync(w, t.UploadId);
        var second = SendAsync(w.Host, HttpMethod.Post, $"/api/uploads/{t.UploadId}/finalize", null, t.Bearer);
        try { await Task.WhenAny(second, w.WaitForBlockedBackendAsync()).WaitAsync(Patience); }
        finally { release.SetResult(); }
        using var firstResponse = await first;
        using var secondResponse = await second;

        Assert.True((int)firstResponse.StatusCode < 500, $"first: {firstResponse.StatusCode}");
        Assert.True((int)secondResponse.StatusCode < 500, $"second: {secondResponse.StatusCode}");
        AssertCommitted(await StatusAsync(w, t), "race.pdf");
        Assert.Equal(1, await VersionsAsync(w));
        Assert.Equal(1, await FilesAsync(w));
        await AssertChargedOnceAsync(w, 2_000);
        // Both commits answer with the one Version.
        var created = results.Select(r => Assert.IsType<CommitVersionResult.Created>(r)).ToList();
        Assert.Equal(2, created.Count);
        Assert.Equal(created[0].VersionId, created[1].VersionId);
    }

    /// <summary>Uploads every byte; the commit of the Version succeeds and recording it in the upload fails.</summary>
    private static async Task UploadWithLostRecordAsync(TusWorld w, Target t)
    {
        w.Repository.FailCommitRecords = 1;
        var (client, location) = await CreateAsync(w, t);
        try { using var _ = await PatchRestAsync(client, location, t); }
        catch (HttpRequestException) { }
        Assert.Equal("Finalizing", await w.StateAsync(t.UploadId));
    }

    private static async Task BackupUploadAsync(TusTestClient client, TusWorld.Registered upload)
    {
        using var created = await client.CreateAsync("/uploads", upload.Data.Size, TusWorld.Metadata(upload));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);
        try { using var _ = await client.PatchAsync(location, 0, upload.Data.OpenAt(0), upload.Data.Size); }
        catch (HttpRequestException) { }
    }

    /// <summary>The lease of the lost finalization expires and the maintenance pass returns the upload to Received.</summary>
    private static async Task RecoverAsync(TusWorld w, string uploadId)
    {
        await w.ScalarAsync($"UPDATE ingest.uploads SET \"FinalizeLeaseUntil\" = now() - interval '10 minutes' WHERE \"Id\" = '{uploadId}'");
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ExpireInactiveUploadsPass>().RunAsync(default);
        Assert.Equal("Received", await w.StateAsync(uploadId));
    }

    private static async Task FinalizeAgainAsync(TusWorld w, string uploadId, string bearer)
    {
        await RecoverAsync(w, uploadId);
        using var client = w.Client(bearer, protocol: bearer == w.MovilToken ? "1" : null).Http;
        using var response = await client.PostAsync($"/api/uploads/{uploadId}/finalize", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task OkAsync(TusWorld w, HttpMethod method, string path, object? body)
    {
        using var response = await SendAsync(w.Host, method, path, body, w.LuciaPwa);
        Assert.True(response.IsSuccessStatusCode, $"{method} {path}: {response.StatusCode}");
    }

    private static async Task<Guid> SingleVersionAsync(TusWorld w)
    {
        Assert.Equal(1, await VersionsAsync(w));
        return (Guid)(await w.ScalarAsync("SELECT \"Id\" FROM storage.file_versions"))!;
    }

    private static async Task<long> FilesAsync(TusWorld w, string where = "\"State\" = 'Active'") => Convert.ToInt64(await w.ScalarAsync(
        $"SELECT count(*) FROM storage.nodes WHERE \"Kind\" = 'File' AND {where}"));

    private static async Task<int> CreationAuditsAsync(TusWorld w) =>
        (await w.AuditAsync()).Count(a => a.Action == "storage.version.created");

    private static async Task AssertChargedOnceAsync(TusWorld w, long size)
    {
        foreach (var (scope, id) in new[] { ("Space", w.PersonalSpace), ("User", w.Lucia) })
        {
            Assert.Equal((size, 0L), (
                Convert.ToInt64(await w.ScalarAsync($"SELECT coalesce(sum(\"UsedBytes\"), 0) FROM storage.usage_counters WHERE \"ScopeType\" = '{scope}' AND \"ScopeId\" = '{id}'")),
                Convert.ToInt64(await w.ScalarAsync($"SELECT coalesce(sum(\"ReservedBytes\"), 0) FROM storage.usage_counters WHERE \"ScopeType\" = '{scope}' AND \"ScopeId\" = '{id}'"))));
        }
        Assert.Equal(1, await CreationAuditsAsync(w));
    }
}
