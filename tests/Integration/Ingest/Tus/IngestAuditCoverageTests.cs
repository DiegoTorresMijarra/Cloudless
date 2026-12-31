using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Tests.Tus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>Issue 0128 (ingest.md 7.4): every Ingest audit action is provoked over HTTP and its principal, outcome and details are checked; none carries content, paths or hashes.</summary>
public sealed class IngestAuditCoverageTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static async Task<AuditEntry> EntryAsync(TusWorld w, string action)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var all = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == action).ToListAsync();
        return Assert.Single(all);
    }

    private static JsonElement Data(AuditEntry entry) => JsonDocument.Parse(entry.DetailsJson).RootElement.GetProperty("data");

    private static Task<HttpResponseMessage> UploadAllAsync(TusTestClient client, Uri location, TusWorld.Registered upload) =>
        client.PatchAsync(location, 0, upload.Data.OpenAt(0), upload.Grant.Size);

    [Fact]
    public async Task ingest_upload_failed_is_audited_for_the_Device_with_failure_uploadId_and_size_and_no_code()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "d", baseNode: w.PersonalRoot);
        using var created = await client.CreateAsync("/uploads", 4096, TusWorld.Metadata(upload));
        using var response = await UploadAllAsync(client, new Uri(client.Http.BaseAddress!, created.Headers.Location!), upload);
        await TusWorld.AssertProblemAsync(response, HttpStatusCode.Forbidden, "node_action_denied");

        var entry = await EntryAsync(w, IngestAuditActions.Failed);

        Assert.Equal("Device", entry.PrincipalType);
        Assert.Equal(w.Movil, entry.PrincipalId);
        Assert.Equal("Failed", entry.Outcome, ignoreCase: true);
        var data = Data(entry);
        Assert.Equal("denied", data.GetProperty("failure").GetString());
        Assert.Equal(upload.UploadId.ToString(), data.GetProperty("uploadId").GetString());
        Assert.Equal("4096", data.GetProperty("size").ToString());
        Assert.False(data.TryGetProperty("code", out _));
    }

    [Fact]
    public async Task ingest_upload_hash_mismatch_is_audited_for_the_Device_without_the_hash()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 4096, name: "h", sha256: new string('a', 64));
        using var created = await client.CreateAsync("/uploads", 4096, TusWorld.Metadata(upload));
        using var response = await UploadAllAsync(client, new Uri(client.Http.BaseAddress!, created.Headers.Location!), upload);
        await TusWorld.AssertProblemAsync(response, (HttpStatusCode)460, "hash_mismatch");

        var entry = await EntryAsync(w, IngestAuditActions.HashMismatch);

        Assert.Equal("Device", entry.PrincipalType);
        Assert.Equal(w.Movil, entry.PrincipalId);
        Assert.Equal("Failed", entry.Outcome, ignoreCase: true);
        Assert.Equal("hash_mismatch", Data(entry).GetProperty("failure").GetString());
        Assert.Equal(upload.UploadId.ToString(), Data(entry).GetProperty("uploadId").GetString());
        Assert.DoesNotContain(new string('a', 64), entry.DetailsJson);
    }

    [Fact]
    public async Task ingest_upload_metadata_mismatch_is_audited_as_failed_for_the_Device_without_the_hash()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, 1000);
        var metadata = TusWorld.Metadata(upload);
        metadata["sha256"] = "sha256:" + new string('b', 64);
        using var response = await client.CreateAsync("/uploads", 1000, metadata);
        await TusWorld.AssertProblemAsync(response, HttpStatusCode.BadRequest, "upload_metadata_mismatch");

        var entry = await EntryAsync(w, IngestAuditActions.MetadataMismatch);

        Assert.Equal("Device", entry.PrincipalType);
        Assert.Equal(w.Movil, entry.PrincipalId);
        Assert.Equal("Failed", entry.Outcome, ignoreCase: true);
        Assert.Contains("sha256", entry.DetailsJson);
        Assert.DoesNotContain(new string('b', 64), entry.DetailsJson);
    }

    [Fact]
    public async Task ingest_access_denied_for_another_Device_is_one_aggregated_Denied_entry_with_the_reason()
    {
        await using var w = await TusWorld.StartAsync(fixture, clock: new MidWindowClock());
        var pc = w.Client(w.PcToken);
        var upload = await w.RegisterAsync(w.Movil, 1000);
        for (var i = 0; i < 5; i++)
        {
            using var response = await pc.CreateAsync("/uploads", 1000, TusWorld.Metadata(upload));
            await TusWorld.AssertProblemAsync(response, HttpStatusCode.NotFound, "upload_not_found");
        }

        var entry = await EntryAsync(w, IngestAuditActions.AccessDenied);

        Assert.Equal("Device", entry.PrincipalType);
        Assert.Equal(w.Pc, entry.PrincipalId);
        Assert.Equal("Denied", entry.Outcome, ignoreCase: true);
        Assert.Equal(5, entry.RepeatCount);
        Assert.Equal("upload_not_owned", Data(entry).GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Upload_expiry_is_not_audited_by_the_maintenance_jobs()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var upload = await w.RegisterAsync(w.Movil, 1000);
        await w.ScalarAsync($"UPDATE ingest.uploads SET \"State\" = 'Received', \"LastActivityAt\" = now() - interval '30 days' WHERE \"Id\" = '{upload.UploadId}'");
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<DeviceCloud.Ingest.Application.Maintenance.ExpireInactiveUploadsPass>().RunAsync(default);
        Assert.Equal("Failed", Convert.ToString(await w.ScalarAsync($"SELECT \"State\" FROM ingest.uploads WHERE \"Id\" = '{upload.UploadId}'")));
        Assert.DoesNotContain(await w.AuditAsync(), a => a.Action.StartsWith("ingest.", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_Ingest_audit_action_has_a_test_in_this_class()
    {
        var constants = typeof(IngestAuditActions).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToHashSet();
        Assert.Equal(["ingest.access.denied", "ingest.upload.failed", "ingest.upload.hash_mismatch", "ingest.upload.metadata_mismatch"], constants.Order().ToArray());
    }
}
