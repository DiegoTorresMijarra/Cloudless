using DeviceCloud.Backup.Contracts;

namespace DeviceCloud.Backup.Application.Ports;

public interface IBackupEventPublisher
{
    /// <summary>Publishes after commit, in process, with no outbox. A failing handler is logged and does not fail the caller.</summary>
    Task PublishAsync(IBackupEvent @event, CancellationToken ct);
}
