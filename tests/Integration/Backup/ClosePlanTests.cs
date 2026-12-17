using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Backup.Infrastructure;
using DeviceCloud.Contracts.Backup.V1;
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

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0113 (backup.md 6.5, 6.13, protocolo-backup.md 4.6), integration layer (ADR-0017): closing the plan reserves the quota in Storage.</summary>
public sealed class ClosePlanTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required Guid LuciaRoot { get; init; }
        public required string LuciaPwa { get; init; }
        public required Guid Device { get; init; }
        public required string DeviceToken { get; init; }
        public required SpyState Spy { get; init; }
        public Guid Run { get; set; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    /// <summary>Lets a test replace or interrupt <c>ReserveQuotaAsync</c> without touching the rest of the port.</summary>
    public sealed class SpyState
    {
        public Func<QuotaReservationRequest, QuotaReservationResult?>? Before { get; set; }
        public Func<QuotaReservationResult, Task>? After { get; set; }
        public int Calls { get; set; }
    }

    public class StorageSpy : DispatchProxy
    {
        public IStorageIngestion Inner { get; set; } = null!;
        public SpyState State { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IStorageIngestion.ReserveQuotaAsync)) return ReserveAsync((QuotaReservationRequest)args![0]!, (CancellationToken)args[1]!);
            try { return method.Invoke(Inner, args); }
            catch (TargetInvocationException e) { ExceptionDispatchInfo.Capture(e.InnerException!).Throw(); throw; }
        }

        private async Task<QuotaReservationResult> ReserveAsync(QuotaReservationRequest request, CancellationToken ct)
        {
            State.Calls++;
            if (State.Before?.Invoke(request) is { } forced) return forced;
            var result = await Inner.ReserveQuotaAsync(request, ct);
            if (State.After is { } after) await after(result);
            return result;
        }
    }

    private async Task<World> StartAsync()
    {
        var database = $"closeplan_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var spy = new SpyState();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, configureServices: s =>
        {
            s.RemoveAll<IBackupLockHook>();
            s.AddSingleton<IBackupLockHook>(new ScriptedBackupLockHook());
            var original = s.Last(d => d.ServiceType == typeof(IStorageIngestion));
            s.Replace(ServiceDescriptor.Describe(typeof(IStorageIngestion), sp =>
            {
                var proxy = DispatchProxy.Create<IStorageIngestion, StorageSpy>();
                var spyProxy = (StorageSpy)(object)proxy;
                spyProxy.Inner = (IStorageIngestion)(original.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!));
                spyProxy.State = spy;
                return proxy;
            }, original.Lifetime));
        });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var root = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value);
        var device = Guid.NewGuid();
        var w = new World
        {
            Host = host, Lucia = lucia, LuciaRoot = root, LuciaPwa = await LoginAsync(host, "lucia"), Device = device, Spy = spy,
            DeviceToken = await host.MintAsync("device", userId: lucia, deviceId: device),
        };
        w.Run = await OpenRunAsync(w, w.DeviceToken, w.Device, "Fotos", "DCIM");
        return w;
    }

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static Task<HttpResponseMessage> DeviceAsync(World w, HttpMethod method, string path, object? body, string? bearer = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", bearer ?? w.DeviceToken);
        request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return w.Host.SecureClient().SendAsync(request);
    }

    private static async Task<Guid> OpenRunAsync(World w, string token, Guid device, string job, string source)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = device, name = job, targetFolderId = w.LuciaRoot,
            sources = new[] { new { name = source, clientPath = "/storage/emulated/0/" + source } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        }, w.LuciaPwa);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var jobId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var open = await DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId, trigger = "manual" }, token);
        var body = await JsonAsync(open);
        Assert.True(open.IsSuccessStatusCode, body.ToString());
        return body.GetProperty("id").GetGuid();
    }

    private static readonly DateTime Started = DateTime.UtcNow;
    private static string Mtime(int hoursAgo = 3) => Started.AddHours(-hoursAgo).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    private static string Hash(string content) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static object File(string path, string content, long? size = null) =>
        new { source = "DCIM", path, size = size ?? Encoding.UTF8.GetByteCount(content), mtime = Mtime(), sha256 = Hash(content) };

    private static async Task SubmitAsync(World w, Guid batchId, params object[] entries)
    {
        var response = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId, entries, deletions = Array.Empty<object>() });
        Assert.True(response.IsSuccessStatusCode, (await JsonAsync(response)).ToString());
    }

    private static Task<HttpResponseMessage> CloseAsync(World w, int batches, int entries, int deletions = 0, string? bearer = null) =>
        DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = batches, entryCount = entries, deletionCount = deletions }, bearer);

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await JsonAsync(response)).GetProperty("code").GetString());
    }

    private static string ConnectionOf(World w) => w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]!;

    private static async Task<object?> RawAsync(World w, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionOf(w));
        await connection.OpenAsync();
        var value = await new NpgsqlCommand(sql, connection).ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private static async Task<long> ScalarAsync(World w, string sql) => Convert.ToInt64(await RawAsync(w, sql));
    private static async Task<string?> TextAsync(World w, string sql) => (await RawAsync(w, sql))?.ToString();
    private static Task<string?> RunColumnAsync(World w, string column) => TextAsync(w, $"SELECT \"{column}\"::text FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'");

    private static async Task SetQuotasAsync(World w, long user, long? space = null)
    {
        await RawAsync(w, $"INSERT INTO storage.user_quotas (\"UserId\", \"QuotaBytes\") VALUES ('{w.Lucia}', {user}) ON CONFLICT (\"UserId\") DO UPDATE SET \"QuotaBytes\" = {user}");
        if (space is { } s) await RawAsync(w, $"UPDATE storage.spaces SET \"QuotaBytes\" = {s}");
    }

    private static async Task SeedFileAsync(World w, string name, string content, DateTimeOffset mtime)
    {
        var root = (Guid)(await RawAsync(w, $"SELECT \"DeviceRootNodeId\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"))!;
        var principal = new CurrentPrincipal(PrincipalType.Device, w.Device, w.Lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
        await InScopeAsync(w.Host, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            var folder = Assert.IsType<FolderResult.Ok>(await ingestion.EnsureFolderPathAsync(principal, root, "DCIM", default));
            var bytes = Encoding.UTF8.GetBytes(content);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            Assert.Equal(BlobStoreResult.Stored, await ingestion.StoreBlobAsync(hash, new MemoryStream(bytes), bytes.Length, default));
            Assert.IsType<CommitVersionResult.Created>(await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(folder.FolderNodeId, name, hash, bytes.Length, mtime, w.Device), default));
            return 0;
        });
    }

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        var entries = await InScopeAsync(host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync());
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    // Escenario: cerrar el plan reserva los bytes de link y upload, no los de unchanged (Q70)
    [Fact]
    public async Task Closing_reserves_only_link_and_upload_bytes_and_ends_the_plan()
    {
        await using var w = await StartAsync();
        await SetQuotasAsync(w, user: 1000);
        var mtime = DateTimeOffset.UtcNow.AddHours(-3);
        await SeedFileAsync(w, "same.jpg", "AAA", mtime);
        await SeedFileAsync(w, "other.jpg", "BBB", mtime);
        await SubmitAsync(w, Guid.NewGuid(),
            new { source = "DCIM", path = "same.jpg", size = 3, mtime = mtime.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), sha256 = Hash("AAA") },
            File("copy.jpg", "BBB"), File("new.jpg", "CCCC"));

        var response = await CloseAsync(w, 1, 3);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("uploading", (await JsonAsync(response)).GetProperty("phase").GetString());
        Assert.Equal("Done", await RunColumnAsync(w, "PlanPhase"));
        // copy.jpg (3 bytes) was linked in the same request, so only new.jpg (4 bytes) remains reserved.
        Assert.Equal(4, await ScalarAsync(w, "SELECT \"RemainingBytes\" FROM storage.quota_reservations WHERE \"State\" = 'Active'"));
        Assert.Equal(7, await ScalarAsync(w, $"SELECT \"ReservedBytes\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"));
        Assert.Equal(4, await ScalarAsync(w, $"SELECT coalesce(max(\"ReservedBytes\"), 0) FROM storage.usage_counters WHERE \"ScopeType\" = 'User' AND \"ScopeId\" = '{w.Lucia}'"));
    }

    // Escenario: el plan no cabe en la cuota (Q70): 507, la Ejecución falla y nada se transfiere
    [Fact]
    public async Task A_plan_that_does_not_fit_gives_507_with_the_scopes_and_fails_the_Run()
    {
        await using var w = await StartAsync();
        await SetQuotasAsync(w, user: 1000, space: 1000);
        await SeedFileAsync(w, "big.bin", new string('A', 900), DateTimeOffset.UtcNow.AddHours(-3));
        await SubmitAsync(w, Guid.NewGuid(), File("new.bin", "X", size: 300));

        var response = await CloseAsync(w, 1, 1);

        Assert.Equal((HttpStatusCode)507, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("quota_exceeded", body.GetProperty("code").GetString());
        var scopes = body.GetProperty("scopes").EnumerateArray().OrderBy(s => s.GetProperty("scope").GetString()).ToArray();
        Assert.Equal(new[] { "space", "user" }.AsEnumerable(), scopes.Select(s => s.GetProperty("scope").GetString()!));
        Assert.All(scopes, s =>
        {
            Assert.Equal(300, s.GetProperty("requiredBytes").GetInt64());
            Assert.Equal(100, s.GetProperty("availableBytes").GetInt64());
            Assert.Equal(200, s.GetProperty("missingBytes").GetInt64());
        });
        Assert.Equal("Failed", await RunColumnAsync(w, "State"));
        Assert.Equal("quota_exceeded", await RunColumnAsync(w, "EndReason"));
        Assert.Equal(0, await ScalarAsync(w, "SELECT count(*) FROM storage.quota_reservations"));
        Assert.Equal(0, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" <> 'Cancelled'"));
        Assert.Contains(await AuditAsync(w.Host), a => a.Action == "backup.run.finished");
    }

    // Escenario: plan incompleto
    [Fact]
    public async Task An_incomplete_plan_gives_409_with_expected_and_received_and_changes_nothing()
    {
        await using var w = await StartAsync();
        await SubmitAsync(w, Guid.NewGuid(), File("a.jpg", "A1"));

        var response = await CloseAsync(w, 2, 2);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("plan_incomplete", body.GetProperty("code").GetString());
        Assert.Equal((2, 2, 0), (body.GetProperty("expected").GetProperty("batchCount").GetInt32(), body.GetProperty("expected").GetProperty("entryCount").GetInt32(), body.GetProperty("expected").GetProperty("deletionCount").GetInt32()));
        Assert.Equal((1, 1, 0), (body.GetProperty("received").GetProperty("batchCount").GetInt32(), body.GetProperty("received").GetProperty("entryCount").GetInt32(), body.GetProperty("received").GetProperty("deletionCount").GetInt32()));
        Assert.Equal("Open", await RunColumnAsync(w, "PlanPhase"));
        Assert.Equal(0, w.Spy.Calls);
    }

    // Escenario: el Espacio se está eliminando
    [Fact]
    public async Task A_deleting_Space_gives_409_space_deleting_and_fails_the_Run()
    {
        await using var w = await StartAsync();
        await SubmitAsync(w, Guid.NewGuid(), File("a.jpg", "A1"));
        w.Spy.Before = _ => new QuotaReservationResult.SpaceDeleting();

        await AssertErrorAsync(await CloseAsync(w, 1, 1), HttpStatusCode.Conflict, "space_deleting");

        Assert.Equal("Failed", await RunColumnAsync(w, "State"));
        Assert.Equal("space_deleting", await RunColumnAsync(w, "EndReason"));
    }

    // Escenario: la reserva ya estaba liberada (caducada): la Ejecución se abandona
    [Fact]
    public async Task A_released_reservation_abandons_the_Run_with_run_not_active()
    {
        await using var w = await StartAsync();
        await SubmitAsync(w, Guid.NewGuid(), File("a.jpg", "A1"));
        w.Spy.Before = _ => new QuotaReservationResult.Released();

        await AssertErrorAsync(await CloseAsync(w, 1, 1), HttpStatusCode.Conflict, "run_not_active");

        Assert.Equal("Abandoned", await RunColumnAsync(w, "State"));
        Assert.Equal("reservation_released", await RunColumnAsync(w, "EndReason"));
    }

    // Escenario: Storage ocupado: 503 con Retry-After y la fase no cambia; el reintento termina
    [Fact]
    public async Task A_busy_Storage_gives_503_with_Retry_After_and_the_retry_completes()
    {
        await using var w = await StartAsync();
        await SubmitAsync(w, Guid.NewGuid(), File("a.jpg", "A1"));
        w.Spy.Before = _ => new QuotaReservationResult.Busy();

        var busy = await CloseAsync(w, 1, 1);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
        Assert.True(busy.Headers.Contains("Retry-After"));
        Assert.Equal("backup_busy", (await JsonAsync(busy)).GetProperty("code").GetString());
        Assert.Equal("Closing", await RunColumnAsync(w, "PlanPhase"));

        w.Spy.Before = null;
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(w, 1, 1)).StatusCode);
        Assert.Equal("Done", await RunColumnAsync(w, "PlanPhase"));
    }

    // Escenario C3 (6.13): el proceso cae tras reservar y antes de pasar a Linking; el reintento recupera la misma reserva
    [Fact]
    public async Task A_crash_after_the_reservation_is_resumed_by_the_repeat_with_the_same_reservation()
    {
        await using var w = await StartAsync();
        await SubmitAsync(w, Guid.NewGuid(), File("a.jpg", "A1"));
        w.Spy.After = _ => throw new InvalidOperationException("crash after reserve");

        try { await CloseAsync(w, 1, 1); } catch (InvalidOperationException) { }
        Assert.Equal("Closing", await RunColumnAsync(w, "PlanPhase"));
        var reservation = await TextAsync(w, "SELECT \"Id\"::text FROM storage.quota_reservations WHERE \"State\" = 'Active'");
        Assert.NotNull(reservation);

        w.Spy.After = null;
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(w, 1, 1)).StatusCode);
        Assert.Equal("Done", await RunColumnAsync(w, "PlanPhase"));
        Assert.Equal(reservation, await RunColumnAsync(w, "QuotaReservationId"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM storage.quota_reservations"));
    }

    // Escenario C4 (6.13): un lote nuevo tras cerrar es plan_closed; un lote ya aceptado recibe su respuesta guardada
    [Fact]
    public async Task After_closing_a_new_batch_is_plan_closed_and_an_accepted_batch_replays()
    {
        await using var w = await StartAsync();
        var accepted = Guid.NewGuid();
        await SubmitAsync(w, accepted, File("a.jpg", "A1"));
        w.Spy.Before = _ => new QuotaReservationResult.Busy();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await CloseAsync(w, 1, 1)).StatusCode);

        var late = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId = Guid.NewGuid(), entries = new[] { File("b.jpg", "B1") }, deletions = Array.Empty<object>() });
        await AssertErrorAsync(late, HttpStatusCode.Conflict, "plan_closed");
        var replay = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId = accepted, entries = new[] { File("a.jpg", "A1") }, deletions = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_entries"));
    }

    // Escenario: otro Device no cierra el plan ajeno
    [Fact]
    public async Task Another_Device_gets_run_not_found_and_an_access_denied_audit()
    {
        await using var w = await StartAsync();
        var other = Guid.NewGuid();
        var otherToken = await w.Host.MintAsync("device", userId: w.Lucia, deviceId: other);

        await AssertErrorAsync(await CloseAsync(w, 0, 0, bearer: otherToken), HttpStatusCode.NotFound, "run_not_found");

        Assert.Single(await AuditAsync(w.Host), a => a.Action == "backup.access.denied" && a.Outcome == "Denied");
        Assert.Equal("Open", await RunColumnAsync(w, "PlanPhase"));
    }

    // Escenario: repetir el cierre en Linking responde el estado actual sin reservar de nuevo
    [Fact]
    public async Task Repeating_the_close_after_the_plan_answers_the_current_state_without_a_second_reservation()
    {
        await using var w = await StartAsync();
        await SubmitAsync(w, Guid.NewGuid(), File("a.jpg", "A1"));
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(w, 1, 1)).StatusCode);

        var again = await CloseAsync(w, 1, 1);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("uploading", (await JsonAsync(again)).GetProperty("phase").GetString());
        Assert.Equal(1, w.Spy.Calls);
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM storage.quota_reservations"));
    }
}
