using System.Net;
using System.Text.Json;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Backup.Infrastructure;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using UserId = DeviceCloud.Identity.Domain.UserId;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0127 (backup.md 7.1, Q82), integration layer (ADR-0017): PWA reads of Runs, incidents and Device status, and cancel by managers over HTTP with PostgreSQL.</summary>
public sealed class RunQueriesHttpTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required string Database { get; init; }
        public required Guid Lucia { get; init; }
        public required Guid LuciaRoot { get; init; }
        public required string LuciaPwa { get; init; }
        public required Guid Device { get; init; }
        public required string DeviceToken { get; init; }
        public required ScriptedBackupLockHook Hook { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync(Dictionary<string, string>? extra = null, Action<IServiceCollection>? configure = null)
    {
        var database = $"rq_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var hook = new ScriptedBackupLockHook();
        var settings = new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" };
        foreach (var (k, v) in extra ?? []) settings[k] = v;
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: settings, configureServices: s =>
        {
            s.RemoveAll<IBackupLockHook>();
            s.AddSingleton<IBackupLockHook>(hook);
            configure?.Invoke(s);
        });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var root = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value);
        var device = Guid.NewGuid();
        return new World
        {
            Host = host, Database = database, Lucia = lucia, LuciaRoot = root, LuciaPwa = await LoginAsync(host, "lucia"), Device = device,
            DeviceToken = await host.MintAsync("device", userId: lucia, deviceId: device), Hook = hook,
        };
    }

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static object Body(Guid device, Guid target, string name = "Fotos", string source = "DCIM", object? schedule = null) => new
    {
        deviceId = device, name, targetFolderId = target,
        sources = new[] { new { name = source, clientPath = "/storage/emulated/0/" + source } },
        schedule = schedule ?? new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
        deleteMode = "keep",
    };

    private static async Task<Guid> FolderAsync(World w, string bearer, Guid parent, string name)
    {
        var response = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await JsonAsync(response)).GetProperty("code").GetString());
    }

    private static async Task<List<(string Action, string Outcome, string Details)>> AuditAsync(OidcTestHost host)
    {
        var entries = await InScopeAsync(host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync());
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!, e.DetailsJson)).ToList();
    }

    private static async Task<int> DeviceRootCountAsync(World w)
    {
        await using var connection = new NpgsqlConnection(w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]);
        await connection.OpenAsync();
        await using var count = new NpgsqlCommand("SELECT count(*) FROM storage.nodes WHERE \"DeviceId\" = @d AND \"Kind\" = 'DeviceRoot'", connection);
        count.Parameters.AddWithValue("d", w.Device);
        return (int)(long)(await count.ExecuteScalarAsync())!;
    }

    private static async Task<JsonElement> CreateOkAsync(World w, object body)
    {
        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", body, w.LuciaPwa);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonAsync(response);
    }

    private static Task<HttpResponseMessage> PutAsync(World w, Guid job, object body, string? ifMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/backup/jobs/{job}") { Content = System.Net.Http.Json.JsonContent.Create(body) };
        request.Headers.Authorization = new("Bearer", w.LuciaPwa);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return w.Host.SecureClient().SendAsync(request);
    }


    private static Task<HttpResponseMessage> DeviceAsync(World w, HttpMethod method, string path, object? body, string? bearer = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", bearer ?? w.DeviceToken);
        request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return w.Host.SecureClient().SendAsync(request);
    }

    private static Task<HttpResponseMessage> OpenAsync(World w, Guid job, string trigger = "manual", string? bearer = null) =>
        DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId = job, trigger }, bearer);

    private static async Task<Guid> JobAsync(World w, string name = "Fotos") =>
        (await CreateOkAsync(w, Body(w.Device, w.LuciaRoot, name, name))).GetProperty("id").GetGuid();


    private static async Task<Guid> OpenRunAsync(World w, Guid job)
    {
        var response = await OpenAsync(w, job);
        var body = await JsonAsync(response);
        Assert.True(response.IsSuccessStatusCode, body.ToString());
        return body.GetProperty("id").GetGuid();
    }

    private static async Task<string> AdminAsync(World w, string name, bool manages)
    {
        var admin = await SeedUserAsync(w.Host, name, IdentityRole.Admin);
        if (manages) await AssignAsync(w.Host, admin, new UserId(w.Lucia));
        return await LoginAsync(w.Host, name);
    }

    private static Task<HttpResponseMessage> GetAsync(World w, string path, string bearer) => SendAsync(w.Host, HttpMethod.Get, path, null, bearer);

    private static async Task<NpgsqlConnection> ConnectionAsync(World w)
    {
        var connection = new NpgsqlConnection(w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<bool> IsActiveAsync(World w, Guid run)
    {
        await using var connection = await ConnectionAsync(w);
        return (bool)(await new NpgsqlCommand($"SELECT \"FinishedAt\" IS NULL FROM backup.backup_runs WHERE \"Id\" = '{run}'", connection).ExecuteScalarAsync())!;
    }

    private static async Task FinishAsync(World w, Guid run)
    {
        Assert.Equal(HttpStatusCode.NoContent, (await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{run}/cancel", new { failed = false })).StatusCode);
    }

    // Escenario: el propietario ve sus Ejecuciones
    [Fact]
    public async Task The_owner_lists_the_Runs_of_a_Job_newest_first_with_state_and_stats_and_pages_them()
    {
        await using var w = await StartAsync();
        var job = await JobAsync(w);
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var id = await OpenRunAsync(w, job);
            await FinishAsync(w, id);
            ids.Add(id);
        }

        var response = await GetAsync(w, $"/api/backup/jobs/{job}/runs", w.LuciaPwa);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(3, items.Count);
        ids.Reverse();
        Assert.Equal(ids, items.Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal("cancelled", items[0].GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Object, items[0].GetProperty("stats").ValueKind);
        Assert.True(items[0].GetProperty("stats").TryGetProperty("uploaded", out _));

        var first = await JsonAsync(await GetAsync(w, $"/api/backup/jobs/{job}/runs?limit=2", w.LuciaPwa));
        Assert.Equal(2, first.GetProperty("items").GetArrayLength());
        var cursor = first.GetProperty("nextCursor").GetString()!;
        var secondResponse = await GetAsync(w, $"/api/backup/jobs/{job}/runs?limit=2&cursor={Uri.EscapeDataString(cursor)}", w.LuciaPwa);
        Assert.True(secondResponse.IsSuccessStatusCode, secondResponse.StatusCode + " " + await secondResponse.Content.ReadAsStringAsync());
        var second = await JsonAsync(secondResponse);
        Assert.Equal(ids[2], second.GetProperty("items")[0].GetProperty("id").GetGuid());
        await AssertErrorAsync(await GetAsync(w, $"/api/backup/jobs/{job}/runs?cursor=zzz", w.LuciaPwa), HttpStatusCode.BadRequest, "invalid_cursor");
        await AssertErrorAsync(await GetAsync(w, $"/api/backup/jobs/{Guid.NewGuid()}/runs", w.LuciaPwa), HttpStatusCode.NotFound, "job_not_found");
    }

    // Escenario: informe con incidencias
    [Fact]
    public async Task The_incidents_of_a_Run_come_without_clientPath_and_with_the_truncation_flag()
    {
        await using var w = await StartAsync();
        var run = await OpenRunAsync(w, await JobAsync(w));
        await InScopeAsync(w.Host, async sp =>
        {
            await sp.GetRequiredService<IRunPlanRepository>().AddIssuesAsync(new BackupRunId(run),
            [
                new RunIssue { RunId = new BackupRunId(run), Seq = 1, SourceName = "DCIM", RelativePath = "a/b.jpg", Code = "client_read_error", Severity = DeviceCloud.Backup.Domain.IssueSeverity.Error, At = DateTimeOffset.UtcNow },
                new RunIssue { RunId = new BackupRunId(run), Seq = 2, SourceName = "DCIM", RelativePath = "c.jpg", Code = "client_symlink_skipped", Severity = DeviceCloud.Backup.Domain.IssueSeverity.Warning, At = DateTimeOffset.UtcNow },
            ], 1000, default);
            return 0;
        });

        var response = await GetAsync(w, $"/api/backup/runs/{run}/issues", w.LuciaPwa);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal("DCIM", items[0].GetProperty("source").GetString());
        Assert.Equal("a/b.jpg", items[0].GetProperty("path").GetString());
        Assert.Equal("client_read_error", items[0].GetProperty("code").GetString());
        Assert.Equal("error", items[0].GetProperty("severity").GetString());
        Assert.All(items, i => Assert.False(i.TryGetProperty("clientPath", out _)));
        Assert.False(body.GetProperty("truncated").GetBoolean());
        await AssertErrorAsync(await GetAsync(w, $"/api/backup/runs/{Guid.NewGuid()}/issues", w.LuciaPwa), HttpStatusCode.NotFound, "run_not_found");
    }

    // Escenario: panel de estado del Dispositivo
    [Fact]
    public async Task The_Device_status_panel_gives_the_last_contact_and_each_Job_with_its_last_Run()
    {
        await using var w = await StartAsync();
        var first = await JobAsync(w, "Fotos");
        var second = await JobAsync(w, "Docs");
        var run = await OpenRunAsync(w, first);
        await FinishAsync(w, run);

        Assert.Equal(HttpStatusCode.OK, (await DeviceAsync(w, HttpMethod.Get, "/api/backup/device/jobs", null)).StatusCode);
        var response = await GetAsync(w, $"/api/backup/devices/{w.Device}/status", w.LuciaPwa);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(JsonValueKind.String, body.GetProperty("lastContactAt").ValueKind);
        Assert.Equal(1, body.GetProperty("protocolVersion").GetInt32());
        var jobs = body.GetProperty("jobs").EnumerateArray().ToDictionary(j => j.GetProperty("id").GetGuid());
        Assert.Equal(2, jobs.Count);
        Assert.Equal(run, jobs[first].GetProperty("lastRun").GetProperty("runId").GetGuid());
        Assert.Equal("Fotos", jobs[first].GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, jobs[second].GetProperty("lastRun").ValueKind);
        Assert.True(jobs[second].TryGetProperty("overdueSince", out _));
    }

    // Escenario: permiso denegado a un admin que no gestiona al usuario (+ Device status ajeno)
    [Fact]
    public async Task An_admin_that_does_not_manage_the_user_is_user_not_manageable_and_audited()
    {
        await using var w = await StartAsync();
        await JobAsync(w);
        var admin = await AdminAsync(w, "ana", manages: false);

        await AssertErrorAsync(await GetAsync(w, $"/api/backup/jobs?userId={w.Lucia}", admin), HttpStatusCode.Forbidden, "user_not_manageable");

        Assert.Contains(await AuditAsync(w.Host), a => a.Action == "backup.access.denied");
        await AssertErrorAsync(await GetAsync(w, $"/api/backup/devices/{w.Device}/status", admin), HttpStatusCode.NotFound, "device_not_found");
    }

    // Escenario: un admin gestor lee
    [Fact]
    public async Task A_managing_admin_reads_the_Jobs_Runs_and_status_of_the_user()
    {
        await using var w = await StartAsync();
        var job = await JobAsync(w);
        var run = await OpenRunAsync(w, job);
        var admin = await AdminAsync(w, "ana", manages: true);

        var jobs = await GetAsync(w, $"/api/backup/jobs?userId={w.Lucia}", admin);
        Assert.Equal(HttpStatusCode.OK, jobs.StatusCode);
        Assert.Equal(job, (await JsonAsync(jobs))[0].GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(w, $"/api/backup/jobs/{job}/runs", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(w, $"/api/backup/runs/{run}", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(w, $"/api/backup/runs/{run}/issues", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(w, $"/api/backup/devices/{w.Device}/status", admin)).StatusCode);
    }

    // Escenario: el admin gestor no ve las rutas locales (N17)
    [Fact]
    public async Task A_managing_admin_does_not_see_the_client_paths_but_the_owner_does()
    {
        await using var w = await StartAsync();
        var job = await JobAsync(w);
        var admin = await AdminAsync(w, "ana", manages: true);

        var seen = await JsonAsync(await GetAsync(w, $"/api/backup/jobs/{job}", admin));
        Assert.False(seen.GetProperty("sources")[0].TryGetProperty("clientPath", out _), seen.ToString());
        Assert.Equal("Fotos", seen.GetProperty("sources")[0].GetProperty("name").GetString());

        var own = await JsonAsync(await GetAsync(w, $"/api/backup/jobs/{job}", w.LuciaPwa));
        Assert.Equal("/storage/emulated/0/Fotos", own.GetProperty("sources")[0].GetProperty("clientPath").GetString());
    }

    // Escenario: error, un admin gestor no puede cancelar
    [Fact]
    public async Task A_managing_admin_cannot_cancel_a_Run_it_is_run_not_manageable_audited_and_the_Run_stays_active()
    {
        await using var w = await StartAsync();
        var run = await OpenRunAsync(w, await JobAsync(w));
        var admin = await AdminAsync(w, "ana", manages: true);

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/runs/{run}/cancel", null, admin), HttpStatusCode.Forbidden, "run_not_manageable");

        Assert.True(await IsActiveAsync(w, run));
        Assert.Contains(await AuditAsync(w.Host), a => a.Action == "backup.access.denied");
    }

    // Escenario: el superadmin cancela una Ejecucion ajena para liberar cuota (Q82)
    [Fact]
    public async Task The_superadmin_cancels_a_foreign_Run_with_the_extra_audit_and_the_end_reason()
    {
        await using var w = await StartAsync();
        var run = await OpenRunAsync(w, await JobAsync(w));
        await SeedUserAsync(w.Host, "root", IdentityRole.Superadmin);
        var root = await LoginAsync(w.Host, "root");

        var cancel = await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/runs/{run}/cancel", null, root);

        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        Assert.False(await IsActiveAsync(w, run));
        Assert.Equal("cancelled", await StateTextAsync(w, run));
        Assert.Equal("cancelled_by_superadmin", await EndReasonAsync(w, run));
        var audit = await AuditAsync(w.Host);
        Assert.Single(audit, a => a.Action == "backup.run.finished");
        var extra = Assert.Single(audit, a => a.Action == "backup.run.cancelled_by_superadmin");
        Assert.Equal("succeeded", extra.Outcome, ignoreCase: true);
        var details = JsonDocument.Parse(extra.Details).RootElement;
        var data = details.GetProperty("data");
        Assert.True(data.TryGetProperty("reservedBytes", out _), extra.Details);
        Assert.Equal(w.Device, Guid.Parse(data.GetProperty("deviceId").GetString()!));
        await using var connection = await ConnectionAsync(w);
        await using var row = new NpgsqlCommand("SELECT \"TargetId\", \"SpaceId\" IS NOT NULL FROM audit.audit_entries WHERE \"Action\" = 'backup.run.cancelled_by_superadmin'", connection);
        await using var reader = await row.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(w.Lucia, reader.GetGuid(0));
        Assert.True(reader.GetBoolean(1));
    }

    private static async Task<string> StateTextAsync(World w, Guid run)
    {
        await using var connection = await ConnectionAsync(w);
        return (string)(await new NpgsqlCommand($"SELECT lower(\"State\"::text) FROM backup.backup_runs WHERE \"Id\" = '{run}'", connection).ExecuteScalarAsync())!;
    }

    private static async Task<string?> EndReasonAsync(World w, Guid run)
    {
        await using var connection = await ConnectionAsync(w);
        return (string?)await new NpgsqlCommand($"SELECT \"EndReason\" FROM backup.backup_runs WHERE \"Id\" = '{run}'", connection).ExecuteScalarAsync();
    }

    // Escenario: el superadmin cancela una Ejecucion de su propio Dispositivo
    [Fact]
    public async Task The_superadmin_cancelling_a_Run_of_his_own_Device_is_a_normal_cancel()
    {
        await using var w = await StartAsync();
        var root = await SeedUserAsync(w.Host, "root", IdentityRole.Superadmin);
        var rootBearer = await LoginAsync(w.Host, "root");
        var rootSpace = await InScopeAsync(w.Host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(root.Value, default))!.RootNodeId.Value);
        var device = Guid.NewGuid();
        var deviceToken = await w.Host.MintAsync("device", userId: root.Value, deviceId: device);
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(device, rootSpace, "Servidor", "SRV"), rootBearer);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var job = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var open = await DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId = job, trigger = "manual" }, deviceToken);
        var run = (await JsonAsync(open)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/runs/{run}/cancel", null, rootBearer)).StatusCode);

        Assert.Equal("user_stopped", await EndReasonAsync(w, run));
        Assert.DoesNotContain(await AuditAsync(w.Host), a => a.Action == "backup.run.cancelled_by_superadmin");
    }

    // Escenario: permiso denegado al superadmin sin Sesion Pwa (Q82)
    [Fact]
    public async Task A_superadmin_Token_cannot_cancel_even_a_missing_Run_it_is_interactive_session_required()
    {
        await using var w = await StartAsync();
        var run = await OpenRunAsync(w, await JobAsync(w));
        var root = await SeedUserAsync(w.Host, "root", IdentityRole.Superadmin);
        var token = await w.Host.MintAsync("oauth_client", userId: root.Value);

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/runs/{run}/cancel", null, token), HttpStatusCode.Forbidden, "interactive_session_required");
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/runs/{Guid.NewGuid()}/cancel", null, token), HttpStatusCode.Forbidden, "interactive_session_required");

        Assert.True(await IsActiveAsync(w, run));
    }

    // Escenario: permiso denegado al propietario del Espacio de destino (Q82)
    [Fact]
    public async Task The_owner_of_another_Space_cannot_cancel_the_Run_it_is_run_not_found_and_audited()
    {
        await using var w = await StartAsync();
        var run = await OpenRunAsync(w, await JobAsync(w));
        await SeedUserAsync(w.Host, "pablo", IdentityRole.User);

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/runs/{run}/cancel", null, await LoginAsync(w.Host, "pablo")), HttpStatusCode.NotFound, "run_not_found");

        Assert.True(await IsActiveAsync(w, run));
        Assert.Contains(await AuditAsync(w.Host), a => a.Action == "backup.access.denied");
    }
}
