using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Authorization.Contracts;

/// <summary>Result of <see cref="ITokenScopeValidator.ValidateAsync"/> (authorization.md 3.3, 7.8). A failure carries the id of the first offending Node.</summary>
public abstract record TokenScopeValidation
{
    /// <summary>Every Node exists, is active and the issuer holds <c>token.issue</c> on it.</summary>
    public sealed record Valid : TokenScopeValidation;

    /// <summary>The Node does not exist or is in the trash: the caller answers <c>400 invalid_scope</c>.</summary>
    public sealed record InvalidScope(Guid NodeId) : TokenScopeValidation;

    /// <summary>The issuer lacks <c>token.issue</c> on the Node: the caller answers <c>403 node_action_denied</c>.</summary>
    public sealed record Denied(Guid NodeId) : TokenScopeValidation;
}

/// <summary>
/// Validates the Nodes of a Token at its issuance (Q24, issue 0088). Called by <c>IssueToken</c> of Identity. The actions of the Token are
/// not compared with the issuer's: the intersection is applied on each use (authorization.md 5.1).
/// </summary>
public interface ITokenScopeValidator
{
    Task<TokenScopeValidation> ValidateAsync(CurrentPrincipal issuer, IReadOnlyCollection<Guid> scopeNodeIds, CancellationToken ct);
}
