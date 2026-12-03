using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

internal sealed class FakeMaintenanceLock : IMaintenanceLock
{
    public HashSet<MaintenanceKind> Held { get; } = [];
    public List<string> Log { get; } = [];

    /// <summary>The kinds whose handle says it no longer holds the lock (its connection died).</summary>
    public HashSet<MaintenanceKind> Lost { get; } = [];

    public Task<IAsyncDisposable?> TryAcquireAsync(MaintenanceKind kind, CancellationToken ct)
    {
        if (!Held.Add(kind))
            return Task.FromResult<IAsyncDisposable?>(null);
        Log.Add($"lock:{kind}");
        return Task.FromResult<IAsyncDisposable?>(new Handle(this, kind));
    }

    private sealed class Handle(FakeMaintenanceLock owner, MaintenanceKind kind) : IMaintenanceLockHandle
    {
        public Task<bool> IsHeldAsync(CancellationToken ct) => Task.FromResult(!owner.Lost.Contains(kind));

        public ValueTask DisposeAsync()
        {
            owner.Held.Remove(kind);
            owner.Log.Add($"unlock:{kind}");
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class FakeMaintenanceRuns(List<string> log) : IMaintenanceRunRepository
{
    public Dictionary<Guid, MaintenanceRun> Rows { get; } = [];

    /// <summary>Thrown by <see cref="CompleteAsync"/> when set.</summary>
    public Exception? CompleteFailure { get; set; }

    /// <summary>Thrown by <see cref="StartAsync"/> when set.</summary>
    public Exception? StartFailure { get; set; }

    public Task<MaintenanceRun> StartAsync(MaintenanceKind kind, DateTimeOffset at, CancellationToken ct)
    {
        if (StartFailure is not null)
            throw StartFailure;
        log.Add($"start:{kind}");
        var run = new MaintenanceRun(Guid.NewGuid(), kind, at, null, MaintenanceStatus.Running, new Dictionary<string, long>(), null);
        Rows[run.Id] = run;
        return Task.FromResult(run);
    }

    public Task CompleteAsync(Guid id, MaintenanceStatus status, IReadOnlyDictionary<string, long> stats, string? errorCode, DateTimeOffset at, CancellationToken ct)
    {
        if (CompleteFailure is not null)
            throw CompleteFailure;
        log.Add($"complete:{status}");
        Rows[id] = Rows[id] with { Status = status, Stats = stats, ErrorCode = errorCode, FinishedAt = at };
        return Task.CompletedTask;
    }

    public Task<int> FailInterruptedAsync(MaintenanceKind kind, DateTimeOffset at, CancellationToken ct)
    {
        log.Add($"interrupted:{kind}");
        var stale = Rows.Values.Where(r => r.Kind == kind && r.Status == MaintenanceStatus.Running).ToList();
        foreach (var r in stale)
            Rows[r.Id] = r with { Status = MaintenanceStatus.Failed, ErrorCode = "interrupted", FinishedAt = at };
        return Task.FromResult(stale.Count);
    }

    public Task<MaintenanceRun?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(Rows.GetValueOrDefault(id));

    public Task<IReadOnlyList<MaintenanceRun>> ListAsync(MaintenanceKind? kind, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<MaintenanceRun>>(Rows.Values.Where(r => kind is null || r.Kind == kind).OrderByDescending(r => r.StartedAt).Take(limit).ToList());
}

internal sealed class FakeMaintenanceJob(MaintenanceKind kind, Func<CancellationToken, Task<MaintenanceJobResult>> run) : IMaintenanceJob
{
    public MaintenanceKind Kind { get; } = kind;
    public Task<MaintenanceJobResult> RunAsync(CancellationToken ct) => run(ct);
}

/// <summary>Issue 0060 (storage.md 6.13, 2.1): one pass of a maintenance job, its lock and its row, with fakes.</summary>
public class MaintenanceJobsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly List<string> _log = [];
    private readonly FakeMaintenanceLock _lock = new();
    private readonly FakeMaintenanceRuns _runs;
    private readonly FakeTimeProvider _time = new(Now);

    public MaintenanceJobsTests()
    {
        _runs = new FakeMaintenanceRuns(_log);
        _lock.Log.Clear();
    }

    private MaintenanceJobs Sut(Func<CancellationToken, Task<MaintenanceJobResult>>? run = null) =>
        new(_lock, _runs, [new FakeMaintenanceJob(MaintenanceKind.Retention, run ?? (_ => Task.FromResult(new MaintenanceJobResult(new Dictionary<string, long> { ["versionsPurged"] = 3 }))))], _time);

    [Fact]
    public async Task A_scheduled_pass_leaves_a_succeeded_run_with_its_stats_and_releases_the_lock()
    {
        var outcome = await Sut().RunScheduledAsync(MaintenanceKind.Retention, CancellationToken.None);

        Assert.NotNull(outcome);
        Assert.Equal(MaintenanceStatus.Succeeded, outcome.Run.Status);
        Assert.Equal(3, outcome.Run.Stats["versionsPurged"]);
        Assert.Equal(Now, outcome.Run.FinishedAt);
        Assert.Empty(_lock.Held);
        Assert.Equal(MaintenanceStatus.Succeeded, _runs.Rows[outcome.Run.Id].Status);
    }

    [Fact]
    public async Task A_kind_that_is_already_running_is_not_started_again()
    {
        _lock.Held.Add(MaintenanceKind.Retention);

        var outcome = await Sut().RunScheduledAsync(MaintenanceKind.Retention, CancellationToken.None);
        var ticket = await Sut().TryBeginAsync(MaintenanceKind.Retention, CancellationToken.None);

        Assert.Null(outcome);
        Assert.Null(ticket);
        Assert.Empty(_runs.Rows);
    }

    [Fact]
    public async Task Another_kind_does_not_wait_for_a_running_one()
    {
        _lock.Held.Add(MaintenanceKind.UsageRecompute);

        var ticket = await Sut().TryBeginAsync(MaintenanceKind.Retention, CancellationToken.None);

        Assert.NotNull(ticket);
        await ticket.Lock.DisposeAsync();
    }

    [Fact]
    public async Task Rows_left_running_by_a_dead_process_are_failed_before_the_new_one_starts()
    {
        var stale = await _runs.StartAsync(MaintenanceKind.Retention, Now.AddHours(-5), CancellationToken.None);
        _log.Clear();

        var ticket = await Sut().TryBeginAsync(MaintenanceKind.Retention, CancellationToken.None);

        Assert.NotNull(ticket);
        Assert.Equal(["interrupted:Retention", "start:Retention"], _log);
        Assert.Equal((MaintenanceStatus.Failed, "interrupted"), (_runs.Rows[stale.Id].Status, _runs.Rows[stale.Id].ErrorCode));
        await ticket.Lock.DisposeAsync();
    }

    [Fact]
    public async Task A_lock_whose_connection_died_is_reported_in_the_stats_and_the_errors()
    {
        _lock.Lost.Add(MaintenanceKind.Retention);

        var outcome = await Sut(_ => Task.FromResult(new MaintenanceJobResult(new Dictionary<string, long> { ["versionsPurged"] = 3 })))
            .RunScheduledAsync(MaintenanceKind.Retention, CancellationToken.None);

        Assert.NotNull(outcome);
        Assert.Equal(1, outcome.Run.Stats["lockLost"]);
        Assert.Equal(3, outcome.Run.Stats["versionsPurged"]);
        Assert.Single(outcome.Errors);
        Assert.Empty(_lock.Held);
    }

    [Fact]
    public async Task The_next_delay_is_the_interval_less_what_passed_since_the_last_run_of_the_kind_started()
    {
        var sut = Sut(_ => Task.FromResult(new MaintenanceJobResult(new Dictionary<string, long>())));
        var interval = TimeSpan.FromHours(24);
        Assert.Equal(interval, await sut.NextDelayAsync(MaintenanceKind.Retention, interval, CancellationToken.None));

        await _runs.StartAsync(MaintenanceKind.Retention, Now.AddHours(-10), CancellationToken.None);
        await _runs.StartAsync(MaintenanceKind.Reconcile, Now.AddMinutes(-1), CancellationToken.None);
        Assert.Equal(TimeSpan.FromHours(14), await sut.NextDelayAsync(MaintenanceKind.Retention, interval, CancellationToken.None));

        await _runs.StartAsync(MaintenanceKind.Retention, Now.AddDays(-3), CancellationToken.None);
        _runs.Rows.Values.Where(r => r.Kind == MaintenanceKind.Retention).ToList().ForEach(r => _runs.Rows[r.Id] = r with { StartedAt = Now.AddDays(-3) });
        Assert.Equal(TimeSpan.Zero, await sut.NextDelayAsync(MaintenanceKind.Retention, interval, CancellationToken.None));
    }

    [Fact]
    public async Task A_job_that_throws_leaves_a_failed_run_keeps_the_error_and_releases_the_lock()
    {
        var boom = new InvalidOperationException("boom");

        var outcome = await Sut(_ => throw boom).RunScheduledAsync(MaintenanceKind.Retention, CancellationToken.None);

        Assert.NotNull(outcome);
        Assert.Equal((MaintenanceStatus.Failed, "unexpected"), (outcome.Run.Status, outcome.Run.ErrorCode));
        Assert.Same(boom, Assert.Single(outcome.Errors));
        Assert.Empty(_lock.Held);
    }

    [Fact]
    public async Task A_job_that_reports_failures_leaves_a_failed_run_with_its_stats()
    {
        var failure = new InvalidOperationException("one batch");
        var result = new MaintenanceJobResult(new Dictionary<string, long> { ["failedBatches"] = 1 }, "partial_failure", [failure]);

        var outcome = await Sut(_ => Task.FromResult(result)).RunScheduledAsync(MaintenanceKind.Retention, CancellationToken.None);

        Assert.NotNull(outcome);
        Assert.Equal((MaintenanceStatus.Failed, "partial_failure"), (outcome.Run.Status, outcome.Run.ErrorCode));
        Assert.Equal(1, outcome.Run.Stats["failedBatches"]);
        Assert.Same(failure, Assert.Single(outcome.Errors));
    }

    [Fact]
    public async Task A_cancelled_pass_is_marked_cancelled_and_releases_the_lock()
    {
        using var cts = new CancellationTokenSource();
        var sut = Sut(async ct =>
        {
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return new MaintenanceJobResult(new Dictionary<string, long>());
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.RunScheduledAsync(MaintenanceKind.Retention, cts.Token));

        var row = Assert.Single(_runs.Rows.Values);
        Assert.Equal((MaintenanceStatus.Failed, "cancelled"), (row.Status, row.ErrorCode));
        Assert.Empty(_lock.Held);
    }

    [Fact]
    public void Only_the_kinds_with_a_job_are_supported()
    {
        var sut = Sut();

        Assert.True(sut.IsSupported(MaintenanceKind.Retention));
        Assert.False(sut.IsSupported(MaintenanceKind.BlobGc));
    }
}

/// <summary>Issue 0060 (storage.md 9.3), <c>RunMaintenanceNow</c> and the list of runs: permissions, audit, kinds and the lock, with fakes.</summary>
public class MaintenanceAdministrationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly List<string> _log = [];
    private readonly FakeMaintenanceLock _lock = new();
    private readonly FakeMaintenanceRuns _runs;
    private readonly FakeAuditLog _audit = new();
    private readonly QueueRecorder _queue = new();
    private readonly FakeTimeProvider _time = new(Now);

    public MaintenanceAdministrationTests() => _runs = new FakeMaintenanceRuns(_log);

    private MaintenanceAdministration Sut()
    {
        var jobs = new MaintenanceJobs(_lock, _runs,
            new[] { MaintenanceKind.Retention, MaintenanceKind.UsageRecompute, MaintenanceKind.Reconcile }
                .Select(k => (IMaintenanceJob)new FakeMaintenanceJob(k, _ => Task.FromResult(new MaintenanceJobResult(new Dictionary<string, long>())))).ToList(), _time);
        return new MaintenanceAdministration(jobs, _runs, _queue, _audit, _time);
    }

    private static CurrentPrincipal Principal(GlobalRole role, SessionKind? session = SessionKind.Pwa, PrincipalType type = PrincipalType.User) =>
        new(type, Guid.NewGuid(), Guid.NewGuid(), role, null, Guid.NewGuid(), session);

    // Escenario: lanzar el mantenimiento a mano
    [Theory]
    [InlineData("retention", MaintenanceKind.Retention)]
    [InlineData("usage", MaintenanceKind.UsageRecompute)]
    [InlineData("reconcile", MaintenanceKind.Reconcile)]
    public async Task A_superadmin_starts_the_run_and_it_is_queued_and_audited(string kind, MaintenanceKind expected)
    {
        var principal = Principal(GlobalRole.Superadmin);

        var runId = await Sut().RunNowAsync(principal, kind, "10.0.0.5", CancellationToken.None);

        var run = _runs.Rows[runId];
        Assert.Equal((expected, MaintenanceStatus.Running), (run.Kind, run.Status));
        var ticket = Assert.Single(_queue.Tickets);
        Assert.Equal((runId, expected), (ticket.RunId, ticket.Kind));
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.MaintenanceTriggered, AuditOutcome.Succeeded, runId, principal.UserId), (record.Action, record.Outcome, record.TargetId, record.Principal.Id));
        Assert.Equal(kind, record.Details["kind"]);
        Assert.Equal("10.0.0.5", record.SourceAddress);
    }

    // Escenario: un admin no puede lanzar el mantenimiento
    [Fact]
    public async Task An_admin_is_denied_and_the_denial_is_audited()
    {
        var principal = Principal(GlobalRole.Admin);

        var error = await Assert.ThrowsAsync<SpaceException>(() => Sut().RunNowAsync(principal, "retention", null, CancellationToken.None));

        Assert.Equal("superadmin_required", error.Code);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.AccessDenied, AuditOutcome.Denied), (record.Action, record.Outcome));
        Assert.Empty(_runs.Rows);
        Assert.Empty(_queue.Tickets);
    }

    [Theory]
    [InlineData(SessionKind.Device)]
    [InlineData(null)]
    public async Task A_superadmin_without_an_interactive_session_is_denied(SessionKind? session)
    {
        var principal = Principal(GlobalRole.Superadmin, session);

        var error = await Assert.ThrowsAsync<SpaceException>(() => Sut().RunNowAsync(principal, "retention", null, CancellationToken.None));

        Assert.Equal("interactive_session_required", error.Code);
        Assert.Equal(StorageAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
        Assert.Empty(_runs.Rows);
    }

    [Fact]
    public async Task A_token_is_denied_even_if_it_belongs_to_a_superadmin()
    {
        var principal = Principal(GlobalRole.Superadmin, null, PrincipalType.Token);

        var error = await Assert.ThrowsAsync<SpaceException>(() => Sut().RunNowAsync(principal, "retention", null, CancellationToken.None));

        Assert.Equal("interactive_session_required", error.Code);
    }

    // Escenario: tipo de mantenimiento desconocido
    [Theory]
    [InlineData("defrag")]
    [InlineData("")]
    [InlineData("blobgc")]
    public async Task An_unknown_kind_is_not_found_and_starts_nothing(string kind)
    {
        var error = await Assert.ThrowsAsync<SpaceException>(() => Sut().RunNowAsync(Principal(GlobalRole.Superadmin), kind, null, CancellationToken.None));

        Assert.Equal("maintenance_kind_not_found", error.Code);
        Assert.Empty(_runs.Rows);
        Assert.Empty(_audit.Records);
    }

    // Escenario: ejecución solapada
    [Fact]
    public async Task The_lock_is_released_even_when_giving_up_the_run_fails_too()
    {
        _queue.Failure = new InvalidOperationException("queue closed");
        _runs.CompleteFailure = new InvalidOperationException("database down");

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Sut().RunNowAsync(Principal(GlobalRole.Superadmin), "retention", null, CancellationToken.None));

        Assert.Empty(_lock.Held);
    }

    [Theory]
    [InlineData(MaintenanceKind.Retention, "retention")]
    [InlineData(MaintenanceKind.UsageRecompute, "usage")]
    [InlineData(MaintenanceKind.Reconcile, "reconcile")]
    public void The_API_names_of_the_kinds_are_the_ones_the_launch_accepts(MaintenanceKind kind, string name) =>
        Assert.Equal(name, MaintenanceAdministration.NameOf(kind));

    [Fact]
    public async Task A_kind_that_is_already_running_is_a_conflict()
    {
        _lock.Held.Add(MaintenanceKind.Retention);

        var error = await Assert.ThrowsAsync<SpaceException>(() => Sut().RunNowAsync(Principal(GlobalRole.Superadmin), "retention", null, CancellationToken.None));

        Assert.Equal("maintenance_already_running", error.Code);
        Assert.Empty(_runs.Rows);
        Assert.Empty(_queue.Tickets);
    }

    [Fact]
    public async Task The_list_of_runs_is_for_the_superadmin_and_can_be_filtered_by_kind()
    {
        await _runs.StartAsync(MaintenanceKind.Retention, Now.AddHours(-2), CancellationToken.None);
        await _runs.StartAsync(MaintenanceKind.Reconcile, Now.AddHours(-1), CancellationToken.None);

        var all = await Sut().ListAsync(Principal(GlobalRole.Superadmin), null, null, CancellationToken.None);
        var retention = await Sut().ListAsync(Principal(GlobalRole.Superadmin), "retention", null, CancellationToken.None);

        Assert.Equal([MaintenanceKind.Reconcile, MaintenanceKind.Retention], all.Select(r => r.Kind));
        Assert.Equal(MaintenanceKind.Retention, Assert.Single(retention).Kind);
    }

    [Fact]
    public async Task The_list_of_runs_is_denied_to_an_admin_and_audited()
    {
        var error = await Assert.ThrowsAsync<SpaceException>(() => Sut().ListAsync(Principal(GlobalRole.Admin), null, null, CancellationToken.None));

        Assert.Equal("superadmin_required", error.Code);
        Assert.Equal(StorageAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task The_list_rejects_an_unknown_kind()
    {
        var error = await Assert.ThrowsAsync<SpaceException>(() => Sut().ListAsync(Principal(GlobalRole.Superadmin), "defrag", null, CancellationToken.None));

        Assert.Equal("maintenance_kind_not_found", error.Code);
    }

    private sealed class QueueRecorder : IMaintenanceQueue
    {
        public List<MaintenanceTicket> Tickets { get; } = [];
        public Exception? Failure { get; set; }

        public void Enqueue(MaintenanceTicket ticket)
        {
            if (Failure is not null)
                throw Failure;
            Tickets.Add(ticket);
        }
    }
}
