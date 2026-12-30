namespace DeviceCloud.Authorization.Domain;

/// <summary>Who asks: a user (through a Session) or a Token. The Token has no Session kind of its own; it is always evaluated as a non-Pwa principal.</summary>
public enum PrincipalKind { User = 0, Token = 1 }

/// <summary>The kind of Session of the principal (Identity), as the evaluator needs it.</summary>
public enum AccessSessionKind { Pwa = 0, Device = 1, OAuthClient = 2 }

/// <summary>A Node of the path from the evaluated Node to the root, with its «no inheritance» mark and its ACEs.</summary>
public sealed record PathNode(Guid NodeId, bool InheritanceCut, IReadOnlyList<Ace> Aces);

/// <summary>The facts the evaluator needs, already read (the evaluator does no I/O). authorization.md 5.1.</summary>
public sealed record EvaluationInput
{
    public PrincipalKind Principal { get; init; } = PrincipalKind.User;
    public AccessSessionKind Session { get; init; } = AccessSessionKind.Pwa;
    public Guid UserId { get; init; }
    public AccessRole Role { get; init; } = AccessRole.User;

    /// <summary>The single action to evaluate (ignored by <see cref="AccessEvaluator.EvaluateAll"/>).</summary>
    public NodeActions Action { get; init; }

    /// <summary>Token only: the actions of its scope.</summary>
    public NodeActions TokenScopeActions { get; init; }

    /// <summary>Token only: the Node is in the subtree of some <c>ScopeNodeIds</c>.</summary>
    public bool InTokenScope { get; init; }

    /// <summary>Device Session only: the Node is in the subtree of some DeviceRoot or Job destination.</summary>
    public bool InDeviceReach { get; init; }

    public Guid OwnerUserId { get; init; }

    /// <summary>An <c>AdminAssignment(U, Space, SpaceId)</c> exists.</summary>
    public bool AssignedToSpace { get; init; }

    /// <summary>An <c>AdminAssignment(U, User, OwnerUserId)</c> exists and the current owner has role <c>user</c> (Q53).</summary>
    public bool AssignedToOwner { get; init; }

    /// <summary>The groups of the user.</summary>
    public IReadOnlySet<Guid> GroupIds { get; init; } = new HashSet<Guid>();

    /// <summary>From the evaluated Node (depth 0) to the root, with the ACEs of any principal (the evaluator picks those of the user and their groups).</summary>
    public IReadOnlyList<PathNode> Path { get; init; } = [];
}

public enum AccessBasis { Owner, Superadmin, AdminAssignment, Acl }

public enum AccessDenialReason { SensitiveActionNotAllowed, OutOfTokenScope,

    /// <summary>Step 3.2 for an OAuthClient Session: the action or the Node is outside the grant (authorization.md 16.1).</summary>
    OutOfClientGrant, OutOfDeviceReach, NoAce, DeniedByAce, NotGrantedByAce }

public enum DecidedBy { None, Individual, Groups }

/// <summary>Why the evaluator decided as it did (reused by the explanation of 0086).</summary>
/// <param name="CutNodeId">The first Node of the path with the «no inheritance» mark (where the search stopped), if any.</param>
/// <param name="DecidingNodeId">The Node whose ACEs decided, if the ACL was reached and some Node had ACEs.</param>
/// <param name="DecidedBy">The individual ACE or the union of the groups.</param>
/// <param name="DecidingAces">The ACEs that decided.</param>
public sealed record EvaluationTrace(Guid? CutNodeId, Guid? DecidingNodeId, DecidedBy DecidedBy, IReadOnlyList<Ace> DecidingAces)
{
    public static EvaluationTrace Empty { get; } = new(null, null, DecidedBy.None, []);
}

public abstract record EvaluationResult(EvaluationTrace Trace)
{
    public sealed record Allowed(AccessBasis Basis, EvaluationTrace Trace) : EvaluationResult(Trace);

    public sealed record Denied(AccessDenialReason Reason, EvaluationTrace Trace) : EvaluationResult(Trace);
}

/// <summary>The pure implementation of the algorithm of authorization.md 5.1 (steps 3 to 8).</summary>
public static class AccessEvaluator
{
    public static EvaluationResult Evaluate(EvaluationInput input)
    {
        if (Filter(input) is { } filtered)
        {
            return filtered;
        }

        return Decide(input, FindDecider(input), input.Action);
    }

    /// <summary>The decision of each action of the catalogue for the same Node; the path is walked once.</summary>
    public static IReadOnlyDictionary<NodeActions, EvaluationResult> EvaluateAll(EvaluationInput input)
    {
        var decider = FindDecider(input);
        return NodeActionCatalog.Singles.ToDictionary(
            a => a,
            a => Filter(input with { Action = a }) ?? Decide(input, decider, a));
    }

    private static bool IsPwaUser(EvaluationInput i) => i.Principal == PrincipalKind.User && i.Session == AccessSessionKind.Pwa;

    /// <summary>Step 3: filters by kind of principal.</summary>
    private static EvaluationResult? Filter(EvaluationInput i)
    {
        var restricted = i.Principal == PrincipalKind.Token || i.Session != AccessSessionKind.Pwa;
        if (restricted && NodeActionCatalog.IsSensitive(i.Action))
        {
            return Denied(AccessDenialReason.SensitiveActionNotAllowed, EvaluationTrace.Empty);
        }

        // A Token and an OAuthClient Session are limited to their scope (the grant); without one, nothing is in it (fail closed).
        var scoped = i.Principal == PrincipalKind.Token || i.Session == AccessSessionKind.OAuthClient;
        if (scoped && ((i.TokenScopeActions & i.Action) == 0 || !i.InTokenScope))
        {
            var reason = i.Principal == PrincipalKind.Token ? AccessDenialReason.OutOfTokenScope : AccessDenialReason.OutOfClientGrant;
            return Denied(reason, EvaluationTrace.Empty);
        }

        if (i.Principal == PrincipalKind.User && i.Session == AccessSessionKind.Device && !i.InDeviceReach)
        {
            return Denied(AccessDenialReason.OutOfDeviceReach, EvaluationTrace.Empty);
        }

        return null;
    }

    private sealed record Decider(Guid? CutNodeId, Guid? NodeId, IReadOnlyList<Ace> Individual, IReadOnlyList<Ace> Groups);

    /// <summary>Step 7.1 and 7.2: truncate at the first mark (inclusive) and find the first Node with an ACE of the user or of their groups.</summary>
    private static Decider FindDecider(EvaluationInput i)
    {
        Guid? cut = null;
        foreach (var node in i.Path)
        {
            if (node.InheritanceCut)
            {
                cut ??= node.NodeId;
            }

            var individual = node.Aces.Where(a => a.Principal == AcePrincipal.User(i.UserId)).ToArray();
            var groups = node.Aces.Where(a => a.Principal.Type == AcePrincipalType.Group && i.GroupIds.Contains(a.Principal.Id)).ToArray();
            if (individual.Length > 0 || groups.Length > 0)
            {
                return new Decider(cut, node.NodeId, individual, groups);
            }

            if (node.InheritanceCut)
            {
                break;
            }
        }

        return new Decider(cut, null, [], []);
    }

    private static EvaluationResult Decide(EvaluationInput i, Decider decider, NodeActions action)
    {
        var trace = new EvaluationTrace(decider.CutNodeId, null, DecidedBy.None, []);
        var pwaUser = IsPwaUser(i);

        // Step 4: superadmin, only in a Pwa Session.
        if (pwaUser && i.Role == AccessRole.Superadmin)
        {
            return Allowed(i.UserId == i.OwnerUserId ? AccessBasis.Owner : AccessBasis.Superadmin, trace);
        }

        // Step 5: owner of the Space, immune to deny.
        if (i.UserId == i.OwnerUserId)
        {
            return Allowed(AccessBasis.Owner, trace);
        }

        // Step 6: assigned admin, only in a Pwa Session.
        if (pwaUser && i.Role == AccessRole.Admin && (i.AssignedToSpace || i.AssignedToOwner))
        {
            return Allowed(AccessBasis.AdminAssignment, trace);
        }

        // Step 7: ACL.
        if (decider.NodeId is null)
        {
            return Denied(AccessDenialReason.NoAce, trace);
        }

        if (decider.Individual.Count > 0)
        {
            var t = trace with { DecidingNodeId = decider.NodeId, DecidedBy = DecidedBy.Individual, DecidingAces = decider.Individual };
            var ace = decider.Individual[0];
            return ace.Denies(action) ? Denied(AccessDenialReason.DeniedByAce, t)
                : ace.Grants(action) ? Allowed(AccessBasis.Acl, t)
                : Denied(AccessDenialReason.NotGrantedByAce, t);
        }

        var tg = trace with { DecidingNodeId = decider.NodeId, DecidedBy = DecidedBy.Groups, DecidingAces = decider.Groups };
        return decider.Groups.Any(a => a.Denies(action)) ? Denied(AccessDenialReason.DeniedByAce, tg)
            : decider.Groups.Any(a => a.Grants(action)) ? Allowed(AccessBasis.Acl, tg)
            : Denied(AccessDenialReason.NotGrantedByAce, tg);
    }

    private static EvaluationResult Allowed(AccessBasis basis, EvaluationTrace trace) => new EvaluationResult.Allowed(basis, trace);

    private static EvaluationResult Denied(AccessDenialReason reason, EvaluationTrace trace) => new EvaluationResult.Denied(reason, trace);
}
