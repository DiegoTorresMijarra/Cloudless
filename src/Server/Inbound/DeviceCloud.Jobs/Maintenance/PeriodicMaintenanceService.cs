using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Jobs.Maintenance;

/// <summary>
/// One <see cref="BackgroundService"/> per kind of maintenance (storage.md 6.13): it waits for the interval of <see cref="IStorageSettings"/> (read again every
/// cycle, so a change of configuration applies without a restart) and then calls the use case through <see cref="MaintenanceJobs"/>, which takes the lock of the
/// kind. The next run is due one interval after the start of the last <see cref="MaintenanceRun"/> of the kind, also across restarts of the Host: a Host that
/// restarts every day does not postpone the job forever. A failed pass is logged and never stops the loop.
/// </summary>
public abstract class PeriodicMaintenanceService(IServiceScopeFactory scopes, IStorageSettings settings, TimeProvider time, ILogger logger) : BackgroundService
{
    /// <summary>The least wait after a pass that was skipped or could not start.</summary>
    public static readonly TimeSpan RetryBackoff = TimeSpan.FromMinutes(1);

    protected abstract MaintenanceKind Kind { get; }

    protected abstract TimeSpan IntervalOf(MaintenanceSettings maintenance);

    /// <summary>The wait between passes; tests replace it with one that does not depend on the wall clock.</summary>
    protected virtual Task WaitAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, time, ct);

    /// <summary>Kinds that must have run (and finished) before this one in the same cycle, with their interval. Empty by default.</summary>
    protected virtual IReadOnlyList<(MaintenanceKind Kind, Func<MaintenanceSettings, TimeSpan> Interval)> Predecessors => [];

    /// <summary>How often the predecessors are looked at while waiting for them.</summary>
    public static readonly TimeSpan PredecessorPoll = TimeSpan.FromSeconds(30);

    /// <summary>The most a pass waits for its predecessors: a predecessor that cannot run must not block this kind forever.</summary>
    public static readonly TimeSpan PredecessorWaitCap = TimeSpan.FromHours(6);

    /// <summary>Waits while a predecessor is running or due and not started, up to <see cref="PredecessorWaitCap"/>. The manual trigger does not pass through here.</summary>
    public async Task WaitForPredecessorsAsync(CancellationToken ct)
    {
        var waited = TimeSpan.Zero;
        while (waited < PredecessorWaitCap && await AnyPredecessorPendingAsync(ct))
        {
            await WaitAsync(PredecessorPoll, ct);
            waited += PredecessorPoll;
        }
    }

    private async Task<bool> AnyPredecessorPendingAsync(CancellationToken ct)
    {
        if (Predecessors.Count == 0)
            return false;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var jobs = scope.ServiceProvider.GetRequiredService<MaintenanceJobs>();
            foreach (var (kind, interval) in Predecessors)
                if (await jobs.IsPendingAsync(kind, interval(settings.Current.Maintenance), ct))
                    return true;
            return false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "The runs before {Kind} could not be read; it goes ahead.", Kind);
            return false;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var productive = true;
            while (!stoppingToken.IsCancellationRequested)
            {
                var delay = await NextDelayAsync(stoppingToken);
                // A pass that was skipped (the kind runs elsewhere) or that could not even start leaves nothing new stored: the schedule would say "overdue"
                // again at once. Back off instead of spinning.
                if (!productive)
                {
                    var floor = TimeSpan.FromTicks(Math.Min(IntervalOf(settings.Current.Maintenance).Ticks, RetryBackoff.Ticks));
                    delay = delay > floor ? delay : floor;
                }
                await WaitAsync(delay, stoppingToken);
                await WaitForPredecessorsAsync(stoppingToken);
                var outcome = await RunOnceAsync(stoppingToken);
                productive = outcome is not null;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    /// <summary>How long to wait before the next pass: the interval, less what has already passed since the last run of the kind started.</summary>
    public async Task<TimeSpan> NextDelayAsync(CancellationToken ct)
    {
        var interval = IntervalOf(settings.Current.Maintenance);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<MaintenanceJobs>().NextDelayAsync(Kind, interval, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "The last run of {Kind} could not be read; waiting a whole interval.", Kind);
            return interval;
        }
    }

    /// <summary>One pass in its own scope. Returns the outcome, or null if the kind was already running or the pass could not even start.</summary>
    public async Task<MaintenanceOutcome?> RunOnceAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var outcome = await scope.ServiceProvider.GetRequiredService<MaintenanceJobs>().RunScheduledAsync(Kind, ct);
            if (outcome is null)
                logger.LogInformation("{Kind} is already running elsewhere; this pass is skipped.", Kind);
            else
                MaintenanceLogging.Report(logger, outcome);
            return outcome;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "The scheduled {Kind} pass failed.", Kind);
            return null;
        }
    }
}

internal static class MaintenanceLogging
{
    public static void Report(ILogger logger, MaintenanceOutcome outcome)
    {
        var run = outcome.Run;
        if (run.Status == MaintenanceStatus.Succeeded)
            logger.LogInformation("{Kind} finished: {Stats}.", run.Kind, string.Join(", ", run.Stats.Select(s => $"{s.Key}={s.Value}")));
        else
            logger.LogWarning("{Kind} finished with {ErrorCode}: {Stats}.", run.Kind, run.ErrorCode, string.Join(", ", run.Stats.Select(s => $"{s.Key}={s.Value}")));
        foreach (var error in outcome.Errors)
            logger.LogWarning(error, "{Kind} reported a failure.", run.Kind);
    }
}

/// <c>RunRetention</c> every <c>Maintenance:RunRetentionInterval</c>.
public sealed class RetentionJobService(IServiceScopeFactory scopes, IStorageSettings settings, TimeProvider time, ILogger<RetentionJobService> logger)
    : PeriodicMaintenanceService(scopes, settings, time, logger)
{
    protected override MaintenanceKind Kind => MaintenanceKind.Retention;

    protected override TimeSpan IntervalOf(MaintenanceSettings maintenance) => maintenance.RunRetentionInterval;
}

/// <c>PurgeTrash.ExecuteExpiredAsync</c> every <c>Maintenance:PurgeExpiredTrashInterval</c>.
public sealed class TrashPurgeJobService(IServiceScopeFactory scopes, IStorageSettings settings, TimeProvider time, ILogger<TrashPurgeJobService> logger)
    : PeriodicMaintenanceService(scopes, settings, time, logger)
{
    protected override MaintenanceKind Kind => MaintenanceKind.TrashPurge;

    protected override TimeSpan IntervalOf(MaintenanceSettings maintenance) => maintenance.PurgeExpiredTrashInterval;
}

/// <c>CollectGarbage</c> every <c>Maintenance:CollectGarbageInterval</c> (daily, like retention and the trash purge: the Blobs they leave without references are marked the same day).
public sealed class GcJobService(IServiceScopeFactory scopes, IStorageSettings settings, TimeProvider time, ILogger<GcJobService> logger)
    : PeriodicMaintenanceService(scopes, settings, time, logger)
{
    protected override MaintenanceKind Kind => MaintenanceKind.BlobGc;

    // Daily order of storage.md 6.13: retention, trash purge, then the GC, so the Blobs they leave orphaned are marked the same day.
    protected override IReadOnlyList<(MaintenanceKind Kind, Func<MaintenanceSettings, TimeSpan> Interval)> Predecessors =>
    [
        (MaintenanceKind.Retention, m => m.RunRetentionInterval),
        (MaintenanceKind.TrashPurge, m => m.PurgeExpiredTrashInterval),
    ];

    protected override TimeSpan IntervalOf(MaintenanceSettings maintenance) => maintenance.CollectGarbageInterval;
}

/// <c>RecomputeUsage</c> every <c>Maintenance:RecomputeUsageInterval</c>.
public sealed class UsageRecomputeJobService(IServiceScopeFactory scopes, IStorageSettings settings, TimeProvider time, ILogger<UsageRecomputeJobService> logger)
    : PeriodicMaintenanceService(scopes, settings, time, logger)
{
    protected override MaintenanceKind Kind => MaintenanceKind.UsageRecompute;

    protected override TimeSpan IntervalOf(MaintenanceSettings maintenance) => maintenance.RecomputeUsageInterval;
}

/// <c>ReconcileWithIdentity</c> every <c>Maintenance:ReconcileWithIdentityInterval</c>.
public sealed class ReconcileJobService(IServiceScopeFactory scopes, IStorageSettings settings, TimeProvider time, ILogger<ReconcileJobService> logger)
    : PeriodicMaintenanceService(scopes, settings, time, logger)
{
    protected override MaintenanceKind Kind => MaintenanceKind.Reconcile;

    protected override TimeSpan IntervalOf(MaintenanceSettings maintenance) => maintenance.ReconcileWithIdentityInterval;
}

/// <c>ExpireQuotaReservations</c> every <see cref="Interval"/> (issue 0102, local proposal): releases the reservations whose expiry has passed. Not configurable.
public sealed class QuotaReservationsJobService(IServiceScopeFactory scopes, IStorageSettings settings, TimeProvider time, ILogger<QuotaReservationsJobService> logger)
    : PeriodicMaintenanceService(scopes, settings, time, logger)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    protected override MaintenanceKind Kind => MaintenanceKind.QuotaReservations;

    protected override TimeSpan IntervalOf(MaintenanceSettings maintenance) => Interval;
}

/// <c>SpaceDeletion.ProcessAsync</c> every <see cref="Interval"/> (issue 0068): it finds the Spaces in <c>Deleting</c> and purges them. Not configurable: it is cheap when
/// there is nothing to do, and a deletion should not wait for the day.
public sealed class SpaceDeletionJobService(IServiceScopeFactory scopes, IStorageSettings settings, TimeProvider time, ILogger<SpaceDeletionJobService> logger)
    : PeriodicMaintenanceService(scopes, settings, time, logger)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override MaintenanceKind Kind => MaintenanceKind.SpaceDeletion;

    protected override TimeSpan IntervalOf(MaintenanceSettings maintenance) => Interval;
}
