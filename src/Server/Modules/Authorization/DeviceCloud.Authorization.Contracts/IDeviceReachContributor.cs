namespace DeviceCloud.Authorization.Contracts;

/// <summary>
/// Extension point (authorization.md 3.3): extra subtree roots that a Device reaches besides its own DeviceRoots. The evaluator unions the roots of
/// every contributor with <c>ListDeviceRootIdsAsync</c>. No implementation in E3 or E4 (the destinations of the Jobs are DeviceRoots of the Device).
/// </summary>
public interface IDeviceReachContributor
{
    Task<IReadOnlyCollection<Guid>> GetReachRootsAsync(Guid deviceId, CancellationToken ct);
}
