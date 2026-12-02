using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Storage.Contracts;

/// <summary>Outcome of <see cref="IDeviceRootProvisioning.EnsureDeviceRootAsync"/> (storage.md 3.3). Busy: the retries of the unit of work ran out; try later.</summary>
public abstract record DeviceRootResult
{
    /// <summary>The <c>DeviceRoot</c> of the Device in the Space of the destination (created now or already there, wherever it is in the Space).</summary>
    public sealed record Ok(Guid DeviceRootNodeId) : DeviceRootResult;

    /// <summary>The Device is not the principal's, or the principal lacks <c>backup.manage</c> on the destination.</summary>
    public sealed record Denied : DeviceRootResult;

    public sealed record Busy : DeviceRootResult;

    /// <summary><see cref="Code"/> is the stable error code: <c>device_not_found</c>, <c>node_not_found</c>, <c>parent_not_folder</c>, <c>device_root_nesting</c>, <c>device_root_in_trash</c>, <c>node_in_trash</c>...</summary>
    public sealed record Invalid(string Code) : DeviceRootResult;
}

/// <summary>Facade of Storage for Backup (storage.md 3.3, 6.3): the <c>DeviceRoot</c> of a Device under the destination of a Job.</summary>
public interface IDeviceRootProvisioning
{
    /// <summary>
    /// Creates (or returns) the <c>DeviceRoot</c> of the Device in the Space of <paramref name="parentNodeId"/>, under that parent. Idempotent per
    /// (Space, Device). Needs <c>backup.manage</c> on the parent and that the Device belongs to the user of the principal.
    /// </summary>
    Task<DeviceRootResult> EnsureDeviceRootAsync(CurrentPrincipal principal, Guid deviceId, Guid parentNodeId, CancellationToken ct);
}
