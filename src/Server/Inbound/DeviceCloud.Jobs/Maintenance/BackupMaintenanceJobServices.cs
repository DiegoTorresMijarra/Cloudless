using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Jobs.Maintenance;

/// <summary>
/// Issue 0123 (backup.md 6.12): the schedule of a maintenance job of Backup. It waits the interval of <c>Backup:Maintenance</c> (read again each cycle), runs
/// the <typeparamref name="TPass"/> in its own scope (the pass takes the lock of its kind) and starts again. A failed pass is recorded and logged and never stops the loop.
/// </summary>
public abstract class BackupMaintenanceJobService<TPass>(IServiceScopeFactory scopes, IBackupSettings settings, TimeProvider time, ILogger logger) : BackgroundService
    where TPass : class, IMaintenancePass
{
    protected abstract TimeSpan IntervalOf(BackupMaintenanceIntervals maintenance);

    /// <summary>The wait between passes; tests replace it with one that does not depend on the wall clock.</summary>
    protected virtual Task WaitAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, time, ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await WaitAsync(IntervalOf(settings.Current.Maintenance), stoppingToken);
                await RunOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One pass in its own scope. Only the cancellation of the caller propagates.</summary>
    public async Task<MaintenanceOutcome> RunOnceAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<TPass>().RunAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "{Pass} could not run; it is retried in the next pass.", typeof(TPass).Name);
            return MaintenanceOutcome.Failed;
        }
    }
}

public class AbandonRunsJobService(IServiceScopeFactory scopes, IBackupSettings settings, TimeProvider time, ILogger<AbandonRunsJobService> logger)
    : BackupMaintenanceJobService<AbandonRunsPass>(scopes, settings, time, logger)
{
    protected override TimeSpan IntervalOf(BackupMaintenanceIntervals m) => m.AbandonRuns;
}

public class ReconcileReservationsJobService(IServiceScopeFactory scopes, IBackupSettings settings, TimeProvider time, ILogger<ReconcileReservationsJobService> logger)
    : BackupMaintenanceJobService<ReconcileReservationsPass>(scopes, settings, time, logger)
{
    protected override TimeSpan IntervalOf(BackupMaintenanceIntervals m) => m.ReconcileReservations;
}

public class PurgeRunEntriesJobService(IServiceScopeFactory scopes, IBackupSettings settings, TimeProvider time, ILogger<PurgeRunEntriesJobService> logger)
    : BackupMaintenanceJobService<PurgeRunEntriesPass>(scopes, settings, time, logger)
{
    protected override TimeSpan IntervalOf(BackupMaintenanceIntervals m) => m.PurgeRunEntries;
}

public class ExpirePendingDeletionsJobService(IServiceScopeFactory scopes, IBackupSettings settings, TimeProvider time, ILogger<ExpirePendingDeletionsJobService> logger)
    : BackupMaintenanceJobService<ExpirePendingDeletionsPass>(scopes, settings, time, logger)
{
    protected override TimeSpan IntervalOf(BackupMaintenanceIntervals m) => m.ExpirePendingDeletions;
}

public class DetectOverdueJobService(IServiceScopeFactory scopes, IBackupSettings settings, TimeProvider time, ILogger<DetectOverdueJobService> logger)
    : BackupMaintenanceJobService<DetectOverdueJobsPass>(scopes, settings, time, logger)
{
    protected override TimeSpan IntervalOf(BackupMaintenanceIntervals m) => m.DetectOverdue;
}

/// <summary>
/// Issue 0123: starts a job on demand. The pass runs in the background in its own scope; the call returns when the pass has taken its lock and stored its
/// record (its id), or null if the pass ended without one because the lock was taken. A pass that fails before its record exists propagates as an exception.
/// </summary>
public sealed class BackgroundMaintenanceLauncher(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, ILogger<BackgroundMaintenanceLauncher> logger) : IMaintenanceLauncher
{
    public async Task<Guid?> StartAsync(string kind, CancellationToken ct)
    {
        var started = new TaskCompletionSource<Guid?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var pass = scope.ServiceProvider.GetServices<IMaintenancePass>().First(p => p.Name == kind);
                var outcome = await pass.RunAsync(lifetime.ApplicationStopping, id => started.TrySetResult(id));
                started.TrySetResult(null);
                if (outcome == MaintenanceOutcome.Failed) logger.LogWarning("The manual {Kind} run failed; its record has the code.", kind);
            }
            catch (Exception e)
            {
                started.TrySetException(e);
                if (e is not OperationCanceledException) logger.LogError(e, "The manual {Kind} run did not finish.", kind);
            }
        }, CancellationToken.None);
        return await started.Task.WaitAsync(ct);
    }
}
