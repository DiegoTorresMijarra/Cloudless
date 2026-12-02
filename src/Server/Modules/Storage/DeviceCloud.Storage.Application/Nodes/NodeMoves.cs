using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>Body of <c>PATCH /api/nodes/{id}</c>: a new name, a new parent, or both. <see cref="Confirm"/> accepts a stricter versioning policy at the destination.</summary>
public sealed record UpdateNodeCommand(string? Name, Guid? ParentId, bool Confirm = false);

public sealed class NodeMoves(
    INodeRepository nodes,
    ISpaceRepository spaces,
    IFileVersionRepository versions,
    INodeVersioningOverrideRepository overrides,
    IStorageUnitOfWork unitOfWork,
    IStorageSettings settings,
    NodeAccessGuard guard,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    public Task UpdateAsync(CurrentPrincipal principal, Guid nodeId, UpdateNodeCommand command, string? sourceAddress, CancellationToken ct)
    {
        _ = (nodes, spaces, versions, overrides, unitOfWork, settings, guard, audit, events, time); // skeleton for the red run
        return Task.CompletedTask;
    }
}
