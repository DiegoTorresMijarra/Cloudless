namespace DeviceCloud.Audit.Application.Ports;

/// <summary>Outbound port: the Space a Node belongs to, or null when unknown or unavailable.</summary>
public interface IAuditSpaceResolver
{
    Task<Guid?> ResolveSpaceAsync(Guid nodeId, CancellationToken ct);
}
