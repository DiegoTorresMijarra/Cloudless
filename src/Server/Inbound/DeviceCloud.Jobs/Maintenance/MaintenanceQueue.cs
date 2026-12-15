using System.Threading.Channels;
using DeviceCloud.Storage.Application.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Jobs.Maintenance;

/// <summary>
/// Hands the runs started by <c>RunMaintenanceNow</c> to <see cref="MaintenanceRunnerService"/>, which executes them after the request was answered
/// (<c>202</c>). The ticket carries the lock of the kind: while it waits in the queue nobody else starts the same kind.
/// </summary>
public sealed class ChannelMaintenanceQueue : IMaintenanceQueue
{
    private readonly Channel<MaintenanceTicket> _channel = Channel.CreateUnbounded<MaintenanceTicket>(new UnboundedChannelOptions { SingleReader = true });

    public void Enqueue(MaintenanceTicket ticket)
    {
        if (!_channel.Writer.TryWrite(ticket))
            throw new InvalidOperationException("The maintenance queue is closed.");
    }

    internal ChannelReader<MaintenanceTicket> Reader => _channel.Reader;

    internal void Complete() => _channel.Writer.TryComplete();
}

/// <summary>Executes the queued manual runs one at a time, each in its own scope.</summary>
public sealed class MaintenanceRunnerService(ChannelMaintenanceQueue queue, IServiceScopeFactory scopes, ILogger<MaintenanceRunnerService> logger) : BackgroundService
{
    private readonly List<Task> _running = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Every ticket in its own task: a long retention pass must not hold back a usage recomputation (each kind has its own lock anyway).
            await foreach (var ticket in queue.Reader.ReadAllAsync(stoppingToken))
            {
                lock (_running)
                {
                    _running.RemoveAll(t => t.IsCompleted);
                    _running.Add(Task.Run(() => RunAsync(ticket, stoppingToken), CancellationToken.None));
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown: what is still queued is released below.
        }
        Task[] pending;
        lock (_running)
            pending = [.. _running];
        await Task.WhenAll(pending);
    }

    /// <summary>Executes one ticket. Public so that tests drive it without the loop.</summary>
    public async Task RunAsync(MaintenanceTicket ticket, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var outcome = await scope.ServiceProvider.GetRequiredService<MaintenanceJobs>().ExecuteAsync(ticket, ct);
            MaintenanceLogging.Report(logger, outcome);
        }
        catch (Exception e)
        {
            // ExecuteAsync already stored the failure and released the lock: only cancellation or a failure of the store reaches here.
            logger.LogError(e, "The manual {Kind} run {RunId} did not finish.", ticket.Kind, ticket.RunId);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Complete();
        await base.StopAsync(cancellationToken);
        while (queue.Reader.TryRead(out var pending))
            await pending.Lock.DisposeAsync();
    }
}

public static class StorageJobsExtensions
{
    /// <summary>Registers the periodic maintenance services (issue 0060) and the queue of manual runs. Requires the Storage persistence.</summary>
    public static IServiceCollection AddStorageJobs(this IServiceCollection services)
    {
        services.AddSingleton<ChannelMaintenanceQueue>();
        services.AddSingleton<IMaintenanceQueue>(sp => sp.GetRequiredService<ChannelMaintenanceQueue>());
        services.AddHostedService<MaintenanceRunnerService>();
        services.AddHostedService<RetentionJobService>();
        services.AddHostedService<TrashPurgeJobService>();
        services.AddHostedService<GcJobService>();
        services.AddHostedService<UsageRecomputeJobService>();
        services.AddHostedService<ReconcileJobService>();
        services.AddHostedService<SpaceDeletionJobService>();
        services.AddHostedService<QuotaReservationsJobService>();
        services.AddHostedService<ThumbnailWorkerService>();
        return services;
    }
}
