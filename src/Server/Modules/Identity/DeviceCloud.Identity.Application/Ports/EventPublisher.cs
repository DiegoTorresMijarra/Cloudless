using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Identity.Application.Ports;

/// <summary>Output port: publishes Identity events in process, after the commit and without outbox (identity.md 7.1, Q36).</summary>
public interface IIdentityEventPublisher
{
    Task PublishAsync(IIdentityEvent @event, CancellationToken ct);
}
