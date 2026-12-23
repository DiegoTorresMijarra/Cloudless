using System.Collections.Concurrent;
using System.Globalization;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Devices;

/// <summary>Reads the agent header of a Device request; a malformed one is ignored and noted at most once an hour per Device. One per process.</summary>
public sealed class AgentHeaderReader(TimeProvider clock, IAgentHeaderDiagnostics diagnostics)
{
    private static readonly TimeSpan WarningInterval = TimeSpan.FromHours(1);
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _warned = new();

    public AgentInfo? Read(Guid deviceId, string? header)
    {
        if (string.IsNullOrEmpty(header)) return null;
        var agent = AgentInfo.Parse(header);
        if (agent is null && ShouldWarn(deviceId)) diagnostics.Malformed(deviceId);
        return agent;
    }

    private bool ShouldWarn(Guid deviceId)
    {
        var now = clock.GetUtcNow();
        if (_warned.TryAdd(deviceId, now)) return true;
        return _warned.TryGetValue(deviceId, out var last) && now - last >= WarningInterval && _warned.TryUpdate(deviceId, now, last);
    }
}

/// <summary>Issue 0180: notes that a Device was turned away by the protocol version filter. Never alters or fails the rejected request.</summary>
public sealed class RecordProtocolRejection(IDeviceBackupStateStore states, AgentHeaderReader agents, IAgentHeaderDiagnostics diagnostics, TimeProvider clock)
{
    private static readonly TimeSpan WriteThrottle = TimeSpan.FromMinutes(1);

    public async Task ExecuteAsync(CurrentPrincipal principal, string? protocolHeader, string? agentHeader, CancellationToken ct)
    {
        var deviceId = principal.PrincipalId;
        int? version = int.TryParse(protocolHeader, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        try
        {
            await states.RecordRejectionAsync(new Domain.DeviceId(deviceId), new Domain.UserId(principal.UserId), version,
                agents.Read(deviceId, agentHeader), clock.GetUtcNow(), WriteThrottle, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            diagnostics.RejectionNotRecorded(deviceId, e);
        }
    }
}

internal static class DeviceBackupAgents
{
    /// <summary>The agent last reported by the Device, or null when it never sent the header.</summary>
    public static DeviceBackupAgent? Agent(this DeviceBackupState? state) =>
        state is { AgentProduct: { } product, AgentVersion: { } version, AgentOs: { } os, AgentArch: { } arch, AgentReportedAt: { } at }
            ? new DeviceBackupAgent(product, version, os, arch, at)
            : null;
}
