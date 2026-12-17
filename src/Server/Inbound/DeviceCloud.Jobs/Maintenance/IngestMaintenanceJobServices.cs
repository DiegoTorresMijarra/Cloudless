using DeviceCloud.Ingest.Application.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Jobs.Maintenance;

/// <summary>
/// Issue 0124 (ingest.md 6.7): the schedule of a maintenance job of Ingest. It waits the interval of <c>Ingest:Maintenance</c> (read again each cycle), runs
/// the <typeparamref name="TPass"/> in its own scope (the pass takes the lock of its kind) and starts again. A failed pass is recorded and logged and never stops the loop.
/// </summary>
public abstract class IngestMaintenanceJobService<TPass>(IServiceScopeFactory scopes, IngestMaintenanceSchedule schedule, TimeProvider time, ILogger logger) : BackgroundService
    where TPass : class, IIngestMaintenancePass
{
    protected abstract TimeSpan Interval(IngestMaintenanceSchedule schedule);

    /// <summary>The wait between passes; tests replace it with one that does not depend on the wall clock.</summary>
    protected virtual Task WaitAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, time, ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await WaitAsync(Interval(schedule), stoppingToken);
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

public class ExpireInactiveUploadsJobService(IServiceScopeFactory scopes, IngestMaintenanceSchedule schedule, TimeProvider time, ILogger<ExpireInactiveUploadsJobService> logger)
    : IngestMaintenanceJobService<ExpireInactiveUploadsPass>(scopes, schedule, time, logger)
{
    protected override TimeSpan Interval(IngestMaintenanceSchedule s) => s.ExpireInactiveUploads;
}

public class CleanStagingJobService(IServiceScopeFactory scopes, IngestMaintenanceSchedule schedule, TimeProvider time, ILogger<CleanStagingJobService> logger)
    : IngestMaintenanceJobService<CleanStagingPass>(scopes, schedule, time, logger)
{
    protected override TimeSpan Interval(IngestMaintenanceSchedule s) => s.CleanStaging;
}
