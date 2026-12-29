using DeviceCloud.Identity.Application.Reauthentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Jobs.Maintenance;

/// <summary>
/// Runs <see cref="PurgeReauthenticationProofs"/> shortly after the Host starts and then once a day (identity.md 15.10, issue 0311). A failed
/// pass is logged and never stops the loop. It is not one of the kinds of the maintenance API: nobody launches it by hand.
/// </summary>
public class PurgeReauthenticationProofsJobService(IServiceScopeFactory scopes, TimeProvider time, ILogger<PurgeReauthenticationProofsJobService> logger)
    : BackgroundService
{
    public static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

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
                await WaitAsync(Interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One pass in its own scope. Null if another pass is running or it failed (logged); only the caller's cancellation propagates.</summary>
    public async Task<int?> RunOnceAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var deleted = await scope.ServiceProvider.GetRequiredService<PurgeReauthenticationProofs>().RunAsync(ct);
            if (deleted > 0)
                logger.LogInformation("PurgeReauthenticationProofs deleted {Count} spent proofs.", deleted);
            return deleted;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "PurgeReauthenticationProofs failed; it is retried in the next pass.");
            return null;
        }
    }
}
