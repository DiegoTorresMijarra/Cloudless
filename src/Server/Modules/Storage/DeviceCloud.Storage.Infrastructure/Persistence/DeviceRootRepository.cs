using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary><see cref="IDeviceRootRepository"/> over PostgreSQL: plain reads, no tracking, no locks.</summary>
internal sealed class DeviceRootRepository(StorageDbContext db) : IDeviceRootRepository
{
    public async Task<Node?> FindAnyAsync(SpaceId space, DeviceId device, CancellationToken ct)
    {
        var rows = await db.Nodes.AsNoTracking()
            .Where(n => n.SpaceId == space.Value && n.DeviceId == device.Value && n.Kind == NodeKind.DeviceRoot)
            .ToListAsync(ct);
        return (rows.FirstOrDefault(n => n.State == NodeState.Active) ?? rows.FirstOrDefault())?.ToDomain();
    }

    public async Task<IReadOnlySet<Guid>> ListDevicesWithDeviceRootAsync(IReadOnlyCollection<Guid> deviceIds, CancellationToken ct)
    {
        var ids = deviceIds.ToList();
        var found = await db.Nodes.AsNoTracking()
            .Where(n => n.Kind == NodeKind.DeviceRoot && n.DeviceId != null && ids.Contains(n.DeviceId.Value))
            .Select(n => n.DeviceId!.Value).Distinct().ToListAsync(ct);
        return found.ToHashSet();
    }
}
