using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Authorization.Application.Assignments;

/// <summary>Writes on each NodeAcl the Space its Node is in now (issue 0144). Call it inside the unit of work.</summary>
internal static class AclSpaces
{
    public static async Task<int> CorrectAsync(INodeAclRepository acls, IEnumerable<KeyValuePair<Guid, NodeLocation>> locations, CancellationToken ct)
    {
        var changed = 0;
        foreach (var space in locations.GroupBy(l => l.Value.SpaceId, l => l.Key).OrderBy(g => g.Key))
            changed += await acls.SetSpaceAsync(space.Key, space.ToList(), ct);
        return changed;
    }
}
