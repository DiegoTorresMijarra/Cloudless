namespace DeviceCloud.Authorization.Domain;

public enum AcePrincipalType { User = 0, Group = 1 }

/// <summary>The principal of an ACE: a user or a flat group. Devices and Tokens have no ACEs of their own (Q51).</summary>
public readonly record struct AcePrincipal(AcePrincipalType Type, Guid Id)
{
    public static AcePrincipal User(Guid id) => new(AcePrincipalType.User, id);
    public static AcePrincipal Group(Guid id) => new(AcePrincipalType.Group, id);
}

/// <summary>An access control entry: explicit <c>Allow</c> and <c>Deny</c> masks for one principal on one Node.</summary>
public sealed record Ace
{
    private Ace(AcePrincipal principal, NodeActions allow, NodeActions deny)
    {
        Principal = principal;
        Allow = allow;
        Deny = deny;
    }

    public AcePrincipal Principal { get; }
    public NodeActions Allow { get; }
    public NodeActions Deny { get; }

    /// <summary>Raises <c>empty_ace</c> (no actions) or <c>conflicting_flags</c> (an action in both masks).</summary>
    public static Ace Create(AcePrincipal principal, NodeActions allow, NodeActions deny)
    {
        if ((allow & ~NodeActionCatalog.All) != 0 || (deny & ~NodeActionCatalog.All) != 0)
            throw new AuthorizationDomainException(AuthorizationErrorCodes.InvalidAction);
        if ((allow | deny) == NodeActions.None) throw new AuthorizationDomainException(AuthorizationErrorCodes.EmptyAce);
        if ((allow & deny) != NodeActions.None) throw new AuthorizationDomainException(AuthorizationErrorCodes.ConflictingFlags);
        return new Ace(principal, allow, deny);
    }

    /// <summary>True if the action is in <c>Allow</c>. No implications: <c>write</c> never grants <c>read</c>.</summary>
    public bool Grants(NodeActions action) => action != NodeActions.None && (Allow & action) == action;

    public bool Denies(NodeActions action) => (Deny & action) != NodeActions.None;
}
