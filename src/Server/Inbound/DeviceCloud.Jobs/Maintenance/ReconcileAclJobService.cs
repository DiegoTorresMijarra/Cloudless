using DeviceCloud.Authorization.Application.Assignments;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Jobs.Maintenance;

/// <summary>
/// Runs <see cref="ReconcileAcl"/> shortly after the Host starts and then every <c>Authorization:Maintenance:ReconcileInterval</c> (authorization.md 7.9,
/// issue 0091). The reconciliation is idempotent, so a pass after each restart is harmless. A failed pass is logged and never stops the loop.
/// </summary>
public class ReconcileAclJobService(IServiceScopeFactory scopes, ReconcileAclSchedule schedule, TimeProvider time, ILogger<ReconcileAclJobService> logger) : BackgroundService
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

    /// <summary>One pass in its own scope. Returns null if it failed (logged); only the cancellation of the caller propagates.</summary>
    public async Task<ReconcileAclResult?> RunOnceAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<ReconcileAcl>().RunAsync(ct);
            if (result.AclsDeleted > 0 || result.AssignmentsRemoved > 0 || result.AclsMoved > 0)
                logger.LogInformation("ReconcileAcl removed {Acls} orphan ACLs and {Assignments} inert assignments, and corrected the Space of {Moved} ACLs.",
                    result.AclsDeleted, result.AssignmentsRemoved, result.AclsMoved);
            return result;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "ReconcileAcl failed; it is retried in the next pass.");
            return null;
        }
    }
}
