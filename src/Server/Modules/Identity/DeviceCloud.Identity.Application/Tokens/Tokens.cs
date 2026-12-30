using System.Diagnostics.Metrics;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Application.Tokens;

/// <param name="Kind"><c>api_key</c> or <c>ai</c>.</param>
public sealed record IssueTokenCommand(Guid ActorUserId, string? Name, string? Kind, IReadOnlyList<string>? ScopeNodeIds,
    IReadOnlyList<string>? ScopeActions, DateTimeOffset? ExpiresAt, string? SourceAddress)
{
    public bool? RequireOutOfBandApproval { get; init; }
}

/// <summary>The issued Token. <see cref="Secret"/> is the complete token and exists only in this result.</summary>
public sealed record IssuedToken(Guid Id, string Name, string Kind, string Prefix, string Secret, IReadOnlyList<Guid> ScopeNodeIds,
    IReadOnlyList<string> ScopeActions, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <param name="NodeId">The Node that made the issuance fail with <c>invalid_scope</c> (not found or trashed) or <c>node_action_denied</c> (no <c>token.issue</c>); otherwise null.</param>
public sealed record IssueTokenResult(IssuedToken? Token, string? ErrorCode, Guid? NodeId = null)
{
    public bool Succeeded => ErrorCode is null;
}

/// <summary>
/// Use case <c>IssueToken</c> (identity.md 6.7). Only an Active user issues, and the owner is always that user. The Nodes are checked only
/// for being well formed and not empty, and then by <see cref="ITokenScopeValidator"/> (each Node exists and is active, and the issuer holds
/// <c>token.issue</c> on it). The requested actions are not compared with the issuer's: the intersection is applied on each use. The complete secret is returned once and
/// reaches neither the store nor the audit.
/// </summary>
public sealed class IssueToken(IUserRepository users, ITokenStore tokens, ISecretGenerator secrets, IIdentitySettings settings, IAuditLog audit, TimeProvider clock,
    ITokenScopeValidator scopes)
{
    private const string Operation = "token.issue";

    public async Task<IssueTokenResult> ExecuteAsync(IssueTokenCommand command, CancellationToken ct)
    {
        var actor = await users.GetAsync(new UserId(command.ActorUserId), ct);
        if (actor is not { Status: UserStatus.Active })
        {
            await AccessDenied.RecordAsync(audit, clock, command.ActorUserId, IdentityErrorCodes.InsufficientRole, Operation, null, command.SourceAddress, ct);
            return new IssueTokenResult(null, IdentityErrorCodes.InsufficientRole);
        }

        if (!TryParseKind(command.Kind, out var kind))
            return new IssueTokenResult(null, IdentityErrorCodes.InvalidTokenKind);
        if (!TryParseNodes(command.ScopeNodeIds, out var nodes))
            return new IssueTokenResult(null, IdentityErrorCodes.InvalidScope);

        var issuer = new CurrentPrincipal(PrincipalType.User, actor.Id.Value, actor.Id.Value, UserManagementSupport.ToContracts(actor.Role), null, null, SessionKind.Pwa);
        switch (await scopes.ValidateAsync(issuer, nodes, ct))
        {
            case TokenScopeValidation.InvalidScope invalid:
                return new IssueTokenResult(null, IdentityErrorCodes.InvalidScope, invalid.NodeId);
            case TokenScopeValidation.Denied denied:
                await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, IdentityErrorCodes.NodeActionDenied, Operation, denied.NodeId, command.SourceAddress, ct);
                return new IssueTokenResult(null, IdentityErrorCodes.NodeActionDenied, denied.NodeId);
        }

        var now = clock.GetUtcNow();
        var generated = secrets.NewToken(kind);
        Token token;
        try
        {
            token = Token.Issue(TokenId.New(), actor.Id, kind, command.Name ?? "", generated.Prefix, generated.Hash,
                Domain.TokenScope.Create(nodes, command.ScopeActions ?? []), now, command.ExpiresAt, settings.Current.ApiTokenMaxLifetime,
                command.RequireOutOfBandApproval);
        }
        catch (IdentityDomainException e)
        {
            return new IssueTokenResult(null, e.Code);
        }

        await tokens.AddAsync(token, ct);
        // The Token exists from here on: a cancelled caller must neither leave it unaudited nor lose its secret.
        await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.User(actor.Id.Value), IdentityAuditActions.TokenIssued, AuditOutcome.Succeeded,
            null, token.Id.Value, new Dictionary<string, string>
            {
                ["kind"] = KindName(kind),
                ["prefix"] = token.Prefix.Value,
                ["actions"] = string.Join(',', token.Scope.ScopeActions.Select(a => a.Value)),
                ["expiresAt"] = token.ExpiresAt.ToString("O"),
            }, command.SourceAddress), CancellationToken.None);

        return new IssueTokenResult(new IssuedToken(token.Id.Value, token.Name, KindName(kind), token.Prefix.Value, generated.Secret,
            token.Scope.ScopeNodeIds, [.. token.Scope.ScopeActions.Select(a => a.Value)], token.CreatedAt, token.ExpiresAt), null);
    }

    internal static string KindName(TokenKind kind) => kind == TokenKind.Ai ? "ai" : "api_key";

    private static bool TryParseKind(string? value, out TokenKind kind)
    {
        kind = default;
        switch (value)
        {
            case "api_key": kind = TokenKind.ApiKey; return true;
            case "ai": kind = TokenKind.Ai; return true;
            default: return false;
        }
    }

    private static bool TryParseNodes(IReadOnlyList<string>? values, out List<Guid> nodes)
    {
        nodes = [];
        if (values is not { Count: > 0 }) return false;
        foreach (var value in values)
        {
            if (!Guid.TryParse(value, out var id) || id == Guid.Empty) return false;
            nodes.Add(id);
        }
        return true;
    }
}

/// <summary>What the inbound adapters may ask about a bearer without touching the domain.</summary>
public static class TokenBearer
{
    /// <summary>Whether a bearer looks like an opaque Token (<c>dc_ak_</c> or <c>dc_ai_</c>); it does not say that it is valid.</summary>
    public static bool HasTokenMarker(string? bearer) => TokenFormat.HasTokenMarker(bearer);
}

/// <summary>Outcome of <see cref="ValidateToken"/>: the principal, or the error code of the <c>401</c>.</summary>
public sealed record TokenValidation(CurrentPrincipal? Principal, string? ErrorCode)
{
    /// <summary>Why the MCP resource refuses it; null on any other surface or when the Token is accepted.</summary>
    public McpRefusal? McpRefusal { get; init; }
}

/// <summary>
/// Use case <c>ValidateToken</c> (identity.md 6.7): the principal of a bearer that is a Token, or <c>null</c> for <c>invalid_token</c> (unknown,
/// tampered, expired, revoked or owner not Active). The hash is compared in constant time. Rejections are counted in the metric
/// <c>identity.token.rejected</c> and not audited (local decision: a scanner would flood the table).
/// </summary>
public sealed class ValidateToken(ITokenStore tokens, IUserRepository users, ISecretGenerator secrets, TimeProvider clock, IAuditLog audit)
{
    public const string MeterName = "DeviceCloud.Identity";
    public const string RejectedCounterName = "identity.token.rejected";

    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> Rejected = Meter.CreateCounter<long>(RejectedCounterName, description: "Opaque Token bearers that did not validate, by reason.");

    /// <param name="bearer">The credential as it came.</param>
    /// <param name="acceptsAiTokens">Whether the surface is the MCP resource (<see cref="McpResourceEndpoint"/>).</param>
    /// <param name="sourceAddress">Recorded with a refusal by kind.</param>
    public async Task<TokenValidation> ExecuteAsync(string? bearer, bool acceptsAiTokens, string? sourceAddress, CancellationToken ct)
    {
        if (!TokenFormat.TryParse(bearer, out var kind, out var prefix)) return Reject("malformed");

        var token = await tokens.FindByPrefixAsync(prefix, ct);
        // An unknown prefix and a wrong secret look the same to the caller; the hash is compared in constant time.
        if (token is null || token.Kind != kind || token.SecretHash != secrets.HashToken(bearer!)) return Reject(token is null ? "unknown" : "mismatch");

        var now = clock.GetUtcNow();
        var (id, ownerId) = (token.Id.Value, token.OwnerUserId.Value);
        if (token.IsRevoked) return Reject("revoked", new McpRefusal(McpRefusal.InvalidToken, id, ownerId));
        if (token.IsExpired(now)) return Reject("expired", new McpRefusal(McpRefusal.InvalidToken, id, ownerId));

        var owner = await users.GetAsync(token.OwnerUserId, ct);
        if (owner is not { Status: UserStatus.Active }) return Reject("owner_not_active", new McpRefusal(McpRefusal.UserInactive, id, ownerId));

        // The MCP resource only takes ai Tokens: an API key is refused there before it is marked as used; the adapter audits it.
        if (token.Kind != TokenKind.Ai && acceptsAiTokens)
            return Reject(IdentityErrorCodes.TokenKindNotAllowed, new McpRefusal(McpRefusal.TokenKindNotAllowed, id, ownerId), IdentityErrorCodes.TokenKindNotAllowed);

        // After every validity check, so that only the holder of a live Token learns why; before anything is touched (identity.md 15.3, U1).
        if (token.Kind == TokenKind.Ai && !acceptsAiTokens)
        {
            Rejected.Add(1, new KeyValuePair<string, object?>("reason", IdentityErrorCodes.TokenKindNotAllowed));
            await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.Token(token.Id.Value, owner.Id.Value), IdentityAuditActions.AccessDenied,
                AuditOutcome.Denied, null, null,
                new Dictionary<string, string> { ["reason"] = IdentityErrorCodes.TokenKindNotAllowed, ["operation"] = "api.request" }, sourceAddress), ct);
            return new TokenValidation(null, IdentityErrorCodes.TokenKindNotAllowed);
        }

        if (token.TouchLastUsed(now))
        {
            try
            {
                await tokens.UpdateAsync(token, ct);
            }
            catch (IdentityConcurrencyException)
            {
                // LastUsedAt is best effort: another request touched or revoked the Token meanwhile. A revocation is seen by the next request.
            }
        }

        return new TokenValidation(new CurrentPrincipal(PrincipalType.Token, token.Id.Value, owner.Id.Value, UserManagementSupport.ToContracts(owner.Role),
            new Contracts.TokenScope(token.Scope.ScopeNodeIds, [.. token.Scope.ScopeActions.Select(a => a.Value)]), null, null)
        {
            TokenKind = token.Kind == TokenKind.Ai ? TokenCredentialKind.Ai : TokenCredentialKind.ApiKey,
            CredentialExpiresAt = token.ExpiresAt,
            RequireOutOfBandApproval = token.RequireOutOfBandApproval,
        }, null);
    }

    private static TokenValidation Reject(string reason, McpRefusal? mcp = null, string code = IdentityErrorCodes.InvalidToken)
    {
        Rejected.Add(1, new KeyValuePair<string, object?>("reason", reason));
        return new TokenValidation(null, code) { McpRefusal = mcp };
    }
}
