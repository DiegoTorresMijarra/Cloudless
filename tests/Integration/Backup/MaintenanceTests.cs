using System.Net;
using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.Options;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Tests.Tus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0123 (backup.md 6.12), integration layer (ADR-0017): abandoning inactive Runs, reconciling reservations, purging entries and manual maintenance over PostgreSQL.</summary>
public sealed class MaintenanceTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class NoPublisher : IIdentityEventPublisher
    {
        public Task PublishAsync(IIdentityEvent @event, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>Pauses the first Storage lock taken at <see cref="Point"/> once armed, until <see cref="Gate"/> is released.</summary>
    private sealed class PauseHook : IStorageLockHook
    {
        private int armed;
        public string Point { get; set; } = "";
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Arm(string point) { Point = point; Volatile.Write(ref armed, 1); }

        public async Task AfterLockAsync(string point, string key, CancellationToken ct)
        {
            if (point != Point || Interlocked.CompareExchange(ref armed, 0, 1) != 1) return;
            Reached.TrySetResult();
            await Gate.Task.WaitAsync(ct);
        }
    }

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required string LuciaPwa { get; init; }
        public required string RootPwa { get; init; }
        public required Guid Target { get; init; }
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

    private async Task<World> StartAsync(bool publishEvents = true, Action<IServiceCollection>? extra = null)
    {
        var database = $"maint_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var staging = Path.Combine(Path.GetTempPath(), "devicecloud-maint-it", Guid.NewGuid().ToString("N"));
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000", ["Ingest:Staging:RootPath"] = staging }, configureServices: s =>
            {
                extra?.Invoke(s);
                if (publishEvents) return;
                s.RemoveAll<IIdentityEventPublisher>();
                s.AddScoped<IIdentityEventPublisher, NoPublisher>();
            });
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        await SeedUserAsync(host, "pablo", IdentityRole.User);
        var luciaPwa = await LoginAsync(host, "lucia");
        var rootPwa = await LoginAsync(host, "root");
        var target = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value);
        var device = Guid.NewGuid();
        var w = new World { Host = host, Lucia = lucia, LuciaPwa = luciaPwa, RootPwa = rootPwa, Target = target, Device = device, DeviceToken = await host.MintAsync("device", userId: lucia, deviceId: device) };
        (w.Job, w.Run) = await OpenRunAsync(w, device, w.DeviceToken, "Fotos");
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
        request.Headers.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return w.Host.SecureClient().SendAsync(request);
    }

    private static async Task<(Guid Job, Guid Run)> OpenRunAsync(World w, Guid device, string token, string name)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = device, name, targetFolderId = w.Target,
            sources = new[] { new { name = "DCIM", clientPath = "/storage/emulated/0/DCIM" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        }, w.LuciaPwa);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var jobId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        return (jobId, await OpenOnJobAsync(w, jobId, token));
    }

    private static async Task<Guid> OpenOnJobAsync(World w, Guid jobId, string token)
    {
        var open = await DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId, trigger = "manual" }, token);
        var body = await JsonAsync(open);
        Assert.True(open.StatusCode == HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetGuid();
    }

    private static readonly DateTime Started = DateTime.UtcNow;
    private static string Mtime() => Started.AddHours(-3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    private static string Hex(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static async Task PlanAsync(World w, params string[] contents)
    {
        var entries = contents.Select((c, i) => new { source = "DCIM", path = $"f{i}.jpg", size = Encoding.UTF8.GetByteCount(c), mtime = Mtime(), sha256 = "sha256:" + Hex(c) }).ToArray();
        var batch = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId = Guid.NewGuid(), entries, deletions = Array.Empty<object>() });
        Assert.True(batch.IsSuccessStatusCode, (await JsonAsync(batch)).ToString());
        var close = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = 1, entryCount = entries.Length, deletionCount = 0 });
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
    }

    private static async Task UploadAsync(World w, string uploadId, string path, string content)
    {
        var http = w.Host.SecureClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", w.DeviceToken);
        http.DefaultRequestHeaders.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        var client = new TusTestClient(http);
        var size = Encoding.UTF8.GetByteCount(content);
        var metadata = new Dictionary<string, string>
        {
            ["uploadId"] = uploadId, ["runId"] = w.Run.ToString(), ["nodePath"] = $"DCIM/{path}",
            ["sha256"] = "sha256:" + Hex(content), ["size"] = size.ToString(), ["mtime"] = Mtime().Replace("Z", ".000Z"),
        };
        using var created = await client.CreateAsync("/uploads", size, metadata);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var location = new Uri(http.BaseAddress!, created.Headers.Location!);
        using var patch = await client.PatchAsync(location, 0, new MemoryStream(Encoding.UTF8.GetBytes(content)), size);
        Assert.True(patch.IsSuccessStatusCode, patch.StatusCode.ToString());
    }

    private static string ConnectionOf(World w) => w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]!;

    private static async Task<object?> RawAsync(World w, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionOf(w));
        await connection.OpenAsync();
        var value = await new NpgsqlCommand(sql, connection).ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private static async Task<string?> TextAsync(World w, string sql) => (await RawAsync(w, sql))?.ToString();
    private static Task<string?> StateAsync(World w, Guid run) => TextAsync(w, $"SELECT \"State\" FROM backup.backup_runs WHERE \"Id\" = '{run}'");
    private static Task<string?> ReasonAsync(World w, Guid run) => TextAsync(w, $"SELECT \"EndReason\" FROM backup.backup_runs WHERE \"Id\" = '{run}'");
    private static Task<string?> ReservationAsync(World w) => TextAsync(w, "SELECT \"State\" FROM storage.quota_reservations ORDER BY \"CreatedAt\" DESC LIMIT 1");
    private static Task<string?> UploadStatesAsync(World w) => TextAsync(w, "SELECT string_agg(\"State\", ',' ORDER BY \"State\") FROM ingest.uploads");
    private static Task<long> RunEventsAsync(World w) => CountAsync(w, "SELECT count(*) FROM audit.audit_entries WHERE \"Action\" = 'backup.run.finished'");
    private static async Task<long> CountAsync(World w, string sql) => Convert.ToInt64(await RawAsync(w, sql));

    private static async Task ExecAsync(World w, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionOf(w));
        await connection.OpenAsync();
        await new NpgsqlCommand(sql, connection).ExecuteNonQueryAsync();
    }

    private static Task<ReconcileDevicesResult> ReconcileAsync(World w) => InScopeAsync(w.Host, sp => sp.GetRequiredService<ReconcileDevices>().ExecuteAsync(default));

    private static Task<T> RunAsync<T>(World w, Func<IServiceProvider, Task<T>> f) => InScopeAsync(w.Host, f);
    private static Task<AbandonRunsResult> AbandonAsync(World w) => RunAsync(w, sp => sp.GetRequiredService<AbandonInactiveRuns>().ExecuteAsync(default));
    private static Task BackdateRunAsync(World w, string interval) => ExecAsync(w, $"UPDATE backup.backup_runs SET \"LastActivityAt\" = now() - interval '{interval}' WHERE \"Id\" = '{w.Run}'");

    private static async Task<string> CreateReceivingUploadAsync(World w, string content, string path)
    {
        var uploadId = (await TextAsync(w, $"SELECT \"UploadId\"::text FROM backup.backup_run_entries WHERE \"RunId\" = '{w.Run}' ORDER BY \"Seq\" LIMIT 1"))!;
        var http = w.Host.SecureClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", w.DeviceToken);
        http.DefaultRequestHeaders.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        var size = Encoding.UTF8.GetByteCount(content);
        using var created = await new TusTestClient(http).CreateAsync("/uploads", size, new Dictionary<string, string>
        {
            ["uploadId"] = uploadId, ["runId"] = w.Run.ToString(), ["nodePath"] = $"DCIM/{path}",
            ["sha256"] = "sha256:" + Hex(content), ["size"] = size.ToString(), ["mtime"] = Mtime().Replace("Z", ".000Z"),
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return uploadId;
    }

    // Escenario: Run inactivo
    [Fact]
    public async Task An_inactive_Run_is_Abandoned_its_Receiving_uploads_are_cancelled_and_the_reservation_released()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA");
        await CreateReceivingUploadAsync(w, "AAAA", "f0.jpg");
        await BackdateRunAsync(w, "7 hours");
        await ExecAsync(w, "UPDATE ingest.uploads SET \"LastActivityAt\" = now() - interval '7 hours'");

        var result = await AbandonAsync(w);

        Assert.Equal(1, result.Inactive);
        Assert.Equal(("Abandoned", "inactive"), (await StateAsync(w, w.Run), await ReasonAsync(w, w.Run)));
        Assert.Equal("Cancelled", await UploadStatesAsync(w));
        Assert.Equal("Released", await ReservationAsync(w));
        Assert.Equal(1, await RunEventsAsync(w));
    }

    // Escenario: una subida larga mantiene vivo el Run
    [Fact]
    public async Task A_recent_upload_keeps_the_Run_alive_even_if_the_Run_itself_looks_inactive()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA");
        await CreateReceivingUploadAsync(w, "AAAA", "f0.jpg");
        await BackdateRunAsync(w, "7 hours");

        var result = await AbandonAsync(w);

        Assert.Equal(0, result.Inactive);
        Assert.Equal("Uploading", await StateAsync(w, w.Run));
        Assert.Equal("Active", await ReservationAsync(w));
    }

    [Fact]
    public async Task A_Run_over_the_maximum_duration_is_Abandoned_with_max_duration_even_if_active()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA");
        await ExecAsync(w, $"UPDATE backup.backup_runs SET \"StartedAt\" = now() - interval '8 days' WHERE \"Id\" = '{w.Run}'");

        var result = await AbandonAsync(w);
        var again = await AbandonAsync(w);

        Assert.Equal(1, result.MaxDuration);
        Assert.Equal(0, again.Examined);
        Assert.Equal(("Abandoned", "max_duration"), (await StateAsync(w, w.Run), await ReasonAsync(w, w.Run)));
    }

    // Escenario: reserva huerfana
    [Fact]
    public async Task An_orphan_reservation_of_a_terminal_Run_is_released_as_Reconciled_and_a_second_pass_does_nothing()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA");
        await ExecAsync(w, $"UPDATE backup.backup_runs SET \"State\" = 'Failed', \"EndReason\" = 'x', \"FinishedAt\" = now(), \"CleanupCompletedAt\" = now() WHERE \"Id\" = '{w.Run}'");
        await ExecAsync(w, "UPDATE storage.quota_reservations SET \"CreatedAt\" = now() - interval '1 hour'");

        var first = await RunAsync(w, sp => sp.GetRequiredService<ReconcileReservations>().ExecuteAsync(default));
        var second = await RunAsync(w, sp => sp.GetRequiredService<ReconcileReservations>().ExecuteAsync(default));

        Assert.Equal(1, first.Released);
        Assert.Equal(0, second.Released);
        Assert.Equal("Released", await ReservationAsync(w));
        Assert.Equal("Reconciled", await TextAsync(w, "SELECT \"ReleaseReason\" FROM storage.quota_reservations LIMIT 1"));
    }

    // Escenario: limpieza interrumpida
    [Fact]
    public async Task An_interrupted_cleanup_is_finished_by_the_reconcile_pass()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA");
        await CreateReceivingUploadAsync(w, "AAAA", "f0.jpg");
        await ExecAsync(w, $"UPDATE backup.backup_runs SET \"State\" = 'Failed', \"EndReason\" = 'x', \"FinishedAt\" = now() WHERE \"Id\" = '{w.Run}'");

        var result = await RunAsync(w, sp => sp.GetRequiredService<ReconcileReservations>().ExecuteAsync(default));

        Assert.Equal(1, result.CleanupsFinished);
        Assert.NotNull(await RawAsync(w, $"SELECT \"CleanupCompletedAt\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"));
        Assert.Equal("Cancelled", await UploadStatesAsync(w));
        Assert.Equal("Released", await ReservationAsync(w));
    }

    // Escenario: purga de entradas
    [Fact]
    public async Task Entries_of_Runs_finished_beyond_the_retention_are_purged_and_the_Stats_and_issues_are_kept()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA", "BBBB", "CCCC");
        await ExecAsync(w, $"UPDATE backup.backup_runs SET \"State\" = 'Failed', \"EndReason\" = 'x', \"Stats\" = '{{\"total\":3}}', \"StartedAt\" = now() - interval '32 days', \"FinishedAt\" = now() - interval '31 days', \"CleanupCompletedAt\" = now() - interval '31 days' WHERE \"Id\" = '{w.Run}'");

        var purged = await RunAsync(w, sp => sp.GetRequiredService<PurgeRunEntries>().ExecuteAsync(default));

        Assert.Equal(3, purged);
        Assert.Equal(0, await CountAsync(w, $"SELECT count(*) FROM backup.backup_run_entries WHERE \"RunId\" = '{w.Run}'"));
        Assert.Equal(0, await CountAsync(w, $"SELECT count(*) FROM backup.backup_run_batches WHERE \"RunId\" = '{w.Run}'"));
        Assert.Equal(1, await CountAsync(w, $"SELECT count(*) FROM backup.backup_runs WHERE \"Id\" = '{w.Run}' AND \"Stats\"::jsonb ->> 'total' = '3'"));
    }

    [Fact]
    public async Task Entries_of_a_recent_Run_are_not_purged()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA");
        await ExecAsync(w, $"UPDATE backup.backup_runs SET \"State\" = 'Failed', \"EndReason\" = 'x', \"FinishedAt\" = now() - interval '2 days' WHERE \"Id\" = '{w.Run}'");

        var purged = await RunAsync(w, sp => sp.GetRequiredService<PurgeRunEntries>().ExecuteAsync(default));

        Assert.Equal(0, purged);
        Assert.Equal(1, await CountAsync(w, "SELECT count(*) FROM backup.backup_run_entries"));
    }

    // Escenario: ejecucion manual (HTTP)
    [Fact]
    public async Task A_non_superadmin_cannot_run_maintenance_403_superadmin_required_and_it_is_audited()
    {
        await using var w = await StartAsync();

        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/admin/backup/maintenance/abandon-runs", null, w.LuciaPwa);
        var body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("superadmin_required", body.GetProperty("code").GetString());
        Assert.Equal(1, await CountAsync(w, "SELECT count(*) FROM audit.audit_entries WHERE \"Action\" = 'backup.access.denied' AND \"Outcome\" = 'Denied'"));
        Assert.Equal(0, await CountAsync(w, "SELECT count(*) FROM backup.backup_maintenance_runs"));
    }

    [Fact]
    public async Task A_superadmin_starts_a_pass_gets_202_with_the_record_and_lists_it()
    {
        await using var w = await StartAsync();

        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/admin/backup/maintenance/abandon-runs", null, w.RootPwa);
        var body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var runId = body.GetProperty("runId").GetGuid();
        for (var i = 0; i < 200 && await CountAsync(w, $"SELECT count(*) FROM backup.backup_maintenance_runs WHERE \"Id\" = '{runId}' AND \"Status\" = 'Succeeded'") == 0; i++)
            await Task.Delay(50);
        var list = await SendAsync(w.Host, HttpMethod.Get, "/api/admin/backup/maintenance?kind=abandon-runs", null, w.RootPwa);
        var text = await list.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Contains(runId.ToString(), text);
        Assert.Contains("Succeeded", text);
    }

    [Fact]
    public async Task An_unknown_kind_is_404_maintenance_kind_not_found()
    {
        await using var w = await StartAsync();

        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/admin/backup/maintenance/nope", null, w.RootPwa);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("maintenance_kind_not_found", (await JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_kind_already_running_is_409_maintenance_already_running()
    {
        await using var w = await StartAsync();
        var lockTaken = await InScopeAsync(w.Host, async sp =>
        {
            var l = sp.GetRequiredService<DeviceCloud.Backup.Application.Ports.IBackupMaintenanceLock>();
            await using var handle = await l.TryAcquireAsync(DeviceCloud.Backup.Domain.BackupMaintenanceKind.AbandonRuns, default);
            Assert.NotNull(handle);
            var response = await SendAsync(w.Host, HttpMethod.Post, "/api/admin/backup/maintenance/abandon-runs", null, w.RootPwa);
            return (response.StatusCode, (await JsonAsync(response)).GetProperty("code").GetString());
        });

        Assert.Equal((HttpStatusCode.Conflict, "maintenance_already_running"), lockTaken);
    }

    private static Task<bool> ExtendAsync(World w, Guid reservation) => InScopeAsync(w.Host, async sp =>
        await sp.GetRequiredService<ReservationExtender>().ExtendAsync(w.Run, reservation,
            JobSupport.ActorOf(new CurrentPrincipal(PrincipalType.Device, w.Device, w.Lucia, DeviceCloud.Identity.Contracts.GlobalRole.User, null, null, SessionKind.Device)), "10.0.0.1", default));

    // Issue 0123: the reservation follows the activity of the Run (backup.md 6.12), against real Storage.
    [Fact]
    public async Task A_reservation_about_to_expire_is_extended_by_the_Run_activity_and_the_Host_gives_Ingest_the_same_interval()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA");
        var reservation = Guid.Parse((await TextAsync(w, "SELECT \"Id\"::text FROM storage.quota_reservations"))!);
        await ExecAsync(w, "UPDATE storage.quota_reservations SET \"ExpiresAt\" = now() + interval '10 minutes'");

        Assert.True(await ExtendAsync(w, reservation));

        var left = await CountAsync(w, "SELECT extract(epoch FROM (\"ExpiresAt\" - now()))::bigint FROM storage.quota_reservations");
        Assert.InRange(left, 7 * 3600 - 120, 7 * 3600 + 5);
        Assert.False(await InScopeAsync(w.Host, sp => Task.FromResult(sp.GetRequiredService<IOptions<DeviceCloud.Ingest.Infrastructure.Settings.IngestOptions>>().Value.ReservationExtendInterval
            != sp.GetRequiredService<DeviceCloud.Backup.Application.Settings.IBackupSettings>().Current.ReservationExtendInterval)));
    }

    [Fact]
    public async Task A_reservation_already_released_ends_the_Run_with_reservation_released()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA");
        var reservation = Guid.Parse((await TextAsync(w, "SELECT \"Id\"::text FROM storage.quota_reservations"))!);
        await ExecAsync(w, "UPDATE storage.quota_reservations SET \"State\" = 'Released', \"ReleaseReason\" = 'Expired'");

        Assert.False(await ExtendAsync(w, reservation));

        Assert.Equal(("Abandoned", "reservation_released"), (await StateAsync(w, w.Run), await ReasonAsync(w, w.Run)));
    }

    // Escenario C6: subida que termina despues del Abandoned
    [Fact]
    public async Task A_finalization_paused_before_the_commit_while_the_Run_is_Abandoned_creates_the_Version_within_the_quota_and_counts_lateCommits()
    {
        var hook = new PauseHook();
        await using var w = await StartAsync(extra: s =>
        {
            s.RemoveAll<IStorageLockHook>();
            s.AddSingleton<IStorageLockHook>(hook);
        });
        await ExecAsync(w, $"INSERT INTO storage.user_quotas (\"UserId\", \"QuotaBytes\") VALUES ('{w.Lucia}', 4) ON CONFLICT (\"UserId\") DO UPDATE SET \"QuotaBytes\" = 4");
        await PlanAsync(w, "AAAA");
        var uploadId = (await TextAsync(w, $"SELECT \"UploadId\"::text FROM backup.backup_run_entries WHERE \"RunId\" = '{w.Run}' ORDER BY \"Seq\" LIMIT 1"))!;
        hook.Arm(StorageLockPoints.OrderedNode);

        var upload = UploadAsync(w, uploadId, "f0.jpg", "AAAA");
        await hook.Reached.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await BackdateRunAsync(w, "7 hours");
        await ExecAsync(w, "UPDATE ingest.uploads SET \"LastActivityAt\" = now() - interval '7 hours'");
        var abandoned = await AbandonAsync(w);
        hook.Gate.SetResult();
        await upload.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(1, abandoned.Inactive);
        Assert.Equal(("Abandoned", "inactive"), (await StateAsync(w, w.Run), await ReasonAsync(w, w.Run)));
        Assert.Equal(1, await CountAsync(w, "SELECT count(*) FROM storage.file_versions"));
        Assert.InRange(await CountAsync(w, "SELECT coalesce(max(\"UsedBytes\"), 0) FROM storage.usage_counters"), 0, 4);
        Assert.Equal("Released", await ReservationAsync(w));
        Assert.Equal(1, await CountAsync(w, $"SELECT coalesce((\"Stats\"->>'lateCommits')::int, 0) FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"));
    }

    // Issue 0125 (backup.md 6.12): detect overdue Jobs, over PostgreSQL.
    private sealed class OverdueRecorder : DeviceCloud.Backup.Contracts.IBackupEventHandler<DeviceCloud.Backup.Contracts.BackupJobOverdue>
    {
        public System.Collections.Concurrent.ConcurrentQueue<DeviceCloud.Backup.Contracts.BackupJobOverdue> Seen { get; } = new();
        public Task HandleAsync(DeviceCloud.Backup.Contracts.BackupJobOverdue @event, CancellationToken ct) { Seen.Enqueue(@event); return Task.CompletedTask; }
    }

    private static Task<MaintenanceOutcome> DetectAsync(World w) =>
        InScopeAsync(w.Host, sp => sp.GetRequiredService<DetectOverdueJobsPass>().RunAsync(default));

    private static Task BackdateJobAsync(World w, string interval) =>
        ExecAsync(w, $"UPDATE backup.backup_jobs SET \"CreatedAt\" = now() - interval '{interval}', \"LastSuccessfulRunAt\" = now() - interval '{interval}' WHERE \"Id\" = '{w.Job}'");

    [Fact]
    public async Task An_overdue_Job_is_marked_publishes_one_event_and_a_second_pass_neither_moves_the_start_nor_republishes()
    {
        var recorder = new OverdueRecorder();
        await using var w = await StartAsync(extra: s => s.AddSingleton<DeviceCloud.Backup.Contracts.IBackupEventHandler<DeviceCloud.Backup.Contracts.BackupJobOverdue>>(recorder));
        await BackdateJobAsync(w, "4 hours");

        var first = await DetectAsync(w);
        var started = await TextAsync(w, $"SELECT \"OverdueSince\"::text FROM backup.backup_jobs WHERE \"Id\" = '{w.Job}'");
        var second = await DetectAsync(w);

        Assert.Equal(MaintenanceOutcome.Succeeded, first);
        Assert.Equal(MaintenanceOutcome.Succeeded, second);
        Assert.NotNull(started);
        Assert.Equal(started, await TextAsync(w, $"SELECT \"OverdueSince\"::text FROM backup.backup_jobs WHERE \"Id\" = '{w.Job}'"));
        var seen = Assert.Single(recorder.Seen);
        Assert.Equal((w.Job, w.Device, w.Lucia), (seen.JobId, seen.DeviceId, seen.UserId));
        Assert.Equal("1,0", await TextAsync(w, "SELECT string_agg(\"Stats\"::jsonb ->> 'marked', ',' ORDER BY \"StartedAt\") FROM backup.backup_maintenance_runs WHERE \"Status\" = 'Succeeded'"));
        var view = await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/jobs/{w.Job}", null, w.LuciaPwa));
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, view.GetProperty("overdueSince").ValueKind);
    }

    [Fact]
    public async Task A_Job_within_its_margin_is_not_marked()
    {
        var recorder = new OverdueRecorder();
        await using var w = await StartAsync(extra: s => s.AddSingleton<DeviceCloud.Backup.Contracts.IBackupEventHandler<DeviceCloud.Backup.Contracts.BackupJobOverdue>>(recorder));
        await BackdateJobAsync(w, "2 hours");

        await DetectAsync(w);

        Assert.Equal(0, await CountAsync(w, "SELECT count(*) FROM backup.backup_jobs WHERE \"OverdueSince\" IS NOT NULL"));
        Assert.Empty(recorder.Seen);
    }

    [Fact]
    public async Task A_Job_of_a_revoked_Device_is_not_marked_and_publishes_nothing()
    {
        var recorder = new OverdueRecorder();
        await using var w = await StartAsync(extra: s => s.AddSingleton<DeviceCloud.Backup.Contracts.IBackupEventHandler<DeviceCloud.Backup.Contracts.BackupJobOverdue>>(recorder));
        await BackdateJobAsync(w, "4 hours");
        await ExecAsync(w, $"UPDATE identity.devices SET \"RevokedAt\" = now(), \"RevokedByUserId\" = \"UserId\" WHERE \"Id\" = '{w.Device}'");

        await DetectAsync(w);

        Assert.Equal(0, await CountAsync(w, "SELECT count(*) FROM backup.backup_jobs WHERE \"OverdueSince\" IS NOT NULL"));
        Assert.Empty(recorder.Seen);
    }

    [Fact]
    public async Task A_correct_Run_ends_the_overdue_episode_and_a_later_one_publishes_again()
    {
        var recorder = new OverdueRecorder();
        await using var w = await StartAsync(extra: s => s.AddSingleton<DeviceCloud.Backup.Contracts.IBackupEventHandler<DeviceCloud.Backup.Contracts.BackupJobOverdue>>(recorder));
        await BackdateJobAsync(w, "4 hours");
        await DetectAsync(w);
        await ExecAsync(w, $"UPDATE backup.backup_jobs SET \"OverdueSince\" = NULL, \"LastSuccessfulRunAt\" = now() - interval '5 hours', \"CreatedAt\" = now() - interval '5 hours' WHERE \"Id\" = '{w.Job}'");

        await DetectAsync(w);

        Assert.Equal(2, recorder.Seen.Count);
    }

    [Fact]
    public async Task A_superadmin_runs_detect_overdue_by_hand_and_gets_202_with_the_record()
    {
        await using var w = await StartAsync();
        await BackdateJobAsync(w, "4 hours");

        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/admin/backup/maintenance/detect-overdue", null, w.RootPwa);
        var body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var runId = body.GetProperty("runId").GetGuid();
        for (var i = 0; i < 200 && await CountAsync(w, $"SELECT count(*) FROM backup.backup_maintenance_runs WHERE \"Id\" = '{runId}' AND \"Status\" = 'Succeeded'") == 0; i++)
            await Task.Delay(50);
        Assert.Equal(1, await CountAsync(w, "SELECT count(*) FROM backup.backup_jobs WHERE \"OverdueSince\" IS NOT NULL"));
    }

    [Fact]
    public async Task A_non_superadmin_cannot_run_detect_overdue_403_superadmin_required_and_it_is_audited()
    {
        await using var w = await StartAsync();

        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/admin/backup/maintenance/detect-overdue", null, w.LuciaPwa);
        var body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("superadmin_required", body.GetProperty("code").GetString());
        Assert.Equal(1, await CountAsync(w, "SELECT count(*) FROM audit.audit_entries WHERE \"Action\" = 'backup.access.denied' AND \"Outcome\" = 'Denied'"));
        Assert.Equal(0, await CountAsync(w, "SELECT count(*) FROM backup.backup_maintenance_runs"));
    }
}
