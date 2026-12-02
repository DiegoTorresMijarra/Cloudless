using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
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
    protected abstract MaintenanceKind Kind { get; }

    protected abstract TimeSpan IntervalOf(MaintenanceSettings maintenance);

    /// <summary>The wait between passes; tests replace it with one that does not depend on the wall clock.</summary>
    protected virtual Task WaitAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, time, ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await WaitAsync(await NextDelayAsync(stoppingToken), stoppingToken);
                await RunOnceAsync(stoppingToken);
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
            var last = (await scope.ServiceProvider.GetRequiredService<IMaintenanceRunRepository>().ListAsync(Kind, 1, ct)).FirstOrDefault();
            if (last is not null)
            {
                var due = last.StartedAt + interval - time.GetUtcNow();
                return due > TimeSpan.Zero ? (due < interval ? due : interval) : TimeSpan.Zero;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "The last run of {Kind} could not be read; waiting a whole interval.", Kind);
        }
        return interval;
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
