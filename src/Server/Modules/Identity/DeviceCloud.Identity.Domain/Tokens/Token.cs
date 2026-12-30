using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Domain;

/// <summary>
/// What a Token may reach: Nodes (ids are only checked for being well formed; existence is Authorization's, E3) and
/// catalog actions, never the sensitive ones (<c>share</c>, <c>admin</c>, <c>token.issue</c>).
/// </summary>
public sealed record TokenScope
{
    public IReadOnlyList<Guid> ScopeNodeIds { get; } = [];
    public IReadOnlyList<ScopeAction> ScopeActions { get; } = [];

    private TokenScope() { } // for the persistence mapping; real instances come from Create

    private TokenScope(IReadOnlyList<Guid> nodeIds, IReadOnlyList<ScopeAction> actions)
    {
        ScopeNodeIds = nodeIds;
        ScopeActions = actions;
    }

    /// <summary>
    /// Empty or unknown actions and empty (zero) node ids fail with <c>invalid_scope</c>; a sensitive action, with
    /// <c>forbidden_scope_action</c>. Duplicates are removed.
    /// </summary>
    public static TokenScope Create(IEnumerable<Guid> nodeIds, IEnumerable<string> actions)
    {
        var nodes = nodeIds.Distinct().ToArray();
        if (nodes.Any(n => n == Guid.Empty)) throw new IdentityDomainException(DomainErrorCodes.InvalidScope);

        var parsed = actions.Select(ScopeAction.Parse).Distinct().ToArray();
        if (parsed.Length == 0) throw new IdentityDomainException(DomainErrorCodes.InvalidScope);
        if (parsed.Any(a => a.IsSensitive)) throw new IdentityDomainException(DomainErrorCodes.ForbiddenScopeAction);

        return new TokenScope(nodes, parsed);
    }
}

/// <summary>An opaque API key or AI token. The secret is never stored, only its hash.</summary>
public sealed class Token
{
    public const int MaxNameLength = 100;

    public TokenId Id { get; private set; }
    public UserId OwnerUserId { get; private set; }
    public TokenKind Kind { get; private set; }
    public string Name { get; private set; } = "";
    public TokenPrefix Prefix { get; private set; }
    public SecretHash SecretHash { get; private set; }
    public TokenScope Scope { get; private set; } = null!;

    /// <summary>A sensitive operation asked with this Token needs an approval given elsewhere (U3). Only meaningful for <c>ai</c>.</summary>
    public bool RequireOutOfBandApproval { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? LastUsedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public UserId? RevokedByUserId { get; private set; }

    private Token() { }

    /// <param name="expiresAt">Mandatory: null or not after <paramref name="now"/> is <c>expiration_required</c>.</param>
    /// <param name="maxLifetime"><c>ApiTokenMaxLifetime</c>; a later expiry is <c>expiration_too_long</c>.</param>
    public static Token Issue(TokenId id, UserId owner, TokenKind kind, string name, TokenPrefix prefix,
        SecretHash secretHash, TokenScope scope, DateTimeOffset now, DateTimeOffset? expiresAt, TimeSpan maxLifetime,
        bool? requireOutOfBandApproval = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxNameLength || trimmed.Any(char.IsControl))
            throw new IdentityDomainException(DomainErrorCodes.InvalidTokenName);
        if (expiresAt is not { } expiry || expiry <= now)
            throw new IdentityDomainException(DomainErrorCodes.ExpirationRequired);
        if (expiry - now > maxLifetime)
            throw new IdentityDomainException(DomainErrorCodes.ExpirationTooLong);

        return new Token
        {
            Id = id, OwnerUserId = owner, Kind = kind, Name = trimmed, Prefix = prefix, SecretHash = secretHash,
            Scope = scope, CreatedAt = now, ExpiresAt = expiry,
            RequireOutOfBandApproval = kind == TokenKind.Ai && (requireOutOfBandApproval ?? true),
        };
    }

    public void SetRequireOutOfBandApproval(bool value) => RequireOutOfBandApproval = Kind == TokenKind.Ai && value;

    public bool IsRevoked => RevokedAt is not null;

    public bool IsExpired(DateTimeOffset now) => ExpiresAt <= now;

    public bool IsUsable(DateTimeOffset now) => !IsRevoked && !IsExpired(now);

    public void Revoke(UserId by, DateTimeOffset now)
    {
        if (IsRevoked) throw new IdentityDomainException(DomainErrorCodes.TokenAlreadyRevoked);
        RevokedAt = now;
        RevokedByUserId = by;
    }

    /// <summary>Records use, at most once per minute. Returns whether it changed.</summary>
    public bool TouchLastUsed(DateTimeOffset now)
    {
        if (LastUsedAt is { } last && now - last < TimeSpan.FromMinutes(1)) return false;
        LastUsedAt = now;
        return true;
    }
}
