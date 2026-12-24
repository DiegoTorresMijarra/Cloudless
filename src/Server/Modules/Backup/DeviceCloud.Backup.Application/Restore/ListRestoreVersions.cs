using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Restore;

/// <summary>Issue 0184: the Versions of a File that hangs from a DeviceRoot of the Device.</summary>
public sealed class ListRestoreVersions(RestoreAccess access, IStorageRestoreReads reads, IStorageQueries storage)
{
    private const string Operation = "backup.restore.versions";
    private const string NotAFile = "not_a_file";

    public async Task<JobOutcome<RestoreFileVersionsView>> ExecuteAsync(CurrentPrincipal principal, Guid nodeId, bool includeTrash,
        string? sourceAddress, CancellationToken ct)
    {
        var (roots, code) = await access.RootsAsync(principal, Operation, sourceAddress, ct);
        if (roots is null) return Fail(code!);

        if (roots.Count == 0 || !await storage.IsInSubtreeAsync(nodeId, roots, ct)) return await HiddenAsync(principal, nodeId, sourceAddress, ct);
        var location = await storage.GetNodeLocationAsync(nodeId, ct);
        if (location is null || (location.State == StorageNodeState.Trashed && !includeTrash))
            return await HiddenAsync(principal, nodeId, sourceAddress, ct);
        // What the Device cannot read says nothing, not even what kind of Node it is.
        if (location.Kind != StorageNodeKind.File)
            return await access.CanReadAsync(principal, nodeId, ct) ? Fail(NotAFile) : await HiddenAsync(principal, nodeId, sourceAddress, ct);

        if (await reads.ListVersionsAsync(principal, nodeId, includeTrash, ct) is not RestoreVersionsResult.Found found)
            return await HiddenAsync(principal, nodeId, sourceAddress, ct);

        // The path goes from the DeviceRoot down to the File, both ends as in the listing.
        var ancestors = await storage.GetAncestorIdsAsync(nodeId, ct);
        // Moved out of every DeviceRoot since the check above.
        if (!ancestors.Any(roots.Contains)) return await HiddenAsync(principal, nodeId, sourceAddress, ct);
        var below = ancestors.TakeWhile(id => !roots.Contains(id)).ToList();
        var names = await storage.GetNodeNamesAsync(below, ct);
        var path = string.Join('/', Enumerable.Reverse(below).Select(id => names.GetValueOrDefault(id, "")));
        return JobOutcome.Ok(new RestoreFileVersionsView(found.NodeId, path, found.Trashed, found.Versions));
    }

    private async Task<JobOutcome<RestoreFileVersionsView>> HiddenAsync(CurrentPrincipal principal, Guid nodeId, string? sourceAddress, CancellationToken ct) =>
        Fail(await access.NotFoundAsync(principal, Operation, nodeId, sourceAddress, ct));

    private static JobOutcome<RestoreFileVersionsView> Fail(string code) => JobOutcome.Fail<RestoreFileVersionsView>(code);
}
