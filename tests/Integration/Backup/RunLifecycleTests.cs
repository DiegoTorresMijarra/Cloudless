using System.Net;
using System.Text.Json;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Audit.Infrastructure.Persistence;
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

/// <summary>Issue 0111 (backup.md 6.3, protocolo-backup.md 4.3, 4.4, 4.11), integration layer (ADR-0017): open, resume and cancel of Runs over HTTP with PostgreSQL.</summary>
public sealed class RunLifecycleTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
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
        var database = $"runs_{Guid.NewGuid():N}";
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

    private static async Task<(HttpStatusCode Status, Guid Id, JsonElement Body)> OpenOkAsync(World w, Guid job, string trigger = "manual")
    {
        var response = await OpenAsync(w, job, trigger);
        var body = await JsonAsync(response);
        Assert.True(response.IsSuccessStatusCode, body.ToString());
        return (response.StatusCode, body.GetProperty("id").GetGuid(), body);
    }

    private static async Task<long> ScalarAsync(World w, string sql)
    {
        await using var connection = new NpgsqlConnection(w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]);
        await connection.OpenAsync();
        return (long)(await new NpgsqlCommand(sql, connection).ExecuteScalarAsync())!;
    }

    private static async Task WaitForAdvisoryWaiterAsync(World w)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (await ScalarAsync(w, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND wait_event = 'advisory'") == 0)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "the second request never waited for the Device lock");
            await Task.Yield();
        }
    }

    /// <summary>Runs two requests so that the second one is waiting for the Device lock while the first holds it.</summary>
    private static async Task<(HttpResponseMessage First, HttpResponseMessage Second)> RaceAsync(World w, Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
    {
        var holding = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var paused = 0;
        w.Hook.OnLock = async (point, _, _) =>
        {
            if (point != BackupLockPoints.Device || Interlocked.Increment(ref paused) != 1) return;
            holding.SetResult();
            await release.Task;
        };
        var a = first();
        await holding.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var b = second();
        await WaitForAdvisoryWaiterAsync(w);
        release.SetResult();
        return (await a, await b);
    }

    // Escenario: abrir una Ejecución
    [Fact]
    public async Task Opening_a_Run_is_201_planning_open_and_audits_started()
    {
        await using var w = await StartAsync();
        var job = await JobAsync(w);

        var response = await OpenAsync(w, job);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var run = await JsonAsync(response);
        Assert.Equal(job, run.GetProperty("jobId").GetGuid());
        Assert.Equal("planning", run.GetProperty("state").GetString());
        Assert.Equal("open", run.GetProperty("planPhase").GetString());
        Assert.False(run.TryGetProperty("resumed", out _));
        var started = Assert.Single(await AuditAsync(w.Host), a => a.Action == "backup.run.started");
        Assert.Equal("Succeeded", started.Outcome, ignoreCase: true);
        Assert.Contains(run.GetProperty("id").GetString()!, started.Details);
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_runs"));
    }

    // Escenario: reanudar la Ejecución activa
    [Fact]
    public async Task Opening_again_resumes_the_active_Run_as_200_and_does_not_audit_a_second_start()
    {
        await using var w = await StartAsync();
        var job = await JobAsync(w);
        var (_, id, _) = await OpenOkAsync(w, job);

        var response = await OpenAsync(w, job, "scheduled");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var run = await JsonAsync(response);
        Assert.Equal(id, run.GetProperty("id").GetGuid());
        Assert.True(run.GetProperty("resumed").GetBoolean());
        Assert.Single(await AuditAsync(w.Host), a => a.Action == "backup.run.started");
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_runs"));
    }

    // Escenario: dos aperturas a la vez (C5)
    [Fact]
    public async Task Two_concurrent_openings_of_the_same_Job_leave_one_active_Run_and_both_return_it()
    {
        await using var w = await StartAsync();
        var job = await JobAsync(w);

        var (a, b) = await RaceAsync(w, () => OpenAsync(w, job), () => OpenAsync(w, job));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created], new[] { a.StatusCode, b.StatusCode }.OrderBy(s => (int)s).ToArray());
        Assert.Equal((await JsonAsync(a)).GetProperty("id").GetGuid(), (await JsonAsync(b)).GetProperty("id").GetGuid());
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_runs"));
        Assert.Single(await AuditAsync(w.Host), x => x.Action == "backup.run.started");
    }

    // Escenario: el límite diario
    [Fact]
    public async Task Past_the_daily_limit_opening_is_429_run_limit_exceeded_with_Retry_After()
    {
        await using var w = await StartAsync(new() { ["Backup:MaxRunsPerDevicePerDay"] = "2" });
        var job = await JobAsync(w);
        for (var i = 0; i < 2; i++)
        {
            var (_, id, _) = await OpenOkAsync(w, job);
            Assert.Equal(HttpStatusCode.NoContent, (await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{id}/cancel", new { failed = false })).StatusCode);
        }

        var response = await OpenAsync(w, job);

        await AssertErrorAsync(response, HttpStatusCode.TooManyRequests, "run_limit_exceeded");
        Assert.True(response.Headers.RetryAfter?.Delta > TimeSpan.Zero, "Retry-After is missing");
        Assert.Equal(2, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_runs"));
    }

    // Escenario: el destino está en la papelera
    [Fact]
    public async Task A_DeviceRoot_in_the_trash_is_409_job_target_unavailable()
    {
        await using var w = await StartAsync();
        var created = await CreateOkAsync(w, Body(w.Device, w.LuciaRoot));
        var root = created.GetProperty("deviceRootNodeId").GetGuid();
        Assert.True((await SendAsync(w.Host, HttpMethod.Delete, $"/api/nodes/{root}", null, w.LuciaPwa)).IsSuccessStatusCode);

        await AssertErrorAsync(await OpenAsync(w, created.GetProperty("id").GetGuid()), HttpStatusCode.Conflict, "job_target_unavailable");

        Assert.Equal(0, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_runs"));
    }

    // Escenario: Job desactivado
    [Fact]
    public async Task A_disabled_Job_is_409_job_disabled_and_an_unknown_one_is_404_job_not_found()
    {
        await using var w = await StartAsync();
        var job = await JobAsync(w);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/jobs/{job}/disable", null, w.LuciaPwa)).StatusCode);

        await AssertErrorAsync(await OpenAsync(w, job), HttpStatusCode.Conflict, "job_disabled");
        await AssertErrorAsync(await OpenAsync(w, Guid.NewGuid()), HttpStatusCode.NotFound, "job_not_found");
    }

    // Escenario: el propietario cancela desde la PWA
    [Fact]
    public async Task The_owner_cancels_from_the_PWA_the_Run_is_cancelled_and_finished_is_audited()
    {
        await using var w = await StartAsync();
        var (_, id, _) = await OpenOkAsync(w, await JobAsync(w));

        var cancel = await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/runs/{id}/cancel", null, w.LuciaPwa);

        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        var read = await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/runs/{id}", null, w.LuciaPwa);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("cancelled", (await JsonAsync(read)).GetProperty("state").GetString());
        Assert.Equal("user_stopped", await EndReasonAsync(w, id));
        Assert.Single(await AuditAsync(w.Host), a => a.Action == "backup.run.finished");
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/runs/{id}/cancel", null, w.LuciaPwa), HttpStatusCode.Conflict, "run_not_active");
        Assert.NotEqual(0, await ScalarAsync(w, $"SELECT count(*) FROM backup.backup_runs WHERE \"Id\" = '{id}' AND \"CleanupCompletedAt\" IS NOT NULL"));
    }

    private static async Task<string?> EndReasonAsync(World w, Guid run)
    {
        await using var connection = new NpgsqlConnection(w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]);
        await connection.OpenAsync();
        return (string?)await new NpgsqlCommand($"SELECT \"EndReason\" FROM backup.backup_runs WHERE \"Id\" = '{run}'", connection).ExecuteScalarAsync();
    }

    // Escenario: el agente cancela o falla la Ejecución
    [Fact]
    public async Task The_agent_cancels_or_fails_a_Run_idempotently()
    {
        await using var w = await StartAsync();
        var job = await JobAsync(w);
        var (_, stopped, _) = await OpenOkAsync(w, job);

        Assert.Equal(HttpStatusCode.NoContent, (await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{stopped}/cancel", new { failed = false, reason = "user pressed stop" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{stopped}/cancel", new { failed = true })).StatusCode);
        Assert.Equal("user_stopped", await EndReasonAsync(w, stopped));

        var (_, failed, _) = await OpenOkAsync(w, job);
        Assert.Equal(HttpStatusCode.NoContent, (await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{failed}/cancel", new { failed = true, reason = "disk" })).StatusCode);
        Assert.Equal("agent_reported_failure", await EndReasonAsync(w, failed));
        var read = await DeviceAsync(w, HttpMethod.Get, $"/api/backup/runs/{failed}", null);
        Assert.Equal("failed", (await JsonAsync(read)).GetProperty("state").GetString());
        Assert.Equal(2, (await AuditAsync(w.Host)).Count(a => a.Action == "backup.run.finished"));
        Assert.DoesNotContain("user pressed stop", string.Join("", (await AuditAsync(w.Host)).Select(a => a.Details)));
    }

    // Escenario: borrar el Job cancela la Ejecución
    [Fact]
    public async Task Deleting_the_Job_cancels_its_active_Run_with_job_deleted()
    {
        await using var w = await StartAsync();
        var job = await JobAsync(w);
        var (_, id, _) = await OpenOkAsync(w, job);

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Delete, $"/api/backup/jobs/{job}", null, w.LuciaPwa)).StatusCode);

        Assert.Equal("job_deleted", await EndReasonAsync(w, id));
        Assert.Equal("cancelled", (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/runs/{id}", null, w.LuciaPwa))).GetProperty("state").GetString());
        Assert.Single(await AuditAsync(w.Host), a => a.Action == "backup.run.finished");
    }

    // Escenario: sin backup.manage en el DeviceRoot
    [Fact]
    public async Task Losing_backup_manage_on_the_DeviceRoot_is_403_job_not_authorized_and_audited()
    {
        await using var w = await StartAsync();
        var pablo = (await SeedUserAsync(w.Host, "pablo", IdentityRole.User)).Value;
        var pabloPwa = await LoginAsync(w.Host, "pablo");
        var pabloRoot = await InScopeAsync(w.Host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(pablo, default))!.RootNodeId.Value);
        var shared = await FolderAsync(w, pabloPwa, pabloRoot, "Compartida");
        var grant = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{shared}/acl/entries/user/{w.Lucia}", new { allow = new[] { "read", "write", "backup.manage" } }, pabloPwa);
        Assert.True(grant.IsSuccessStatusCode, await grant.Content.ReadAsStringAsync());
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, shared), w.LuciaPwa);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var job = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var change = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{shared}/acl/entries/user/{w.Lucia}", new { allow = new[] { "read", "write" } }, pabloPwa);
        Assert.True(change.IsSuccessStatusCode, await change.Content.ReadAsStringAsync());

        await AssertErrorAsync(await OpenAsync(w, job), HttpStatusCode.Forbidden, "job_not_authorized");

        var denied = Assert.Single(await AuditAsync(w.Host), a => a.Action == "backup.access.denied");
        Assert.Equal("Denied", denied.Outcome, ignoreCase: true);
        Assert.Equal(0, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_runs"));
    }

    // Escenario: la Ejecución de otro Device
    [Fact]
    public async Task The_Run_of_another_Device_is_404_run_not_found_and_audited_and_a_token_is_not_interactive()
    {
        await using var w = await StartAsync();
        var (_, id, _) = await OpenOkAsync(w, await JobAsync(w));
        var otherId = Guid.NewGuid();
        var other = await w.Host.MintAsync("device", userId: w.Lucia, deviceId: otherId);

        await AssertErrorAsync(await DeviceAsync(w, HttpMethod.Get, $"/api/backup/runs/{id}", null, other), HttpStatusCode.NotFound, "run_not_found");
        await AssertErrorAsync(await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{id}/cancel", new { failed = false }, other), HttpStatusCode.NotFound, "run_not_found");
        var oauth = await w.Host.MintAsync("oauth_client", userId: w.Lucia);
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/runs/{id}", null, oauth), HttpStatusCode.Forbidden, "interactive_session_required");
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/runs/{id}/cancel", null, oauth), HttpStatusCode.Forbidden, "interactive_session_required");

        var denied = (await AuditAsync(w.Host)).Where(a => a.Action == "backup.access.denied").ToList();
        // The two attempts share the aggregation key (same Device, Run and reason): one aggregated entry (RepeatCount is covered by BackupAuditCoverageTests).
        Assert.NotEmpty(denied);
        Assert.All(denied, d => Assert.Equal("Denied", d.Outcome, ignoreCase: true));
        Assert.Equal("planning", (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/runs/{id}", null, w.LuciaPwa))).GetProperty("state").GetString());
    }

    // Escenario: N12, nueve Ejecuciones en 24 h y dos Jobs a la vez
    [Fact]
    public async Task With_nine_Runs_in_24_hours_two_Jobs_opened_at_once_give_one_201_and_one_429()
    {
        await using var w = await StartAsync();
        var one = await JobAsync(w, "Fotos");
        var two = await JobAsync(w, "Docs");
        for (var i = 0; i < 9; i++)
        {
            var (_, id, _) = await OpenOkAsync(w, one);
            Assert.Equal(HttpStatusCode.NoContent, (await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{id}/cancel", new { failed = false })).StatusCode);
        }

        var (a, b) = await RaceAsync(w, () => OpenAsync(w, one), () => OpenAsync(w, two));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.TooManyRequests], new[] { a.StatusCode, b.StatusCode }.OrderBy(s => (int)s).ToArray());
        var rejected = a.StatusCode == HttpStatusCode.TooManyRequests ? a : b;
        Assert.Equal("run_limit_exceeded", (await JsonAsync(rejected)).GetProperty("code").GetString());
        Assert.Equal(10, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_runs"));
    }
}
