using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>A folder where a scoped credential can start reading. <see cref="Path"/> never names what hangs above it.</summary>
public sealed record AccessibleRootView(Guid Id, string Kind, string Name, string SpaceName, string Path);

/// <summary>
/// The starting points of a Token or an OAuth client (storage.md 12, issue 0275): the Nodes of its scope that exist, are active and can be read,
/// without those that hang from another one of the list. Not a denied access, so nothing is audited for the ones left out.
/// </summary>
public sealed class ListAccessibleRoots(INodeRepository nodes, ISpaceRepository spaces, NodeAccessGuard guard)
{
    public async Task<IReadOnlyList<AccessibleRootView>> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        // Only scoped credentials have roots of their own; the PWA Session of a user starts at its Spaces.
        if (principal is { Type: PrincipalType.User, SessionKind: not SessionKind.OAuthClient })
            throw new NodeException(StorageAuthorizationErrorCodes.SessionKindNotAllowed);

        var readable = new Dictionary<NodeId, (Node Node, IReadOnlyList<NodeAncestor> Chain)>();
        foreach (var id in (principal.Scope?.ScopeNodeIds ?? []).Distinct())
        {
            var node = await nodes.GetAsync(new NodeId(id), ct);
            if (node is null || node.State != NodeState.Active || !await guard.CanReadAsync(principal, id, ct))
                continue;
            readable[node.Id] = (node, await nodes.GetAncestorsAsync(node.Id, ct));
        }

        var roots = new List<AccessibleRootView>(readable.Count);
        foreach (var (node, chain) in readable.Values)
        {
            if (chain.Any(a => a.Depth > 0 && readable.ContainsKey(a.Node.Id)))
                continue;
            var space = await spaces.GetAsync(node.SpaceId, ct);
            if (space is null)
                continue;
            var path = TrimmedPath.Of(chain.Count > 1 ? [null, node.Name.Value] : [node.Name.Value]);
            roots.Add(new AccessibleRootView(node.Id.Value, node.Kind.ToString().ToLowerInvariant(), node.Name.Value, space.Name.Value, path));
        }

        return roots.OrderBy(r => r.SpaceName, StringComparer.Ordinal).ThenBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Id).ToList();
    }
}
