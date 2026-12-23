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
        var tus = w.Client(w.MovilToken);
        await w.CreateAsync(tus, w.Movil, 100 * Mb);
        await w.CreateAsync(tus, w.Movil, 200 * Mb);
        var interactive = await SendAsync(w.Host, HttpMethod.Post, "/api/uploads/interactive", new
        {
            parentNodeId = w.PersonalRoot,
            items = new[] { new { clientKey = "a", relativePath = "a.jpg", size = 10, mtime = "2026-11-30T12:00:00Z", namePolicy = "AddVersion" } },
        }, w.LuciaPwa);
        Assert.True(interactive.IsSuccessStatusCode, await interactive.Content.ReadAsStringAsync());

        var response = await SendAsync(w.Host, HttpMethod.Get, Endpoint, null, root);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode} {text}");
        var body = JsonDocument.Parse(text).RootElement;

        var staging = body.GetProperty("staging");
        Assert.True(staging.GetProperty("totalBytes").GetInt64() > 0);
        Assert.InRange(staging.GetProperty("freeBytes").GetInt64(), 1, staging.GetProperty("totalBytes").GetInt64());
        Assert.Equal(300 * Mb, staging.GetProperty("committedBytes").GetInt64());
        Assert.True(staging.GetProperty("minFreeBytes").GetInt64() > 0);
        Assert.Equal(2, body.GetProperty("openUploads").GetProperty("backup").GetInt32());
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
