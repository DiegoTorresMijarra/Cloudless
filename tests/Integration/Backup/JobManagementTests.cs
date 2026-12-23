using System.Net;
using System.Text.Json;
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

/// <summary>Issue 0109 (backup.md 6.1, 7.1), integration layer (ADR-0017): the Job endpoints with real Sessions, the E3 ACL and PostgreSQL.</summary>
public sealed class JobManagementTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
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
        var database = $"jobs_{Guid.NewGuid():N}";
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

    // Escenario: crear un Job y su DeviceRoot en el Espacio personal
    [Fact]
    public async Task Creating_a_Job_makes_the_DeviceRoot_and_audits_without_the_client_path()
    {
        await using var w = await StartAsync();
        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot), w.LuciaPwa);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("\"1\"", response.Headers.ETag?.Tag);
        var job = await JsonAsync(response);
        Assert.Equal(1, job.GetProperty("revision").GetInt32());
        Assert.False(job.GetProperty("deviceRootReused").GetBoolean());
        Assert.NotEqual(Guid.Empty, job.GetProperty("deviceRootNodeId").GetGuid());
        Assert.False(string.IsNullOrEmpty(job.GetProperty("deviceRootPath").GetString()));
        Assert.Equal(1, await DeviceRootCountAsync(w));
        var created = Assert.Single(await AuditAsync(w.Host), a => a.Action == "backup.job.created");
        Assert.Equal("Succeeded", created.Outcome, ignoreCase: true);
        Assert.DoesNotContain("clientPath", created.Details, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/storage/", created.Details);
    }

    // Escenario: reutilizar el DeviceRoot existente aunque el destino elegido sea otra carpeta (Q72)
    [Fact]
    public async Task A_second_Job_reuses_the_DeviceRoot_even_when_the_chosen_folder_is_another()
    {
        await using var w = await StartAsync();
        var copias = await FolderAsync(w, w.LuciaPwa, w.LuciaRoot, "Copias");
        var otra = await FolderAsync(w, w.LuciaPwa, w.LuciaRoot, "Otra");
        var first = await CreateOkAsync(w, Body(w.Device, copias, "Fotos", "DCIM"));

        var second = await CreateOkAsync(w, Body(w.Device, otra, "Musica", "Music"));

        Assert.True(second.GetProperty("deviceRootReused").GetBoolean());
        Assert.Equal(first.GetProperty("deviceRootNodeId").GetGuid(), second.GetProperty("deviceRootNodeId").GetGuid());
        Assert.Equal(otra, second.GetProperty("targetFolderId").GetGuid());
        Assert.Equal(1, await DeviceRootCountAsync(w));
    }

    // Escenario: dos orígenes que difieren solo en mayúsculas bajo el mismo DeviceRoot
    [Fact]
    public async Task A_source_name_repeated_under_the_same_DeviceRoot_is_source_name_taken()
    {
        await using var w = await StartAsync();
        await CreateOkAsync(w, Body(w.Device, w.LuciaRoot, "Fotos", "DCIM"));

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot, "Otro", "dcim"), w.LuciaPwa),
            HttpStatusCode.Conflict, "source_name_taken");
    }

    [Fact]
    public async Task A_repeated_Job_name_is_job_name_taken_and_a_cron_every_five_minutes_is_invalid_schedule()
    {
        await using var w = await StartAsync();
        await CreateOkAsync(w, Body(w.Device, w.LuciaRoot, "Fotos", "DCIM"));

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot, "fotos", "Music"), w.LuciaPwa),
            HttpStatusCode.Conflict, "job_name_taken");
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs",
            Body(w.Device, w.LuciaRoot, "Cron", "Docs", new { kind = "cron", cron = "*/5 * * * *", timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false }), w.LuciaPwa),
            HttpStatusCode.BadRequest, "invalid_schedule");
    }

    [Fact]
    public async Task Too_many_sources_and_an_empty_name_are_400()
    {
        await using var w = await StartAsync();
        var many = new
        {
            deviceId = w.Device, name = "Mucho", targetFolderId = w.LuciaRoot,
            sources = Enumerable.Range(0, 21).Select(i => new { name = "S" + i, clientPath = "/s" + i }).ToArray(),
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false }, deleteMode = "keep",
        };

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", many, w.LuciaPwa), HttpStatusCode.BadRequest, "too_many_sources");
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot, "Fotos", " "), w.LuciaPwa), HttpStatusCode.BadRequest, "invalid_name");
    }

    [Fact]
    public async Task The_limit_of_Jobs_per_Device_is_job_limit_reached()
    {
        await using var w = await StartAsync(new() { ["Backup:MaxJobsPerDevice"] = "1" });
        await CreateOkAsync(w, Body(w.Device, w.LuciaRoot, "Fotos", "DCIM"));

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot, "Otro", "Music"), w.LuciaPwa),
            HttpStatusCode.Conflict, "job_limit_reached");
    }

    // Escenario: dos creaciones simultáneas con el límite en 1 (el cierre por Device serializa)
    [Fact]
    public async Task Two_concurrent_creations_with_a_limit_of_one_leave_a_single_Job()
    {
        await using var w = await StartAsync(new() { ["Backup:MaxJobsPerDevice"] = "1" });
        var first = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var paused = 0;
        w.Hook.OnLock = async (point, _, _) =>
        {
            if (point != BackupLockPoints.Device || Interlocked.Increment(ref paused) != 1) return;
            first.SetResult();
            await release.Task;
        };

        var a = SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot, "A", "DCIM"), w.LuciaPwa);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var b = SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot, "B", "Music"), w.LuciaPwa);
        await using (var connection = new NpgsqlConnection(w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]))
        {
            await connection.OpenAsync();
            {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while ((long)(await new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND wait_event = 'advisory'", connection).ExecuteScalarAsync())! == 0)
            {
                Assert.True(DateTimeOffset.UtcNow < deadline, "the second creation never waited for the Device lock");
                await Task.Yield();
            }
        }
        }
        release.SetResult();

        var statuses = new[] { (await a).StatusCode, (await b).StatusCode }.OrderBy(s => (int)s).ToArray();
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], statuses);
    }

    // Escenario: editar con If-Match
    [Fact]
    public async Task Editing_requires_the_current_revision_in_If_Match()
    {
        await using var w = await StartAsync();
        var created = await CreateOkAsync(w, Body(w.Device, w.LuciaRoot));
        var id = created.GetProperty("id").GetGuid();
        var edit = Body(w.Device, w.LuciaRoot, "Renombrado");

        await AssertErrorAsync(await PutAsync(w, id, edit, null), (HttpStatusCode)428, "revision_required");
        await AssertErrorAsync(await PutAsync(w, id, edit, "\"7\""), HttpStatusCode.PreconditionFailed, "revision_mismatch");
        var ok = await PutAsync(w, id, edit, "\"1\"");

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("\"2\"", ok.Headers.ETag?.Tag);
        var body = await JsonAsync(ok);
        Assert.Equal(2, body.GetProperty("revision").GetInt32());
        Assert.Equal("Renombrado", body.GetProperty("name").GetString());
        Assert.Contains(await AuditAsync(w.Host), a => a.Action == "backup.job.updated");
    }

    [Fact]
    public async Task Run_now_answers_202_and_a_disabled_Job_is_job_disabled()
    {
        await using var w = await StartAsync();
        var id = (await CreateOkAsync(w, Body(w.Device, w.LuciaRoot))).GetProperty("id").GetGuid();

        var run = await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/jobs/{id}/run-now", null, w.LuciaPwa);
        Assert.Equal(HttpStatusCode.Accepted, run.StatusCode);
        Assert.True((await JsonAsync(run)).TryGetProperty("runRequestedAt", out _));
        Assert.Contains(await AuditAsync(w.Host), a => a.Action == "backup.job.run_requested" && a.Outcome.Equals("Succeeded", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/jobs/{id}/disable", null, w.LuciaPwa)).StatusCode);
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/jobs/{id}/run-now", null, w.LuciaPwa), HttpStatusCode.Conflict, "job_disabled");
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/jobs/{id}/enable", null, w.LuciaPwa)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Delete, $"/api/backup/jobs/{id}", null, w.LuciaPwa)).StatusCode);
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/jobs/{id}", null, w.LuciaPwa), HttpStatusCode.NotFound, "job_not_found");
    }

    [Fact]
    public async Task Listing_returns_only_the_Jobs_of_the_owner_filtered_by_Device()
    {
        await using var w = await StartAsync();
        var id = (await CreateOkAsync(w, Body(w.Device, w.LuciaRoot))).GetProperty("id").GetGuid();

        var list = await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/jobs?deviceId={w.Device}", null, w.LuciaPwa);
        var other = await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/jobs?deviceId={Guid.NewGuid()}", null, w.LuciaPwa);

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(id, Assert.Single((await JsonAsync(list)).EnumerateArray().ToList()).GetProperty("id").GetGuid());
        Assert.Empty((await JsonAsync(other)).EnumerateArray());
    }

    // Escenario: sin `write` en la carpeta (Q73)
    [Fact]
    public async Task Without_write_on_the_folder_it_is_node_action_denied_and_no_DeviceRoot_is_made()
    {
        await using var w = await StartAsync();
        var pablo = (await SeedUserAsync(w.Host, "pablo", IdentityRole.User)).Value;
        var pabloDevice = Guid.NewGuid();
        await w.Host.MintAsync("device", userId: pablo, deviceId: pabloDevice);
        var shared = await FolderAsync(w, w.LuciaPwa, w.LuciaRoot, "Compartida");
        var grant = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{shared}/acl/entries/user/{pablo}", new { allow = new[] { "read" } }, w.LuciaPwa);
        Assert.True(grant.IsSuccessStatusCode);

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(pabloDevice, shared), await LoginAsync(w.Host, "pablo")),
            HttpStatusCode.Forbidden, "node_action_denied");

        var denied = Assert.Single(await AuditAsync(w.Host), a => a.Action == "backup.access.denied");
        Assert.Equal("Denied", denied.Outcome, ignoreCase: true);
        await using var connection = new NpgsqlConnection(w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]);
        await connection.OpenAsync();
        var roots = (long)(await new NpgsqlCommand($"SELECT count(*) FROM storage.nodes WHERE \"DeviceId\" = '{pabloDevice}'", connection).ExecuteScalarAsync())!;
        Assert.Equal(0, roots);
    }

    // Escenario: el DeviceRoot reutilizado ya no admite escritura al Device (Q72)
    [Fact(Skip = "The owner of the Space is immune to deny (Q50) and a DeviceRoot lives in the Space of its owner, so no ACE can make the Device-shaped principal lose write here; covered in unit tests with a denying authorization fake (Create_is_denied_when_the_Device_itself_cannot_write_in_the_DeviceRoot).")]
    public Task A_reused_DeviceRoot_where_the_Device_cannot_write_is_node_action_denied() => Task.CompletedTask;

    // Escenario: una sesión que no es interactiva
    [Fact]
    public async Task A_Device_session_is_session_kind_not_allowed_and_a_client_session_is_interactive_session_required()
    {
        await using var w = await StartAsync();

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot), w.DeviceToken), HttpStatusCode.Forbidden, "session_kind_not_allowed");
        var oauth = await w.Host.MintAsync("oauth_client", userId: w.Lucia);
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot), oauth), HttpStatusCode.Forbidden, "interactive_session_required");

        var denied = (await AuditAsync(w.Host)).Where(a => a.Action == "backup.access.denied").ToList();
        Assert.Equal(2, denied.Count);
        Assert.Equal(0, await DeviceRootCountAsync(w));
    }

    // Escenario: el Device de otro usuario
    [Fact]
    public async Task The_Device_of_another_user_is_device_not_found()
    {
        await using var w = await StartAsync();
        await SeedUserAsync(w.Host, "pablo", IdentityRole.User);

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot), await LoginAsync(w.Host, "pablo")),
            HttpStatusCode.NotFound, "device_not_found");
        Assert.Contains(await AuditAsync(w.Host), a => a.Action == "backup.access.denied");
    }

    // Escenario: ni el superadmin ni el admin gestor gestionan los Jobs de otro (Q74)
    [Fact]
    public async Task Neither_a_superadmin_nor_a_managing_admin_reach_the_Jobs_of_a_user()
    {
        await using var w = await StartAsync();
        var id = (await CreateOkAsync(w, Body(w.Device, w.LuciaRoot))).GetProperty("id").GetGuid();
        var admin = await SeedUserAsync(w.Host, "ana", IdentityRole.Admin);
        await AssignAsync(w.Host, admin, new UserId(w.Lucia));
        await SeedUserAsync(w.Host, "root", IdentityRole.Superadmin);

        foreach (var name in new[] { "ana", "root" })
        {
            var bearer = await LoginAsync(w.Host, name);
            await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/jobs/{id}/disable", null, bearer), HttpStatusCode.NotFound, "job_not_found");
            await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot, name, "X" + name), bearer), HttpStatusCode.NotFound, "device_not_found");
        }

        Assert.True((await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/jobs/{id}", null, w.LuciaPwa))).GetProperty("enabled").GetBoolean());
        Assert.True((await AuditAsync(w.Host)).Count(a => a.Action == "backup.access.denied") >= 4);
    }

    [Fact]
    public async Task A_revoked_Device_is_device_not_active()
    {
        await using var w = await StartAsync();
        await using (var connection = new NpgsqlConnection(w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]))
        {
            await connection.OpenAsync();
            await using var revoke = new NpgsqlCommand("UPDATE identity.devices SET \"RevokedAt\" = now(), \"RevokedByUserId\" = \"UserId\" WHERE \"Id\" = @d", connection);
            revoke.Parameters.AddWithValue("d", w.Device);
            Assert.Equal(1, await revoke.ExecuteNonQueryAsync());
        }

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot), w.LuciaPwa), HttpStatusCode.Conflict, "device_not_active");
    }

    private static async Task<Guid> DeviceAsync(World w, DeviceCloud.Identity.Domain.DevicePlatform platform)
    {
        var id = Guid.NewGuid();
        await InScopeAsync(w.Host, async sp =>
        {
            await sp.GetRequiredService<DeviceCloud.Identity.Application.Ports.IDeviceRepository>().AddAsync(DeviceCloud.Identity.Domain.Device.Link(
                new DeviceCloud.Identity.Domain.DeviceId(id), new UserId(w.Lucia), platform.ToString(), platform,
                DeviceCloud.Identity.Domain.SessionId.New(), DateTimeOffset.UtcNow), default);
            return true;
        });
        return id;
    }

    private static object PathBody(Guid device, Guid target, string name, params (string Name, string Path)[] sources) => new
    {
        deviceId = device, name, targetFolderId = target,
        sources = sources.Select(s => new { name = s.Name, clientPath = s.Path }).ToArray(),
        schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
        deleteMode = "keep",
    };

    private static async Task AssertInvalidPathAsync(HttpResponseMessage response, string source, string platform, string reason)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await JsonAsync(response);
        Assert.Equal("invalid_client_path", problem.GetProperty("code").GetString());
        Assert.Equal(source, problem.GetProperty("source").GetString());
        Assert.Equal(platform, problem.GetProperty("platform").GetString());
        Assert.Equal(reason, problem.GetProperty("reason").GetString());
    }

    private static async Task<int> JobCountAsync(World w) =>
        (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, "/api/backup/jobs", null, w.LuciaPwa))).GetArrayLength();

    // Escenario (0148): una ruta valida por plataforma
    [Theory]
    [InlineData(DeviceCloud.Identity.Domain.DevicePlatform.Windows, "C:\\Users\\lucia\\Documentos")]
    [InlineData(DeviceCloud.Identity.Domain.DevicePlatform.Windows, "Z:\\Compartido")]
    [InlineData(DeviceCloud.Identity.Domain.DevicePlatform.Linux, "/home/lucia/fotos")]
    [InlineData(DeviceCloud.Identity.Domain.DevicePlatform.Android, "/storage/emulated/0/DCIM")]
    [InlineData(DeviceCloud.Identity.Domain.DevicePlatform.Android, "content://com.android.externalstorage.documents/tree/primary%3ADCIM")]
    public async Task A_path_in_the_format_of_the_platform_of_the_Device_is_accepted(DeviceCloud.Identity.Domain.DevicePlatform platform, string path)
    {
        await using var w = await StartAsync();
        var device = await DeviceAsync(w, platform);

        await CreateOkAsync(w, PathBody(device, w.LuciaRoot, "Fotos", ("Origen", path)));
    }

    // Escenario (0148): ruta de Linux relativa o con "..", de red o en el espacio de nombres de Windows, unidad en Linux
    [Theory]
    [InlineData(DeviceCloud.Identity.Domain.DevicePlatform.Linux, "fotos", "invalid_format")]
    [InlineData(DeviceCloud.Identity.Domain.DevicePlatform.Linux, "/home/lucia/../root", "invalid_format")]
    [InlineData(DeviceCloud.Identity.Domain.DevicePlatform.Linux, "D:\\Fotos", "invalid_format")]
    [InlineData(DeviceCloud.Identity.Domain.DevicePlatform.Windows, "\\\\nas\\fotos\\2024", "network_path_not_supported")]
    [InlineData(DeviceCloud.Identity.Domain.DevicePlatform.Windows, "//nas/fotos/2024", "network_path_not_supported")]
    [InlineData(DeviceCloud.Identity.Domain.DevicePlatform.Windows, "\\\\?\\C:\\Datos", "invalid_format")]
    [InlineData(DeviceCloud.Identity.Domain.DevicePlatform.Windows, "\\\\?\\UNC\\nas\\fotos", "invalid_format")]
    public async Task An_invalid_path_is_invalid_client_path_with_its_source_platform_and_reason_and_nothing_is_created(
        DeviceCloud.Identity.Domain.DevicePlatform platform, string path, string reason)
    {
        await using var w = await StartAsync();
        var device = await DeviceAsync(w, platform);

        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs",
            PathBody(device, w.LuciaRoot, "Fotos", ("Bien", platform == DeviceCloud.Identity.Domain.DevicePlatform.Windows ? "C:\\a" : "/a"), ("NAS", path)), w.LuciaPwa);

        await AssertInvalidPathAsync(response, "NAS", platform.ToString(), reason);
        Assert.Equal(0, await JobCountAsync(w));
        Assert.DoesNotContain(await AuditAsync(w.Host), a => a.Action == "backup.job.created" || a.Details.Contains("nas", StringComparison.OrdinalIgnoreCase));
    }

    // Escenario (0148): anadir un origen de red al editar
    [Fact]
    public async Task Editing_a_Job_with_a_network_source_is_invalid_client_path_and_the_Job_keeps_its_revision()
    {
        await using var w = await StartAsync();
        var device = await DeviceAsync(w, DeviceCloud.Identity.Domain.DevicePlatform.Windows);
        var id = (await CreateOkAsync(w, PathBody(device, w.LuciaRoot, "Fotos", ("Docs", "C:\\Docs")))).GetProperty("id").GetGuid();

        var response = await PutAsync(w, id, PathBody(device, w.LuciaRoot, "Fotos", ("Docs", "C:\\Docs"), ("Red", "\\\\servidor\\recurso")), "\"1\"");

        await AssertInvalidPathAsync(response, "Red", "Windows", "network_path_not_supported");
        var job = await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/jobs/{id}", null, w.LuciaPwa));
        Assert.Equal(1, job.GetProperty("revision").GetInt32());
        Assert.Single(job.GetProperty("sources").EnumerateArray());
    }

    // Escenario (0148): superadmin creando un Job en el Device de lucia: device_not_found sin validar la ruta
    [Fact]
    public async Task The_path_is_not_validated_for_a_Device_of_another_user()
    {
        await using var w = await StartAsync();
        await SeedUserAsync(w.Host, "root", IdentityRole.Superadmin);

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", PathBody(w.Device, w.LuciaRoot, "Fotos", ("Mal", "fotos")), await LoginAsync(w.Host, "root")),
            HttpStatusCode.NotFound, "device_not_found");
    }

    // Escenario (0148): carpeta de destino que no se puede leer: 404, igual que una que no existe; con read y sin write, 403
    [Fact]
    public async Task A_target_folder_the_user_cannot_read_is_node_not_found_and_one_they_can_only_read_is_node_action_denied()
    {
        await using var w = await StartAsync();
        var pablo = (await SeedUserAsync(w.Host, "pablo", IdentityRole.User)).Value;
        var pabloRoot = await InScopeAsync(w.Host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(pablo, default))!.RootNodeId.Value);
        var pabloPwa = await LoginAsync(w.Host, "pablo");
        var copias = await FolderAsync(w, pabloPwa, pabloRoot, "Copias");
        var readable = await FolderAsync(w, pabloPwa, pabloRoot, "Lectura");
        var grant = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{readable}/acl/entries/user/{w.Lucia}", new { allow = new[] { "read" } }, pabloPwa);
        Assert.True(grant.IsSuccessStatusCode);
        var id = (await CreateOkAsync(w, Body(w.Device, w.LuciaRoot))).GetProperty("id").GetGuid();

        foreach (var target in new[] { copias, Guid.NewGuid() })
        {
            await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, target, "Otro", "Music"), w.LuciaPwa),
                HttpStatusCode.NotFound, "node_not_found");
            await AssertErrorAsync(await PutAsync(w, id, Body(w.Device, target), "\"1\""), HttpStatusCode.NotFound, "node_not_found");
        }
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, readable, "Otro", "Music"), w.LuciaPwa),
            HttpStatusCode.Forbidden, "node_action_denied");
        await AssertErrorAsync(await PutAsync(w, id, Body(w.Device, readable), "\"1\""), HttpStatusCode.Forbidden, "node_action_denied");
    }

    private sealed class BusyRoots : IDeviceRootProvisioning
    {
        public Task<DeviceRootResult> EnsureDeviceRootAsync(CurrentPrincipal principal, Guid deviceId, Guid parentNodeId, CancellationToken ct) =>
            Task.FromResult<DeviceRootResult>(new DeviceRootResult.Busy());
    }

    [Fact]
    public async Task A_busy_Storage_is_503_backup_busy_with_Retry_After()
    {
        await using var w = await StartAsync(configure: s => { s.RemoveAll<IDeviceRootProvisioning>(); s.AddSingleton<IDeviceRootProvisioning>(new BusyRoots()); });

        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot), w.LuciaPwa);

        await AssertErrorAsync(response, HttpStatusCode.ServiceUnavailable, "backup_busy");
        Assert.Equal("5", Assert.Single(response.Headers.GetValues("Retry-After")));
    }

    [Fact]
    public async Task Updating_a_Job_of_a_revoked_Device_is_409_device_not_active_but_disabling_it_works()
    {
        await using var w = await StartAsync();
        var job = await CreateOkAsync(w, Body(w.Device, w.LuciaRoot));
        var id = job.GetProperty("id").GetGuid();
        await using (var connection = new NpgsqlConnection(w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]))
        {
            await connection.OpenAsync();
            await using var revoke = new NpgsqlCommand("UPDATE identity.devices SET \"RevokedAt\" = now(), \"RevokedByUserId\" = \"UserId\" WHERE \"Id\" = @d", connection);
            revoke.Parameters.AddWithValue("d", w.Device);
            Assert.Equal(1, await revoke.ExecuteNonQueryAsync());
        }

        await AssertErrorAsync(await PutAsync(w, id, Body(w.Device, w.LuciaRoot, "Nuevo"), "\"1\""), HttpStatusCode.Conflict, "device_not_active");
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/jobs/{id}/disable", null, w.LuciaPwa)).StatusCode);
    }

    [Fact]
    public async Task An_unknown_deleteMode_is_400_invalid_request()
    {
        await using var w = await StartAsync();
        var body = new
        {
            deviceId = w.Device, name = "Fotos", targetFolderId = w.LuciaRoot,
            sources = new[] { new { name = "DCIM", clientPath = "/storage/emulated/0/DCIM" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "purge",
        };

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", body, w.LuciaPwa), HttpStatusCode.BadRequest, "invalid_request");
    }

    private sealed class ExhaustedUnitOfWork : DeviceCloud.Backup.Application.Ports.IBackupUnitOfWork
    {
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) =>
            throw new DeviceCloud.Backup.Application.Ports.BackupBusyException("retries exhausted");
    }

    [Fact]
    public async Task Exhausted_unit_of_work_retries_are_503_backup_busy_with_Retry_After()
    {
        await using var w = await StartAsync(configure: s =>
        {
            s.RemoveAll<DeviceCloud.Backup.Application.Ports.IBackupUnitOfWork>();
            s.AddSingleton<DeviceCloud.Backup.Application.Ports.IBackupUnitOfWork>(new ExhaustedUnitOfWork());
        });

        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, w.LuciaRoot), w.LuciaPwa);

        await AssertErrorAsync(response, HttpStatusCode.ServiceUnavailable, "backup_busy");
        Assert.Equal("5", Assert.Single(response.Headers.GetValues("Retry-After")));
    }

    private sealed class RefusingProvisioning(IDeviceRootProvisioning inner) : IDeviceRootProvisioning
    {
        public bool Refuse { get; set; }

        public Task<DeviceRootResult> EnsureDeviceRootAsync(CurrentPrincipal principal, Guid deviceId, Guid parentNodeId, CancellationToken ct) =>
            Refuse ? Task.FromResult<DeviceRootResult>(new DeviceRootResult.Denied()) : inner.EnsureDeviceRootAsync(principal, deviceId, parentNodeId, ct);
    }

    // The denial of the provisioning names no Node (storage.md 12.5): there is nothing to translate it by, so the answer is the constant 404.
    [Fact]
    public async Task A_denial_that_names_no_Node_is_the_constant_404_when_creating_and_when_moving_a_Job()
    {
        var refusing = false;
        await using var w = await StartAsync(configure: s => s.AddScoped<IDeviceRootProvisioning>(sp =>
            new RefusingProvisioning(ActivatorUtilities.CreateInstance<DeviceCloud.Storage.Application.Devices.DeviceRootProvisioning>(sp)) { Refuse = refusing }));
        var job = (await CreateOkAsync(w, Body(w.Device, w.LuciaRoot))).GetProperty("id").GetGuid();
        var other = await FolderAsync(w, w.LuciaPwa, w.LuciaRoot, "Otra");
        refusing = true;

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", Body(w.Device, other, "Musica", "Music"), w.LuciaPwa),
            HttpStatusCode.NotFound, "node_not_found");
        await AssertErrorAsync(await PutAsync(w, job, Body(w.Device, other), "\"1\""), HttpStatusCode.NotFound, "node_not_found");
    }
}
