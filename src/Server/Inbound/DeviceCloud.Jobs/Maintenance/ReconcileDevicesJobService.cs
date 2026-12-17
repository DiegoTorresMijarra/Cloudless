using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Jobs.Maintenance;

/// <summary>
/// Issue 0122 (backup.md 6.12): runs <see cref="ReconcileDevices"/> every <c>Maintenance.ReconcileDevices</c> (15 minutes by default), the first pass
/// after one interval. Each pass takes the maintenance lock, so with several instances only one runs it. A failed pass is recorded and never stops the loop.
/// </summary>
public class ReconcileDevicesJobService(IServiceScopeFactory scopes, IBackupSettings settings, TimeProvider time, ILogger<ReconcileDevicesJobService> logger) : BackgroundService
{
    /// <summary>The wait between passes; tests replace it with one that does not depend on the wall clock.</summary>
    protected virtual Task WaitAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, time, ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await WaitAsync(settings.Current.Maintenance.ReconcileDevices, stoppingToken);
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
            return await scope.ServiceProvider.GetRequiredService<ReconcileDevicesPass>().RunAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "ReconcileDevices could not run; it is retried in the next pass.");
            return MaintenanceOutcome.Failed;
        }
    }
}
