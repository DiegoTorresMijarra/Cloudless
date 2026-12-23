using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>
/// The tree lock of the Space of one or more Nodes (storage.md 6.4, 12.11, issue 0178). The <c>SpaceId</c> that says which lock to take is read
/// without locks, so a move between Spaces may have changed it by the time the lock is held: every use of <see cref="INodeRepository.LockTreeAsync"/>
/// that starts from a Node goes through here.
/// </summary>
internal static class TreeLockRevalidation
{
    /// <summary>
    /// Runs, inside an open unit of work and under a savepoint: the tree lock of the Spaces of <paramref name="ids"/> (ascending <c>SpaceId</c>),
    /// <paramref name="lockNodes"/>, the check that every Node is still in the Space it was read in, and <paramref name="act"/>. If one is not, the
    /// rollback to the savepoint releases the locks of the old Spaces and it starts again, up to <paramref name="attempts"/> times; then it is
    /// <see cref="StorageBusyException"/>. A Node that does not exist is not a change: <paramref name="act"/> decides what it means.
    /// </summary>
    public static async Task<T> ExecuteAsync<T>(INodeRepository nodes, IStorageUnitOfWork unitOfWork, int attempts, IReadOnlyList<NodeId> ids,
        Func<CancellationToken, Task> lockNodes, Func<CancellationToken, Task<T>> act, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            var seen = await ReadSpacesAsync(nodes, ids, ct);
            try
            {
                return await unitOfWork.WithSavepointAsync(async token =>
                {
                    // The text order of the ids is the order of uuid in PostgreSQL, the one of the Space rows.
                    foreach (var space in seen.Values.Distinct().OrderBy(s => s.Value.ToString("D"), StringComparer.Ordinal))
                        await nodes.LockTreeAsync(space, token);
                    await lockNodes(token);
                    if (Changed(seen, await ReadSpacesAsync(nodes, ids, token)))
                        throw new SpaceChangedException();
                    return await act(token);
                }, ct);
            }
            catch (SpaceChangedException)
            {
                // Next attempt.
            }
            catch (StorageDomainException e) when (e.Code == StorageErrorCodes.SpaceDeleting)
            {
                // The gate of the lock refused a Space the Node may have left already: only the Space it is in now counts.
                if (!Changed(seen, await ReadSpacesAsync(nodes, ids, ct)))
                    throw;
            }
        }
        throw new StorageBusyException($"The Space of the Node changed {attempts} time(s) while its tree lock was being taken.");
    }

    private static async Task<Dictionary<NodeId, SpaceId>> ReadSpacesAsync(INodeRepository nodes, IReadOnlyList<NodeId> ids, CancellationToken ct)
    {
        var spaces = new Dictionary<NodeId, SpaceId>(ids.Count);
        foreach (var id in ids)
            if (await nodes.GetAsync(id, ct) is { } node)
                spaces[id] = node.SpaceId;
        return spaces;
    }

    private static bool Changed(Dictionary<NodeId, SpaceId> before, Dictionary<NodeId, SpaceId> now) =>
        now.Any(n => before.TryGetValue(n.Key, out var space) && space != n.Value);

    private sealed class SpaceChangedException : Exception;
}
