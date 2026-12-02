using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Ports;

/// <summary>
/// Reads of <c>DeviceRoot</c> Nodes that <see cref="INodeRepository.FindDeviceRootAsync"/> does not give: it only sees active ones, and the
/// automatic <c>DeviceRoot</c> (storage.md 6.3) counts one in the trash as the Device's own. Reads only, no locks.
/// </summary>
public interface IDeviceRootRepository
{
    /// <summary>The <c>DeviceRoot</c> of the Device in the Space, active or in the trash (the active one if both exist). Null if none.</summary>
    Task<Node?> FindAnyAsync(SpaceId space, DeviceId device, CancellationToken ct);

    /// <summary>Which of these Devices have at least one <c>DeviceRoot</c>, active or in the trash, in any Space.</summary>
    Task<IReadOnlySet<Guid>> ListDevicesWithDeviceRootAsync(IReadOnlyCollection<Guid> deviceIds, CancellationToken ct);
}
