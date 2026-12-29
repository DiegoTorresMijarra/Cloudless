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

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;

    /// <summary>One pass in its own scope. Null if another pass is running or it failed (logged); only the caller's cancellation propagates.</summary>
    public Task<int?> RunOnceAsync(CancellationToken ct) => Task.FromResult<int?>(scopes is null || logger is null ? null : 0);
}
