using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Authorization.Application;

/// <summary>
/// Who would gain <c>read</c> over a Node if it were moved (issue 0302, authorization.md 16.5). Every candidate is decided with
/// <see cref="AccessEvaluator"/> on the chain of the destination and on the current one; nothing is audited or changed.
/// </summary>
public sealed partial class AuthorizationService
{
    private const int UserPageSize = 500;

    public async Task<NewReadersResult> GetNewReadersAsync(Guid nodeId, Guid destParentId, int maxCandidates, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= settings.Current.AncestorRecheckAttempts; attempt++)
        {
            var source = await storage.GetAncestorIdsAsync(nodeId, ct);
            var destination = await storage.GetAncestorIdsAsync(destParentId, ct);
            if (source.Count == 0 || destination.Count == 0)
                return new NewReadersResult([], false);
            var result = await unitOfWork.ReadSnapshotAsync(
                token => ComputeNewReadersAsync(nodeId, source, destination, maxCandidates, token), ct);
            if (source.SequenceEqual(await storage.GetAncestorIdsAsync(nodeId, ct))
                && destination.SequenceEqual(await storage.GetAncestorIdsAsync(destParentId, ct)))
                return result;
        }
        throw new AuthorizationBusyException("The position of the Node keeps changing.");
    }

    private async Task<NewReadersResult> ComputeNewReadersAsync(Guid nodeId, IReadOnlyList<Guid> source, IReadOnlyList<Guid> destination,
        int maxCandidates, CancellationToken ct)
    {
        var location = await storage.GetNodeLocationAsync(nodeId, ct);
        if (location is null)
            return new NewReadersResult([], false);

        var aces = await acls.GetPathAcesAsync([.. source.Union(destination)], ct);
        var byNode = aces.Nodes.ToDictionary(n => n.NodeId);
        List<PathNode> Chain(IEnumerable<Guid> path) => [.. path.Select(id => byNode.GetValueOrDefault(id) ?? new PathNode(id, false, []))];
        var current = Chain(source);
        var moved = Chain(destination);
        // As it would be once moved: the Node's own ACEs and inheritance cut travel with it.
        List<PathNode> movedWithNode = [current[0], .. moved];

        var members = new Dictionary<Guid, IReadOnlyList<Guid>>();
        foreach (var group in aces.Nodes.SelectMany(n => n.Aces).Where(a => a.Principal.Type == AcePrincipalType.Group).Select(a => a.Principal.Id).Distinct())
            members[group] = [.. await groups.ListMembersAsync(group, ct)];
        var groupsOf = members.SelectMany(g => g.Value.Select(u => (User: u, Group: g.Key))).ToLookup(x => x.User, x => x.Group);

        // Candidates: somebody an ACE of the destination chain gives 'read' to, up to the first inheritance cut.
        var granted = new HashSet<Guid>();
        foreach (var node in movedWithNode.Skip(1))
        {
            foreach (var ace in node.Aces.Where(a => a.Grants(Domain.NodeActions.Read)))
                granted.UnionWith(ace.Principal.Type == AcePrincipalType.Group ? members[ace.Principal.Id] : [ace.Principal.Id]);
            if (node.InheritanceCut)
                break;
        }
        if (granted.Count == 0)
            return new NewReadersResult([], false);

        var users = new List<IdentityUserSummary>();
        // Identity caps the page size, so only an empty page ends the listing.
        while (true)
        {
            var page = await identity.ListUsersAsync(new IdentityUserFilter(Status: IdentityUserStatus.Active, Skip: users.Count, Take: UserPageSize), ct);
            if (page.Count == 0)
                break;
            users.AddRange(page);
        }

        var admins = new HashSet<Guid>(await assignments.ListAdminsOfAsync(AssignmentTarget.Space(location.SpaceId), ct));
        if (location.OwnerUserId is { } owner && users.FirstOrDefault(u => u.Id == owner)?.Role == GlobalRole.User)
            admins.UnionWith(await assignments.ListAdminsOfAsync(AssignmentTarget.User(owner), ct));

        var candidates = users
            .Where(u => granted.Contains(u.Id) && u.Id != location.OwnerUserId && u.Role != GlobalRole.Superadmin && !admins.Contains(u.Id))
            .OrderBy(u => u.UserName, StringComparer.Ordinal)
            .ToList();

        var newReaders = new List<NewReader>();
        foreach (var user in candidates.Take(maxCandidates))
        {
            var groupIds = groupsOf[user.Id].ToHashSet();
            bool Reads(List<PathNode> path) => AccessEvaluator.Evaluate(new EvaluationInput
            {
                Principal = PrincipalKind.User,
                Session = AccessSessionKind.Pwa,
                UserId = user.Id,
                Role = (AccessRole)(int)user.Role,
                Action = Domain.NodeActions.Read,
                OwnerUserId = location.OwnerUserId,
                GroupIds = groupIds,
                Path = [.. path
                    .Select(n => n with
                    {
                        Aces = [.. n.Aces.Where(a => a.Principal.Type == AcePrincipalType.Group ? groupIds.Contains(a.Principal.Id) : a.Principal.Id == user.Id)],
                    })
                    .Where(n => n.InheritanceCut || n.Aces.Count > 0)],
                AssignedToSpace = false,
                AssignedToOwner = false,
            }) is EvaluationResult.Allowed;

            if ((Reads(moved) || Reads(movedWithNode)) && !Reads(current))
                newReaders.Add(new NewReader(user.Id, user.UserName, user.DisplayName));
        }
        return new NewReadersResult(newReaders, candidates.Count > maxCandidates);
    }
}
