using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0060 (scenarios 5 to 8): the maintenance endpoints with the real Host, PostgreSQL and the principals of E1 (ADR-0017, integration layer).</summary>
public sealed class MaintenanceEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"maintenance_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, configureServices: null);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task<List<string>> AuditActionsAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        return (await audit.Entries.AsNoTracking().OrderBy(e => e.At).Select(e => e.Action).ToListAsync());
    }

    private static async Task<JsonElement> WaitForRunAsync(OidcTestHost host, string token, string kind, Guid runId)
    {
        for (var i = 0; i < 100; i++)
        {
            var list = await SendAsync(host, HttpMethod.Get, $"/api/admin/storage/maintenance?kind={kind}", null, token);
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var run = (await JsonAsync(list)).EnumerateArray().FirstOrDefault(r => r.GetProperty("id").GetGuid() == runId);
            if (run.ValueKind == JsonValueKind.Object && run.GetProperty("status").GetString() != "Running")
                return run;
            await Task.Delay(100);
        }
        throw new TimeoutException("The maintenance run did not finish.");
    }

    // Escenario: lanzar un trabajo a mano
    [Fact]
    public async Task The_superadmin_launches_a_run_gets_202_with_its_id_and_it_finishes_and_is_audited()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var token = await LoginAsync(host, "root");

        var response = await SendAsync(host, HttpMethod.Post, "/api/admin/storage/maintenance/retention", null, token);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var runId = (await JsonAsync(response)).GetProperty("runId").GetGuid();
        var run = await WaitForRunAsync(host, token, "retention", runId);
        Assert.Equal("Succeeded", run.GetProperty("status").GetString());
        Assert.Equal("retention", run.GetProperty("kind").GetString());
        Assert.Equal(0, run.GetProperty("stats").GetProperty("versionsPurged").GetInt64());
        Assert.Contains("storage.maintenance.triggered", await AuditActionsAsync(host));
    }

    // Escenario: una ejecucion solapada
    [Fact]
    public async Task A_launch_while_the_same_kind_is_running_is_409_maintenance_already_running()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var token = await LoginAsync(host, "root");
        await using var scope = host.Factory.Services.CreateAsyncScope();
        await using var held = await scope.ServiceProvider.GetRequiredService<IMaintenanceLock>().TryAcquireAsync(MaintenanceKind.Retention, default);
        Assert.NotNull(held);

        var retention = await SendAsync(host, HttpMethod.Post, "/api/admin/storage/maintenance/retention", null, token);
        var usage = await SendAsync(host, HttpMethod.Post, "/api/admin/storage/maintenance/usage", null, token);

        Assert.Equal((HttpStatusCode.Conflict, "maintenance_already_running"), (retention.StatusCode, await CodeAsync(retention)));
        Assert.Equal(HttpStatusCode.Accepted, usage.StatusCode);
    }

    // Escenario: un admin no puede lanzarlo
    [Fact]
    public async Task An_admin_gets_403_and_the_denial_is_audited_and_nothing_runs()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "ana", IdentityRole.Admin);
        var token = await LoginAsync(host, "ana");

        var post = await SendAsync(host, HttpMethod.Post, "/api/admin/storage/maintenance/retention", null, token);
        var get = await SendAsync(host, HttpMethod.Get, "/api/admin/storage/maintenance", null, token);

        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);
        var actions = await AuditActionsAsync(host);
        Assert.Contains("storage.access.denied", actions);
        Assert.DoesNotContain("storage.maintenance.triggered", actions);
    }

    // Issue 0063, escenario: lanzamiento manual denegado
    [Fact]
    public async Task An_admin_cannot_launch_gc_and_the_superadmin_can()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "ana", IdentityRole.Admin);
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var adminToken = await LoginAsync(host, "ana");
        var rootToken = await LoginAsync(host, "root");

        var denied = await SendAsync(host, HttpMethod.Post, "/api/admin/storage/maintenance/gc", null, adminToken);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var actionsAfterDenial = await AuditActionsAsync(host);
        Assert.Contains("storage.access.denied", actionsAfterDenial);
        Assert.DoesNotContain("storage.maintenance.triggered", actionsAfterDenial);

        var accepted = await SendAsync(host, HttpMethod.Post, "/api/admin/storage/maintenance/gc", null, rootToken);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var run = await WaitForRunAsync(host, rootToken, "gc", (await JsonAsync(accepted)).GetProperty("runId").GetGuid());
        Assert.Equal("gc", run.GetProperty("kind").GetString());
        Assert.Equal("Succeeded", run.GetProperty("status").GetString());
        Assert.Equal(0, run.GetProperty("stats").GetProperty("blobsDeleted").GetInt64());
    }

    // Issue 0102, escenario: caducar reservas a mano (kind reservations)
    [Fact]
    public async Task An_admin_cannot_launch_the_reservations_pass_and_the_superadmin_can()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "ana", IdentityRole.Admin);
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var adminToken = await LoginAsync(host, "ana");
        var rootToken = await LoginAsync(host, "root");

        var denied = await SendAsync(host, HttpMethod.Post, "/api/admin/storage/maintenance/reservations", null, adminToken);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Contains("storage.access.denied", await AuditActionsAsync(host));

        var accepted = await SendAsync(host, HttpMethod.Post, "/api/admin/storage/maintenance/reservations", null, rootToken);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var run = await WaitForRunAsync(host, rootToken, "reservations", (await JsonAsync(accepted)).GetProperty("runId").GetGuid());
        Assert.Equal("reservations", run.GetProperty("kind").GetString());
        Assert.Equal("Succeeded", run.GetProperty("status").GetString());
        Assert.Equal(0, run.GetProperty("stats").GetProperty("released").GetInt64());
    }

    // Escenario: un tipo de trabajo desconocido
    [Fact]
    public async Task An_unknown_kind_is_404_and_no_run_is_stored()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var token = await LoginAsync(host, "root");

        var response = await SendAsync(host, HttpMethod.Post, "/api/admin/storage/maintenance/defrag", null, token);
        var list = await SendAsync(host, HttpMethod.Get, "/api/admin/storage/maintenance?kind=retention", null, token);

        Assert.Equal((HttpStatusCode.NotFound, "maintenance_kind_not_found"), (response.StatusCode, await CodeAsync(response)));
        Assert.Empty((await JsonAsync(list)).EnumerateArray());
    }

    [Fact]
    public async Task The_list_names_the_kind_the_way_the_API_does_and_an_unknown_kind_filter_is_404()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var token = await LoginAsync(host, "root");

        var all = await SendAsync(host, HttpMethod.Get, "/api/admin/storage/maintenance", null, token);
        var unknown = await SendAsync(host, HttpMethod.Get, "/api/admin/storage/maintenance?kind=defrag", null, token);

        Assert.All((await JsonAsync(all)).EnumerateArray(), r => Assert.Contains(r.GetProperty("kind").GetString(), new[] { "retention", "usage", "reconcile" }));
        Assert.Equal((HttpStatusCode.NotFound, "maintenance_kind_not_found"), (unknown.StatusCode, await CodeAsync(unknown)));
    }
}
