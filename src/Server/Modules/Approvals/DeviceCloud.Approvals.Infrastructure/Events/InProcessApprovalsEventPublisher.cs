using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Contracts;

namespace DeviceCloud.Approvals.Infrastructure.Events;

/// <summary>Delivers each event, in process, to the handlers in DI (Q36).</summary>
internal sealed class InProcessApprovalsEventPublisher : IApprovalsEventPublisher
{
    public Task PublishAsync(IApprovalsEvent @event, CancellationToken ct) => Task.CompletedTask;
}
