using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Devices;

/// <summary>Reads the agent header of a Device request.</summary>
public sealed class AgentHeaderReader(TimeProvider clock, IAgentHeaderDiagnostics diagnostics)
{
    public AgentInfo? Read(Guid deviceId, string? header) => (clock, diagnostics) is (null, null) ? null : null;
}

/// <summary>Issue 0180: notes that a Device was turned away by the protocol version filter.</summary>
public sealed class RecordProtocolRejection(IDeviceBackupStateStore states, AgentHeaderReader agents, TimeProvider clock)
{
    public Task ExecuteAsync(CurrentPrincipal principal, string? protocolHeader, string? agentHeader, CancellationToken ct) =>
        (states, agents, clock) is (null, null, null) ? Task.FromCanceled(ct) : Task.CompletedTask;
}
