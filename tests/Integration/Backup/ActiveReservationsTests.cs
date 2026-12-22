using System.Net;
using System.Text.Json;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0149 (backup.md 14.1), integration layer (ADR-0017): the active Runs that hold quota, over PostgreSQL and HTTP.</summary>
public sealed class ActiveReservationsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const long Gb = 1_000_000_000;
    private const string Endpoint = "/api/admin/backup/active-reservations";

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required Guid Root { get; init; }
        public required Guid Marta { get; init; }
        public required string LuciaPwa { get; init; }
        public required string RootPwa { get; init; }
        public required Guid Device { get; init; }
        public required string DeviceToken { get; init; }
        public required Guid PersonalSpace { get; init; }
        public required Guid PersonalFolder { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync()
    {
        var database = $"resv_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var staging = Path.Combine(Path.GetTempPath(), "devicecloud-resv-it", Guid.NewGuid().ToString("N"));
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000", ["Ingest:Staging:RootPath"] = staging });
        var root = (await SeedUserAsync(host, "root", IdentityRole.Superadmin)).Value;
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var marta = (await SeedUserAsync(host, "marta", IdentityRole.Admin)).Value;
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var personal = (await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!;
        var device = Guid.NewGuid();
        return new World
        {
            Host = host, Lucia = lucia, Root = root, Marta = marta, Device = device,
            LuciaPwa = await LoginAsync(host, "lucia"), RootPwa = await LoginAsync(host, "root"),
            DeviceToken = await host.MintAsync("device", userId: lucia, deviceId: device),
            PersonalSpace = personal.Id.Value, PersonalFolder = personal.RootNodeId.Value,
        };
    }

    private static Task<HttpResponseMessage> DeviceAsync(World w, HttpMethod method, string path, object? body)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", w.DeviceToken);
        request.Headers.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return w.Host.SecureClient().SendAsync(request);
    }

    /// <summary>A Job with its Run whose closed plan reserves <paramref name="size"/> bytes (nothing is uploaded).</summary>
    private static async Task<(Guid Job, Guid Run)> ReservingRunAsync(World w, string name, Guid targetFolder, long size)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = w.Device, name, targetFolderId = targetFolder,
            sources = new[] { new { name, clientPath = $"/storage/emulated/0/{name}" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        }, w.LuciaPwa);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var job = (await JsonAsync(created)).GetProperty("id").GetGuid();

        var open = await DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId = job, trigger = "manual" });
        Assert.True(open.StatusCode == HttpStatusCode.Created, await open.Content.ReadAsStringAsync());
        var run = (await JsonAsync(open)).GetProperty("id").GetGuid();

        var entries = new[]
        {
            new
            {
                source = name, path = "big.bin", size, mtime = DateTime.UtcNow.AddHours(-3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
                sha256 = "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(run.ToByteArray())),
            },
        };
        var batch = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{run}/manifest", new { batchId = Guid.NewGuid(), entries, deletions = Array.Empty<object>() });
        Assert.True(batch.IsSuccessStatusCode, await batch.Content.ReadAsStringAsync());
        var close = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{run}/plan/close", new { batchCount = 1, entryCount = 1, deletionCount = 0 });
        Assert.True(close.StatusCode == HttpStatusCode.OK, await close.Content.ReadAsStringAsync());
        return (job, run);
    }

    private static async Task<(Guid Space, Guid Folder)> FamilySpaceAsync(World w)
    {
        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/spaces", new { name = "Fotos familia", ownerUserId = w.Lucia }, w.RootPwa);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await JsonAsync(response);
        return (body.GetProperty("id").GetGuid(), body.GetProperty("rootNodeId").GetGuid());
    }

    private static async Task<JsonElement> ListAsync(World w, string query)
    {
        var response = await SendAsync(w.Host, HttpMethod.Get, Endpoint + query, null, w.RootPwa);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return await JsonAsync(response);
    }

    private static Guid[] Runs(JsonElement body) => [.. body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("runId").GetGuid())];
    private static long Total(JsonElement body) => body.GetProperty("totals").GetProperty("remainingBytes").GetInt64();

    private static async Task AssertProblemAsync(World w, string path, string bearer, HttpStatusCode status, string code)
    {
        var response = await SendAsync(w.Host, HttpMethod.Get, path, null, bearer);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{response.StatusCode} {text}");
        Assert.Equal(code, JsonDocument.Parse(text).RootElement.GetProperty("code").GetString());
    }

    // Escenarios: Ejecuciones que retienen cuota de un Espacio y de un usuario; cancelar la Ejecucion la saca de la lista
    [Fact]
    public async Task The_superadmin_sees_the_Runs_that_hold_quota_by_Space_and_by_user_and_a_cancelled_one_disappears()
    {
        await using var w = await StartAsync();
        var family = await FamilySpaceAsync(w);
        var small = await ReservingRunAsync(w, "Docs", w.PersonalFolder, 1 * Gb);
        var large = await ReservingRunAsync(w, "DCIM", w.PersonalFolder, 3 * Gb);
        var shared = await ReservingRunAsync(w, "Familia", family.Folder, 2 * Gb);

        var bySpace = await ListAsync(w, $"?spaceId={w.PersonalSpace}");

        Assert.Equal([large.Run, small.Run], Runs(bySpace));
        Assert.Equal(4 * Gb, Total(bySpace));
        var item = bySpace.GetProperty("items")[0];
        Assert.Equal(large.Job, item.GetProperty("jobId").GetGuid());
        Assert.Equal("DCIM", item.GetProperty("jobName").GetString());
        Assert.Equal(w.Device, item.GetProperty("deviceId").GetGuid());
        Assert.False(string.IsNullOrEmpty(item.GetProperty("deviceName").GetString()));
        Assert.Equal(w.Lucia, item.GetProperty("userId").GetGuid());
        Assert.Equal("lucia", item.GetProperty("userName").GetString());
        Assert.Equal(w.PersonalSpace, item.GetProperty("spaceId").GetGuid());
        Assert.False(string.IsNullOrEmpty(item.GetProperty("spaceName").GetString()));
        Assert.Equal("uploading", item.GetProperty("runState").GetString());
        Assert.True(item.GetProperty("startedAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-10));
        Assert.True(item.GetProperty("lastActivityAt").GetDateTimeOffset() >= item.GetProperty("startedAt").GetDateTimeOffset());
        Assert.Equal(3 * Gb, item.GetProperty("reservedBytes").GetInt64());
        Assert.Equal(3 * Gb, item.GetProperty("remainingBytes").GetInt64());
        Assert.True(item.GetProperty("expiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
        Assert.DoesNotContain("clientPath", bySpace.ToString());
        Assert.DoesNotContain("/storage/emulated", bySpace.ToString());

        var byUser = await ListAsync(w, $"?userId={w.Lucia}");
        Assert.Equal([large.Run, shared.Run, small.Run], Runs(byUser));
        Assert.Equal(6 * Gb, Total(byUser));
        Assert.Equal("Fotos familia", byUser.GetProperty("items")[1].GetProperty("spaceName").GetString());
        Assert.Equal(Runs(byUser), Runs(await ListAsync(w, "")));
        Assert.Empty(Runs(await ListAsync(w, $"?userId={w.Marta}")));

        var cancel = await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/runs/{large.Run}/cancel", null, w.RootPwa);
        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);

        var after = await ListAsync(w, $"?spaceId={w.PersonalSpace}");
        Assert.Equal([small.Run], Runs(after));
        Assert.Equal(1 * Gb, Total(after));
    }

    // Escenario: reserva huerfana
    [Fact]
    public async Task An_active_reservation_whose_Run_has_finished_is_orphan()
    {
        await using var w = await StartAsync();
        var run = await ReservingRunAsync(w, "DCIM", w.PersonalFolder, 2 * Gb);
        // The Run ends without its reservation being released (what a crash between both would leave until the reconciliation).
        var connectionString = w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]!;
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await new NpgsqlCommand($"UPDATE backup.backup_runs SET \"State\" = 'Failed', \"EndReason\" = 'agent_reported_failure', \"FinishedAt\" = now() WHERE \"Id\" = '{run.Run}'", connection).ExecuteNonQueryAsync();
        }

        var body = await ListAsync(w, $"?spaceId={w.PersonalSpace}");

        Assert.Equal([run.Run], Runs(body));
        Assert.Equal("orphan", body.GetProperty("items")[0].GetProperty("runState").GetString());
        Assert.Equal(2 * Gb, Total(body));
    }

    // Escenarios: error con ambos filtros; permiso denegado a un admin y a un superadmin con Token
    [Fact]
    public async Task Both_filters_are_invalid_query_and_only_the_superadmin_in_a_Pwa_session_may_read()
    {
        await using var w = await StartAsync();
        var assign = await SendAsync(w.Host, HttpMethod.Put, $"/api/admin/admins/{w.Marta}/assignments/spaces/{w.PersonalSpace}", null, w.RootPwa);
        Assert.True(assign.StatusCode == HttpStatusCode.NoContent, await assign.Content.ReadAsStringAsync());
        var marta = await LoginAsync(w.Host, "marta");
        var token = await w.Host.MintAsync("oauth_client", userId: w.Root, role: "superadmin");

        await AssertProblemAsync(w, $"{Endpoint}?spaceId={w.PersonalSpace}&userId={w.Lucia}", w.RootPwa, HttpStatusCode.BadRequest, "invalid_query");
        await AssertProblemAsync(w, $"{Endpoint}?spaceId={w.PersonalSpace}", marta, HttpStatusCode.Forbidden, "superadmin_required");
        await AssertProblemAsync(w, Endpoint, w.LuciaPwa, HttpStatusCode.Forbidden, "superadmin_required");
        await AssertProblemAsync(w, Endpoint, token, HttpStatusCode.Forbidden, "interactive_session_required");
        await AssertProblemAsync(w, Endpoint, w.DeviceToken, HttpStatusCode.Forbidden, "session_kind_not_allowed");

        var connectionString = w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var count = await new NpgsqlCommand(
            $"SELECT count(*) FROM audit.audit_entries WHERE \"Action\" = 'backup.access.denied' AND \"Details\"->'data'->>'reason' = 'superadmin_required' AND \"Details\"->'data'->>'operation' = 'reservations.list' AND \"Outcome\" = 'Denied'",
            connection).ExecuteScalarAsync();
        Assert.Equal(2L, count);
    }
}
