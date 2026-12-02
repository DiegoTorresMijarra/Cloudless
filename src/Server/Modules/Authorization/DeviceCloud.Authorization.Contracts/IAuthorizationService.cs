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

    /// <summary>Provisional policy of E2 (storage.md 5.1, rule 7): nobody granted the action. E3 replaces it with the ACL reasons.</summary>
    NotPermitted,
}

public abstract record AuthorizationDecision
{
    /// <param name="AuditAsSuperadmin">True for a superadmin in a Space that is not theirs: the caller audits <c>storage.superadmin.access</c>.</param>
    public sealed record Allowed(bool AuditAsSuperadmin) : AuthorizationDecision;

    public sealed record Denied(DenialReason Reason) : AuthorizationDecision;
}

/// <summary>
/// Definitive port (ADR-0007, Q37). Decides whether the principal may exercise <paramref name="action"/> on a Node. A denial is a result,
/// never an exception: the caller answers <c>403 node_action_denied</c> and audits <c>storage.access.denied</c>.
/// </summary>
public interface IAuthorizationService
{
    Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct);
}
