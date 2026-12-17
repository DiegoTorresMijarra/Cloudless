using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Backup.Application.PendingDeletions;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0121 (Q75, backup.md 6.5 and 6.6), integration layer (ADR-0017): mass deletions wait for the user over PostgreSQL and the real Storage.</summary>
public sealed class PendingDeletionTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required Guid Target { get; init; }
        public required string LuciaPwa { get; init; }
        public required Guid Device { get; init; }
        public required string DeviceToken { get; init; }
        public Guid Job { get; set; }
        public Guid Run { get; set; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync()
    {
        var database = $"pending_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var luciaPwa = await LoginAsync(host, "lucia");
        var target = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value);
        var device = Guid.NewGuid();
        var w = new World
        {
            Host = host, Lucia = lucia, Target = target, LuciaPwa = luciaPwa, Device = device,
            DeviceToken = await host.MintAsync("device", userId: lucia, deviceId: device),
        };
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = w.Device, name = "Fotos", targetFolderId = w.Target,
            sources = new[] { new { name = "DCIM", clientPath = "/storage/emulated/0/DCIM" }, new { name = "Docs", clientPath = "/storage/emulated/0/Docs" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "propagate",
        }, w.LuciaPwa);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        w.Job = (await JsonAsync(created)).GetProperty("id").GetGuid();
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

    private static async Task OpenRunAsync(World w)
    {
        var open = await DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId = w.Job, trigger = "manual" });
        var body = await JsonAsync(open);
        Assert.True(open.IsSuccessStatusCode, body.ToString());
        w.Run = body.GetProperty("id").GetGuid();
    }

    private static readonly DateTime Started = DateTime.UtcNow;
    private static string Mtime() => Started.AddHours(-3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    private static string Hex(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    private static object FileEntry(string source, string path, string content = "C") => new { source, path, size = Encoding.UTF8.GetByteCount(content), mtime = Mtime(), sha256 = "sha256:" + Hex(content) };

    private static string ConnectionOf(World w) => w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]!;

    private static async Task<object?> RawAsync(World w, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionOf(w));
        await connection.OpenAsync();
        var value = await new NpgsqlCommand(sql, connection).ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private static async Task<string?> TextAsync(World w, string sql) => (await RawAsync(w, sql))?.ToString();
    private static async Task<long> CountAsync(World w, string sql) => Convert.ToInt64(await RawAsync(w, sql));
    private static Task<string?> NodeStateAsync(World w, Guid node) => TextAsync(w, $"SELECT \"State\"::text FROM storage.nodes WHERE \"Id\" = '{node}'");
    private static Task<long> PendingCountAsync(World w, string state) => CountAsync(w, $"SELECT count(*) FROM backup.pending_deletions WHERE \"State\" = '{state}'");
    private static Task<long> EntriesInAsync(World w, string state) =>
        CountAsync(w, $"SELECT count(*) FROM backup.backup_run_entries WHERE \"RunId\" = '{w.Run}' AND \"Kind\" = 'Deletion' AND \"State\" = '{state}'");
    private static async Task<Guid> PendingIdAsync(World w)
    {
        var id = await RawAsync(w, "SELECT \"Id\" FROM backup.pending_deletions WHERE \"State\" = 'Pending'");
        Assert.True(id is Guid, "the Run left no Pending PendingDeletion");
        return (Guid)id!;
    }

    private static CurrentPrincipal DevicePrincipal(World w) => new(PrincipalType.Device, w.Device, w.Lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    /// <summary>Seeds Files under the source folder as the Device would have committed them in an earlier Run; all share one Blob.</summary>
    private static async Task<List<Guid>> SeedAsync(World w, string source, int count, string prefix = "f")
    {
        var root = (Guid)(await RawAsync(w, $"SELECT \"DeviceRootNodeId\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"))!;
        return await InScopeAsync(w.Host, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            var principal = DevicePrincipal(w);
            var folder = Assert.IsType<FolderResult.Ok>(await ingestion.EnsureFolderPathAsync(principal, root, source, default));
            var bytes = Encoding.UTF8.GetBytes("C");
            Assert.True(await ingestion.StoreBlobAsync(Hex("C"), new MemoryStream(bytes), bytes.Length, default) is BlobStoreResult.Stored or BlobStoreResult.AlreadyPresent);
            var nodes = new List<Guid>();
            for (var i = 0; i < count; i++)
            {
                var name = $"{prefix}{i}.jpg";
                Assert.IsType<CommitVersionResult.Created>(await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(folder.FolderNodeId, name, Hex("C"), bytes.Length, DateTimeOffset.UtcNow.AddHours(-3), w.Device), default));
                nodes.Add(Assert.IsType<PathLookup.File>((await ingestion.GetCurrentFilesAsync(folder.FolderNodeId, [name], default))[0]).NodeId);
            }
            return nodes;
        });
    }

    private static async Task<HttpResponseMessage> PlanAsync(World w, object[] files, params (string Source, string Path)[] deletions)
    {
        var batch = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest",
            new { batchId = Guid.NewGuid(), entries = files, deletions = deletions.Select(d => new { source = d.Source, path = d.Path }).ToArray() });
        Assert.True(batch.IsSuccessStatusCode, (await JsonAsync(batch)).ToString());
        return await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = 1, entryCount = files.Length, deletionCount = deletions.Length });
    }

    private static (string, string)[] Paths(string source, int count, string prefix = "f") => [.. Enumerable.Range(0, count).Select(i => (source, $"{prefix}{i}.jpg"))];

    private static async Task<JsonElement> CompleteAsync(World w) => await JsonAsync(await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/complete", null));

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        var entries = await InScopeAsync(host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync());
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, body);
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    private static Task<HttpResponseMessage> ConfirmAsync(World w, Guid id, string? token = null, object? body = null) =>
        SendAsync(w.Host, HttpMethod.Post, $"/api/backup/pending-deletions/{id}/confirm", body ?? new { confirm = true }, token ?? w.LuciaPwa);

    /// <summary>A Run with <paramref name="count"/> Files in DCIM and all of them deleted: always massive. Leaves the plan closed and the Run not completed.</summary>
    private static async Task<List<Guid>> MassivePlanAsync(World w, int count = 150)
    {
        var nodes = await SeedAsync(w, "DCIM", count);
        var close = await PlanAsync(w, [], Paths("DCIM", count));
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        return nodes;
    }

    // Escenario: mas de 100 borrados
    [Fact]
    public async Task More_than_100_deletions_in_the_Run_are_retained_as_a_PendingDeletion_and_nothing_is_trashed()
    {
        await using var w = await StartAsync();
        var nodes = await SeedAsync(w, "DCIM", 520);

        var close = await PlanAsync(w, [], Paths("DCIM", 101));
        var report = await CompleteAsync(w);

        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        Assert.Equal(1, await PendingCountAsync(w, "Pending"));
        Assert.Equal(101, await CountAsync(w, "SELECT \"FileCount\" FROM backup.pending_deletions"));
        Assert.Equal(101, await EntriesInAsync(w, "PendingConfirmation"));
        Assert.Equal("Pending", await TextAsync(w, $"SELECT \"MassDeletionDecision\"::text FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"));
        Assert.Equal(520, await CountAsync(w, "SELECT count(*) FROM storage.nodes WHERE \"State\" = 'Active' AND \"Name\" LIKE 'f%.jpg'"));
        Assert.Equal(101, report.GetProperty("stats").GetProperty("deletionPending").GetInt64());
        Assert.Contains(("backup.deletion.pending", "Succeeded"), await AuditAsync(w.Host));
        Assert.Equal(520, nodes.Count);
    }

    // Escenario: mas del 20 % de un origen
    [Fact]
    public async Task More_than_20_percent_of_a_source_makes_all_the_deletions_of_the_Run_pending_even_those_of_a_small_source()
    {
        await using var w = await StartAsync();
        await SeedAsync(w, "DCIM", 200);
        await SeedAsync(w, "Docs", 30);

        await PlanAsync(w, [], [.. Paths("DCIM", 41), .. Paths("Docs", 2)]);

        Assert.Equal(43, await EntriesInAsync(w, "PendingConfirmation"));
        Assert.Equal(0, await EntriesInAsync(w, "Deleted"));
        Assert.Equal(43, await CountAsync(w, "SELECT \"FileCount\" FROM backup.pending_deletions"));
    }

    // Escenario: el origen se mide antes de los links
    [Fact]
    public async Task The_active_Files_of_the_source_are_counted_before_the_links_of_the_Run()
    {
        await using var w = await StartAsync();
        await SeedAsync(w, "DCIM", 60);
        var links = Enumerable.Range(0, 100).Select(i => FileEntry("DCIM", $"new/n{i}.jpg")).ToArray();

        await PlanAsync(w, links, Paths("DCIM", 30));

        var json = await TextAsync(w, $"SELECT \"SourceActiveFilesAtClose\"::text FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'");
        Assert.NotNull(json);
        var counted = JsonDocument.Parse(json);
        Assert.Equal(60, counted.RootElement.GetProperty("DCIM").GetInt64());
        Assert.Equal(1, await PendingCountAsync(w, "Pending"));
        Assert.Equal(30, await EntriesInAsync(w, "PendingConfirmation"));
    }

    // Escenario: origen pequeno
    [Fact]
    public async Task A_small_source_with_few_deletions_goes_to_the_trash_without_a_PendingDeletion()
    {
        await using var w = await StartAsync();
        var nodes = await SeedAsync(w, "DCIM", 10);

        await PlanAsync(w, [], Paths("DCIM", 5));

        Assert.Equal(0, await CountAsync(w, "SELECT count(*) FROM backup.pending_deletions"));
        Assert.Equal(5, await EntriesInAsync(w, "Deleted"));
        Assert.Equal("Trashed", await NodeStateAsync(w, nodes[0]));
        Assert.Equal("Applied", await TextAsync(w, $"SELECT \"MassDeletionDecision\"::text FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"));
    }

    // Escenario: cierre repetido
    [Fact]
    public async Task A_repeated_close_does_not_duplicate_the_PendingDeletion()
    {
        await using var w = await StartAsync();
        await MassivePlanAsync(w);

        var again = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = 1, entryCount = 0, deletionCount = 150 });

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1, await CountAsync(w, "SELECT count(*) FROM backup.pending_deletions"));
        Assert.Equal(1, (await AuditAsync(w.Host)).Count(a => a.Action == "backup.deletion.pending"));
    }

    // Escenario: el usuario confirma
    [Fact]
    public async Task Confirming_trashes_the_Nodes_and_skips_those_the_user_moved_out_of_the_source()
    {
        await using var w = await StartAsync();
        var nodes = await MassivePlanAsync(w);
        var root = (Guid)(await RawAsync(w, $"SELECT \"DeviceRootNodeId\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"))!;
        foreach (var moved in nodes.Take(2))
        {
            var response = await SendAsync(w.Host, HttpMethod.Patch, $"/api/nodes/{moved}", new { parentId = root }, w.LuciaPwa);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }
        var id = await PendingIdAsync(w);

        var confirm = await ConfirmAsync(w, id);
        var body = await JsonAsync(confirm);

        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Equal(148, body.GetProperty("trashed").GetInt32());
        var skipped = body.GetProperty("skipped").EnumerateArray().ToList();
        Assert.Equal(2, skipped.Count);
        Assert.All(skipped, s => Assert.Equal("outside_source", s.GetProperty("reason").GetString()));
        Assert.Equal("Active", await NodeStateAsync(w, nodes[0]));
        Assert.Equal("Trashed", await NodeStateAsync(w, nodes[10]));
        Assert.Equal(1, await PendingCountAsync(w, "Confirmed"));
        Assert.Contains(("backup.deletion.confirmed", "Succeeded"), await AuditAsync(w.Host));
    }

    // Escenario: confirmacion sin confirm
    [Fact]
    public async Task Confirming_without_the_confirm_flag_is_confirmation_required_and_keeps_the_PendingDeletion()
    {
        await using var w = await StartAsync();
        await MassivePlanAsync(w);
        var id = await PendingIdAsync(w);

        await AssertErrorAsync(await ConfirmAsync(w, id, body: new { confirm = false }), HttpStatusCode.Conflict, "confirmation_required");

        Assert.Equal(1, await PendingCountAsync(w, "Pending"));
    }

    // Escenario: el usuario rechaza
    [Fact]
    public async Task Rejecting_keeps_every_Node_and_a_second_decision_is_pending_deletion_not_pending()
    {
        await using var w = await StartAsync();
        var nodes = await MassivePlanAsync(w);
        var id = await PendingIdAsync(w);

        var reject = await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/pending-deletions/{id}/reject", null, w.LuciaPwa);

        Assert.Equal(HttpStatusCode.NoContent, reject.StatusCode);
        Assert.Equal(1, await PendingCountAsync(w, "Rejected"));
        Assert.Equal("Active", await NodeStateAsync(w, nodes[0]));
        Assert.Contains(("backup.deletion.rejected", "Succeeded"), await AuditAsync(w.Host));
        await AssertErrorAsync(await ConfirmAsync(w, id), HttpStatusCode.Conflict, "pending_deletion_not_pending");
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/pending-deletions/{id}/reject", null, w.LuciaPwa), HttpStatusCode.Conflict, "pending_deletion_not_pending");
    }

    // Escenario: sustitucion
    [Fact]
    public async Task A_new_massive_Run_supersedes_the_previous_PendingDeletion_of_the_Job()
    {
        await using var w = await StartAsync();
        await MassivePlanAsync(w);
        var first = await PendingIdAsync(w);
        await CompleteAsync(w);
        await OpenRunAsync(w);

        await PlanAsync(w, [], Paths("DCIM", 150));

        Assert.Equal(1, await PendingCountAsync(w, "Superseded"));
        Assert.Equal(1, await PendingCountAsync(w, "Pending"));
        await AssertErrorAsync(await ConfirmAsync(w, first), HttpStatusCode.Conflict, "pending_deletion_not_pending");
    }

    // Escenario: caducidad
    [Fact]
    public async Task A_PendingDeletion_older_than_the_expiry_becomes_Expired_and_deletes_nothing()
    {
        await using var w = await StartAsync();
        var nodes = await MassivePlanAsync(w);
        await RawAsync(w, "UPDATE backup.pending_deletions SET \"CreatedAt\" = now() - interval '15 days', \"ExpiresAt\" = now() - interval '1 day'");

        var expired = await InScopeAsync(w.Host, sp => sp.GetRequiredService<ExpirePendingDeletions>().ExecuteAsync(default));

        Assert.Equal(1, expired);
        Assert.Equal(1, await PendingCountAsync(w, "Expired"));
        Assert.Equal("Active", await NodeStateAsync(w, nodes[0]));
        Assert.Contains(("backup.deletion.expired", "Succeeded"), await AuditAsync(w.Host));
        await AssertErrorAsync(await ConfirmAsync(w, await ExpiredIdAsync(w)), HttpStatusCode.Conflict, "pending_deletion_not_pending");
    }

    private static async Task<Guid> ExpiredIdAsync(World w) => (Guid)(await RawAsync(w, "SELECT \"Id\" FROM backup.pending_deletions WHERE \"State\" = 'Expired'"))!;

    // Escenario: el File reaparece antes de confirmar
    [Fact]
    public async Task A_File_seen_by_a_later_Run_is_skipped_as_seen_by_later_run()
    {
        await using var w = await StartAsync();
        var nodes = await MassivePlanAsync(w);
        var id = await PendingIdAsync(w);
        await CompleteAsync(w);
        await OpenRunAsync(w);
        await PlanAsync(w, [FileEntry("DCIM", "f0.jpg")]);

        var body = await JsonAsync(await ConfirmAsync(w, id));

        Assert.Equal(149, body.GetProperty("trashed").GetInt32());
        var skipped = Assert.Single(body.GetProperty("skipped").EnumerateArray());
        Assert.Equal("seen_by_later_run", skipped.GetProperty("reason").GetString());
        Assert.Equal(nodes[0], skipped.GetProperty("nodeId").GetGuid());
        Assert.Equal("Active", await NodeStateAsync(w, nodes[0]));
    }

    // Escenario: sesion de Device
    [Fact]
    public async Task A_Device_session_cannot_decide_and_the_denial_is_audited()
    {
        await using var w = await StartAsync();
        await MassivePlanAsync(w);
        var id = await PendingIdAsync(w);

        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/pending-deletions/{id}/confirm", new { confirm = true }, w.DeviceToken), HttpStatusCode.Forbidden, "session_kind_not_allowed");
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/jobs/{w.Job}/pending-deletions", null, w.DeviceToken), HttpStatusCode.Forbidden, "session_kind_not_allowed");

        Assert.Contains(("backup.access.denied", "Denied"), await AuditAsync(w.Host));
        Assert.Equal(1, await PendingCountAsync(w, "Pending"));
    }

    // Escenario: otro usuario, administrador o superadministrador
    [Fact]
    public async Task Another_user_an_admin_and_a_superadmin_get_pending_deletion_not_found_and_nothing_changes()
    {
        await using var w = await StartAsync();
        var nodes = await MassivePlanAsync(w);
        var id = await PendingIdAsync(w);
        foreach (var (name, role) in new[] { ("pablo", IdentityRole.User), ("ana", IdentityRole.Admin), ("root", IdentityRole.Superadmin) })
        {
            await SeedUserAsync(w.Host, name, role);
            var token = await LoginAsync(w.Host, name);
            await AssertErrorAsync(await ConfirmAsync(w, id, token), HttpStatusCode.NotFound, "pending_deletion_not_found");
            await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/pending-deletions/{id}/reject", null, token), HttpStatusCode.NotFound, "pending_deletion_not_found");
            await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/pending-deletions/{id}", null, token), HttpStatusCode.NotFound, "pending_deletion_not_found");
        }

        Assert.Equal(1, await PendingCountAsync(w, "Pending"));
        Assert.Equal("Active", await NodeStateAsync(w, nodes[0]));
        Assert.Contains(("backup.access.denied", "Denied"), await AuditAsync(w.Host));
        await AssertErrorAsync(await ConfirmAsync(w, Guid.NewGuid()), HttpStatusCode.NotFound, "pending_deletion_not_found");
    }

    // Escenario: lista y detalle
    [Fact]
    public async Task The_owner_lists_the_PendingDeletions_of_the_Job_and_reads_the_items_by_page()
    {
        await using var w = await StartAsync();
        await MassivePlanAsync(w);
        var id = await PendingIdAsync(w);

        var list = await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/jobs/{w.Job}/pending-deletions", null, w.LuciaPwa);
        var detail = await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/pending-deletions/{id}?offset=10&limit=5", null, w.LuciaPwa));

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var summary = Assert.Single((await JsonAsync(list)).EnumerateArray());
        Assert.Equal(id, summary.GetProperty("id").GetGuid());
        Assert.Equal(150, summary.GetProperty("fileCount").GetInt32());
        Assert.Equal("pending", summary.GetProperty("state").GetString());
        var items = detail.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(5, items.Count);
        Assert.Equal("DCIM", items[0].GetProperty("source").GetString());
        Assert.Equal("f10.jpg", items[0].GetProperty("path").GetString());
    }

    // Escenario: confirmaciones concurrentes
    [Fact]
    public async Task Two_concurrent_confirmations_apply_once_and_the_other_is_pending_deletion_not_pending()
    {
        await using var w = await StartAsync();
        var nodes = await MassivePlanAsync(w);
        var id = await PendingIdAsync(w);

        // Hold the row: both requests queue behind this lock, so the interleaving does not depend on timing.
        await using var holder = new NpgsqlConnection(ConnectionOf(w));
        await holder.OpenAsync();
        await using var tx = await holder.BeginTransactionAsync();
        await new NpgsqlCommand($"SELECT 1 FROM backup.pending_deletions WHERE \"Id\" = '{id}' FOR UPDATE", holder, tx).ExecuteScalarAsync();
        var first = ConfirmAsync(w, id);
        var second = ConfirmAsync(w, id);
        while (await CountAsync(w, "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE '%pending_deletions%'") < 2)
            await Task.Yield();
        await tx.CommitAsync();
        var results = await Task.WhenAll(first, second);

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        var rejected = Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("pending_deletion_not_pending", JsonDocument.Parse(await rejected.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString());
        Assert.Equal(150, await CountAsync(w, "SELECT count(*) FROM storage.nodes WHERE \"State\" = 'Trashed' AND \"Name\" LIKE 'f%.jpg'"));
        Assert.Equal(1, (await AuditAsync(w.Host)).Count(a => a.Action == "backup.deletion.confirmed"));
        Assert.Equal(150, nodes.Count);
    }
}
