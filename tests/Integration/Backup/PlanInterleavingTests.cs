using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Backup.Infrastructure;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>
/// Issue 0130 (backup.md 6.13, ADR-0013, ADR-0017): interleavings of the plan (open, batches, close) over HTTP with PostgreSQL.
/// Every interleaving is forced with a lock hook, a gate on the Ingest registration or a wait on <c>pg_stat_activity</c>; never with a fixed delay.
/// </summary>
public sealed class PlanInterleavingTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required Guid LuciaRoot { get; init; }
        public required string LuciaPwa { get; init; }
        public required Guid Device { get; init; }
        public required string DeviceToken { get; init; }
        public required ScriptedBackupLockHook LockHook { get; init; }
        public required UploadHooks Uploads { get; init; }
        public required SpyState Spy { get; init; }
        public Guid Job { get; set; }
        public Guid Run { get; set; }
        public ConcurrentBag<HttpStatusCode> Statuses { get; } = [];

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    /// <summary>Runs right after Ingest has stored the registration of a batch and before Backup saves it.</summary>
    private sealed class UploadHooks
    {
        public Func<Task>? AfterRegister { get; set; }
    }

    private sealed class HookedUploads(IIngestUploads inner, UploadHooks hooks) : IIngestUploads
    {
        public async Task<IReadOnlyList<RegisteredUpload>> RegisterAsync(IReadOnlyList<UploadGrant> grants, bool ready, CancellationToken ct)
        {
            var result = await inner.RegisterAsync(grants, ready, ct);
            if (hooks.AfterRegister is { } after) await after();
            return result;
        }

        public Task<int> ActivateAsync(Guid correlationId, Guid? quotaReservationId, CancellationToken ct) => inner.ActivateAsync(correlationId, quotaReservationId, ct);
        public Task<int> CancelAsync(Guid correlationId, string reason, CancellationToken ct) => inner.CancelAsync(correlationId, reason, ct);
        public Task<int> CancelUploadsAsync(IReadOnlyCollection<string> uploadIds, string reason, CancellationToken ct) => inner.CancelUploadsAsync(uploadIds, reason, ct);
    }

    public sealed class SpyState
    {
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
            var result = await Inner.ReserveQuotaAsync(request, ct);
            if (State.After is { } after) await after(result);
            return result;
        }
    }

    private async Task<World> StartAsync(bool openRun = true)
    {
        var database = $"interleave_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var lockHook = new ScriptedBackupLockHook();
        var uploads = new UploadHooks();
        var spy = new SpyState();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, configureServices: s =>
        {
            s.RemoveAll<IBackupLockHook>();
            s.AddSingleton<IBackupLockHook>(lockHook);
            var ingest = s.Last(d => d.ServiceType == typeof(IIngestUploads));
            s.Replace(ServiceDescriptor.Describe(typeof(IIngestUploads), sp => new HookedUploads(
                (IIngestUploads)(ingest.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, ingest.ImplementationType!)), uploads), ingest.Lifetime));
            var storage = s.Last(d => d.ServiceType == typeof(IStorageIngestion));
            s.Replace(ServiceDescriptor.Describe(typeof(IStorageIngestion), sp =>
            {
                var proxy = DispatchProxy.Create<IStorageIngestion, StorageSpy>();
                var spyProxy = (StorageSpy)(object)proxy;
                spyProxy.Inner = (IStorageIngestion)(storage.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, storage.ImplementationType!));
                spyProxy.State = spy;
                return proxy;
            }, storage.Lifetime));
        });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var root = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value);
        var device = Guid.NewGuid();
        var w = new World
        {
            Host = host, Lucia = lucia, LuciaRoot = root, LuciaPwa = await LoginAsync(host, "lucia"), Device = device,
            DeviceToken = await host.MintAsync("device", userId: lucia, deviceId: device), LockHook = lockHook, Uploads = uploads, Spy = spy,
        };
        w.Job = await CreateJobAsync(w, device, "PC");
        if (openRun) w.Run = await OpenAsync(w);
        return w;
    }

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static async Task<HttpResponseMessage> DeviceAsync(World w, HttpMethod method, string path, object? body, string? bearer = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", bearer ?? w.DeviceToken);
        request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        var response = await w.Host.SecureClient().SendAsync(request);
        w.Statuses.Add(response.StatusCode);
        return response;
    }

    private static async Task<Guid> CreateJobAsync(World w, Guid device, string name)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = device, name, targetFolderId = w.LuciaRoot,
            sources = new[] { new { name = "DCIM", clientPath = "/storage/emulated/0/DCIM" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        }, w.LuciaPwa);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await JsonAsync(created)).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> OpenRequestAsync(World w) => DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId = w.Job, trigger = "manual" });

    private static async Task<Guid> OpenAsync(World w)
    {
        var open = await OpenRequestAsync(w);
        var body = await JsonAsync(open);
        Assert.True(open.IsSuccessStatusCode, body.ToString());
        return body.GetProperty("id").GetGuid();
    }

    private static readonly DateTime Started = DateTime.UtcNow;
    private static string Hash(string content) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static object File(string path, string content) =>
        new { source = "DCIM", path, size = Encoding.UTF8.GetByteCount(content), mtime = Started.AddHours(-3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), sha256 = Hash(content) };

    private static Task<HttpResponseMessage> ManifestAsync(World w, Guid batchId, object[] entries, string? bearer = null) =>
        DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId, entries, deletions = Array.Empty<object>() }, bearer);

    private static Task<HttpResponseMessage> CloseAsync(World w, int batches, int entries) =>
        DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = batches, entryCount = entries, deletionCount = 0 });

    private static async Task<string> OkBodyAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return text;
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

    /// <summary>Waits until a backend of the database is blocked on a lock (the server's state, not a guess of time).</summary>
    private static async Task WaitForBlockedBackendAsync(World w)
    {
        using var timeout = new CancellationTokenSource(Limit);
        while (await ScalarAsync(w, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND pid <> pg_backend_pid()") == 0)
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Delay(20); // polls pg_stat_activity; the condition awaited is the server's
        }
    }

    /// <summary>A two-party barrier: each caller waits for the other (bounded), and says whether the other arrived.</summary>
    private sealed class Barrier(int parties)
    {
        private int _arrived;
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Complete => _all.Task.IsCompletedSuccessfully;

        public async Task ArriveAsync()
        {
            if (Interlocked.Increment(ref _arrived) >= parties) _all.TrySetResult();
            await _all.Task.WaitAsync(Limit);
        }
    }

    /// <summary>The properties of 0130, checked at the end of every case.</summary>
    private static async Task AssertInvariantsAsync(World w)
    {
        Assert.DoesNotContain(w.Statuses, s => (int)s >= 500);
        Assert.Equal(0, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_entries e JOIN ingest.uploads u ON u.\"Id\" = e.\"UploadId\" WHERE u.\"State\" = 'Cancelled'"));
        Assert.Equal(0, await ScalarAsync(w, "SELECT count(*) FROM (SELECT \"UploadId\" FROM backup.backup_run_entries WHERE \"UploadId\" IS NOT NULL GROUP BY \"UploadId\" HAVING count(*) > 1) d"));
        Assert.Equal(
            await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_entries WHERE \"UploadId\" IS NOT NULL"),
            await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" <> 'Cancelled'"));
        Assert.True(await ScalarAsync(w, "SELECT count(*) FROM storage.quota_reservations") <= 1, "more than one reservation for the Run");
        Assert.Equal(0, await ScalarAsync(w, "SELECT count(*) FROM (SELECT \"CorrelationId\", \"GrantKey\" FROM ingest.uploads WHERE \"State\" <> 'Cancelled' GROUP BY 1, 2 HAVING count(*) > 1) d"));
    }

    // Escenario C5: dos aperturas a la vez del mismo Job dan una sola Ejecución activa y ambas la devuelven
    [Fact]
    public async Task Two_simultaneous_opens_of_the_same_Job_give_one_active_Run_and_both_return_it()
    {
        await using var w = await StartAsync(openRun: false);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = 0;
        w.LockHook.OnLock = async (point, _, _) =>
        {
            if (point != BackupLockPoints.Device || Interlocked.Exchange(ref first, 1) != 0) return;
            reached.TrySetResult();
            await release.Task; // the first open holds the Device lock
        };

        var open1 = OpenRequestAsync(w);
        await reached.Task.WaitAsync(Limit);
        var open2 = OpenRequestAsync(w);
        await WaitForBlockedBackendAsync(w); // the second open is waiting for the Device lock
        release.SetResult();
        var responses = await Task.WhenAll(open1, open2);

        var ids = new List<Guid>();
        foreach (var response in responses)
        {
            var body = await JsonAsync(response);
            Assert.True(response.IsSuccessStatusCode, body.ToString());
            ids.Add(body.GetProperty("id").GetGuid());
        }
        Assert.Equal(ids[0], ids[1]);
        Assert.Equal(1, await ScalarAsync(w, $"SELECT count(*) FROM backup.backup_runs WHERE \"JobId\" = '{w.Job}'"));
        Assert.Equal(1, await ScalarAsync(w, $"SELECT count(*) FROM backup.backup_runs WHERE \"JobId\" = '{w.Job}' AND \"State\" = 'Planning'"));
        await AssertInvariantsAsync(w);
    }

    // Escenario B2/R3 (C4 con C16): una copia de B1 pausada antes de guardar, el plan se cierra, y la copia recibe la respuesta guardada sin cancelar nada
    [Fact]
    public async Task A_copy_of_an_accepted_batch_paused_before_saving_gets_the_saved_response_after_the_plan_is_closed()
    {
        await using var w = await StartAsync();
        var b1 = Guid.NewGuid();
        object[] entries = [File("a.jpg", "A1"), File("b.jpg", "B1"), File("c.jpg", "C1")];
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = 0;
        w.Uploads.AfterRegister = async () =>
        {
            if (Interlocked.Exchange(ref first, 1) != 0) return;
            registered.TrySetResult();
            await release.Task;
        };

        var copy = ManifestAsync(w, b1, entries);
        await registered.Task.WaitAsync(Limit); // the copy registered its uploads in Ingest and has not saved
        var accepted = await OkBodyAsync(await ManifestAsync(w, b1, entries));
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(w, 1, 3)).StatusCode);
        Assert.Equal(3, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" <> 'Cancelled'"));
        release.SetResult();

        Assert.Equal(accepted, await OkBodyAsync(await copy));
        Assert.Equal(3, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" <> 'Cancelled'"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_batches"));
        await AssertInvariantsAsync(w);
    }

    // Escenario C16: el mismo lote B4 con tres entradas, enviado dos veces en paralelo (ambos registran antes de que ninguno guarde)
    [Fact]
    public async Task The_same_batch_sent_twice_in_parallel_gives_identical_responses_and_one_upload_per_entry()
    {
        await using var w = await StartAsync();
        var b4 = Guid.NewGuid();
        object[] entries = [File("a.jpg", "A1"), File("b.jpg", "B1"), File("c.jpg", "C1")];
        var barrier = new Barrier(2);
        w.Uploads.AfterRegister = barrier.ArriveAsync;

        var responses = await Task.WhenAll(ManifestAsync(w, b4, entries), ManifestAsync(w, b4, entries));

        Assert.True(barrier.Complete, "both sends must have registered before either saved");
        var bodies = new List<string>();
        foreach (var response in responses) bodies.Add(await OkBodyAsync(response));
        Assert.Equal(bodies[0], bodies[1]);
        Assert.Equal(3, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_entries"));
        Assert.Equal(3, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" <> 'Cancelled'"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_batches"));
        await AssertInvariantsAsync(w);
    }

    // Escenario N7: dos lotes con "DCIM/a.jpg" y "DCIM/A.JPG" clasifican a la vez; solo se cancela la subida de la entrada rechazada
    [Fact]
    public async Task Two_batches_with_the_same_normalized_key_classified_at_once_accept_one_and_reject_the_other_with_name_conflict()
    {
        await using var w = await StartAsync();
        var barrier = new Barrier(2);
        w.Uploads.AfterRegister = barrier.ArriveAsync;

        var responses = await Task.WhenAll(
            ManifestAsync(w, Guid.NewGuid(), [File("a.jpg", "A1")]),
            ManifestAsync(w, Guid.NewGuid(), [File("A.JPG", "A2")]));

        Assert.True(barrier.Complete, "both batches must have registered before either saved");
        var results = new List<string>();
        foreach (var response in responses)
        {
            var entry = JsonDocument.Parse(await OkBodyAsync(response)).RootElement.GetProperty("entries")[0];
            results.Add(entry.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString()! : entry.GetProperty("result").GetString()!);
        }
        Assert.Equal(["name_conflict", "upload"], results.Order().ToArray());
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_entries"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" <> 'Cancelled'"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Cancelled'"));
        await AssertInvariantsAsync(w);
    }

    // Escenario C3: el cierre reservó la cuota y cayó antes de Linking; el agente repite el cierre
    [Fact]
    public async Task A_close_that_reserved_and_crashed_before_Linking_is_repeated_with_a_single_reservation()
    {
        await using var w = await StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await ManifestAsync(w, Guid.NewGuid(), [File("a.jpg", "A1"), File("b.jpg", "B1")])).StatusCode);
        w.Spy.After = _ => throw new InvalidOperationException("crash after reserve");

        try { Assert.Equal(HttpStatusCode.InternalServerError, (await CloseAsync(w, 1, 2)).StatusCode); } // the test host may surface the crash as a response
        catch (InvalidOperationException) { }
        w.Statuses.Clear(); // the crashed request has no response
        Assert.Equal("Closing", await RunColumnAsync(w, "PlanPhase"));
        var reservation = await TextAsync(w, "SELECT \"Id\"::text FROM storage.quota_reservations WHERE \"State\" = 'Active'");
        Assert.NotNull(reservation);

        w.Spy.After = null;
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(w, 1, 2)).StatusCode);

        Assert.Contains(await RunColumnAsync(w, "PlanPhase"), new[] { "Linking", "Done" });
        Assert.Equal(reservation, await RunColumnAsync(w, "QuotaReservationId"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM storage.quota_reservations"));
        await AssertInvariantsAsync(w);
    }

    // Escenario de permiso: el "Móvil" envía un lote a la Ejecución de "PC" mientras esta se cierra
    [Fact]
    public async Task Another_Device_sending_a_batch_while_the_Run_is_closing_gets_run_not_found_and_the_close_is_unaffected()
    {
        await using var w = await StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await ManifestAsync(w, Guid.NewGuid(), [File("a.jpg", "A1")])).StatusCode);
        var mobile = Guid.NewGuid();
        var mobileToken = await w.Host.MintAsync("device", userId: w.Lucia, deviceId: mobile);
        var reserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Spy.After = async _ =>
        {
            reserved.TrySetResult();
            await release.Task; // the close of "PC" is holding its reservation
        };

        var close = CloseAsync(w, 1, 1);
        await reserved.Task.WaitAsync(Limit);
        Assert.Equal("Closing", await RunColumnAsync(w, "PlanPhase"));
        var denied = await ManifestAsync(w, Guid.NewGuid(), [File("m.jpg", "M1")], mobileToken);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Equal("run_not_found", (await JsonAsync(denied)).GetProperty("code").GetString());
        release.SetResult();

        Assert.Equal(HttpStatusCode.OK, (await close).StatusCode);
        Assert.Equal("Done", await RunColumnAsync(w, "PlanPhase"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM backup.backup_run_entries"));
        Assert.Equal(1, await ScalarAsync(w, "SELECT count(*) FROM storage.quota_reservations"));
        await AssertInvariantsAsync(w);
    }
}
