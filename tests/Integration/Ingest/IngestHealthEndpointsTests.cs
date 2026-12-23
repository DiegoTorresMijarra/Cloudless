using System.Net;
using System.Text.Json;
using DeviceCloud.Ingest.Application.Maintenance;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Integration.Tests.Ingest.Tus;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Ingest;

/// <summary>Issue 0150 (ingest.md 12.11), integration layer (ADR-0017): the staging panel over PostgreSQL, the local disk and HTTP.</summary>
public sealed class IngestHealthEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Endpoint = "/api/admin/health/ingest";
    private const long Mb = 1_000_000;

    private static async Task<string> SignInAsync(TusWorld w, string name, IdentityRole role)
    {
        await SeedUserAsync(w.Host, name, role);
        return await LoginAsync(w.Host, name);
    }

    // Escenarios: espacio libre y comprometido del staging con subidas abiertas; trabajos de mantenimiento de Ingest
    [Fact]
    public async Task The_superadmin_reads_the_staging_the_open_uploads_and_the_maintenance_of_Ingest()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var root = await SignInAsync(w, "root", IdentityRole.Superadmin);
        // One Receiving and one Ready upload of each class: only the Receiving ones are open (ingest.md 12.11).
        var (_, backupReceiving) = await w.CreateAsync(w.Client(w.MovilToken), w.Movil, 100 * Mb);
        var backupReady = await w.RegisterAsync(w.Movil, 200 * Mb);
        var interactiveReceiving = await InteractiveTusTests.RegisterAsync(w, 10, name: "a.jpg");
        using (var created = await w.Client(w.LuciaPwa, protocol: null).CreateAsync("/uploads", 10, new Dictionary<string, string> { ["uploadId"] = interactiveReceiving.UploadId }))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var interactiveReady = await InteractiveTusTests.RegisterAsync(w, 20, name: "b.jpg");
        Assert.Equal("Receiving", await w.StateAsync(backupReceiving.UploadId));
        Assert.Equal("Ready", await w.StateAsync(backupReady.UploadId));
        Assert.Equal("Receiving", await w.StateAsync(interactiveReceiving.UploadId));
        Assert.Equal("Ready", await w.StateAsync(interactiveReady.UploadId));

        var response = await SendAsync(w.Host, HttpMethod.Get, Endpoint, null, root);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode} {text}");
        var body = JsonDocument.Parse(text).RootElement;

        var staging = body.GetProperty("staging");
        Assert.True(staging.GetProperty("totalBytes").GetInt64() > 0);
        Assert.InRange(staging.GetProperty("freeBytes").GetInt64(), 1, staging.GetProperty("totalBytes").GetInt64());
        Assert.Equal(100 * Mb + 10, staging.GetProperty("committedBytes").GetInt64());
        Assert.True(staging.GetProperty("minFreeBytes").GetInt64() > 0);
        Assert.Equal(1, body.GetProperty("openUploads").GetProperty("backup").GetInt32());
        Assert.Equal(1, body.GetProperty("openUploads").GetProperty("interactive").GetInt32());
        Assert.Equal(["expire-uploads", "clean-staging"], body.GetProperty("maintenance").EnumerateArray().Select(m => m.GetProperty("kind").GetString()));
        Assert.DoesNotContain(w.StagingRoot, text);
        Assert.DoesNotContain("/DCIM", text);
    }

    // Escenario: un admin no lee los paneles
    [Fact]
    public async Task An_admin_gets_403_superadmin_required_and_the_denial_is_audited()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var marta = await SignInAsync(w, "marta", IdentityRole.Admin);

        var response = await SendAsync(w.Host, HttpMethod.Get, Endpoint, null, marta);

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.Forbidden, "superadmin_required");
        Assert.Equal(1L, await w.ScalarAsync("SELECT count(*) FROM audit.audit_entries WHERE \"Action\" = 'ingest.access.denied' AND \"Outcome\" = 'Denied' AND \"Details\"->'data'->>'operation' = 'health.get' AND \"Details\"->'data'->>'reason' = 'superadmin_required'"));
    }
}
