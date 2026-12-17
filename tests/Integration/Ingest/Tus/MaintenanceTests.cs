using System.Net;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Maintenance;
using DeviceCloud.Ingest.Infrastructure;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Tests.Tus;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>Issue 0124 (ingest.md 6.7), integration layer (ADR-0017): the maintenance passes over PostgreSQL, the disk staging and the real tus endpoint. The rows and files are backdated: the Host runs on the real clock.</summary>
public sealed class MaintenanceTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Uploads = "ingest.uploads";

    private static async Task<MaintenanceOutcome> RunAsync<TPass>(TusWorld w) where TPass : IIngestMaintenancePass
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TPass>().RunAsync(default);
    }

    private static Task<MaintenanceOutcome> ExpireAsync(TusWorld w) => RunAsync<ExpireInactiveUploadsPass>(w);

    private static Task Backdate(TusWorld w, string id, string column, string interval) =>
        w.ScalarAsync($"UPDATE {Uploads} SET \"{column}\" = now() - interval '{interval}' WHERE \"Id\" = '{id}'");

    private static string[] StagingFiles(TusWorld w) => Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories);

    private async Task<(TusWorld World, TusTestClient Client, Uri Location, TusWorld.Registered Upload)> ReceivingAsync(long size = 1000, int patched = 100)
    {
        var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var (location, upload) = await w.CreateAsync(client, w.Movil, size);
        if (patched > 0)
            using (var patch = await client.PatchAsync(location, 0, upload.Data.OpenAt(0).Limit(patched), patched))
                Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        return (w, client, location, upload);
    }

    [Fact]
    public async Task A_resource_with_the_last_PATCH_25_hours_ago_goes_back_to_Ready_loses_its_staging_and_answers_404_then_the_agent_creates_it_again_at_0()
    {
        var (w, client, location, upload) = await ReceivingAsync();
        await using var _ = w;
        await Backdate(w, upload.UploadId, "LastActivityAt", "25 hours");

        var outcome = await ExpireAsync(w);

        Assert.Equal(MaintenanceOutcome.Succeeded, outcome);
        Assert.Equal("Ready", await w.StateAsync(upload.UploadId));
        Assert.Empty(StagingFiles(w));
        using (var head = await client.HeadAsync(location)) Assert.Equal(HttpStatusCode.NotFound, head.StatusCode);

        using var again = await client.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        var second = new Uri(client.Http.BaseAddress!, again.Headers.Location!);
        Assert.Equal(0L, await client.OffsetAsync(second));
        Assert.Equal("Receiving", await w.StateAsync(upload.UploadId));
        Assert.Equal(0L, await w.OffsetOfAsync(upload.UploadId));
    }

    [Fact]
    public async Task A_PATCH_that_holds_the_lock_wins_over_the_expiry_which_then_leaves_the_upload_Receiving()
    {
        var (w, client, location, upload) = await ReceivingAsync();
        await using var _ = w;
        await Backdate(w, upload.UploadId, "LastActivityAt", "25 hours");
        var inside = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var first = 0;
        w.Hook.OnLock = async (point, _, _) =>
        {
            if (point != IngestLockPoints.Upload || Interlocked.Exchange(ref first, 1) != 0) return;
            inside.SetResult();
            await release.Task;
        };

        var patch = client.PatchAsync(location, 100, upload.Data.OpenAt(100).Limit(100), 100);
        await inside.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var expiry = ExpireAsync(w);
        await w.WaitForBlockedBackendAsync();
        release.SetResult();
        using var response = await patch;
        await expiry.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("Receiving", await w.StateAsync(upload.UploadId));
        Assert.Equal(200L, await w.OffsetOfAsync(upload.UploadId));
        Assert.Single(StagingFiles(w));
    }

    [Fact]
    public async Task An_expiry_that_holds_the_lock_wins_over_the_PATCH_which_gets_404_and_leaves_no_staging()
    {
        var (w, client, location, upload) = await ReceivingAsync();
        await using var _ = w;
        await Backdate(w, upload.UploadId, "LastActivityAt", "25 hours");
        var inside = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var first = 0;
        w.Hook.OnLock = async (point, _, _) =>
        {
            if (point != IngestLockPoints.Upload || Interlocked.Exchange(ref first, 1) != 0) return;
            inside.SetResult();
            await release.Task;
        };

        var expiry = ExpireAsync(w);
        await inside.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var patch = client.PatchAsync(location, 100, upload.Data.OpenAt(100).Limit(100), 100);
        await w.WaitForBlockedBackendAsync();
        release.SetResult();
        await expiry.WaitAsync(TimeSpan.FromSeconds(30));
        using var response = await patch;

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("Ready", await w.StateAsync(upload.UploadId));
        Assert.Empty(StagingFiles(w));
    }

    [Fact]
    public async Task A_Finalizing_upload_with_the_lease_expired_10_minutes_ago_and_its_staging_goes_back_to_Received_and_finalize_completes_it()
    {
        var (w, client, _, upload) = await ReceivingAsync(1000, 600);
        await using var _w = w;
        await File.AppendAllBytesAsync(Assert.Single(StagingFiles(w)), await ReadAsync(upload.Data.OpenAt(600)));
        await w.ScalarAsync($"UPDATE {Uploads} SET \"State\" = 'Finalizing', \"Offset\" = 1000, \"FinalizeToken\" = 'AAAAAAAAAAAAAAAAAAAAAA', \"FinalizeLeaseUntil\" = now() - interval '10 minutes' WHERE \"Id\" = '{upload.UploadId}'");

        await ExpireAsync(w);

        Assert.Equal("Received", await w.StateAsync(upload.UploadId));
        using var finalize = await client.Http.PostAsync($"/api/uploads/{upload.UploadId}/finalize", null);
        Assert.Equal(HttpStatusCode.OK, finalize.StatusCode);
        Assert.Equal("Committed", await w.StateAsync(upload.UploadId));
    }

    [Fact]
    public async Task A_Finalizing_upload_with_the_lease_expired_and_no_staging_fails_with_finalize_timeout()
    {
        var (w, _, _, upload) = await ReceivingAsync();
        await using var _w = w;
        File.Delete(Assert.Single(StagingFiles(w)));
        await w.ScalarAsync($"UPDATE {Uploads} SET \"State\" = 'Finalizing', \"FinalizeToken\" = 'AAAAAAAAAAAAAAAAAAAAAA', \"FinalizeLeaseUntil\" = now() - interval '10 minutes' WHERE \"Id\" = '{upload.UploadId}'");

        await ExpireAsync(w);

        Assert.Equal("Failed", await w.StateAsync(upload.UploadId));
        Assert.Equal("finalize_timeout", await w.ScalarAsync($"SELECT \"FailureCode\" FROM {Uploads} WHERE \"Id\" = '{upload.UploadId}'"));
    }

    [Fact]
    public async Task A_Received_upload_idle_for_25_hours_fails_with_finalize_timeout_publishes_UploadFailed_and_a_new_resource_is_410_upload_gone()
    {
        var (w, client, _, upload) = await ReceivingAsync();
        await using var _w = w;
        await w.ScalarAsync($"UPDATE {Uploads} SET \"State\" = 'Received', \"LastActivityAt\" = now() - interval '25 hours' WHERE \"Id\" = '{upload.UploadId}'");

        await ExpireAsync(w);

        Assert.Equal("Failed", await w.StateAsync(upload.UploadId));
        Assert.Equal("finalize_timeout", await w.ScalarAsync($"SELECT \"FailureCode\" FROM {Uploads} WHERE \"Id\" = '{upload.UploadId}'"));
        var failed = Assert.Single(w.Events.Published.OfType<DeviceCloud.Ingest.Contracts.UploadFailed>());
        Assert.Equal("finalize_timeout", failed.Code);
        using var create = await client.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));
        await TusWorld.AssertProblemAsync(create, HttpStatusCode.Gone, "upload_gone");
    }

    [Fact]
    public async Task A_Ready_upload_registered_8_days_ago_is_Cancelled_with_grant_expired_and_one_of_6_days_is_not_touched()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var old = await w.RegisterAsync(w.Movil, 1000);
        var recent = await w.RegisterAsync(w.Movil, 1000);
        await Backdate(w, old.UploadId, "CreatedAt", "8 days");
        await Backdate(w, recent.UploadId, "CreatedAt", "6 days");

        await ExpireAsync(w);

        Assert.Equal("Cancelled", await w.StateAsync(old.UploadId));
        Assert.Equal("grant_expired", await w.ScalarAsync($"SELECT \"CancelReason\" FROM {Uploads} WHERE \"Id\" = '{old.UploadId}'"));
        Assert.Equal("Ready", await w.StateAsync(recent.UploadId));
    }

    [Fact]
    public async Task An_orphan_staging_file_of_2_hours_is_deleted_and_the_staging_of_a_live_upload_or_a_young_orphan_is_not_touched()
    {
        var (w, _, _, upload) = await ReceivingAsync();
        await using var _w = w;
        var live = Assert.Single(StagingFiles(w));
        File.SetLastWriteTimeUtc(live, DateTime.UtcNow.AddHours(-3));
        var oldOrphan = Path.Combine(w.StagingRoot, "orphan-old");
        var youngOrphan = Path.Combine(w.StagingRoot, "orphan-young");
        await File.WriteAllBytesAsync(oldOrphan, [1, 2, 3]);
        await File.WriteAllBytesAsync(youngOrphan, [1, 2, 3]);
        File.SetLastWriteTimeUtc(oldOrphan, DateTime.UtcNow.AddHours(-2));

        var outcome = await RunAsync<CleanStagingPass>(w);

        Assert.Equal(MaintenanceOutcome.Succeeded, outcome);
        Assert.False(File.Exists(oldOrphan));
        Assert.True(File.Exists(youngOrphan));
        Assert.True(File.Exists(live));
        Assert.Equal("Receiving", await w.StateAsync(upload.UploadId));
    }

    [Fact]
    public async Task Each_pass_leaves_a_Succeeded_run_record_with_its_statistics()
    {
        var (w, _, _, upload) = await ReceivingAsync();
        await using var _w = w;
        await Backdate(w, upload.UploadId, "LastActivityAt", "25 hours");

        await ExpireAsync(w);
        await RunAsync<CleanStagingPass>(w);

        Assert.Equal("Succeeded", await w.ScalarAsync("SELECT \"Status\" FROM ingest.ingest_maintenance_runs WHERE \"Kind\" = 'ExpireUploads'"));
        Assert.Equal("1", (await w.ScalarAsync("SELECT \"Stats\"->>'returnedToReady' FROM ingest.ingest_maintenance_runs WHERE \"Kind\" = 'ExpireUploads'"))?.ToString());
        Assert.Equal("Succeeded", await w.ScalarAsync("SELECT \"Status\" FROM ingest.ingest_maintenance_runs WHERE \"Kind\" = 'CleanStaging'"));
    }

    private static async Task<byte[]> ReadAsync(Stream source)
    {
        await using var _ = source;
        using var memory = new MemoryStream();
        await source.CopyToAsync(memory);
        return memory.ToArray();
    }
}
