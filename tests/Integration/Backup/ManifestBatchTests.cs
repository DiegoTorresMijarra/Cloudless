using System.Net;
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

/// <summary>Issue 0112 (backup.md 6.4, protocolo-backup.md 4.5), integration layer (ADR-0017): manifest batches over HTTP with PostgreSQL, Storage and Ingest.</summary>
public sealed class ManifestBatchTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required Guid LuciaRoot { get; init; }
        public required string LuciaPwa { get; init; }
        public required Guid Device { get; init; }
        public required string DeviceToken { get; init; }
        public Guid Run { get; set; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    /// <summary>Lets a test stop the registration of uploads right after Ingest has stored them.</summary>
    private sealed class GateState
    {
        public TaskCompletionSource Registered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Armed { get; set; }
    }

    private sealed class GatedUploads(IIngestUploads inner, GateState gate) : IIngestUploads
    {
        public async Task<IReadOnlyList<RegisteredUpload>> RegisterAsync(IReadOnlyList<UploadGrant> grants, bool ready, CancellationToken ct)
        {
            var result = await inner.RegisterAsync(grants, ready, ct);
            if (gate.Armed)
            {
                gate.Registered.TrySetResult();
                await gate.Release.Task;
            }
            return result;
        }

        public Task<int> ActivateAsync(Guid correlationId, Guid? quotaReservationId, CancellationToken ct) => inner.ActivateAsync(correlationId, quotaReservationId, ct);
        public Task<int> CancelAsync(Guid correlationId, string reason, CancellationToken ct) => inner.CancelAsync(correlationId, reason, ct);
        public Task<int> CancelUploadsAsync(IReadOnlyCollection<string> uploadIds, string reason, CancellationToken ct) => inner.CancelUploadsAsync(uploadIds, reason, ct);
    }

    private async Task<World> StartAsync(Dictionary<string, string>? extra = null, GateState? gate = null)
    {
        var database = $"manifest_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var settings = new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" };
        foreach (var (k, v) in extra ?? []) settings[k] = v;
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: settings, configureServices: s =>
        {
            s.RemoveAll<IBackupLockHook>();
            s.AddSingleton<IBackupLockHook>(new ScriptedBackupLockHook());
            if (gate is null) return;
            var original = s.Last(d => d.ServiceType == typeof(IIngestUploads));
            s.Replace(ServiceDescriptor.Describe(typeof(IIngestUploads), sp => new GatedUploads(
                (IIngestUploads)(original.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!)), gate), original.Lifetime));
        });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var root = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value);
        var device = Guid.NewGuid();
        var w = new World
        {
            Host = host, Lucia = lucia, LuciaRoot = root, LuciaPwa = await LoginAsync(host, "lucia"), Device = device,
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

    private static void Same(string?[] expected, IEnumerable<string?> actual) => Assert.Equal(expected.AsEnumerable(), actual);

    private static string Hash(string content) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static readonly DateTime Started = DateTime.UtcNow;

    // Fixed per process: two files "with the same content" must also have the same mtime to be identical.
    private static string Mtime(int hoursAgo = 3) => Started.AddHours(-hoursAgo).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

    private static object File(string path, string content, string source = "DCIM", string? mtime = null, long? size = null, string? hash = null) =>
        new { source, path, size = size ?? Encoding.UTF8.GetByteCount(content), mtime = mtime ?? Mtime(), sha256 = hash ?? Hash(content) };

    private static object Batch(Guid batchId, object[] entries, object[]? deletions = null) => new { batchId, entries, deletions = deletions ?? [] };

    private static Task<HttpResponseMessage> ManifestAsync(World w, object body, Guid? run = null, string? bearer = null) =>
        DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{run ?? w.Run}/manifest", body, bearer);

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        var body = await JsonAsync(response);
        Assert.True(HttpStatusCode.OK == response.StatusCode, body.ToString());
        return body;
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await JsonAsync(response)).GetProperty("code").GetString());
    }

    private static async Task<long> ScalarAsync(World w, string sql)
    {
        await using var connection = new NpgsqlConnection(w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]);
        await connection.OpenAsync();
        return Convert.ToInt64(await new NpgsqlCommand(sql, connection).ExecuteScalarAsync());
    }

    private static async Task<Guid> DeviceRootAsync(World w)
    {
        await using var connection = new NpgsqlConnection(w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]);
        await connection.OpenAsync();
        return (Guid)(await new NpgsqlCommand($"SELECT \"DeviceRootNodeId\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'", connection).ExecuteScalarAsync())!;
    }

    /// <summary>Stores a Blob and commits a Version of it at <c>Source/path</c> of the DeviceRoot, as the Device of the owner.</summary>
    private static async Task SeedFileAsync(World w, string directory, string name, string content, DateTimeOffset mtime)
    {
        var root = await DeviceRootAsync(w);
        var principal = new CurrentPrincipal(PrincipalType.Device, w.Device, w.Lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
        await InScopeAsync(w.Host, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            var folder = Assert.IsType<FolderResult.Ok>(await ingestion.EnsureFolderPathAsync(principal, root, directory, default));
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

    // Escenario: clasificar entradas como unchanged, link y upload
    [Fact]
    public async Task Entries_are_classified_unchanged_link_and_upload_and_the_upload_waits_in_Ingest()
    {
        await using var w = await StartAsync();
        var mtime = DateTimeOffset.UtcNow.AddHours(-3);
        await SeedFileAsync(w, "DCIM", "same.jpg", "AAA", mtime);
        await SeedFileAsync(w, "DCIM", "other.jpg", "BBB", mtime);

        var response = await OkAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [
            File("same.jpg", "AAA", mtime: mtime.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")),
            File("copy.jpg", "BBB"),
            File("sub/new.jpg", "CCC")])));

        var entries = response.GetProperty("entries");
        Same(["unchanged", "link", "upload"], entries.EnumerateArray().Select(e => e.GetProperty("result").GetString()).ToArray());
        Assert.Equal([0, 1, 2], entries.EnumerateArray().Select(e => e.GetProperty("index").GetInt32()).ToArray());
        Assert.All(entries.EnumerateArray(), e => Assert.NotEqual(Guid.Empty, e.GetProperty("entryId").GetGuid()));
        Assert.False(entries[0].TryGetProperty("uploadId", out _));
        Assert.False(entries[1].TryGetProperty("uploadId", out _));
        var uploadId = entries[2].GetProperty("uploadId").GetString()!;
        Assert.Equal(22, uploadId.Length);
        Assert.Equal(1, await ScalarAsync(w, $"SELECT count(*) FROM ingest.uploads WHERE \"Id\" = '{uploadId}' AND \"State\" = 'Waiting' AND \"GrantKey\" = '{entries[2].GetProperty("entryId").GetGuid()}'"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads"));
        Assert.Equal(3, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_entries"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_batches"));
    }

    // Escenario: un hash que existe pero no es del usuario no se enlaza (Q71)
    [Fact]
    public async Task A_Blob_the_user_never_uploaded_is_not_linked_without_proof_of_possession()
    {
        await using var w = await StartAsync();
        await InScopeAsync(w.Host, async sp =>
        {
            var bytes = Encoding.UTF8.GetBytes("ZZZ");
            await sp.GetRequiredService<IStorageIngestion>().StoreBlobAsync(Convert.ToHexStringLower(SHA256.HashData(bytes)), new MemoryStream(bytes), bytes.Length, default);
            return 0;
        });

        var response = await OkAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [File("z.jpg", "ZZZ")])));

        Assert.Equal("upload", response.GetProperty("entries")[0].GetProperty("result").GetString());
    }

    // Escenario: reenviar el mismo lote devuelve la misma respuesta
    [Fact]
    public async Task Resending_the_same_batch_returns_the_same_response_even_with_the_Run_cancelled()
    {
        await using var w = await StartAsync();
        var batch = Batch(Guid.NewGuid(), [File("a.jpg", "A1"), File("b.jpg", "B1")], [new { source = "DCIM", path = "gone.jpg" }]);

        var first = (await OkAsync(await ManifestAsync(w, batch))).GetRawText();
        Assert.Equal(first, (await OkAsync(await ManifestAsync(w, batch))).GetRawText());
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_batches"));
        Assert.Equal(2, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads"));

        Assert.Equal(HttpStatusCode.NoContent, (await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/cancel", new { failed = false })).StatusCode);
        Assert.Equal(first, (await OkAsync(await ManifestAsync(w, batch))).GetRawText());
    }

    // Escenario: envíos paralelos del mismo lote (C16)
    [Fact]
    public async Task Parallel_sends_of_the_same_batch_get_one_response_and_leave_one_batch()
    {
        await using var w = await StartAsync();
        var batch = Batch(Guid.NewGuid(), [File("a.jpg", "A1"), File("b.jpg", "B1"), File("c.jpg", "C1")]);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ManifestAsync(w, batch)));
        var texts = new List<string>();
        foreach (var r in responses) texts.Add((await OkAsync(r)).GetRawText());

        Assert.Single(texts.Distinct());
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_batches"));
        Assert.Equal(3, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_entries"));
        Assert.Equal(3, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Waiting'"));
    }

    // Escenario: mismo batchId con otro cuerpo
    [Fact]
    public async Task The_same_batchId_with_another_body_is_409_batch_id_reused()
    {
        await using var w = await StartAsync();
        var id = Guid.NewGuid();
        await OkAsync(await ManifestAsync(w, Batch(id, [File("a.jpg", "A1")])));

        await AssertErrorAsync(await ManifestAsync(w, Batch(id, [File("a.jpg", "A2")])), HttpStatusCode.Conflict, "batch_id_reused");
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_entries"));
    }

    // Escenario: errores por entrada
    [Fact]
    public async Task Entries_with_errors_report_their_code_by_index_and_the_valid_ones_are_stored()
    {
        await using var w = await StartAsync();
        var response = await OkAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [
            File("../etc/passwd", "x"),
            File("ok.jpg", "ok"),
            File("a/./b.jpg", "x"),
            File("dir/bad\u0001name.jpg", "x"),
            File("x.jpg", "x", source: "Nope"),
            File("neg.jpg", "x", size: -1),
            File("mt.jpg", "x", mtime: "yesterday"),
            File("h.jpg", "x", hash: "sha256:ABC"),
            File(string.Join('/', Enumerable.Repeat("d", 70)) + "/f.jpg", "x")])));

        var entries = response.GetProperty("entries").EnumerateArray().ToArray();
        Same(["error", "upload", "error", "error", "error", "error", "error", "error", "error"], entries.Select(e => e.GetProperty("result").GetString()).ToArray());
        Same(["invalid_path", null, "invalid_path", "invalid_name", "unknown_source", "invalid_size", "invalid_mtime", "invalid_hash", "invalid_path"],
            entries.Select(e => e.TryGetProperty("code", out var c) ? c.GetString() : null).ToArray());
        Assert.All(entries.Where(e => e.GetProperty("result").GetString() == "error"), e => Assert.False(e.TryGetProperty("entryId", out var id) && id.ValueKind != JsonValueKind.Null));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_entries"));
    }

    // Escenario: lote mal formado
    [Fact]
    public async Task A_malformed_or_empty_batch_is_400_invalid_batch()
    {
        await using var w = await StartAsync();
        await AssertErrorAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [])), HttpStatusCode.BadRequest, "invalid_batch");
        await AssertErrorAsync(await ManifestAsync(w, Batch(Guid.Empty, [File("a.jpg", "a")])), HttpStatusCode.BadRequest, "invalid_batch");
        await AssertErrorAsync(await ManifestAsync(w, new { batchId = "not-a-guid", entries = new[] { 1 } }), HttpStatusCode.BadRequest, "invalid_batch");
        await AssertErrorAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [.. Enumerable.Range(0, 1001).Select(i => File($"f{i}.jpg", "x"))])), HttpStatusCode.RequestEntityTooLarge, "batch_too_large");
        Assert.Equal(0, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_batches"));
    }

    // Escenario: mtime en el futuro
    [Fact]
    public async Task A_future_mtime_is_a_warning_and_the_entry_is_admitted()
    {
        await using var w = await StartAsync();
        var response = await OkAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [File("f.jpg", "F", mtime: DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"))])));

        var entry = response.GetProperty("entries")[0];
        Assert.Equal("upload", entry.GetProperty("result").GetString());
        Same(["future_mtime"], entry.GetProperty("warnings").EnumerateArray().Select(x => x.GetString()).ToArray());
    }

    // Escenario: lote de más de 1 MiB
    [Fact]
    public async Task A_batch_over_one_MiB_is_413_batch_too_large()
    {
        await using var w = await StartAsync();
        var big = new string('a', 1_500_000);
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest")
        {
            Content = new StringContent($"{{\"batchId\":\"{Guid.NewGuid()}\",\"entries\":[],\"deletions\":[],\"x\":\"{big}\"}}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new("Bearer", w.DeviceToken);
        request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");

        await AssertErrorAsync(await w.Host.SecureClient().SendAsync(request), HttpStatusCode.RequestEntityTooLarge, "batch_too_large");
    }

    // Escenario: lote de 1000 entradas y plan demasiado grande
    [Fact]
    public async Task A_batch_of_1000_entries_is_accepted_and_the_next_one_over_the_plan_limit_is_413_plan_too_large()
    {
        await using var w = await StartAsync(new() { ["Backup:PlanMaxEntries"] = "1000" });
        var response = await OkAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [.. Enumerable.Range(0, 1000).Select(i => File($"d{i % 10}/f{i}.jpg", $"c{i}"))])));

        Assert.Equal(1000, response.GetProperty("entries").GetArrayLength());
        Assert.Equal(1000, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_entries"));
        Assert.Equal(1000, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads"));

        await AssertErrorAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [File("extra.jpg", "extra")])), HttpStatusCode.RequestEntityTooLarge, "plan_too_large");
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_batches"));
    }

    // Issue 0126, escenario: error por limites del plan (0111, 0112, 0115 ya lo implementan: prueba conjunta con ajustes reducidos)
    [Fact]
    public async Task The_plan_and_path_limits_answer_413_plan_too_large_and_invalid_path_per_entry()
    {
        await using var w = await StartAsync(new() { ["Backup:PlanMaxEntries"] = "2000", ["Backup:PathMaxSegments"] = "64", ["Backup:PathMaxChars"] = "1024" });
        for (var batch = 0; batch < 2; batch++)
            OkAndCount(await OkAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [.. Enumerable.Range(0, 1000).Select(i => File($"d{i % 10}/b{batch}f{i}.jpg", $"c{batch}-{i}"))]))), 1000);
        await AssertErrorAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [.. Enumerable.Range(0, 1000).Select(i => File($"d{i % 10}/b2f{i}.jpg", $"c2-{i}"))])), HttpStatusCode.RequestEntityTooLarge, "plan_too_large");
        Assert.Equal(2000, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_entries"));

        var deep = string.Join('/', Enumerable.Repeat("d", 64)) + "/f.jpg";   // 65 segments
        var long1025 = string.Join('/', Enumerable.Repeat(new string('a', 100), 10)) + "/fffffffffff.jpg"; // 1025 characters
        var atLimit = string.Join('/', Enumerable.Repeat("d", 63)) + "/f.jpg";  // 64 segments: valid
        Assert.Equal(1025, long1025.Length);
        var fresh = await StartAsync(new() { ["Backup:PlanMaxEntries"] = "2000", ["Backup:PathMaxSegments"] = "64", ["Backup:PathMaxChars"] = "1024" });
        await using var _ = fresh;
        var entries = (await OkAsync(await ManifestAsync(fresh, Batch(Guid.NewGuid(), [File(deep, "x"), File(long1025, "y"), File(atLimit, "z")])))).GetProperty("entries").EnumerateArray().ToArray();
        Same(["error", "error", "upload"], entries.Select(e => e.GetProperty("result").GetString()).ToArray());
        Same(["invalid_path", "invalid_path", null], entries.Select(e => e.TryGetProperty("code", out var c) ? c.GetString() : null).ToArray());
    }

    private static void OkAndCount(JsonElement response, int expected) => Assert.Equal(expected, response.GetProperty("entries").GetArrayLength());

    // Escenario: carrera con el cierre del plan (C4)
    [Fact]
    public async Task A_batch_that_loses_the_race_with_the_closing_of_the_plan_is_409_plan_closed_and_cancels_its_uploads()
    {
        var gate = new GateState();
        await using var w = await StartAsync(gate: gate);
        gate.Armed = true;

        var pending = ManifestAsync(w, Batch(Guid.NewGuid(), [File("a.jpg", "A1"), File("b.jpg", "B1")]));
        await gate.Registered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(2, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Waiting'"));
        Assert.Equal(1, await ScalarAsync(w, $"WITH u AS (UPDATE backup.backup_runs SET \"PlanPhase\" = 'Closing' WHERE \"Id\" = '{w.Run}' RETURNING 1) SELECT count(*) FROM u"));
        gate.Release.SetResult();

        await AssertErrorAsync(await pending, HttpStatusCode.Conflict, "plan_closed");
        Assert.Equal(0, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_batches"));
        Assert.Equal(2, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Cancelled'"));
        Assert.Equal(0, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Waiting'"));
    }

    // Escenario: Run terminada
    [Fact]
    public async Task A_new_batch_on_a_terminated_Run_is_409_run_not_active()
    {
        await using var w = await StartAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/cancel", new { failed = false })).StatusCode);

        await AssertErrorAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [File("a.jpg", "A1")])), HttpStatusCode.Conflict, "run_not_active");
    }

    // Escenario: Ejecución de otro Dispositivo
    [Fact]
    public async Task The_Run_of_another_Device_is_404_run_not_found_and_audits_the_denial()
    {
        await using var w = await StartAsync();
        var other = Guid.NewGuid();
        var otherToken = await w.Host.MintAsync("device", userId: w.Lucia, deviceId: other);
        await OpenRunAsync(w, otherToken, other, "Otro", "DCIM");

        await AssertErrorAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [File("a.jpg", "A1")]), bearer: otherToken), HttpStatusCode.NotFound, "run_not_found");
        await AssertErrorAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [File("a.jpg", "A1")]), run: Guid.NewGuid()), HttpStatusCode.NotFound, "run_not_found");

        Assert.Single(await AuditAsync(w.Host), a => a.Action == "backup.access.denied" && a.Outcome == "Denied");
        Assert.Equal(0, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_batches"));
    }

    // Escenario: la misma ruta con otro lote (N7) y un archivo frente a un borrado (N10)
    [Fact]
    public async Task The_same_normalized_key_in_another_batch_conflicts_and_a_file_wins_over_a_deletion()
    {
        await using var w = await StartAsync();
        await OkAsync(await ManifestAsync(w, Batch(Guid.NewGuid(), [File("Dir/A.jpg", "A1")])));

        var response = await OkAsync(await ManifestAsync(w, Batch(Guid.NewGuid(),
            [File("dir/a.jpg", "A1"), File("DIR/A.JPG", "A2"), File("n.jpg", "N"), File("n.jpg", "N")],
            [new { source = "DCIM", path = "N.JPG" }, new { source = "DCIM", path = "dir/A.jpg" }, new { source = "DCIM", path = "free.jpg" }, new { source = "DCIM", path = "free.jpg" }])));

        var entries = response.GetProperty("entries").EnumerateArray().ToArray();
        Same(["duplicate_entry", "name_conflict", "upload", "duplicate_entry"], entries.Select(e => e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : e.GetProperty("result").GetString()).ToArray());
        var deletions = response.GetProperty("deletions").EnumerateArray().ToArray();
        Same(["ignored_conflicts_with_file", "ignored_conflicts_with_file", "ignored_keep_mode", "duplicate_entry"],
            deletions.Select(d => d.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : d.GetProperty("result").GetString()).ToArray());
    }
}
