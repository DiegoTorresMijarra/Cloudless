using DeviceCloud.Storage.Application.Ports;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>
/// Canary of issue 0068 (N4 of storage.md 6.14): every lock primitive of <see cref="INodeRepository"/> must be classified, so that a new one cannot start a write
/// on a Space that is being deleted without somebody deciding whether it needs the gate. The behaviour of each gated primitive is tested on PostgreSQL
/// (<c>SpaceDeletionPersistenceTests</c>).
/// </summary>
public class NodeLockGateCanaryTests
{
    /// <summary>They check the state of the Space under <c>FOR SHARE</c> and throw <c>space_deleting</c>.</summary>
    private static readonly string[] Gated = [nameof(INodeRepository.LockTreeAsync), nameof(INodeRepository.LockParentForInsertAsync),
        nameof(INodeRepository.LockForUpdateAsync), nameof(INodeRepository.LockNodesInOrderAsync)];

    /// <summary>Always called after <c>LockTreeAsync</c> in the same transaction, which already did the check.</summary>
    private static readonly string[] CoveredByTheTreeLock = [nameof(INodeRepository.LockSubtreeForUpdateAsync)];

    [Fact]
    public void Every_Lock_primitive_of_the_node_repository_is_classified_for_the_Space_gate()
    {
        var locks = typeof(INodeRepository).GetMethods().Select(m => m.Name).Where(n => n.StartsWith("Lock", StringComparison.Ordinal)).Distinct().Order().ToList();

        var unclassified = locks.Except(Gated).Except(CoveredByTheTreeLock).ToList();

        Assert.True(unclassified.Count == 0,
            $"New lock primitive(s) {string.Join(", ", unclassified)}: gate them with GateSpacesAsync (N4) and add a case to SpaceDeletionPersistenceTests, or document why the tree lock covers them.");
        Assert.Empty(Gated.Concat(CoveredByTheTreeLock).Except(locks)); // a renamed or removed primitive must leave this list too
    }
}
