using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using DomainPrincipalRef = DeviceCloud.Storage.Domain.PrincipalRef;
using DomainPrincipalType = DeviceCloud.Storage.Domain.PrincipalType;
using DomainUserId = DeviceCloud.Storage.Domain.UserId;

namespace DeviceCloud.Storage.Application.Authorization;

/// <summary>Outcome of <see cref="NodeAccessGuard"/>: allowed, or the error code of the <c>403</c> the adapter answers.</summary>
public sealed record NodeAccessResult(bool IsAllowed, string? ErrorCode)
{
    /// <summary>Why it is allowed; null when denied. A listing uses it to know whether the decision covers the whole Space.</summary>
    public DecisionBasis? Basis { get; init; }
}

/// <summary>
/// What every Storage use case does with a decision of <see cref="IAuthorizationService"/> (storage.md 5.1): a denial becomes
/// <c>node_action_denied</c> and the audit <c>storage.access.denied</c>; an access of a superadmin to a Space that is not theirs is audited as
/// <c>storage.superadmin.access</c>. The adapter answers <c>403</c> with <see cref="NodeAccessResult.ErrorCode"/>, or <c>404 node_not_found</c> when the principal cannot read the Node
/// (storage.md 12.2).
/// </summary>
public sealed class NodeAccessGuard(IAuthorizationService authorization, IAuditLog audit, TimeProvider time)
{
    public async Task<NodeAccessResult> RequireAsync(CurrentPrincipal principal, string action, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        switch (await authorization.AuthorizeAsync(principal, action, nodeId, ct))
        {
            case AuthorizationDecision.Allowed { AuditAsSuperadmin: true } allowed:
                await Record(principal, StorageAuditActions.SuperadminAccess, AuditOutcome.Succeeded, action, null, nodeId, sourceAddress, ct);
                return new NodeAccessResult(true, null) { Basis = allowed.Basis };
            case AuthorizationDecision.Allowed allowed:
                return new NodeAccessResult(true, null) { Basis = allowed.Basis };
            case AuthorizationDecision.Denied denied:
                await Record(principal, StorageAuditActions.AccessDenied, AuditOutcome.Denied, action, denied.Reason, nodeId, sourceAddress, ct);
                return new NodeAccessResult(false, StorageAuthorizationErrorCodes.NodeActionDenied);
            default:
                throw new InvalidOperationException("Unknown authorization decision.");
        }
    }

    /// <summary>
    /// Defense in depth of 0217 for the use cases that only the REST API calls: a Device is refused before any Node or Space is read. The
    /// facades that Backup and Ingest call with the Device principal must not use it.
    /// </summary>
    public async Task RefuseDeviceAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct)
    {
        if (await DeviceSessionRefusal.CheckAsync(audit, time, principal, sourceAddress, ct) is { } code)
            throw new Nodes.NodeException(code);
    }

    /// <summary>Whether the Node can be read, without auditing: it only chooses between <c>node_not_found</c> and a denial that has already been audited.</summary>
    public async Task<bool> CanReadAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct) =>
        await authorization.AuthorizeAsync(principal, NodeActions.Read, nodeId, ct) is AuthorizationDecision.Allowed;

    /// <summary>
    /// The superadmin and an assignment exist only in a PWA Session and cover the whole Space, ancestors included: evaluating them again would
    /// only audit accesses that did not happen. The owner does not count: a Token or a Device of the owner does not reach above its scope.
    /// </summary>
    public static bool CoversAncestors(DecisionBasis? basis) => basis is DecisionBasis.Superadmin or DecisionBasis.AdminAssignment;

    private Task Record(CurrentPrincipal principal, string auditAction, AuditOutcome outcome, string action, DenialReason? reason, Guid nodeId,
        string? sourceAddress, CancellationToken ct)
    {
        var details = new Dictionary<string, string> { ["action"] = action };
        if (reason is { } r)
            details["reason"] = r.ToString();
        return audit.RecordAsync(new AuditRecord(time.GetUtcNow(), ToAuditPrincipal(principal), auditAction, outcome, nodeId, null, details, sourceAddress), ct);
    }

    /// <summary>The principal as the domain records it (who trashed, who uploaded).</summary>
    internal static DomainPrincipalRef ToPrincipalRef(CurrentPrincipal p) =>
        new(Enum.Parse<DomainPrincipalType>(p.Type.ToString()), p.PrincipalId, new DomainUserId(p.UserId));

    internal static AuditPrincipal ToAuditPrincipal(CurrentPrincipal p) => p.Type switch
    {
        PrincipalType.Device => AuditPrincipal.Device(p.PrincipalId, p.UserId),
        PrincipalType.Token => AuditPrincipal.Token(p.PrincipalId, p.UserId),
        _ => AuditPrincipal.User(p.UserId),
    };

}
