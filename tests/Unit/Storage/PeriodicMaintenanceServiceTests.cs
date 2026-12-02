using DeviceCloud.Jobs.Maintenance;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Unit.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0060 (storage.md 6.13): the periodic services of <c>DeviceCloud.Jobs</c> over fakes of the lock and the runs, with an injected clock.</summary>
public class PeriodicMaintenanceServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly List<string> _log = [];
    private readonly FakeMaintenanceLock _lock = new();
    private readonly FakeMaintenanceRuns _runs;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly SettingsStub _settings = new();
    private readonly ServiceProvider _provider;
    private int _calls;
    private Func<CancellationToken, Task<MaintenanceJobResult>> _job;

    public PeriodicMaintenanceServiceTests()
    {
        _runs = new FakeMaintenanceRuns(_log);
        _job = _ =>
        {
            _calls++;
            return Task.FromResult(new MaintenanceJobResult(new Dictionary<string, long> { ["versionsPurged"] = 1 }));
        };
        var services = new ServiceCollection();
        services.AddSingleton<IMaintenanceRunRepository>(_runs);
        services.AddSingleton(_ => new MaintenanceJobs(_lock, _runs, [new FakeMaintenanceJob(MaintenanceKind.Retention, ct => _job(ct))], _time));
        _provider = services.BuildServiceProvider();
    }

    private RetentionJobService Sut() => new(_provider.GetRequiredService<IServiceScopeFactory>(), _settings, _time, NullLogger<RetentionJobService>.Instance);

    [Fact]
    public async Task Without_a_previous_run_the_first_pass_is_one_interval_away()
    {
        Assert.Equal(TimeSpan.FromHours(24), await Sut().NextDelayAsync(CancellationToken.None));
    }

    [Fact]
    public async Task The_next_pass_is_due_one_interval_after_the_start_of_the_last_run_even_after_a_restart()
    {
        await _runs.StartAsync(MaintenanceKind.Retention, Now.AddHours(-10), CancellationToken.None);

        Assert.Equal(TimeSpan.FromHours(14), await Sut().NextDelayAsync(CancellationToken.None));
    }

    [Fact]
    public async Task An_overdue_pass_runs_at_once_and_the_runs_of_other_kinds_do_not_count()
    {
        await _runs.StartAsync(MaintenanceKind.Retention, Now.AddDays(-3), CancellationToken.None);
        await _runs.StartAsync(MaintenanceKind.UsageRecompute, Now.AddMinutes(-1), CancellationToken.None);

        Assert.Equal(TimeSpan.Zero, await Sut().NextDelayAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_change_of_the_interval_applies_to_the_next_cycle()
    {
        _settings.Maintenance = new MaintenanceSettings { RunRetentionInterval = TimeSpan.FromHours(6) };
        var sut = Sut();

        Assert.Equal(TimeSpan.FromHours(6), await sut.NextDelayAsync(CancellationToken.None));
        _settings.Maintenance = new MaintenanceSettings { RunRetentionInterval = TimeSpan.FromHours(2) };
        Assert.Equal(TimeSpan.FromHours(2), await sut.NextDelayAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_run_in_the_future_never_waits_more_than_one_interval()
    {
        await _runs.StartAsync(MaintenanceKind.Retention, Now.AddHours(5), CancellationToken.None);

        Assert.Equal(TimeSpan.FromHours(24), await Sut().NextDelayAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_pass_calls_the_job_and_stores_its_run()
    {
        var outcome = await Sut().RunOnceAsync(CancellationToken.None);

        Assert.NotNull(outcome);
        Assert.Equal(1, _calls);
        Assert.Equal(MaintenanceStatus.Succeeded, Assert.Single(_runs.Rows.Values).Status);
    }

    [Fact]
    public async Task A_pass_that_finds_the_kind_running_does_nothing()
    {
        _lock.Held.Add(MaintenanceKind.Retention);

        Assert.Null(await Sut().RunOnceAsync(CancellationToken.None));
        Assert.Equal(0, _calls);
    }

    [Fact]
    public async Task A_pass_that_fails_is_contained_and_leaves_a_failed_run()
    {
        _job = _ => throw new InvalidOperationException("boom");

        var outcome = await Sut().RunOnceAsync(CancellationToken.None);

        Assert.Equal(MaintenanceStatus.Failed, outcome!.Run.Status);
    }

    [Fact]
    public async Task The_loop_waits_then_runs_and_survives_a_failing_pass()
    {
        using var cts = new CancellationTokenSource();
        var sut = new LoopProbe(_provider.GetRequiredService<IServiceScopeFactory>(), _settings, _time, cts);
        _job = _ =>
        {
            _calls++;
            if (_calls == 1)
                throw new InvalidOperationException("boom");
            return Task.FromResult(new MaintenanceJobResult(new Dictionary<string, long>()));
        };

        await sut.StartAsync(cts.Token);
        await sut.ExecuteTask!;

        Assert.Equal(3, _calls);
        Assert.All(sut.Waits.Take(4), w => Assert.Equal(TimeSpan.FromHours(24), w));
    }

    [Fact]
    public async Task A_skipped_pass_does_not_make_the_loop_spin_it_waits_at_least_a_minute()
    {
        await _runs.StartAsync(MaintenanceKind.Retention, Now.AddDays(-3), CancellationToken.None); // overdue: the delay is zero
        _lock.Held.Add(MaintenanceKind.Retention);
        using var cts = new CancellationTokenSource();
        var sut = new LoopProbe(_provider.GetRequiredService<IServiceScopeFactory>(), _settings, _time, cts);

        await sut.StartAsync(cts.Token);
        await sut.ExecuteTask!;

        Assert.Equal(0, _calls);
        Assert.Equal(TimeSpan.Zero, sut.Waits[0]);
        Assert.All(sut.Waits.Skip(1), w => Assert.True(w >= TimeSpan.FromMinutes(1), $"waited only {w}"));
    }

    [Fact]
    public async Task A_pass_that_throws_before_storing_its_run_waits_at_least_a_minute_too()
    {
        await _runs.StartAsync(MaintenanceKind.Retention, Now.AddDays(-3), CancellationToken.None);
        _runs.StartFailure = new InvalidOperationException("database down");
        using var cts = new CancellationTokenSource();
        var sut = new LoopProbe(_provider.GetRequiredService<IServiceScopeFactory>(), _settings, _time, cts);

        await sut.StartAsync(cts.Token);
        await sut.ExecuteTask!;

        Assert.All(sut.Waits.Skip(1), w => Assert.True(w >= TimeSpan.FromMinutes(1), $"waited only {w}"));
    }

    [Fact]
    public async Task The_GC_waits_for_the_retention_and_the_trash_purge_of_the_day_before_it_runs()
    {
        var retention = await _runs.StartAsync(MaintenanceKind.Retention, Now.AddDays(-1), CancellationToken.None); // due, not started today
        await _runs.CompleteAsync(retention.Id, MaintenanceStatus.Succeeded, new Dictionary<string, long>(), null, Now.AddDays(-1), CancellationToken.None);
        var purge = await _runs.StartAsync(MaintenanceKind.TrashPurge, Now.AddHours(-1), CancellationToken.None); // still running
        var sut = new GcProbe(_provider.GetRequiredService<IServiceScopeFactory>(), _settings, _time);
        MaintenanceRun? today = null;
        sut.OnWait = n =>
        {
            if (n == 2) // retention starts
                today = _runs.StartAsync(MaintenanceKind.Retention, Now, CancellationToken.None).GetAwaiter().GetResult();
            if (n == 4) // and both end
            {
                _runs.CompleteAsync(today!.Id, MaintenanceStatus.Succeeded, new Dictionary<string, long>(), null, Now, CancellationToken.None).GetAwaiter().GetResult();
                _runs.CompleteAsync(purge.Id, MaintenanceStatus.Succeeded, new Dictionary<string, long>(), null, Now, CancellationToken.None).GetAwaiter().GetResult();
            }
        };

        await sut.WaitForPredecessorsAsync(CancellationToken.None);

        // Waits: retention due (1), retention and purge running (2-4), both finished: the pass goes ahead.
        Assert.Equal(4, sut.WaitCount);
    }

    [Fact]
    public async Task The_GC_does_not_wait_forever_for_a_predecessor_that_never_runs()
    {
        await _runs.StartAsync(MaintenanceKind.Retention, Now.AddDays(-3), CancellationToken.None);
        var sut = new GcProbe(_provider.GetRequiredService<IServiceScopeFactory>(), _settings, _time);

        await sut.WaitForPredecessorsAsync(CancellationToken.None);

        Assert.Equal((int)(PeriodicMaintenanceService.PredecessorWaitCap / PeriodicMaintenanceService.PredecessorPoll), sut.WaitCount);
    }

    [Fact]
    public async Task The_GC_goes_ahead_at_once_when_nothing_before_it_is_pending()
    {
        var sut = new GcProbe(_provider.GetRequiredService<IServiceScopeFactory>(), _settings, _time);

        await sut.WaitForPredecessorsAsync(CancellationToken.None);

        Assert.Equal(0, sut.WaitCount);
    }

    private sealed class GcProbe(IServiceScopeFactory scopes, IStorageSettings settings, TimeProvider time)
        : PeriodicMaintenanceService(scopes, settings, time, NullLogger.Instance)
    {
        public int WaitCount { get; private set; }

        public Action<int> OnWait { get; set; } = _ => { };

        protected override MaintenanceKind Kind => MaintenanceKind.BlobGc;

        protected override TimeSpan IntervalOf(MaintenanceSettings maintenance) => maintenance.CollectGarbageInterval;

        protected override IReadOnlyList<(MaintenanceKind Kind, Func<MaintenanceSettings, TimeSpan> Interval)> Predecessors =>
        [
            (MaintenanceKind.Retention, m => m.RunRetentionInterval),
            (MaintenanceKind.TrashPurge, m => m.PurgeExpiredTrashInterval),
        ];

        protected override Task WaitAsync(TimeSpan delay, CancellationToken ct)
        {
            WaitCount++;
            OnWait(WaitCount);
            return Task.CompletedTask;
        }
    }

    private sealed class SettingsStub : IStorageSettings
    {
        public MaintenanceSettings Maintenance { get; set; } = new();

        public StorageSettingsSnapshot Current => new() { Maintenance = Maintenance };
    }

    /// <summary>Replaces the wait: records it and cancels the loop after the third pass.</summary>
    private sealed class LoopProbe(IServiceScopeFactory scopes, IStorageSettings settings, TimeProvider time, CancellationTokenSource cts)
        : PeriodicMaintenanceService(scopes, settings, time, NullLogger.Instance)
    {
        public List<TimeSpan> Waits { get; } = [];

        protected override MaintenanceKind Kind => MaintenanceKind.Retention;

        protected override TimeSpan IntervalOf(MaintenanceSettings maintenance) => maintenance.RunRetentionInterval;

        protected override Task WaitAsync(TimeSpan delay, CancellationToken ct)
        {
            Waits.Add(delay);
            if (Waits.Count > 3)
                cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }
}

/// <summary>Issue 0060 (review): the queue of manual runs executes each ticket in its own task.</summary>
public class MaintenanceRunnerServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_long_run_does_not_hold_back_the_next_ticket_of_another_kind()
    {
        var log = new List<string>();
        var locks = new FakeMaintenanceLock();
        var runs = new FakeMaintenanceRuns(log);
        var release = new TaskCompletionSource();
        var usageDone = new TaskCompletionSource();
        var jobs = new MaintenanceJobs(locks, runs,
        [
            new FakeMaintenanceJob(MaintenanceKind.Retention, async _ =>
            {
                await release.Task;
                return new MaintenanceJobResult(new Dictionary<string, long>());
            }),
            new FakeMaintenanceJob(MaintenanceKind.UsageRecompute, _ =>
            {
                usageDone.SetResult();
                return Task.FromResult(new MaintenanceJobResult(new Dictionary<string, long>()));
            }),
        ], new FakeTimeProvider(Now));
        var services = new ServiceCollection();
        services.AddSingleton(jobs);
        await using var provider = services.BuildServiceProvider();
        var queue = new ChannelMaintenanceQueue();
        using var runner = new MaintenanceRunnerService(queue, provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<MaintenanceRunnerService>.Instance);

        queue.Enqueue((await jobs.TryBeginAsync(MaintenanceKind.Retention, CancellationToken.None))!);
        queue.Enqueue((await jobs.TryBeginAsync(MaintenanceKind.UsageRecompute, CancellationToken.None))!);
        await runner.StartAsync(CancellationToken.None);

        await usageDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains(MaintenanceKind.Retention, locks.Held);
        release.SetResult();
        await runner.StopAsync(CancellationToken.None);
        Assert.Empty(locks.Held);
    }
}
