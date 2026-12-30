using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Domain;

/// <summary>
/// What a user granted to a third-party OAuth client (identity.md 15.1): the folders and actions its Sessions are limited to. One live grant
/// per (user, client); no expiry of its own.
/// </summary>
public sealed class ClientGrant
{
    public ClientGrantId Id { get; private set; }
    public UserId UserId { get; private set; }
    public string ClientId { get; private set; } = "";
    public TokenScope Scope { get; private set; } = null!;

    /// <summary>OAuth scopes the user consented to; asking for any other one needs a new consent.</summary>
    public IReadOnlyList<string> GrantedScopes { get; private set; } = [];
    public bool RequireOutOfBandApproval { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? LastUsedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public UserId? RevokedByUserId { get; private set; }
    /// <summary>Set once the revocation was audited and published; a retry only replays them while it is null.</summary>
    public DateTimeOffset? RevocationAuditedAt { get; private set; }
    public int Version { get; private set; }

    public bool IsRevoked => RevokedAt is not null;

    private ClientGrant() { }

    public static ClientGrant Create(ClientGrantId id, UserId userId, string clientId, IEnumerable<Guid> nodeIds, IEnumerable<string> actions,
        IEnumerable<string> grantedScopes, bool requireOutOfBandApproval, int maxNodes, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrEmpty(clientId);
        return new ClientGrant
        {
            Id = id, UserId = userId, ClientId = clientId, Scope = ScopeOf(nodeIds, actions, maxNodes),
            GrantedScopes = [.. grantedScopes.Distinct(StringComparer.Ordinal)], RequireOutOfBandApproval = requireOutOfBandApproval,
            CreatedAt = now, UpdatedAt = now, Version = 1,
        };
    }

    /// <summary>Consenting again: the folders and actions are replaced, the OAuth scopes accumulate.</summary>
    public void Update(IEnumerable<Guid> nodeIds, IEnumerable<string> actions, IEnumerable<string> grantedScopes, bool requireOutOfBandApproval,
        int maxNodes, DateTimeOffset now)
    {
        if (IsRevoked) throw new InvalidOperationException("A revoked grant cannot change.");
        Scope = ScopeOf(nodeIds, actions, maxNodes);
        GrantedScopes = [.. GrantedScopes.Union(grantedScopes, StringComparer.Ordinal)];
        RequireOutOfBandApproval = requireOutOfBandApproval;
        UpdatedAt = now;
        Version++;
    }

    public bool Covers(IEnumerable<string> scopes) => !scopes.Except(GrantedScopes, StringComparer.Ordinal).Any();

    private static TokenScope ScopeOf(IEnumerable<Guid> nodeIds, IEnumerable<string> actions, int maxNodes)
    {
        var nodes = nodeIds.Distinct().ToArray();
        var names = actions.Distinct(StringComparer.Ordinal).ToArray();
        if (nodes.Length == 0 || names.Length == 0) throw new IdentityDomainException(DomainErrorCodes.GrantScopeRequired);
        if (nodes.Length > maxNodes) throw new IdentityDomainException(DomainErrorCodes.InvalidScope);
        return TokenScope.Create(nodes, names);
    }
}
