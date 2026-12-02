using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>
/// <see cref="IStorageIngestion"/> (storage.md 3.3). <c>EnsureFolderPathAsync</c> resolves the path one segment at a time, each in its own short
/// transaction that holds a single node lock (<c>FOR SHARE</c> on the parent), so it can never cross with a subtree operation that locks by
/// <c>Id</c> (storage.md 6.14, N2). A folder created before a later segment fails stays: the call is idempotent and the retry continues.
/// </summary>
public sealed class StorageIngestion(INodeRepository nodes, NodeUseCases useCases, NodeAccessGuard guard) : IStorageIngestion
{
    public async Task<FolderResult> EnsureFolderPathAsync(CurrentPrincipal principal, Guid baseNodeId, string relativePath, CancellationToken ct)
    {
        try
        {
            var names = new List<NodeName>();
            foreach (var segment in (relativePath ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!NodeName.TryCreate(segment, out var name))
                    return new FolderResult.Invalid(StorageErrorCodes.InvalidName);
                names.Add(name);
            }

            var current = await nodes.GetAsync(new NodeId(baseNodeId), ct);
            if (current is null)
                return new FolderResult.Invalid(NodeErrorCodes.NodeNotFound);
            if (current.Kind == NodeKind.File)
                return new FolderResult.Invalid(StorageErrorCodes.ParentNotFolder);
            if (current.State != NodeState.Active)
                return new FolderResult.NodeInTrash();
            // Writing on the base is needed only if something is created; each created segment is authorized on its own parent (below).
            foreach (var name in names)
            {
                var child = await FindOrCreateAsync(principal, current.Id, name, ct);
                if (child.Kind == NodeKind.File)
                    return new FolderResult.NameConflict();
                current = child;
            }
            return new FolderResult.Ok(current.Id.Value);
        }
        catch (DeniedException)
        {
            return new FolderResult.Denied();
        }
        catch (StorageBusyException)
        {
            return new FolderResult.Busy();
        }
        catch (StorageDomainException e) when (e.Code == StorageErrorCodes.NodeInTrash)
        {
            return new FolderResult.NodeInTrash();
        }
        catch (StorageDomainException e)
        {
            return new FolderResult.Invalid(e.Code);
        }
        catch (NodeException e)
        {
            return new FolderResult.Invalid(e.Code);
        }
    }

    private sealed class DeniedException : Exception;

    private async Task<Node> FindOrCreateAsync(CurrentPrincipal principal, NodeId parentId, NodeName name, CancellationToken ct)
    {
        if (await nodes.FindActiveChildAsync(parentId, name.NormalizedName, ct) is { } existing)
            return existing;
        // Write on the parent of every folder we create (an E3 deny on an intermediate folder must hold); existing segments need nothing.
        if (!(await guard.RequireAsync(principal, NodeActions.Write, parentId.Value, null, ct)).IsAllowed)
            throw new DeniedException();
        try
        {
            return await useCases.CreateChildFolderAsync(principal, parentId, name, null, ct);
        }
        catch (StorageDomainException e) when (e.Code == StorageErrorCodes.NameConflict)
        {
            // Another writer created the same segment between the lookup and the insert: use theirs.
            return await nodes.FindActiveChildAsync(parentId, name.NormalizedName, ct) ?? throw new StorageBusyException("The folder vanished while being created.", e);
        }
    }
}
