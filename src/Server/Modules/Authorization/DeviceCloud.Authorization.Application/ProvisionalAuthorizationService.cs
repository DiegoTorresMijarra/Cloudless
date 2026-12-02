using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Authorization.Application;

/// <summary>
/// Provisional policy of E2 behind the definitive <see cref="IAuthorizationService"/> (storage.md 5.1, Q37). Rules, in order: sensitive
/// actions, Token, Device, then as the user: superadmin, owner of the Space, admin over their own Space or a <c>user</c>'s, otherwise denied.
/// It reads only the public facades <see cref="IStorageQueries"/> and <see cref="IIdentityQueries"/>. E3 (issue 0077) replaces it with the ACL.
/// </summary>
/// <remarks>
/// Accepted risk until E3 (Q37): an <c>admin</c> reads and administers the Spaces of any <c>user</c> and that access is not audited.
/// </remarks>
public sealed class ProvisionalAuthorizationService(IStorageQueries storage, IIdentityQueries identity) : IAuthorizationService
{
    public async Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!NodeActions.All.Contains(action))
            throw new ArgumentException($"'{action}' is not an action of the catalogue (ADR-0007).", nameof(action));

        var location = await storage.GetNodeLocationAsync(nodeId, ct);
        if (location is null)
            return new AuthorizationDecision.Denied(DenialReason.NodeNotFound);

        var isDevice = principal.Type == PrincipalType.Device || principal.SessionKind == SessionKind.Device;
        var isToken = principal.Type == PrincipalType.Token;
        var isOAuthClient = principal.SessionKind == SessionKind.OAuthClient;

        // Q26 and Q49: a Token, an OAuth client and a Device never share, administer or issue Tokens, not even in their DeviceRoot.
        if (NodeActions.IsSensitive(action) && (isToken || isOAuthClient || isDevice))
            return new AuthorizationDecision.Denied(DenialReason.SensitiveActionNotAllowed);

        if (isToken && !await IsInTokenScopeAsync(principal.Scope, action, nodeId, ct))
            return new AuthorizationDecision.Denied(DenialReason.OutOfTokenScope);

        if (isDevice)
        {
            var roots = await storage.ListDeviceRootIdsAsync(principal.PrincipalId, ct);
            if (roots.Count == 0 || !await storage.IsInSubtreeAsync(nodeId, roots, ct))
                return new AuthorizationDecision.Denied(DenialReason.OutOfDeviceReach);
        }

        // From here on the principal is evaluated as its user (intersection, ADR-0007).
        if (principal.Role == GlobalRole.Superadmin)
            return new AuthorizationDecision.Allowed(AuditAsSuperadmin: location.OwnerUserId != principal.UserId);

        if (location.OwnerUserId == principal.UserId)
            return new AuthorizationDecision.Allowed(false);

        if (principal.Role == GlobalRole.Admin
            && await identity.GetUserSummaryAsync(location.OwnerUserId, ct) is { Role: GlobalRole.User })
            return new AuthorizationDecision.Allowed(false); // rule 6: not audited, accepted risk until E3

        return new AuthorizationDecision.Denied(DenialReason.NotPermitted);
    }

    private async Task<bool> IsInTokenScopeAsync(TokenScope? scope, string action, Guid nodeId, CancellationToken ct) =>
        scope is { ScopeNodeIds.Count: > 0 } && scope.ScopeActions.Contains(action)
        && await storage.IsInSubtreeAsync(nodeId, scope.ScopeNodeIds.ToArray(), ct);
}
