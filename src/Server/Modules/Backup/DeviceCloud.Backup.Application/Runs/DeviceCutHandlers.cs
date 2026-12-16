using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Issue 0122 (backup.md 6.11): placeholder, filled in by the implementation.</summary>
public sealed class DeviceCutHandlers(IBackupRunRepository runs, RunTerminator terminator)
    : IIdentityEventHandler<DeviceRevoked>, IIdentityEventHandler<UserDeactivated>
{
    public Task HandleAsync(DeviceRevoked @event, CancellationToken ct) { _ = (runs, terminator); return Task.CompletedTask; }

    public Task HandleAsync(UserDeactivated @event, CancellationToken ct) => Task.CompletedTask;
}
