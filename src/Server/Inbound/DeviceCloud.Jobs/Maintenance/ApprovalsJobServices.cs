using Microsoft.Extensions.Hosting;

namespace DeviceCloud.Jobs.Maintenance;

public sealed class ExpireApprovalsJobService : BackgroundService
{
    public Task RunOnceAsync(CancellationToken ct) => Task.CompletedTask;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
}

public sealed class MarkInterruptedApprovalsJobService : BackgroundService
{
    public Task RunOnceAsync(CancellationToken ct) => Task.CompletedTask;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
}

public sealed class CancelInactiveCredentialsJobService : BackgroundService
{
    public Task RunOnceAsync(CancellationToken ct) => Task.CompletedTask;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
}

public sealed class PurgeApprovalsJobService : BackgroundService
{
    public Task RunOnceAsync(CancellationToken ct) => Task.CompletedTask;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
}
