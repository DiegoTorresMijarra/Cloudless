using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Authorization.Contracts;

/// <summary>The closed catalogue of actions of ADR-0007. Use these constants, never literals.</summary>
public static class NodeActions
{
    public const string Read = "read";
    public const string Write = "write";
    public const string Delete = "delete";
    public const string Restore = "restore";
    public const string Move = "move";
    public const string History = "history";
    public const string Share = "share";
    public const string Admin = "admin";
    public const string BackupManage = "backup.manage";
    public const string TokenIssue = "token.issue";

    public static IReadOnlyList<string> All { get; } =
        [Read, Write, Delete, Restore, Move, History, Share, Admin, BackupManage, TokenIssue];

    /// <summary>Never exercised by a Token, an OAuth client Session or a Device Session (Q26, Q49).</summary>
    public static bool IsSensitive(string action) => action is Share or Admin or TokenIssue;
}

/// <summary>Why a decision is <see cref="AuthorizationDecision.Denied"/>. E3 adds values to this enum (authorization.md 3.2).</summary>
public enum DenialReason
{
    NodeNotFound,
    SensitiveActionNotAllowed,
    OutOfTokenScope,
    OutOfDeviceReach,

    /// <summary>Provisional policy of E2 (storage.md 5.1, rule 7). The ACL service of E3 no longer returns it (it answers the three reasons below); kept so that E2 callers still compile.</summary>
    NotPermitted,

    /// <summary>No ACE of the user or of their groups on the path (authorization.md 5.1, step 7).</summary>
    NoAce,

    /// <summary>The deciding ACE denies the action.</summary>
    DeniedByAce,

    /// <summary>The deciding ACE exists but does not grant the action.</summary>
    NotGrantedByAce,

    /// <summary>An OAuthClient Session acting outside its grant (authorization.md 16.1).</summary>
    OutOfClientGrant,
}

/// <summary>What justified an <see cref="AuthorizationDecision.Allowed"/> (authorization.md 3.2).</summary>
public enum DecisionBasis { Owner, Superadmin, AdminAssignment, Acl }

public abstract record AuthorizationDecision
{
    /// <param name="AuditAsSuperadmin">True for a superadmin in a Space that is not theirs: the caller audits <c>storage.superadmin.access</c>.</param>
    public sealed record Allowed(bool AuditAsSuperadmin) : AuthorizationDecision
    {
        /// <summary>Why it is allowed. <see cref="AuditAsSuperadmin"/> is true only with <see cref="DecisionBasis.Superadmin"/>.</summary>
        public DecisionBasis Basis { get; init; } = DecisionBasis.Acl;
    }

    public sealed record Denied(DenialReason Reason) : AuthorizationDecision;
}

/// <summary>
/// Definitive port (ADR-0007, Q37). Decides whether the principal may exercise <paramref name="action"/> on a Node. A denial is a result,
/// never an exception: the caller audits <c>storage.access.denied</c> and answers <c>403 node_action_denied</c> only if the principal can read the
/// Node; otherwise <c>404 node_not_found</c>, so that the Node is not disclosed (storage.md 12.2).
/// </summary>
public interface IAuthorizationService
{
    Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct);
}

/// <summary>
/// Read-only queries of Authorization that are not a yes/no decision (authorization.md 3.2). Implemented by the same class as
/// <see cref="IAuthorizationService"/>, which does not change.
/// </summary>
public interface IAuthorizationQueries
{
    /// <summary>
    /// The actions of the catalogue the principal can perform on the Node, with the filters of a Token and of a Device. Empty when the Node does not
    /// exist or the principal has no access; it is the same decision as <c>AuthorizeAsync</c> action by action.
    /// </summary>
    Task<IReadOnlySet<string>> GetEffectiveActionsAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct);

    /// <summary>
    /// The decision of <c>AuthorizeAsync</c> for every Node of <paramref name="nodeIds"/> (duplicates collapse), with a constant number of SQL
    /// queries instead of one evaluation per Node (authorization.md 3.2, Q56). A Node that does not exist is <c>Denied(NodeNotFound)</c>.
    /// An unknown action throws <see cref="ArgumentException"/> like <c>AuthorizeAsync</c>.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, AuthorizationDecision>> AuthorizeManyAsync(
        CurrentPrincipal principal, string action, IReadOnlyCollection<Guid> nodeIds, CancellationToken ct);

    /// <summary>
    /// The users who would read the Node once it is under <paramref name="destParentId"/> and do not read it where it is (authorization.md 16.5,
    /// U5). The owner, the assigned admins, the superadmins and inactive users never count. No side effects. At most
    /// <paramref name="maxCandidates"/> candidates are evaluated; with more, <see cref="NewReadersResult.Truncated"/> is set.
    /// </summary>
    Task<NewReadersResult> GetNewReadersAsync(Guid nodeId, Guid destParentId, int maxCandidates, CancellationToken ct);
}

public sealed record NewReader(Guid UserId, string UserName, string DisplayName);

public sealed record NewReadersResult(IReadOnlyList<NewReader> NewReaders, bool Truncated);
