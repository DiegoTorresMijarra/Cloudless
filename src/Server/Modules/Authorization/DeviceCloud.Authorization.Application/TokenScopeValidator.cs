using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Authorization.Application;

/// <summary>
/// <see cref="ITokenScopeValidator"/> (authorization.md 7.8, issue 0088). Each Node must exist and be active (otherwise
/// <c>InvalidScope</c>) and the issuer must hold <c>token.issue</c> on it (otherwise <c>Denied</c>). The Nodes are checked in order and the
/// first offender is reported. The requested actions are not part of the check: the intersection is applied on each use.
/// </summary>
public sealed class TokenScopeValidator(IStorageQueries storage, IAuthorizationService authorization) : ITokenScopeValidator
{
    public async Task<TokenScopeValidation> ValidateAsync(CurrentPrincipal issuer, IReadOnlyCollection<Guid> scopeNodeIds, CancellationToken ct)
    {
        foreach (var nodeId in scopeNodeIds)
        {
            var location = await storage.GetNodeLocationAsync(nodeId, ct);
            if (location is not { State: StorageNodeState.Active })
                return new TokenScopeValidation.InvalidScope(nodeId);

            var decision = await authorization.AuthorizeAsync(issuer, NodeActions.TokenIssue, nodeId, ct);
            if (decision is AuthorizationDecision.Denied)
                return new TokenScopeValidation.Denied(nodeId);
        }

        return new TokenScopeValidation.Valid();
    }
}
