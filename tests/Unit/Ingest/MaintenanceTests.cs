using System.Text.Json;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Maintenance;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;
using DeviceCloud.Unit.Tests.Backup.Jobs;
using Xunit;

namespace DeviceCloud.Unit.Tests.Ingest;

using Upload = DeviceCloud.Ingest.Domain.Upload;

/// <summary>ExpireInactiveUploads, CleanStaging and the run record (ingest.md 6.7, issue 0124) against in-memory ports and a controlled clock.</summary>
public class MaintenanceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    private sealed class Repo : IUploadRepository
    {
        public List<Upload> Rows { get; } = [];
        /// <summary>What the listings return when it differs from the rows (a snapshot older than the lock).</summary>
        public List<Upload>? StaleListing { get; set; }
        public HashSet<string> Busy { get; } = [];
        public int Updates;
        private IEnumerable<Upload> Source => StaleListing ?? Rows;
        public Task<Upload?> GetAsync(UploadId id, CancellationToken ct) => Task.FromResult(Rows.FirstOrDefault(u => u.Id == id));
        public Task<Upload?> LockAsync(UploadId id, CancellationToken ct) =>
            Busy.Contains(id.Value) ? throw new IngestBusyException("deadlock") : GetAsync(id, ct);
        public Task UpdateAsync(Upload upload, CancellationToken ct) { Updates++; return Task.CompletedTask; }
        public async IAsyncEnumerable<Upload> ListInactiveAsync(DateTimeOffset lastActivityBefore, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var u in Source.Where(u => u.State is UploadState.Receiving or UploadState.Received or UploadState.PendingRetry && u.LastActivityAt < lastActivityBefore)) yield return u;
            await Task.CompletedTask;
        }
        public async IAsyncEnumerable<Upload> ListStalledFinalizationsAsync(DateTimeOffset leaseBefore, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var u in Source.Where(u => u.State == UploadState.Finalizing && u.FinalizeLeaseUntil < leaseBefore)) yield return u;
            await Task.CompletedTask;
        }
        public async IAsyncEnumerable<Upload> ListUnstartedAsync(DateTimeOffset createdBefore, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var u in Source.Where(u => u.State is UploadState.Waiting or UploadState.Ready && u.CreatedAt < createdBefore)) yield return u;
            await Task.CompletedTask;
        }
        public Task<bool> IsStagingKeyLiveAsync(StagingKey key, CancellationToken ct) =>
            Task.FromResult(Rows.Any(u => u.StagingKey == key && !u.IsTerminal));
        public Task<Upload?> LockByTusResourceAsync(TusResourceId id, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Upload>> AddManyAsync(IReadOnlyList<Upload> uploads, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> ActivateAsync(CorrelationId correlation, QuotaReservationId? reservation, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();
        public Task LockStagingAdmissionAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<long> SumOutstandingStagingBytesAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<OpenUploadCounts> CountOpenByKindAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Upload>> ListNonTerminalAsync(CorrelationId correlation, CancellationToken ct) => throw new NotSupportedException();
        public Task LockUserRegistrationAsync(UserId user, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> CountOpenInteractiveAsync(UserId user, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Upload>> ListByCorrelationAsync(CorrelationId correlation, CancellationToken ct) => throw new NotSupportedException();
        public Task<DeviceUploadUsage> GetDeviceUsageAsync(DeviceId device, CancellationToken ct) => throw new NotSupportedException();
        public Task<DeviceUploadUsage> GetUserUsageAsync(UserId user, CancellationToken ct) => throw new NotSupportedException();
        public Task<DateTimeOffset?> GetLastActivityAsync(CorrelationId correlation, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class PassThrough : IIngestUnitOfWork
    {
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
    }

    private sealed class MemoryStaging : IUploadStagingStore
    {
        public Dictionary<string, DateTimeOffset> Files { get; } = [];
        public Task CreateAsync(string key, CancellationToken ct) => Task.CompletedTask;
        public Task<long> GetLengthAsync(string key, CancellationToken ct) => Files.ContainsKey(key) ? Task.FromResult(0L) : throw new StagingNotFoundException(key);
        public Task<long> AppendAsync(string key, long expectedOffset, Stream data, long maxBytes, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(string key, CancellationToken ct) { Files.Remove(key); return Task.CompletedTask; }
        public Task<IReadOnlyList<StagingEntryInfo>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<StagingEntryInfo>>([.. Files.Select(f => new StagingEntryInfo(f.Key, 1, f.Value))]);
        public Task<long> GetAvailableBytesAsync(CancellationToken ct) => Task.FromResult(long.MaxValue);
        public Task<StagingCapacity> GetCapacityAsync(CancellationToken ct) => Task.FromResult(new StagingCapacity(long.MaxValue / 2, long.MaxValue / 2));
    }

    private sealed class Events : IIngestEventPublisher
    {
        public List<IIngestEvent> Published { get; } = [];
        public Task PublishAsync(IIngestEvent @event, CancellationToken ct) { Published.Add(@event); return Task.CompletedTask; }
    }

    private sealed class Settings(IngestSettingsSnapshot snapshot) : IIngestSettings
    {
        public IngestSettingsSnapshot Current { get; } = snapshot;
    }

    private sealed record RunRecord(Guid Id, IngestMaintenanceKind Kind, string Status = MaintenanceStatus.Running, string Stats = "{}");

    private sealed class Runs : IIngestMaintenanceRuns
    {
        public List<RunRecord> Records { get; } = [];
        public Task<Guid> BeginAsync(IngestMaintenanceKind kind, DateTimeOffset now, CancellationToken ct)
        {
            var record = new RunRecord(Guid.NewGuid(), kind);
            Records.Add(record);
            return Task.FromResult(record.Id);
        }
        public Task EndAsync(Guid id, string status, string stats, DateTimeOffset now, CancellationToken ct)
        {
            var i = Records.FindIndex(r => r.Id == id);
            Records[i] = Records[i] with { Status = status, Stats = stats };
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<IngestMaintenanceRecord>> ListLatestAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<int> CloseOrphansAsync(IngestMaintenanceKind kind, DateTimeOffset now, CancellationToken ct)
        {
            var n = 0;
            for (var i = 0; i < Records.Count; i++)
                if (Records[i].Kind == kind && Records[i].Status == MaintenanceStatus.Running) { Records[i] = Records[i] with { Status = MaintenanceStatus.Failed }; n++; }
            return Task.FromResult(n);
        }
    }

    private sealed class Gate(bool free) : IIngestMaintenanceLock
    {
        public int Acquired;
        public Task<IAsyncDisposable?> TryAcquireAsync(IngestMaintenanceKind kind, CancellationToken ct)
        {
            if (!free) return Task.FromResult<IAsyncDisposable?>(null);
            Acquired++;
            return Task.FromResult<IAsyncDisposable?>(new Handle());
        }
        private sealed class Handle : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }
    }

    private sealed class World
    {
        public Repo Repository { get; } = new();
        public MemoryStaging Staging { get; } = new();
        public Events Published { get; } = new();
        public FakeClock Clock { get; } = new(T0);
        public IngestSettingsSnapshot Snapshot { get; set; } = new();

        public ExpireInactiveUploads Expire() => new(Repository, new PassThrough(), Staging, Published, new Settings(Snapshot), Clock);
        public CleanStaging Clean() => new(Repository, Staging, new Settings(Snapshot), Clock);

        private static Upload Register(UploadId id, bool ready, DateTimeOffset createdAt) =>
            Upload.Register(new NewUpload(id, new DeviceId(Guid.NewGuid()), new UserId(Guid.NewGuid()), new CorrelationId(Guid.NewGuid()),
                "g1", new NodeId(Guid.NewGuid()), "DCIM", "c.jpg", "DCIM/c.jpg", new string('a', 64), 10, T0, ready ? new QuotaReservationId(Guid.NewGuid()) : null, 10, ready, createdAt));

        public Upload Add(Upload upload) { Repository.Rows.Add(upload); if (upload.StagingKey is { } k) Staging.Files[k.Value] = T0; return upload; }
        public Upload Waiting(TimeSpan age) => Add(Register(UploadId.New(), false, T0 - age));
        public Upload Ready(TimeSpan age) => Add(Register(UploadId.New(), true, T0 - age));

        public Upload Receiving(TimeSpan idle, UploadId? id = null, bool add = true)
        {
            var u = Register(id ?? UploadId.New(), true, T0 - TimeSpan.FromDays(2));
            u.BeginReceiving(TusResourceId.New(), StagingKey.New(), T0 - idle);
            return add ? Add(u) : u;
        }

        public Upload Received(TimeSpan idle)
        {
            var u = Receiving(idle, add: false);
            u.RecordProgress(u.Size, T0 - idle);
            return Add(u);
        }

        public Upload PendingRetry(TimeSpan idle)
        {
            var u = Receiving(idle, add: false);
            u.RecordProgress(u.Size, T0 - idle);
            var token = FinalizeToken.New();
            u.ClaimFinalization(token, T0 - idle, Lease);
            u.MarkPendingRetry(token, UploadFailureCodes.BlobUnavailable, T0 - idle);
            return Add(u);
        }

        /// <summary>Finalizing whose lease expired <paramref name="expiredAgo"/> ago.</summary>
        public Upload Finalizing(TimeSpan expiredAgo)
        {
            var u = Receiving(TimeSpan.FromHours(1), add: false);
            u.RecordProgress(u.Size, T0 - TimeSpan.FromHours(1));
            u.ClaimFinalization(FinalizeToken.New(), T0 - expiredAgo - Lease, Lease);
            return Add(u);
        }
    }

    private static readonly TimeSpan H25 = TimeSpan.FromHours(25);

    [Fact]
    public async Task A_receiving_upload_idle_for_25_hours_goes_back_to_Ready_and_its_staging_is_deleted()
    {
        var w = new World();
        var upload = w.Receiving(H25);
        var key = upload.StagingKey!.Value.Value;

        var stats = await w.Expire().RunAsync(CancellationToken.None);

        Assert.Equal((UploadState.Ready, null, null, 0L), (upload.State, upload.TusResourceId, upload.StagingKey, upload.Offset));
        Assert.False(w.Staging.Files.ContainsKey(key));
        Assert.Equal(1, stats[ExpireInactiveUploads.ReturnedToReady]);
        Assert.Empty(w.Published.Published);
    }

    [Fact]
    public async Task A_receiving_upload_with_recent_activity_is_not_touched()
    {
        var w = new World();
        var upload = w.Receiving(TimeSpan.FromHours(23));

        await w.Expire().RunAsync(CancellationToken.None);

        Assert.Equal(UploadState.Receiving, upload.State);
        Assert.True(w.Staging.Files.ContainsKey(upload.StagingKey!.Value.Value));
    }

    [Theory]
    [InlineData("received")]
    [InlineData("pending_retry")]
    public async Task A_received_or_pending_retry_upload_idle_for_25_hours_fails_with_finalize_timeout_and_publishes_UploadFailed(string state)
    {
        var w = new World();
        var upload = state == "received" ? w.Received(H25) : w.PendingRetry(H25);
        var key = upload.StagingKey!.Value.Value;

        var stats = await w.Expire().RunAsync(CancellationToken.None);

        Assert.Equal((UploadState.Failed, UploadFailureCodes.FinalizeTimeout), (upload.State, upload.FailureCode));
        Assert.False(w.Staging.Files.ContainsKey(key));
        var failed = Assert.IsType<UploadFailed>(Assert.Single(w.Published.Published));
        Assert.Equal((upload.Id.Value, upload.GrantKey, "finalize_timeout"), (failed.UploadId, failed.GrantKey, failed.Code));
        Assert.Equal(1, stats[ExpireInactiveUploads.Failed]);
    }

    [Fact]
    public async Task A_finalizing_upload_whose_lease_expired_10_minutes_ago_goes_back_to_Received_when_its_staging_exists()
    {
        var w = new World();
        var upload = w.Finalizing(TimeSpan.FromMinutes(10));

        var stats = await w.Expire().RunAsync(CancellationToken.None);

        Assert.Equal((UploadState.Received, null), (upload.State, upload.FinalizeToken));
        Assert.True(w.Staging.Files.ContainsKey(upload.StagingKey!.Value.Value));
        Assert.Equal(1, stats[ExpireInactiveUploads.LeasesRecovered]);
        Assert.Empty(w.Published.Published);
    }

    [Fact]
    public async Task A_finalizing_upload_whose_lease_expired_and_whose_staging_is_gone_fails_with_finalize_timeout()
    {
        var w = new World();
        var upload = w.Finalizing(TimeSpan.FromMinutes(10));
        w.Staging.Files.Clear();

        await w.Expire().RunAsync(CancellationToken.None);

        Assert.Equal((UploadState.Failed, UploadFailureCodes.FinalizeTimeout), (upload.State, upload.FailureCode));
        Assert.Equal("finalize_timeout", Assert.IsType<UploadFailed>(Assert.Single(w.Published.Published)).Code);
    }

    [Fact]
    public async Task A_finalizing_upload_with_a_live_lease_is_not_touched()
    {
        var w = new World();
        var upload = w.Finalizing(TimeSpan.FromMinutes(-2));

        await w.Expire().RunAsync(CancellationToken.None);

        Assert.Equal(UploadState.Finalizing, upload.State);
    }

    [Theory]
    [InlineData(25, UploadState.Cancelled)]
    [InlineData(23, UploadState.Ready)]
    public async Task An_unused_Ready_interactive_upload_expires_after_its_own_grant_age(int ageHours, UploadState expected)
    {
        var world = new World();
        var interactive = world.Add(InteractiveUploadTests.Interactive(now: T0 - TimeSpan.FromHours(ageHours)));
        var backup = world.Ready(TimeSpan.FromHours(ageHours));

        await world.Expire().RunAsync(CancellationToken.None);

        Assert.Equal(expected, interactive.State);
        Assert.Equal(UploadState.Ready, backup.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Waiting_or_Ready_grant_registered_8_days_ago_is_Cancelled_with_grant_expired(bool ready)
    {
        var w = new World();
        var upload = ready ? w.Ready(TimeSpan.FromDays(8)) : w.Waiting(TimeSpan.FromDays(8));

        var stats = await w.Expire().RunAsync(CancellationToken.None);

        Assert.Equal((UploadState.Cancelled, CancelReasons.GrantExpired), (upload.State, upload.CancelReason));
        Assert.Equal(1, stats[ExpireInactiveUploads.GrantsExpired]);
        Assert.Empty(w.Published.Published);
    }

    [Fact]
    public async Task A_grant_registered_6_days_ago_is_kept()
    {
        var w = new World();
        var upload = w.Ready(TimeSpan.FromDays(6));

        await w.Expire().RunAsync(CancellationToken.None);

        Assert.Equal(UploadState.Ready, upload.State);
    }

    [Fact]
    public async Task The_state_is_checked_again_under_the_lock_so_a_PATCH_that_won_the_race_keeps_the_upload_Receiving()
    {
        var w = new World();
        var id = UploadId.New();
        var stale = w.Receiving(H25, id, add: false);
        var fresh = w.Receiving(TimeSpan.Zero, id);
        w.Repository.StaleListing = [stale];

        var stats = await w.Expire().RunAsync(CancellationToken.None);

        Assert.Equal(UploadState.Receiving, fresh.State);
        Assert.True(w.Staging.Files.ContainsKey(fresh.StagingKey!.Value.Value));
        Assert.Equal(0, stats[ExpireInactiveUploads.ReturnedToReady]);
        Assert.Equal(0, w.Repository.Updates);
    }

    [Fact]
    public async Task A_failing_upload_counts_as_an_error_and_the_others_are_still_processed()
    {
        var w = new World();
        var broken = w.Receiving(H25);
        var good = w.Receiving(H25);
        w.Repository.Busy.Add(broken.Id.Value);

        var stats = await w.Expire().RunAsync(CancellationToken.None);

        Assert.Equal((UploadState.Receiving, UploadState.Ready), (broken.State, good.State));
        Assert.Equal((1, 1), (stats[ExpireInactiveUploads.Errors], stats[ExpireInactiveUploads.ReturnedToReady]));
    }

    [Fact]
    public async Task Staging_with_no_live_upload_older_than_the_orphan_age_is_deleted_and_the_rest_is_kept()
    {
        var w = new World();
        var live = w.Receiving(TimeSpan.FromHours(3));
        w.Staging.Files[live.StagingKey!.Value.Value] = T0 - TimeSpan.FromHours(2);
        w.Staging.Files["orphan-old"] = T0 - TimeSpan.FromHours(2);
        w.Staging.Files["orphan-young"] = T0 - TimeSpan.FromMinutes(30);

        var stats = await w.Clean().RunAsync(CancellationToken.None);

        Assert.Equal(new[] { "orphan-young", live.StagingKey!.Value.Value }.Order(StringComparer.Ordinal).ToArray(), w.Staging.Files.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal((1, 2), (stats[CleanStaging.Deleted], stats[CleanStaging.Kept]));
    }

    [Fact]
    public async Task The_staging_of_a_terminal_upload_counts_as_an_orphan()
    {
        var w = new World();
        var upload = w.Receiving(TimeSpan.FromHours(3));
        var key = upload.StagingKey!.Value.Value;
        upload.Cancel(CancelReasons.GrantExpired, T0);
        w.Staging.Files[key] = T0 - TimeSpan.FromHours(2);

        await w.Clean().RunAsync(CancellationToken.None);

        Assert.False(w.Staging.Files.ContainsKey(key));
    }

    private static IngestMaintenance Maintenance(Runs runs, Gate gate) => new(gate, runs, new FakeClock(T0));

    [Fact]
    public async Task A_pass_records_its_run_with_the_statistics()
    {
        var runs = new Runs();
        var outcome = await Maintenance(runs, new Gate(true)).RunAsync(IngestMaintenanceKind.ExpireUploads,
            _ => Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int> { ["failed"] = 3 }), CancellationToken.None);

        Assert.Equal(MaintenanceOutcome.Succeeded, outcome);
        var record = Assert.Single(runs.Records);
        Assert.Equal((IngestMaintenanceKind.ExpireUploads, MaintenanceStatus.Succeeded), (record.Kind, record.Status));
        Assert.Equal(3, JsonDocument.Parse(record.Stats).RootElement.GetProperty("failed").GetInt32());
    }

    [Fact]
    public async Task A_pass_whose_lock_is_taken_is_skipped_without_a_record()
    {
        var runs = new Runs();
        var ran = false;
        var outcome = await Maintenance(runs, new Gate(false)).RunAsync(IngestMaintenanceKind.CleanStaging,
            _ => { ran = true; return Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int>()); }, CancellationToken.None);

        Assert.Equal((MaintenanceOutcome.Skipped, false), (outcome, ran));
        Assert.Empty(runs.Records);
    }

    [Fact]
    public async Task A_failing_pass_is_recorded_with_a_stable_code_and_does_not_throw()
    {
        var runs = new Runs();
        var outcome = await Maintenance(runs, new Gate(true)).RunAsync(IngestMaintenanceKind.ExpireUploads,
            _ => throw new InvalidOperationException("secret path /data/staging/x"), CancellationToken.None);

        Assert.Equal(MaintenanceOutcome.Failed, outcome);
        var record = Assert.Single(runs.Records);
        Assert.Equal(MaintenanceStatus.Failed, record.Status);
        Assert.Equal("maintenance_failed", JsonDocument.Parse(record.Stats).RootElement.GetProperty("errorCode").GetString());
        Assert.DoesNotContain("secret", record.Stats);
    }

    [Fact]
    public async Task A_Running_record_left_by_a_dead_process_is_closed_before_the_new_pass()
    {
        var runs = new Runs();
        runs.Records.Add(new RunRecord(Guid.NewGuid(), IngestMaintenanceKind.ExpireUploads));

        await Maintenance(runs, new Gate(true)).RunAsync(IngestMaintenanceKind.ExpireUploads,
            _ => Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int>()), CancellationToken.None);

        Assert.Equal([MaintenanceStatus.Failed, MaintenanceStatus.Succeeded], runs.Records.Select(r => r.Status).ToArray());
    }
}
