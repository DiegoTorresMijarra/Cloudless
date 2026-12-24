using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Protocol;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Restore;

/// <summary>
/// Issue 0184: the check every restore read starts with (backup.md 15.4). Only an active Device reads, and only what hangs from one of its
/// active DeviceRoots; it is decided before asking Storage, so no permission of the Device principal can widen it.
/// </summary>
public sealed class RestoreAccess(JobSupport support, IStorageQueries storage)
{
    /// <summary>The active DeviceRoots of the calling Device, or the code of the refusal.</summary>
    public async Task<(IReadOnlyList<Guid>? Roots, string? Code)> RootsAsync(CurrentPrincipal principal, string operation, string? sourceAddress,
        CancellationToken ct)
    {
        if (principal.Type != PrincipalType.Device) return (null, CheckDeviceSession.DeviceSessionRequiredCode);
        var (_, code) = await support.LoadOwnDeviceAsync(principal, principal.PrincipalId, requireActive: true, operation, sourceAddress, ct);
        if (code is not null) return (null, code);
        return (await storage.ListDeviceRootIdsAsync(principal.PrincipalId, ct), null);
    }

    /// <summary>Whether the Device still reads the Node; asking audits nothing.</summary>
    public async Task<bool> CanReadAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct) =>
        await support.AuthorizeAsync(principal, NodeActions.Read, nodeId, ct) is AuthorizationDecision.Allowed;

    /// <summary>
    /// Audits what the Device may not see and answers <c>node_not_found</c>, the same as for what does not exist. The entry names the Node
    /// only if it exists: the identifier comes from the client and is part of the aggregation key (authorization.md 8.3).
    /// </summary>
    public async Task<string> NotFoundAsync(CurrentPrincipal principal, string operation, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var known = await storage.GetNodeLocationAsync(nodeId, ct) is null ? (Guid?)null : nodeId;
        await support.DeniedAsync(principal, operation, JobErrorCodes.NodeNotFound, known, principal.PrincipalId, sourceAddress, ct);
        return JobErrorCodes.NodeNotFound;
    }
}
