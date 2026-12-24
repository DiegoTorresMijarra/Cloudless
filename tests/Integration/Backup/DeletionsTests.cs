using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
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

/// <summary>Issue 0120 (backup.md 6.6, protocolo-backup.md 4.8), integration layer (ADR-0017): the deletions of the plan go to the trash as the Device over PostgreSQL and the real Storage.</summary>
public sealed class DeletionsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    /// <summary>Lets a test run an action right after Storage answered the lookup of the current Files (the interleaving of case C8, forced without delays).</summary>
    public sealed class Hooks { public Func<Task>? AfterLookup { get; set; } /* Lookups to let pass first: the massive-deletion decision (0121) looks the Files up once before the apply pass. */ public int SkipLookups { get; set; } }

    public class StorageSpy : DispatchProxy
    {
        public IStorageIngestion Inner { get; set; } = null!;
        public Hooks State { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            try
            {
                var result = method!.Invoke(Inner, args);
                if (method.Name == nameof(IStorageIngestion.GetCurrentFilesAsync)) return AfterAsync((Task<IReadOnlyList<PathLookup>>)result!);
                return result;
            }
            catch (TargetInvocationException e) { ExceptionDispatchInfo.Capture(e.InnerException!).Throw(); throw; }
        }

        private async Task<IReadOnlyList<PathLookup>> AfterAsync(Task<IReadOnlyList<PathLookup>> real)
        {
            var found = await real;
            if (State.SkipLookups > 0) { State.SkipLookups--; return found; }
            if (State.AfterLookup is { } hook) { State.AfterLookup = null; await hook(); }
            return found;
        }
    }

    private sealed class World : IAsyncDisposable
    {
        public Hooks SpyHooks { get; set; } = null!;
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required Guid Target { get; init; }
        public required string LuciaPwa { get; init; }
        public required Guid Device { get; init; }
        public required string DeviceToken { get; init; }
        public string? PabloPwa { get; init; }
        public Guid Job { get; set; }
        public Guid Run { get; set; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync(bool shared = false)
    {
        var database = $"deletions_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var hooks = new Hooks();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, configureServices: s =>
            {
                var original = s.Last(d => d.ServiceType == typeof(IStorageIngestion));
                s.Replace(ServiceDescriptor.Describe(typeof(IStorageIngestion), sp =>
                {
                    var proxy = DispatchProxy.Create<IStorageIngestion, StorageSpy>();
                    var spy = (StorageSpy)(object)proxy;
                    spy.Inner = (IStorageIngestion)(original.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!));
                    spy.State = hooks;
                    return proxy;
                }, original.Lifetime));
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
            // read, write and backup.manage but not delete.
            var grant = await SendAsync(host, HttpMethod.Put, $"/api/nodes/{target}/acl/entries/user/{lucia}", new { allow = new[] { "read", "write", "backup.manage" } }, pabloPwa);
            Assert.True(grant.IsSuccessStatusCode, await grant.Content.ReadAsStringAsync());
        }
        var device = Guid.NewGuid();
        var w = new World
        {
            Host = host, Lucia = lucia, Target = target, LuciaPwa = luciaPwa, Device = device, PabloPwa = pabloPwa,
            DeviceToken = await host.MintAsync("device", userId: lucia, deviceId: device),
        };
        w.SpyHooks = hooks;
        await OpenRunAsync(w);
        return w;
    }

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static Task<HttpResponseMessage> DeviceAsync(World w, HttpMethod method, string path, object? body)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", w.DeviceToken);
        request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return w.Host.SecureClient().SendAsync(request);
    }

    private static object JobBody(World w, string mode) => new
    {
        deviceId = w.Device, name = "Fotos", targetFolderId = w.Target,
        sources = new[] { new { name = "DCIM", clientPath = "/storage/emulated/0/DCIM" } },
        schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
        deleteMode = mode,
    };

    private static async Task OpenRunAsync(World w)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", JobBody(w, "propagate"), w.LuciaPwa);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        w.Job = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var open = await DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId = w.Job, trigger = "manual" });
        var body = await JsonAsync(open);
        Assert.True(open.IsSuccessStatusCode, body.ToString());
        w.Run = body.GetProperty("id").GetGuid();
    }

    private static readonly DateTime Started = DateTime.UtcNow;
    private static string Mtime() => Started.AddHours(-3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    private static string Hex(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    private static object File(string path, string content) => new { source = "DCIM", path, size = Encoding.UTF8.GetByteCount(content), mtime = Mtime(), sha256 = "sha256:" + Hex(content) };
    private static object Deletion(string path) => new { source = "DCIM", path };

    private static string ConnectionOf(World w) => w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]!;

    private static async Task<object?> RawAsync(World w, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionOf(w));
        await connection.OpenAsync();
        var value = await new NpgsqlCommand(sql, connection).ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private static async Task<string?> TextAsync(World w, string sql) => (await RawAsync(w, sql))?.ToString();
    private static Task<string?> EntryAsync(World w, string path, string column) =>
        TextAsync(w, $"SELECT \"{column}\"::text FROM backup.backup_run_entries WHERE \"RunId\" = '{w.Run}' AND \"Kind\" = 'Deletion' AND \"RelativePath\" = '{path}'");

    private static CurrentPrincipal DevicePrincipal(World w) => new(PrincipalType.Device, w.Device, w.Lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    /// <summary>Seeds a File under the Device root as the Device would have committed it in an earlier Run.</summary>
    private static async Task<Guid> SeedFileAsync(World w, string relativeFolder, string name, string content)
    {
        var root = (Guid)(await RawAsync(w, $"SELECT \"DeviceRootNodeId\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"))!;
        return await InScopeAsync(w.Host, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            var principal = DevicePrincipal(w);
            var folder = Assert.IsType<FolderResult.Ok>(await ingestion.EnsureFolderPathAsync(principal, root, relativeFolder, default));
            var bytes = Encoding.UTF8.GetBytes(content);
            Assert.Equal(BlobStoreResult.Stored, await ingestion.StoreBlobAsync(Hex(content), new MemoryStream(bytes), bytes.Length, default));
            Assert.IsType<CommitVersionResult.Created>(await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(folder.FolderNodeId, name, Hex(content), bytes.Length, DateTimeOffset.UtcNow.AddHours(-3), w.Device), default));
            var current = await ingestion.GetCurrentFilesAsync(folder.FolderNodeId, [name], default);
            return Assert.IsType<PathLookup.File>(current[0]).NodeId;
        });
    }

    private static Task<string?> NodeStateAsync(World w, Guid node) => TextAsync(w, $"SELECT \"State\"::text FROM storage.nodes WHERE \"Id\" = '{node}'");

    private static async Task<HttpResponseMessage> PlanAsync(World w, object[] files, params string[] deletions)
    {
        var batch = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId = Guid.NewGuid(), entries = files, deletions = deletions.Select(Deletion).ToArray() });
        Assert.True(batch.IsSuccessStatusCode, (await JsonAsync(batch)).ToString());
        return await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = 1, entryCount = files.Length, deletionCount = deletions.Length });
    }

    private static async Task<JsonElement> CompleteAsync(World w) => await JsonAsync(await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/complete", null));

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        var entries = await InScopeAsync(host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync());
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    private static long Stat(JsonElement report, string name) => report.GetProperty("stats").GetProperty(name).GetInt64();

    // Escenario: borrado propagado
    [Fact]
    public async Task A_propagated_deletion_sends_the_File_to_the_trash_as_the_Device_and_counts_as_deleted()
    {
        await using var w = await StartAsync();
        var file = await SeedFileAsync(w, "DCIM", "a.jpg", "A");

        var close = await PlanAsync(w, [], "a.jpg");
        var report = await CompleteAsync(w);

        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        Assert.Equal("Deleted", await EntryAsync(w, "a.jpg", "State"));
        Assert.Equal("Trashed", await NodeStateAsync(w, file));
        Assert.Contains(("storage.node.trashed", "Succeeded"), await AuditAsync(w.Host));
        Assert.Equal("completed", report.GetProperty("state").GetString());
        Assert.Equal(1, Stat(report, "deleted"));
    }

    // protocolo-backup.md 4.6
    [Fact]
    public async Task The_close_answers_with_the_counts_of_the_deletions_and_the_repeat_answers_the_same()
    {
        await using var w = await StartAsync();
        await SeedFileAsync(w, "DCIM", "a.jpg", "A");

        var first = await JsonAsync(await PlanAsync(w, [], "a.jpg", "ghost.jpg"));
        var repeat = await JsonAsync(await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = 1, entryCount = 0, deletionCount = 2 }));

        foreach (var body in new[] { first, repeat })
        {
            Assert.True(body.TryGetProperty("deletions", out var deletions), body.ToString());
            Assert.Equal((1, 0, 1), (deletions.GetProperty("trashed").GetInt32(), deletions.GetProperty("pendingConfirmation").GetInt32(), deletions.GetProperty("notFound").GetInt32()));
        }
    }

    // Escenario: renombrado
    [Fact]
    public async Task A_rename_links_the_new_name_to_the_same_content_and_trashes_the_old_one()
    {
        await using var w = await StartAsync();
        var old = await SeedFileAsync(w, "DCIM", "a.jpg", "SAME");

        var close = await PlanAsync(w, [File("b.jpg", "SAME")], "a.jpg");
        var report = await CompleteAsync(w);

        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        Assert.Equal("Trashed", await NodeStateAsync(w, old));
        Assert.Equal(1, Convert.ToInt64(await RawAsync(w, $"SELECT count(*) FROM storage.nodes WHERE \"Name\" = 'b.jpg' AND \"State\" = 'Active'")));
        Assert.Equal("completed", report.GetProperty("state").GetString());
        Assert.Equal(1, Stat(report, "deleted"));
    }

    // Escenario: ruta inexistente
    [Fact]
    public async Task A_path_that_does_not_exist_is_not_found_and_not_an_error()
    {
        await using var w = await StartAsync();
        await SeedFileAsync(w, "DCIM", "other.jpg", "O");

        await PlanAsync(w, [], "ghost.jpg");
        var report = await CompleteAsync(w);

        Assert.Equal("DeletionNotFound", await EntryAsync(w, "ghost.jpg", "State"));
        Assert.Equal("completed", report.GetProperty("state").GetString());
        Assert.Equal(1, Stat(report, "deletionNotFound"));
        Assert.Equal(0, Stat(report, "deleted"));
    }

    // Escenario: Job editado a keep antes del cierre
    [Fact]
    public async Task A_Job_edited_to_keep_before_the_close_ignores_the_deletions_and_deletes_nothing()
    {
        await using var w = await StartAsync();
        var file = await SeedFileAsync(w, "DCIM", "a.jpg", "A");
        var batch = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId = Guid.NewGuid(), entries = Array.Empty<object>(), deletions = new[] { Deletion("a.jpg") } });
        Assert.True(batch.IsSuccessStatusCode);
        var put = new HttpRequestMessage(HttpMethod.Put, $"/api/backup/jobs/{w.Job}") { Content = System.Net.Http.Json.JsonContent.Create(JobBody(w, "keep")) };
        put.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        put.Headers.Authorization = new("Bearer", w.LuciaPwa);
        var edited = await w.Host.SecureClient().SendAsync(put);
        Assert.True(edited.IsSuccessStatusCode, await edited.Content.ReadAsStringAsync());

        var close = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = 1, entryCount = 0, deletionCount = 1 });
        var report = await CompleteAsync(w);

        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        Assert.Equal("ignored_keep_mode", await EntryAsync(w, "a.jpg", "ErrorCode"));
        Assert.Equal("Active", await NodeStateAsync(w, file));
        Assert.Equal(0, Stat(report, "deleted"));
        Assert.DoesNotContain(("storage.node.trashed", "Succeeded"), await AuditAsync(w.Host));
    }

    // Escenario: el usuario movio el File fuera del origen
    [Fact]
    public async Task A_File_the_user_moved_out_of_the_source_during_the_close_is_a_warning_and_stays_active()
    {
        await using var w = await StartAsync();
        var file = await SeedFileAsync(w, "DCIM", "a.jpg", "A");
        // The user moves the File right after Storage answered the lookup and before the Device trashes it.
        // It lands directly under the Device root: still deletable by the Device, but outside the source folder.
        var deviceRoot = (Guid)(await RawAsync(w, $"SELECT \"DeviceRootNodeId\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"))!;
        w.SpyHooks.SkipLookups = 1;
        w.SpyHooks.AfterLookup = async () =>
        {
            var moved = await SendAsync(w.Host, HttpMethod.Patch, $"/api/nodes/{file}", new { parentId = deviceRoot }, w.LuciaPwa);
            Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        };

        await PlanAsync(w, [], "a.jpg");
        var report = await CompleteAsync(w);

        Assert.Equal("Active", await NodeStateAsync(w, file));
        Assert.Equal("outside_source", await EntryAsync(w, "a.jpg", "ErrorCode"));
        Assert.Equal("completed", report.GetProperty("state").GetString());
        Assert.Equal(1, report.GetProperty("stats").GetProperty("warningsByCode").GetProperty("outside_source").GetInt64());
        Assert.Equal(0, Stat(report, "deleted"));
    }

    // Escenario: una carpeta no se borra
    [Fact]
    public async Task A_folder_is_not_deleted_and_raises_the_not_a_file_warning()
    {
        await using var w = await StartAsync();
        await SeedFileAsync(w, "DCIM/sub", "x.jpg", "X");

        await PlanAsync(w, [], "sub");
        var report = await CompleteAsync(w);

        Assert.Equal("not_a_file", await EntryAsync(w, "sub", "ErrorCode"));
        Assert.Equal("completed", report.GetProperty("state").GetString());
        Assert.Equal(1, report.GetProperty("stats").GetProperty("warningsByCode").GetProperty("not_a_file").GetInt64());
        Assert.Equal(1, Convert.ToInt64(await RawAsync(w, "SELECT count(*) FROM storage.nodes WHERE \"Name\" = 'sub' AND \"State\" = 'Active'")));
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task Without_the_delete_permission_the_File_stays_active_and_the_entry_fails_with_denied()
    {
        await using var w = await StartAsync(shared: true);
        var file = await SeedFileAsync(w, "DCIM", "a.jpg", "A");

        await PlanAsync(w, [], "a.jpg");
        var report = await CompleteAsync(w);

        Assert.Equal("Failed", await EntryAsync(w, "a.jpg", "State"));
        Assert.Equal("denied", await EntryAsync(w, "a.jpg", "ErrorCode"));
        Assert.Equal("Active", await NodeStateAsync(w, file));
        Assert.Contains(("storage.access.denied", "Denied"), await AuditAsync(w.Host));
        Assert.Equal("completed_with_errors", report.GetProperty("state").GetString());
        Assert.Equal(1, report.GetProperty("stats").GetProperty("errorsByCode").GetProperty("denied").GetInt64());
    }
}
