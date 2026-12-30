using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Application.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Jobs.Maintenance;

/// <summary>
/// The loop of the jobs of Approvals (approvals.md 6.5, issue 0274): each pass runs in its own scope; a failed pass is logged
/// and retried in the next one.
/// </summary>
public abstract class ApprovalsJobService(IServiceScopeFactory scopes, TimeProvider time, ILogger logger) : BackgroundService
{
    protected abstract TimeSpan InitialDelay { get; }
    protected abstract TimeSpan Interval { get; }
    protected abstract Task PassAsync(IServiceProvider services, CancellationToken ct);

    protected ILogger Logger => logger;

    /// <summary>The wait between passes; tests replace it with one that does not depend on the wall clock.</summary>
    protected virtual Task WaitAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, time, ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await WaitAsync(InitialDelay, stoppingToken);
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

    /// <summary>One pass. Only the cancellation of the caller propagates.</summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await PassAsync(scope.ServiceProvider, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "{Job} failed; it is retried in the next pass.", GetType().Name);
        }
    }
}

public class ExpireApprovalsJobService(IServiceScopeFactory scopes, TimeProvider time, IApprovalsSettings settings,
    ILogger<ExpireApprovalsJobService> logger) : ApprovalsJobService(scopes, time, logger)
{
    protected override TimeSpan InitialDelay => Interval;
    protected override TimeSpan Interval => settings.Current.Maintenance.Interval;

    protected override Task PassAsync(IServiceProvider services, CancellationToken ct) =>
        services.GetRequiredService<ExpireApprovals>().RunAsync(ct);
}

/// <summary>
/// The first pass, as soon as the Host starts, interrupts what other instances were executing; it is repeated until it succeeds.
/// From then on, what this instance has been executing for too long.
/// </summary>
public class MarkInterruptedApprovalsJobService(IServiceScopeFactory scopes, TimeProvider time,
    ILogger<MarkInterruptedApprovalsJobService> logger) : ApprovalsJobService(scopes, time, logger)
{
    private volatile bool _startupDone;

    protected override TimeSpan InitialDelay => TimeSpan.Zero;
    protected override TimeSpan Interval => TimeSpan.FromMinutes(5);

    protected override async Task PassAsync(IServiceProvider services, CancellationToken ct)
    {
        var useCase = services.GetRequiredService<MarkInterruptedApprovals>();
        if (!_startupDone)
        {
            await useCase.RunAtStartupAsync(ct);
            _startupDone = true;
        }

        await useCase.RunAsync(ct);
    }
}

public class CancelInactiveCredentialsJobService(IServiceScopeFactory scopes, TimeProvider time,
    ILogger<CancelInactiveCredentialsJobService> logger) : ApprovalsJobService(scopes, time, logger)
{
    protected override TimeSpan InitialDelay => Interval;
    protected override TimeSpan Interval => TimeSpan.FromMinutes(5);

    protected override async Task PassAsync(IServiceProvider services, CancellationToken ct)
    {
        var result = await services.GetRequiredService<CancelApprovalsOfInactiveCredentials>().RunAsync(ct);
        if (result.Failures.Count > 0)
            Logger.LogWarning(result.Failures[0], "{Count} credentials could not be checked; their requests are left pending.",
                result.Failures.Count);
    }
}

public class PurgeApprovalsJobService(IServiceScopeFactory scopes, TimeProvider time, ILogger<PurgeApprovalsJobService> logger)
    : ApprovalsJobService(scopes, time, logger)
{
    protected override TimeSpan InitialDelay => TimeSpan.FromMinutes(5);
    protected override TimeSpan Interval => TimeSpan.FromDays(1);

    protected override async Task PassAsync(IServiceProvider services, CancellationToken ct)
    {
        await services.GetRequiredService<PurgeApprovals>().RunAsync(ct);
        await services.GetRequiredService<PurgeConfirmationNonces>().RunAsync(ct);
    }
}
