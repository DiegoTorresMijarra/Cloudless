using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;

namespace DeviceCloud.Backup.Infrastructure.Events;

public sealed class InProcessBackupEventPublisher : IBackupEventPublisher
{
    public Task PublishAsync(IBackupEvent @event, CancellationToken ct) => throw new NotImplementedException();
}
