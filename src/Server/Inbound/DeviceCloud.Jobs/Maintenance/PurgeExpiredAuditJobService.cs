using DeviceCloud.Audit.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Jobs.Maintenance;

/// <summary>
/// Runs <see cref="PurgeExpiredAudit"/> shortly after the Host starts and then every <c>Audit:Maintenance:RetentionInterval</c>
/// (authorization.md 8.5, issue 0098). A failed pass is logged and never stops the loop.
/// </summary>
public class PurgeExpiredAuditJobService(IServiceScopeFactory scopes, PurgeExpiredAuditSchedule schedule, TimeProvider time, ILogger<PurgeExpiredAuditJobService> logger) : BackgroundService
{
    /// <summary>The wait before the first pass, so the start of the Host is not slowed down.</summary>
    public static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    /// <summary>The wait between passes; tests replace it with one that does not depend on the wall clock.</summary>
    protected virtual Task WaitAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, time, ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await WaitAsync(StartupDelay, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await WaitAsync(schedule.Interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One pass in its own scope. Returns the entries deleted, or null if it failed (logged); only the cancellation of the caller propagates.</summary>
    public async Task<int?> RunOnceAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var deleted = await scope.ServiceProvider.GetRequiredService<PurgeExpiredAudit>().RunAsync(ct);
            if (deleted > 0)
                logger.LogInformation("PurgeExpiredAudit deleted {Count} expired audit entries.", deleted);
            return deleted;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "PurgeExpiredAudit failed; it is retried in the next pass.");
            return null;
        }
    }
}
