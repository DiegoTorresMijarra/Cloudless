using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;
using Xunit;
using DomainUserId = DeviceCloud.Backup.Domain.UserId;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0123: AbandonInactiveRuns, ReconcileReservations and PurgeRunEntries with fakes and a controlled clock (backup.md 6.12).</summary>
public sealed class MaintenanceRunsTests
{
    private static BackupRun Active(JobWorld w, string name, DateTimeOffset startedAt, DateTimeOffset? lastActivity = null)
    {
        var job = BackupJob.Create(new NewBackupJob(BackupJobId.New(), new DeviceId(w.DeviceId), new DomainUserId(w.Owner), name, name.ToUpperInvariant(),
            new SpaceId(w.Space), new NodeId(w.Target), new NodeId(w.CreatedRoot), Schedule.Interval(60, "Europe/Madrid"), DeleteMode.Keep, JobFilters.None,
            [JobSource.Create("DCIM", "DCIM", "/storage/emulated/0/DCIM")], true, new DomainUserId(w.Owner), startedAt));
        var run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Scheduled, 1, startedAt);
        if (lastActivity is { } at) run.TouchActivity(at);
        w.Runs.Stored.Add(run);
        return run;
    }

    private static AbandonInactiveRuns Abandon(JobWorld w, Func<Guid, DateTimeOffset?> ingestActivity, out Fake<IIngestQueries> fake)
    {
        var (queries, f) = Fake<IIngestQueries>.Create();
        f.Members[nameof(IIngestQueries.GetLastActivityAsync)] = a => ingestActivity((Guid)a[0]!);
        fake = f;
        return new AbandonInactiveRuns(w.Runs, queries, w.Settings, w.Terminator(), w.Clock);
    }

    [Fact]
    public async Task A_Run_without_progress_for_longer_than_the_timeout_is_abandoned_and_cleaned_up()
    {
        var w = new JobWorld();
        var run = Active(w, "Fotos", JobWorld.Now.AddHours(-8), JobWorld.Now.AddHours(-7));

        var result = await Abandon(w, _ => null, out _).ExecuteAsync(default);

        Assert.Equal((RunState.Abandoned, EndReasons.Inactive), (run.State, run.EndReason));
        Assert.Equal((1, 1, 0), (result.Examined, result.Inactive, result.MaxDuration));
        var failed = Assert.IsType<BackupRunFailed>(Assert.Single(w.Events.Published));
        Assert.Equal((BackupRunFailureState.Abandoned, BackupEventSeverity.Error), (failed.State, failed.Severity));
        Assert.Equal([(run.Id.Value, EndReasons.Inactive)], w.CancelledUploads);
        Assert.Equal([("BackupRun", run.Id.Value, "Completed")], w.Released);
        Assert.NotNull(run.CleanupCompletedAt);
    }

    [Fact]
    public async Task A_Run_that_makes_progress_while_the_pass_waits_for_its_lock_is_not_abandoned()
    {
        var w = new JobWorld();
        var run = Active(w, "Fotos", JobWorld.Now.AddHours(-8), JobWorld.Now.AddHours(-7));
        w.Runs.OnLock = locked => locked.TouchActivity(JobWorld.Now);

        var result = await Abandon(w, _ => null, out _).ExecuteAsync(default);

        Assert.Equal((RunState.Planning, 0, 0, 0), (run.State, result.Inactive, result.MaxDuration, result.Errors));
        Assert.Empty(w.Events.Published);
        Assert.Empty(w.CancelledUploads);
    }

    [Fact]
    public async Task A_long_upload_in_Ingest_keeps_the_Run_alive_and_a_healthy_Run_is_left_alone()
    {
        var w = new JobWorld();
        var uploading = Active(w, "Fotos", JobWorld.Now.AddHours(-8), JobWorld.Now.AddHours(-7));
        var healthy = Active(w, "Docs", JobWorld.Now.AddHours(-1));

        var result = await Abandon(w, id => id == uploading.Id.Value ? JobWorld.Now.AddMinutes(-10) : null, out _).ExecuteAsync(default);

        Assert.Equal(RunState.Planning, uploading.State);
        Assert.Equal(RunState.Planning, healthy.State);
        Assert.Equal((2, 0, 0), (result.Examined, result.Inactive, result.MaxDuration));
        Assert.Empty(w.Events.Published);
    }

    [Fact]
    public async Task A_Run_older_than_the_maximum_duration_is_abandoned_with_a_warning_even_if_it_progresses()
    {
        var w = new JobWorld();
        var run = Active(w, "Fotos", JobWorld.Now.AddDays(-8), JobWorld.Now.AddMinutes(-2));

        var result = await Abandon(w, _ => JobWorld.Now.AddMinutes(-1), out _).ExecuteAsync(default);

        Assert.Equal((RunState.Abandoned, EndReasons.MaxDuration), (run.State, run.EndReason));
        Assert.Equal((0, 1), (result.Inactive, result.MaxDuration));
        var failed = Assert.IsType<BackupRunFailed>(Assert.Single(w.Events.Published));
        Assert.Equal(BackupEventSeverity.Warning, failed.Severity);
        Assert.Equal(EndReasons.MaxDuration, failed.EndReason);
        Assert.Single(w.Released);
    }

    [Fact]
    public async Task A_second_pass_changes_nothing_and_a_failing_Run_does_not_stop_the_others()
    {
        var w = new JobWorld();
        var broken = Active(w, "A", JobWorld.Now.AddHours(-9), JobWorld.Now.AddHours(-8));
        var stale = Active(w, "B", JobWorld.Now.AddHours(-9), JobWorld.Now.AddHours(-8));
        var abandon = Abandon(w, id => id == broken.Id.Value ? throw new InvalidOperationException("ingest down") : null, out _);

        var first = await abandon.ExecuteAsync(default);
        var second = await abandon.ExecuteAsync(default);

        Assert.Equal(RunState.Abandoned, stale.State);
        Assert.Equal(RunState.Planning, broken.State);
        Assert.Equal((1, 1), (first.Errors, first.Inactive));
        Assert.Equal(1, second.Errors);
        Assert.Single(w.Events.Published);
    }

    [Fact]
    public async Task The_clock_decides_the_timeout()
    {
        var w = new JobWorld();
        var run = Active(w, "Fotos", JobWorld.Now.AddHours(-1), JobWorld.Now.AddHours(-1));
        var abandon = Abandon(w, _ => null, out _);

        await abandon.ExecuteAsync(default);
        Assert.Equal(RunState.Planning, run.State);
        w.Clock.Advance(TimeSpan.FromHours(5).Add(TimeSpan.FromMinutes(1)));
        await abandon.ExecuteAsync(default);

        Assert.Equal(EndReasons.Inactive, run.EndReason);
    }

    // ---- ReconcileReservations ----

    private static (ReconcileReservations Pass, List<(string Kind, Guid Holder, string Reason)> Released) Reservations(JobWorld w, params Guid[] activeHolders)
    {
        var released = new List<(string, Guid, string)>();
        var (storage, g) = Fake<IStorageIngestion>.Create();
        g.Members[nameof(IStorageIngestion.ListActiveQuotaReservationsAsync)] = _ => ToAsync(activeHolders.Select(h =>
            new QuotaReservationInfo(Guid.NewGuid(), "BackupRun", h, w.Space, w.Owner, 10, JobWorld.Now.AddHours(-3), JobWorld.Now.AddHours(1))));
        g.Members[nameof(IStorageIngestion.ReleaseQuotaReservationAsync)] = a => { released.Add(((string)a[0]!, (Guid)a[1]!, (string)a[2]!)); return 10L; };
        return (new ReconcileReservations(w.Runs, storage, w.Terminator(), w.Clock), released);
    }

    private static async IAsyncEnumerable<T> ToAsync<T>(IEnumerable<T> items)
    {
        foreach (var item in items) yield return item;
        await Task.CompletedTask;
    }

    [Fact]
    public async Task An_ended_Run_whose_cleanup_was_interrupted_is_cleaned_up()
    {
        var w = new JobWorld();
        var run = Active(w, "Fotos", JobWorld.Now.AddHours(-2));
        w.UploadsFailure = new InvalidOperationException("ingest down");
        await w.Terminator().TerminateAsync(run.Id.Value, EndReasons.UserStopped, DeviceCloud.Audit.Contracts.AuditPrincipal.System, null, default);
        Assert.Null(run.CleanupCompletedAt);
        w.UploadsFailure = null;
        w.CancelledUploads.Clear();
        w.Released.Clear();

        var (pass, _) = Reservations(w);
        var result = await pass.ExecuteAsync(default);

        Assert.Equal(1, result.CleanupsFinished);
        Assert.NotNull(run.CleanupCompletedAt);
        Assert.Equal([(run.Id.Value, EndReasons.UserStopped)], w.CancelledUploads);
        Assert.Single(w.Released);
        Assert.Single(w.Events.Published);
    }

    [Fact]
    public async Task An_orphan_reservation_of_a_finished_or_missing_Run_is_released_as_Reconciled_and_an_active_one_is_kept()
    {
        var w = new JobWorld();
        var finished = Active(w, "A", JobWorld.Now.AddHours(-5));
        await w.Terminator().TerminateAsync(finished.Id.Value, EndReasons.UserStopped, DeviceCloud.Audit.Contracts.AuditPrincipal.System, null, default);
        var live = Active(w, "B", JobWorld.Now.AddHours(-1));
        var missing = Guid.NewGuid();
        w.Released.Clear();

        var (pass, released) = Reservations(w, finished.Id.Value, live.Id.Value, missing);
        var result = await pass.ExecuteAsync(default);

        Assert.Equal(2, result.Released);
        Assert.Equal([("BackupRun", finished.Id.Value, "Reconciled"), ("BackupRun", missing, "Reconciled")], released);
        Assert.Equal(RunState.Planning, live.State);
    }

    [Fact]
    public async Task A_failing_release_is_counted_and_the_pass_goes_on()
    {
        var w = new JobWorld();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var (storage, g) = Fake<IStorageIngestion>.Create();
        g.Members[nameof(IStorageIngestion.ListActiveQuotaReservationsAsync)] = _ => ToAsync(new[] { a, b }.Select(h =>
            new QuotaReservationInfo(Guid.NewGuid(), "BackupRun", h, w.Space, w.Owner, 10, JobWorld.Now.AddHours(-3), JobWorld.Now.AddHours(1))));
        g.Members[nameof(IStorageIngestion.ReleaseQuotaReservationAsync)] = args => (Guid)args[1]! == a ? throw new InvalidOperationException("storage down") : 10L;

        var result = await new ReconcileReservations(w.Runs, storage, w.Terminator(), w.Clock).ExecuteAsync(default);

        Assert.Equal((1, 1), (result.Errors, result.Released));
    }

    // ---- PurgeRunEntries ----

    [Fact]
    public async Task Purge_removes_entries_older_than_the_retention_in_batches_until_none_is_left()
    {
        var w = new JobWorld();
        var cutoffs = new List<DateTimeOffset>();
        var remaining = 2500;
        var (plans, f) = Fake<IRunPlanRepository>.Create();
        f.Members[nameof(IRunPlanRepository.PurgeEntriesAsync)] = a =>
        {
            cutoffs.Add((DateTimeOffset)a[0]!);
            var take = Math.Min(remaining, (int)a[1]!);
            remaining -= take;
            return take;
        };

        var removed = await new PurgeRunEntries(plans, w.Settings, w.Clock).ExecuteAsync(default);

        Assert.Equal(2500, removed);
        Assert.All(cutoffs, c => Assert.Equal(JobWorld.Now.AddDays(-30), c));
        Assert.True(cutoffs.Count >= 2);
    }
}
