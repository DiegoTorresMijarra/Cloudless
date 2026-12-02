using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Ports;

/// <summary>
/// Deletes the content of a Space that is being deleted (storage.md 6.12, issue 0068). Implemented by the same adapter as <see cref="INodeRepository"/>
/// (it reuses the deletion of Versions and overrides of the trash purge), but kept apart so that the use cases of the tree do not see it.
/// </summary>
public interface ISpaceContentPurger
{
    /// <summary>
    /// Deletes one batch of the Nodes of the Space, leaves first, **never its root Node**, with their Versions, overrides and closure rows. Needs an open
    /// transaction. The rows are locked <c>FOR UPDATE</c> in <c>Id</c> order and only those that still exist after the wait are deleted (N5 of 6.14: what a concurrent
    /// retention, purge or batch took is not counted twice). <see cref="PurgeResult.RootGone"/> is true when no Node below the root remains.
    /// </summary>
    Task<PurgeResult> PurgeSpaceBatchAsync(SpaceId space, NodeId rootNode, int batch, CancellationToken ct);
}
