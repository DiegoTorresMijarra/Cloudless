using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Restore;

/// <summary>Issue 0184: the DeviceRoots the calling Device can restore from (those it still reads), by Space name.</summary>
public sealed class ListRestoreRoots(RestoreAccess access, IStorageQueries storage)
{
    private const string Operation = "backup.restore.roots";

    public async Task<JobOutcome<IReadOnlyList<RestoreRootView>>> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct)
    {
        var (roots, code) = await access.RootsAsync(principal, Operation, sourceAddress, ct);
        if (roots is null) return JobOutcome.Fail<IReadOnlyList<RestoreRootView>>(code!);

        // A root whose read was taken away is not listed: it would still tell the name of its Space (backup.md 15.4).
        var readable = new List<Guid>(roots.Count);
        foreach (var root in roots)
            if (await access.CanReadAsync(principal, root, ct))
                readable.Add(root);
        roots = readable;

        var locations = await storage.GetNodeLocationsManyAsync(roots, ct);
        var names = await storage.GetNodeNamesAsync(roots, ct);
        var spaces = new Dictionary<Guid, SpaceStorageSummary>();
        foreach (var owner in locations.Values.Select(l => l.OwnerUserId).Distinct())
            foreach (var space in (await storage.GetUserStorageSummaryAsync(owner, ct)).Spaces)
                spaces[space.Id] = space;

        var views = new List<RestoreRootView>();
        foreach (var root in roots)
        {
            // A root that stopped existing between the two reads is simply not listed.
            if (!locations.TryGetValue(root, out var location) || !spaces.TryGetValue(location.SpaceId, out var space)) continue;
            views.Add(new RestoreRootView(root, names.GetValueOrDefault(root, ""), space.Id, space.Name, space.Kind));
        }
        return JobOutcome.Ok<IReadOnlyList<RestoreRootView>>([.. views.OrderBy(v => v.SpaceName, StringComparer.Ordinal).ThenBy(v => v.NodeId)]);
    }
}
