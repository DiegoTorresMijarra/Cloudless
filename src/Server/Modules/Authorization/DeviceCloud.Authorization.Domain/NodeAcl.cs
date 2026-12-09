namespace DeviceCloud.Authorization.Domain;

/// <summary>The kinds of Node the domain needs to tell apart for the «no inheritance» mark.</summary>
public enum AclNodeKind { File = 0, Folder = 1, DeviceRoot = 2 }

/// <summary>
/// The ACL of one Node: at most one ACE per principal, an optional «no inheritance» mark and a <see cref="Version"/> (the ETag) that rises on every
/// successful change. It exists in storage while it has any ACE or the mark.
/// </summary>
public sealed class NodeAcl
{
    private readonly Dictionary<AcePrincipal, Ace> _aces = [];

    public NodeAcl(Guid nodeId, Guid spaceId)
    {
        NodeId = nodeId;
        SpaceId = spaceId;
    }

    public Guid NodeId { get; }
    public Guid SpaceId { get; }
    public bool InheritanceCut { get; private set; }
    public long Version { get; private set; }
    public IReadOnlyCollection<Ace> Aces => _aces.Values;
    public bool IsEmpty => _aces.Count == 0 && !InheritanceCut;

    /// <summary>Audit of the last change (who and when); the repository stores it in <c>NodeAcl</c> and in the <c>Ace</c> rows it creates or changes.</summary>
    public DateTimeOffset? UpdatedAt { get; private set; }

    public Guid? UpdatedByUserId { get; private set; }

    /// <summary>Records who made the change and when. A non-empty ACL must be stamped before it is saved.</summary>
    public void Stamp(Guid byUserId, DateTimeOffset at)
    {
        UpdatedByUserId = byUserId;
        UpdatedAt = at;
    }

    /// <summary>Rebuilds a stored ACL (used by the repository).</summary>
    public static NodeAcl Rehydrate(Guid nodeId, Guid spaceId, bool inheritanceCut, long version, IEnumerable<Ace> aces,
        DateTimeOffset? updatedAt = null, Guid? updatedByUserId = null)
    {
        var acl = new NodeAcl(nodeId, spaceId) { InheritanceCut = inheritanceCut, Version = version, UpdatedAt = updatedAt, UpdatedByUserId = updatedByUserId };
        foreach (var ace in aces) acl._aces[ace.Principal] = ace;
        return acl;
    }

    /// <summary>Sets the ACE of its principal, replacing the previous one. A new principal over <paramref name="maxAcesPerNode"/> raises <c>acl_too_large</c>.</summary>
    public void PutAce(Ace ace, int maxAcesPerNode)
    {
        if (!_aces.ContainsKey(ace.Principal) && _aces.Count >= maxAcesPerNode)
            throw new AuthorizationDomainException(AuthorizationErrorCodes.AclTooLarge);
        _aces[ace.Principal] = ace;
        Version++;
    }

    /// <summary>Removes the ACE of a principal; raises <c>ace_not_found</c> if it has none.</summary>
    public void RemoveAce(AcePrincipal principal)
    {
        if (!_aces.Remove(principal)) throw new AuthorizationDomainException(AuthorizationErrorCodes.AceNotFound);
        Version++;
    }

    /// <summary>Marks the Node «no inheritance». Only a Folder or DeviceRoot (<c>not_a_folder</c>) and never the root Node of a Space (<c>inheritance_not_applicable</c>).</summary>
    public void SetInheritanceCut(AclNodeKind kind, bool isSpaceRoot)
    {
        if (kind == AclNodeKind.File) throw new AuthorizationDomainException(AuthorizationErrorCodes.NotAFolder);
        if (isSpaceRoot) throw new AuthorizationDomainException(AuthorizationErrorCodes.InheritanceNotApplicable);
        InheritanceCut = true;
        Version++;
    }

    /// <summary>Removes the mark. Like every successful operation it raises <see cref="Version"/>, even if the mark was not set.</summary>
    public void ClearInheritanceCut()
    {
        InheritanceCut = false;
        Version++;
    }
}
