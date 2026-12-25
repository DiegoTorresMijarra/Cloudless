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
using DeviceCloud.Ingest.Contracts;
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

/// <summary>Issue 0114 (backup.md 6.5, 6.6, 6.12, protocolo-backup.md 4.6 and 4.7), integration layer (ADR-0017): the link phase and the activation of the uploads.</summary>
public sealed class LinkPhaseTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required Guid Target { get; init; }
        public required string LuciaPwa { get; init; }
        public required Guid Device { get; init; }
        public required string DeviceToken { get; init; }
        public required Hooks Spy { get; init; }
        public string? PabloPwa { get; init; }
        public Guid Run { get; set; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    /// <summary>Lets a test intercept <c>CommitVersionAsync</c> (Storage) and <c>ActivateAsync</c> (Ingest) without touching the rest of the ports.</summary>
    public sealed class Hooks
    {
        public Func<CommitVersionRequest, Func<Task<CommitVersionResult>>, Task<CommitVersionResult>>? Commit { get; set; }
        public Func<Task>? AfterActivate { get; set; }
        public int Commits;
        public int Activations;
    }

    public class StorageSpy : DispatchProxy
    {
        public IStorageIngestion Inner { get; set; } = null!;
        public Hooks State { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IStorageIngestion.CommitVersionAsync)) return CommitAsync((CurrentPrincipal)args![0]!, (CommitVersionRequest)args[1]!, (CancellationToken)args[2]!);
            try { return method.Invoke(Inner, args); }
            catch (TargetInvocationException e) { ExceptionDispatchInfo.Capture(e.InnerException!).Throw(); throw; }
        }

        private Task<CommitVersionResult> CommitAsync(CurrentPrincipal principal, CommitVersionRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref State.Commits);
            Task<CommitVersionResult> Real() => Inner.CommitVersionAsync(principal, request, ct);
            return State.Commit is { } hook ? hook(request, Real) : Real();
        }
    }

    public class IngestSpy : DispatchProxy
    {
        public IIngestUploads Inner { get; set; } = null!;
        public Hooks State { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IIngestUploads.ActivateAsync)) return ActivateAsync((Guid)args![0]!, (Guid?)args[1], (CancellationToken)args[2]!);
            try { return method.Invoke(Inner, args); }
            catch (TargetInvocationException e) { ExceptionDispatchInfo.Capture(e.InnerException!).Throw(); throw; }
        }

        private async Task<int> ActivateAsync(Guid correlation, Guid? reservation, CancellationToken ct)
        {
            Interlocked.Increment(ref State.Activations);
            var moved = await Inner.ActivateAsync(correlation, reservation, ct);
            if (State.AfterActivate is { } after) await after();
            return moved;
        }
    }

    private static void Spy<TPort, TProxy>(IServiceCollection s, Action<TProxy, TPort> configure) where TProxy : DispatchProxy where TPort : class
    {
        var original = s.Last(d => d.ServiceType == typeof(TPort));
        s.Replace(ServiceDescriptor.Describe(typeof(TPort), sp =>
        {
            var proxy = DispatchProxy.Create<TPort, TProxy>();
            configure((TProxy)(object)proxy, (TPort)(original.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!)));
            return proxy;
        }, original.Lifetime));
    }

    private async Task<World> StartAsync(Dictionary<string, string>? extra = null, bool shared = false)
    {
        var database = $"linkphase_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var hooks = new Hooks();
        var settings = new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" };
        foreach (var (k, v) in extra ?? []) settings[k] = v;
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: settings, configureServices: s =>
        {
            s.RemoveAll<IBackupLockHook>();
            s.AddSingleton<IBackupLockHook>(new ScriptedBackupLockHook());
            Spy<IStorageIngestion, StorageSpy>(s, (p, inner) => { p.Inner = inner; p.State = hooks; });
            Spy<IIngestUploads, IngestSpy>(s, (p, inner) => { p.Inner = inner; p.State = hooks; });
        });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var luciaPwa = await LoginAsync(host, "lucia");
        var target = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value);
        string? pabloPwa = null;
        if (shared)
        {
            var pablo = (await SeedUserAsync(host, "pablo", IdentityRole.User)).Value;
            pabloPwa = await LoginAsync(host, "pablo");
            var pabloRoot = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(pablo, default))!.RootNodeId.Value);
            var folder = await SendAsync(host, HttpMethod.Post, $"/api/nodes/{pabloRoot}/folders", new { name = "Compartida" }, pabloPwa);
            Assert.Equal(HttpStatusCode.Created, folder.StatusCode);
            target = (await JsonAsync(folder)).GetProperty("id").GetGuid();
            var grant = await SendAsync(host, HttpMethod.Put, $"/api/nodes/{target}/acl/entries/user/{lucia}", new { allow = new[] { "read", "write", "backup.manage" } }, pabloPwa);
            Assert.True(grant.IsSuccessStatusCode, await grant.Content.ReadAsStringAsync());
        }
        var device = Guid.NewGuid();
        var w = new World
        {
            Host = host, Lucia = lucia, Target = target, LuciaPwa = luciaPwa, Device = device, Spy = hooks, PabloPwa = pabloPwa,
            DeviceToken = await host.MintAsync("device", userId: lucia, deviceId: device),
        };
        w.Run = await OpenRunAsync(w);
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

    private static async Task<Guid> OpenRunAsync(World w)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = w.Device, name = "Fotos", targetFolderId = w.Target,
            sources = new[] { new { name = "DCIM", clientPath = "/storage/emulated/0/DCIM" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        }, w.LuciaPwa);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var jobId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var open = await DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId, trigger = "manual" });
        var body = await JsonAsync(open);
        Assert.True(open.IsSuccessStatusCode, body.ToString());
        return body.GetProperty("id").GetGuid();
    }

    private static readonly DateTime Started = DateTime.UtcNow;
    private static string Mtime() => Started.AddHours(-3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    private static string Hex(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    private static object File(string path, string content) => new { source = "DCIM", path, size = Encoding.UTF8.GetByteCount(content), mtime = Mtime(), sha256 = "sha256:" + Hex(content) };

    private static async Task SubmitAsync(World w, params object[] entries)
    {
        var response = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId = Guid.NewGuid(), entries, deletions = Array.Empty<object>() });
        Assert.True(response.IsSuccessStatusCode, (await JsonAsync(response)).ToString());
    }

    private static Task<HttpResponseMessage> CloseAsync(World w, int batches, int entries) =>
        DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = batches, entryCount = entries, deletionCount = 0 });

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
    private static Task<long> EntriesAsync(World w, string where) => ScalarAsync(w, $"SELECT count(*) FROM backup.backup_run_entries WHERE \"RunId\" = '{w.Run}' AND {where}");

    private static CurrentPrincipal DevicePrincipal(World w) => new(PrincipalType.Device, w.Device, w.Lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static async Task SeedFileAsync(World w, string name, string content)
    {
        var root = (Guid)(await RawAsync(w, $"SELECT \"DeviceRootNodeId\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"))!;
        await InScopeAsync(w.Host, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            var principal = DevicePrincipal(w);
            var folder = Assert.IsType<FolderResult.Ok>(await ingestion.EnsureFolderPathAsync(principal, root, "DCIM", default));
            var bytes = Encoding.UTF8.GetBytes(content);
            Assert.Equal(BlobStoreResult.Stored, await ingestion.StoreBlobAsync(Hex(content), new MemoryStream(bytes), bytes.Length, default));
            Assert.IsType<CommitVersionResult.Created>(await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(folder.FolderNodeId, name, Hex(content), bytes.Length, DateTimeOffset.UtcNow.AddHours(-3), w.Device), default));
            return 0;
        });
    }

    private static async Task SetUserQuotaAsync(World w, long user) =>
        await RawAsync(w, $"INSERT INTO storage.user_quotas (\"UserId\", \"QuotaBytes\") VALUES ('{w.Lucia}', {user}) ON CONFLICT (\"UserId\") DO UPDATE SET \"QuotaBytes\" = {user}");

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        var entries = await InScopeAsync(host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync());
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    private static async Task SeedLinksAsync(World w, int count)
    {
        for (var i = 1; i <= count; i++) await SeedFileAsync(w, $"s{i}.jpg", $"L{i}");
    }

    // Escenario: crear las Versiones de link y pasar a Uploading
    [Fact]
    public async Task Links_become_Versions_the_reservation_drops_and_the_Run_moves_to_Uploading()
    {
        await using var w = await StartAsync();
        await SeedLinksAsync(w, 3);
        await SubmitAsync(w, File("c1.jpg", "L1"), File("c2.jpg", "L2"), File("c3.jpg", "L3"), File("u1.jpg", "UP1"), File("u2.jpg", "UPL2"));
        var before = await ScalarAsync(w, "SELECT count(*) FROM storage.file_versions");

        var response = await CloseAsync(w, 1, 5);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("uploading", body.GetProperty("phase").GetString());
        Assert.Equal(2, body.GetProperty("pendingUploads").GetInt32());
        Assert.Equal(0, body.GetProperty("convertedToUpload").GetInt32());
        Assert.Equal(before + 3, await ScalarAsync(w, "SELECT count(*) FROM storage.file_versions"));
        Assert.Equal(3, await ScalarAsync(w, "SELECT count(*) FROM storage.nodes WHERE \"Name\" IN ('c1.jpg','c2.jpg','c3.jpg')"));
        Assert.Equal(3, await EntriesAsync(w, "\"State\" = 'Linked'"));
        Assert.Equal(7, await ScalarAsync(w, "SELECT \"RemainingBytes\" FROM storage.quota_reservations WHERE \"State\" = 'Active'"));
        Assert.Equal(2, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Ready'"));
        Assert.Equal("Done", await RunColumnAsync(w, "PlanPhase"));
        Assert.Equal("Uploading", await RunColumnAsync(w, "State"));
        Assert.NotNull(await RunColumnAsync(w, "UploadsActivatedAt"));
    }

    // Escenario: progreso por lotes
    [Fact]
    public async Task When_the_time_budget_is_spent_the_close_answers_202_with_progress_and_the_repeat_finishes()
    {
        await using var w = await StartAsync(new() { ["Backup:LinkBatchSize"] = "10", ["Backup:LinkTimeBudget"] = "00:00:01" });
        await SeedLinksAsync(w, 12);
        await SubmitAsync(w, Enumerable.Range(1, 12).Select(i => File($"c{i}.jpg", $"L{i}")).ToArray());
        var slow = true;
        w.Spy.Commit = async (_, real) =>
        {
            if (slow) { slow = false; await Task.Delay(TimeSpan.FromMilliseconds(1200)); }
            return await real();
        };

        var first = await CloseAsync(w, 1, 12);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var body = await JsonAsync(first);
        Assert.Equal("linking", body.GetProperty("phase").GetString());
        Assert.True(body.GetProperty("remaining").GetInt32() > 0);
        Assert.True(body.GetProperty("linked").GetInt32() > 0);

        // The repeat links the rest within the same 1 s budget; on a slow machine it may need more than one round,
        // each of them a 202 that makes progress, so it is repeated (bounded) until it finishes.
        var second = await CloseAsync(w, 1, 12);
        for (var round = 0; round < 5 && second.StatusCode == HttpStatusCode.Accepted; round++)
        {
            Assert.Equal("linking", (await JsonAsync(second)).GetProperty("phase").GetString());
            second = await CloseAsync(w, 1, 12);
        }

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("uploading", (await JsonAsync(second)).GetProperty("phase").GetString());
        Assert.Equal(12, await EntriesAsync(w, "\"State\" = 'Linked'"));
        Assert.Equal(12, await ScalarAsync(w, "SELECT count(*) FROM storage.nodes WHERE \"Name\" LIKE 'c%.jpg'"));
    }

    // Escenario: dos cierres simultaneos
    [Fact]
    public async Task Two_simultaneous_closes_create_the_Versions_once_and_the_second_answers_202_without_working()
    {
        await using var w = await StartAsync();
        await SeedLinksAsync(w, 2);
        await SubmitAsync(w, File("c1.jpg", "L1"), File("c2.jpg", "L2"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Spy.Commit = async (_, real) =>
        {
            entered.TrySetResult();
            await release.Task;
            return await real();
        };

        Volatile.Write(ref w.Spy.Commits, 0);
        var firstClose = CloseAsync(w, 1, 2);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = await CloseAsync(w, 1, 2);

        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal("linking", (await JsonAsync(second)).GetProperty("phase").GetString());
        Assert.Equal(1, Volatile.Read(ref w.Spy.Commits));
        release.SetResult();
        var first = await firstClose;
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(2, await ScalarAsync(w, "SELECT count(*) FROM storage.nodes WHERE \"Name\" IN ('c1.jpg','c2.jpg')"));
        Assert.Equal(2, Volatile.Read(ref w.Spy.Commits));
    }

    // Escenario: el Blob pasa a Deleting antes del commit
    [Fact]
    public async Task A_Blob_that_became_unavailable_converts_the_link_into_a_Ready_upload_listed_by_the_endpoint()
    {
        await using var w = await StartAsync();
        await SeedLinksAsync(w, 1);
        await SubmitAsync(w, File("c1.jpg", "L1"));
        await RawAsync(w, $"UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = now() WHERE \"Hash\" = '{Hex("L1")}'::char(64)");

        var response = await CloseAsync(w, 1, 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(1, body.GetProperty("convertedToUpload").GetInt32());
        Assert.Equal(1, body.GetProperty("pendingUploads").GetInt32());
        Assert.Equal("Upload", await TextAsync(w, $"SELECT \"Classification\"::text FROM backup.backup_run_entries WHERE \"RunId\" = '{w.Run}'"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Ready' AND \"GrantKey\" LIKE '%:link'"));
        var list = await JsonAsync(await DeviceAsync(w, HttpMethod.Get, $"/api/backup/runs/{w.Run}/uploads", null));
        var item = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal("c1.jpg", item.GetProperty("path").GetString());
        Assert.Equal(await TextAsync(w, "SELECT \"Id\" FROM ingest.uploads"), item.GetProperty("uploadId").GetString());
    }

    // Escenario: carpeta de origen en la papelera
    [Fact]
    public async Task A_trashed_Device_root_gives_node_in_trash_per_entry_and_the_Run_continues()
    {
        await using var w = await StartAsync();
        await SeedLinksAsync(w, 2);
        await SubmitAsync(w, File("c1.jpg", "L1"), File("c2.jpg", "L2"));
        // Storage ignores a trashed folder of the same name when it ensures a path, so the origin that is in the trash is the Device root itself.
        var root = await TextAsync(w, "SELECT \"Id\"::text FROM storage.nodes WHERE \"Name\" = 'Minted'");
        var trash = await SendAsync(w.Host, HttpMethod.Delete, $"/api/nodes/{root}", null, w.LuciaPwa);
        Assert.True(trash.IsSuccessStatusCode, await trash.Content.ReadAsStringAsync());

        var response = await CloseAsync(w, 1, 2);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("uploading", (await JsonAsync(response)).GetProperty("phase").GetString());
        Assert.Equal(2, await EntriesAsync(w, "\"State\" = 'Failed' AND \"ErrorCode\" = 'node_in_trash'"));
        Assert.Equal(2, await ScalarAsync(w, $"SELECT count(*) FROM backup.run_issues WHERE \"RunId\" = '{w.Run}' AND \"Code\" = 'node_in_trash'"));
        Assert.Equal("Uploading", await RunColumnAsync(w, "State"));
    }

    // Decisión del PM: un plan solo con ficheros vacíos no tiene reserva y aun así activa las subidas
    [Fact]
    public async Task A_plan_with_only_an_empty_file_answers_200_uploading_and_the_upload_is_Ready()
    {
        await using var w = await StartAsync();
        await SubmitAsync(w, File("empty.txt", ""));

        var response = await CloseAsync(w, 1, 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("uploading", (await JsonAsync(response)).GetProperty("phase").GetString());
        Assert.Equal("Uploading", await RunColumnAsync(w, "State"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Ready' AND \"QuotaReservationId\" IS NULL"));
    }

    // Escenario C5: el proceso cae entre activar y guardar Uploading
    [Fact]
    public async Task A_crash_between_activating_and_saving_Uploading_is_recovered_by_the_repeat()
    {
        await using var w = await StartAsync();
        await SeedLinksAsync(w, 1);
        await SubmitAsync(w, File("c1.jpg", "L1"), File("u1.jpg", "UP1"), File("u2.jpg", "UPL2"));
        w.Spy.AfterActivate = () => throw new InvalidOperationException("crash after activate");

        try { await CloseAsync(w, 1, 3); } catch (InvalidOperationException) { }
        Assert.Equal("Linking", await RunColumnAsync(w, "PlanPhase"));
        Assert.Equal(2, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Ready'"));

        w.Spy.AfterActivate = null;
        var again = await CloseAsync(w, 1, 3);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("uploading", (await JsonAsync(again)).GetProperty("phase").GetString());
        Assert.Equal(2, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Ready'"));
        Assert.Equal("Uploading", await RunColumnAsync(w, "State"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM storage.nodes WHERE \"Name\" = 'c1.jpg'"));
        var third = await CloseAsync(w, 1, 3);
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
    }

    // Escenario: el usuario perdio el permiso de escritura
    [Fact]
    public async Task Losing_write_access_gives_denied_per_entry_without_Versions_and_Storage_audits_it()
    {
        await using var w = await StartAsync(shared: true);
        await SeedLinksAsync(w, 1);
        await SubmitAsync(w, File("c1.jpg", "L1"));
        var change = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{w.Target}/acl/entries/user/{w.Lucia}", new { allow = new[] { "read", "backup.manage" } }, w.PabloPwa!);
        Assert.True(change.IsSuccessStatusCode, await change.Content.ReadAsStringAsync());
        var versions = await ScalarAsync(w, "SELECT count(*) FROM storage.file_versions");

        var response = await CloseAsync(w, 1, 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await EntriesAsync(w, "\"State\" = 'Failed' AND \"ErrorCode\" = 'denied'"));
        Assert.Equal(versions, await ScalarAsync(w, "SELECT count(*) FROM storage.file_versions"));
        Assert.Contains(await AuditAsync(w.Host), a => a.Action == "storage.access.denied" && a.Outcome.Equals("Denied", StringComparison.OrdinalIgnoreCase));
    }

    // Issue 0145, escenario 9: el permiso se exige sobre el File, no solo sobre la carpeta (D5)
    [Fact]
    public async Task A_deny_on_the_existing_File_gives_denied_for_its_entry_without_Versions_and_it_is_audited()
    {
        await using var w = await StartAsync(shared: true);
        await SeedFileAsync(w, "a.jpg", "A");
        await SeedFileAsync(w, "other.jpg", "NEW");
        var file = (Guid)(await RawAsync(w, "SELECT \"Id\" FROM storage.nodes WHERE \"Name\" = 'a.jpg'"))!;
        await SubmitAsync(w, File("a.jpg", "NEW"));
        var change = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{file}/acl/entries/user/{w.Lucia}", new { allow = Array.Empty<string>(), deny = new[] { "write" } }, w.PabloPwa!);
        Assert.True(change.IsSuccessStatusCode, await change.Content.ReadAsStringAsync());
        var versions = await ScalarAsync(w, "SELECT count(*) FROM storage.file_versions");

        var response = await CloseAsync(w, 1, 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await EntriesAsync(w, "\"State\" = 'Failed' AND \"ErrorCode\" = 'denied'"));
        Assert.Equal(versions, await ScalarAsync(w, "SELECT count(*) FROM storage.file_versions"));
        Assert.Contains(await AuditAsync(w.Host), e => e.Action == "storage.access.denied" && e.Outcome.Equals("Denied", StringComparison.OrdinalIgnoreCase));
    }

    // Escenario B1: cuota exacta; cada subida se confirma con la reserva y su parte
    [Fact]
    public async Task Exact_quota_every_upload_confirms_with_its_share_and_the_reservation_returns_to_zero()
    {
        await using var w = await StartAsync();
        await SetUserQuotaAsync(w, 1000);
        await SeedFileAsync(w, "big.bin", new string('B', 700));
        var contents = new[] { new string('a', 100), new string('b', 100), new string('c', 100) };
        await SubmitAsync(w, contents.Select((c, i) => File($"n{i}.bin", c)).ToArray());

        var response = await CloseAsync(w, 1, 3);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, (await JsonAsync(response)).GetProperty("pendingUploads").GetInt32());
        var rows = new List<(string File, string Sha, long Size, Guid Reservation, long Share)>();
        await using (var connection = new NpgsqlConnection(ConnectionOf(w)))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT \"FileName\", \"Sha256\", \"Size\", \"QuotaReservationId\", \"ReservedShareBytes\" FROM ingest.uploads ORDER BY \"FileName\"", connection);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetGuid(3), reader.GetInt64(4)));
        }
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal(100, r.Share));

        await InScopeAsync(w.Host, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            var principal = DevicePrincipal(w);
            var root = (Guid)(await RawAsync(w, $"SELECT \"DeviceRootNodeId\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"))!;
            var folder = Assert.IsType<FolderResult.Ok>(await ingestion.EnsureFolderPathAsync(principal, root, "DCIM", default));
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var bytes = Encoding.UTF8.GetBytes(contents[i]);
                Assert.Equal(BlobStoreResult.Stored, await ingestion.StoreBlobAsync(r.Sha, new MemoryStream(bytes), bytes.Length, default));
                var result = await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(folder.FolderNodeId, r.File, r.Sha, r.Size, DateTimeOffset.UtcNow.AddHours(-3), w.Device, r.Reservation, r.Share), default);
                Assert.IsType<CommitVersionResult.Created>(result);
            }
            return 0;
        });

        Assert.Equal(1000, await ScalarAsync(w, $"SELECT \"UsedBytes\" FROM storage.usage_counters WHERE \"ScopeType\" = 'User' AND \"ScopeId\" = '{w.Lucia}'"));
        Assert.Equal(0, await ScalarAsync(w, $"SELECT \"ReservedBytes\" FROM storage.usage_counters WHERE \"ScopeType\" = 'User' AND \"ScopeId\" = '{w.Lucia}'"));
    }

    // GET /uploads: paginacion, cursor invalido y Ejecucion ajena con sus codigos HTTP exactos
    [Fact]
    public async Task Listing_pending_uploads_pages_by_cursor_and_answers_400_invalid_cursor_and_404_run_not_found()
    {
        await using var w = await StartAsync();
        await SubmitAsync(w, File("u1.jpg", "UP1"), File("u2.jpg", "UP22"), File("u3.jpg", "UP333"));
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(w, 1, 3)).StatusCode);

        var page = await JsonAsync(await DeviceAsync(w, HttpMethod.Get, $"/api/backup/runs/{w.Run}/uploads?limit=2", null));
        Assert.Equal(2, page.GetProperty("items").GetArrayLength());
        var cursor = page.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        // protocolo-backup.md 2 and 4.7: the hash travels as "sha256:<hex>".
        Assert.Equal(["sha256:" + Hex("UP1"), "sha256:" + Hex("UP22")], page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("sha256").GetString()));
        var rest = await JsonAsync(await DeviceAsync(w, HttpMethod.Get, $"/api/backup/runs/{w.Run}/uploads?limit=2&cursor={Uri.EscapeDataString(cursor!)}", null));
        Assert.Single(rest.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, rest.GetProperty("nextCursor").ValueKind);

        var bad = await DeviceAsync(w, HttpMethod.Get, $"/api/backup/runs/{w.Run}/uploads?cursor=%25%25", null);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("invalid_cursor", (await JsonAsync(bad)).GetProperty("code").GetString());

        var other = await w.Host.MintAsync("device", userId: w.Lucia, deviceId: Guid.NewGuid());
        var foreign = await DeviceAsync(w, HttpMethod.Get, $"/api/backup/runs/{w.Run}/uploads", null, other);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("run_not_found", (await JsonAsync(foreign)).GetProperty("code").GetString());
    }
}
