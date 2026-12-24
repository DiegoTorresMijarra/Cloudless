using DeviceCloud.Authorization.Domain;

namespace DeviceCloud.Authorization.Application.Acl;

/// <summary>Error codes of the ACL use cases (authorization.md 10.1). The HTTP adapter maps each one.</summary>
public static class AclErrors
{
    public const string NodeActionDenied = "node_action_denied";
    public const string SessionKindNotAllowed = "session_kind_not_allowed";
    public const string ShareExceedsOwnPermissions = "share_exceeds_own_permissions";
    public const string AceAffectsSelf = "ace_affects_self";
    public const string InvalidPrincipalType = "invalid_principal_type";
    public const string PrincipalNotFound = "principal_not_found";
    public const string AclVersionMismatch = "acl_version_mismatch";
    public const string PrincipalNotActive = "principal_not_active";
    public const string NodeNotFound = "node_not_found";
    public const string NodeInTrash = "node_in_trash";
    public const string SpaceDeleting = "space_deleting";
    public const string InvalidAction = AuthorizationErrorCodes.InvalidAction;
    public const string EmptyAce = AuthorizationErrorCodes.EmptyAce;
    public const string ConflictingFlags = AuthorizationErrorCodes.ConflictingFlags;
    public const string AceNotFound = AuthorizationErrorCodes.AceNotFound;
    public const string AclTooLarge = AuthorizationErrorCodes.AclTooLarge;
    public const string NotAFolder = AuthorizationErrorCodes.NotAFolder;
    public const string InheritanceNotApplicable = AuthorizationErrorCodes.InheritanceNotApplicable;
}

/// <summary>Outcome of an ACL use case: a value or an error code (with the <see cref="ExcessActions"/> of <c>share_exceeds_own_permissions</c>).</summary>
public sealed record AclResult<T>(T? Value, string? Error, IReadOnlyList<string>? ExcessActions = null)
{
    public bool Succeeded => Error is null;
    public static AclResult<T> Ok(T value) => new(value, null);
    public static AclResult<T> Fail(string error, IReadOnlyList<string>? excess = null) => new(default, error, excess);
}

public sealed record AclTemplateView(string Name, IReadOnlyList<string> Actions);

public sealed record AclEntryView(string PrincipalType, Guid PrincipalId, string? PrincipalName, IReadOnlyList<string> Allow, IReadOnlyList<string> Deny);

/// <summary>An ancestor ACL. <c>NodeId</c> and <c>Name</c> are null when the actor cannot read that ancestor (authorization.md 7.7).</summary>
public sealed record InheritedAclView(Guid? NodeId, string? Name, IReadOnlyList<AclEntryView> Entries);

public sealed record NodeAclView(
    Guid NodeId, long Version, bool InheritanceCut, IReadOnlyList<AclEntryView> Entries, IReadOnlyList<InheritedAclView> Inherited, Guid? InheritanceStopsAt);

/// <summary><c>Created</c> is true when the ACE did not exist (HTTP 201).</summary>
public sealed record AceChangeView(long Version, bool Created);

/// <summary>The principal an explanation is about (authorization.md 7.7).</summary>
public sealed record ExplainedPrincipalView(string Type, Guid Id, string? Name);

/// <summary>One action of the catalogue: allowed or not and why (<c>reason</c> of authorization.md 7.7).</summary>
public sealed record ExplainedActionView(string Action, bool Allowed, string Reason);

/// <summary>
/// The explanation of the effective permissions of a principal on a Node. <c>InheritanceCut</c> tells that the search stopped at a mark even when
/// the actor cannot read that Node (<c>InheritanceCutAt</c> is then null, like <c>DecidingNodeId</c> for an unreadable deciding Node).
/// </summary>
public sealed record PermissionExplanationView(
    Guid NodeId, ExplainedPrincipalView Principal, string Basis, bool InheritanceCut, Guid? InheritanceCutAt, Guid? DecidingNodeId, string? DecidedBy,
    IReadOnlyList<AclEntryView> DecidingEntries, IReadOnlyList<ExplainedActionView> Actions);
