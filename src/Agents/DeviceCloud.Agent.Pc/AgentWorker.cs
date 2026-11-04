namespace DeviceCloud.Agent.Pc;

/// <summary>Placeholder worker. Backup logic arrives in epic E6.</summary>
public sealed class AgentWorker : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Delay(Timeout.Infinite, stoppingToken);
}
