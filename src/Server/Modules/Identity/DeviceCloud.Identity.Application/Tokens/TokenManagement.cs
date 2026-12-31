using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;

using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Identity.Application.Tokens;

/// <summary>A Token as listings show it: never the secret nor the hash.</summary>
public sealed record TokenSummary(Guid Id, string Name, string Kind, string Prefix, IReadOnlyList<Guid> ScopeNodeIds, IReadOnlyList<string> ScopeActions,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt)
{
    public bool RequireOutOfBandApproval { get; init; }
}

public sealed record ListTokensResult(IReadOnlyList<TokenSummary>? Tokens, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;
}

public sealed record RevokeTokenResult(string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;
}

/// <summary>
/// Use case <c>ListTokens</c> (identity.md 6.7). Anyone lists their own Tokens; a <c>superadmin</c> lists anyone's and an <c>admin</c> those of
/// <c>user</c>s (<see cref="UserManagementPolicy"/>, provisional rule Q19). A plain <c>user</c> asking for someone else, existing or not, gets
/// <c>user_not_manageable</c> so that ids are not probed. The result never carries the secret nor the hash.
/// </summary>
public sealed class ListTokens(IUserRepository users, ITokenStore tokens, IAuditLog audit, TimeProvider clock, IAdministrationScope scope)
{
    private const string Operation = "token.list";

    public async Task<ListTokensResult> ExecuteAsync(Guid actorUserId, Guid? ownerId, bool includeRevoked, string? sourceAddress, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        if (actor is null)
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, Operation, null, sourceAddress, ct);
            return new ListTokensResult(null, IdentityErrorCodes.InsufficientRole);
        }

        var owner = ownerId ?? actor.Id.Value;
        if (owner != actor.Id.Value)
        {
            var target = await users.GetAsync(new UserId(owner), ct);
            if (target is null && actor.Role != GlobalRole.User)
                return new ListTokensResult(null, IdentityErrorCodes.UserNotFound);

            var denied = target is null
                ? IdentityErrorCodes.UserNotManageable
                : await TokenManagementSupport.EvaluateAsync(scope, actor, target, ct);
            if (denied is not null)
            {
                await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, denied, Operation, owner, sourceAddress, ct);
                return new ListTokensResult(null, denied);
            }
        }

        var found = await tokens.ListAsync(new TokenQuery(new UserId(owner), includeRevoked, 0, UserManagementSupport.MaxListed), ct);
        return new ListTokensResult([.. found.Select(t => new TokenSummary(t.Id.Value, t.Name, IssueToken.KindName(t.Kind), t.Prefix.Value, t.Scope.ScopeNodeIds,
            [.. t.Scope.ScopeActions.Select(a => a.Value)], t.CreatedAt, t.ExpiresAt, t.LastUsedAt, t.RevokedAt)
            { RequireOutOfBandApproval = t.RequireOutOfBandApproval })], null);
    }
}

/// <summary>
/// Use case <c>RevokeToken</c> (identity.md 6.7): effective immediately (<c>ValidateToken</c> reads the store on every request). The owner
/// revokes their own; a <c>superadmin</c> any; an <c>admin</c> those of <c>user</c>s. For a plain <c>user</c> a Token of someone else is
/// <c>token_not_found</c> (decision of the issue: the Token's existence is not revealed); an <c>admin</c> on a non manageable owner gets
/// <c>user_not_manageable</c>, audited. Publishes <see cref="TokenRevoked"/> after the commit.
/// </summary>
public sealed class RevokeToken(IUserRepository users, ITokenStore tokens, IIdentityEventPublisher events, IAuditLog audit, TimeProvider clock, IAdministrationScope scope)
{
    private const string Operation = "token.revoke";

    public async Task<RevokeTokenResult> ExecuteAsync(Guid actorUserId, Guid tokenId, string? sourceAddress, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        if (actor is null)
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, Operation, tokenId, sourceAddress, ct);
            return new RevokeTokenResult(IdentityErrorCodes.InsufficientRole);
        }

        var token = await tokens.FindByIdAsync(new TokenId(tokenId), ct);
        if (token is null) return new RevokeTokenResult(IdentityErrorCodes.TokenNotFound);

        if (token.OwnerUserId != actor.Id)
        {
            var owner = await users.GetAsync(token.OwnerUserId, ct);
            if (owner is null) return new RevokeTokenResult(IdentityErrorCodes.TokenNotFound);
            var denied = await TokenManagementSupport.EvaluateAsync(scope, actor, owner, ct);
            if (denied is not null)
            {
                if (actor.Role == GlobalRole.User) return new RevokeTokenResult(IdentityErrorCodes.TokenNotFound);
                await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, denied, Operation, tokenId, sourceAddress, ct);
                return new RevokeTokenResult(denied);
            }
        }

        var now = clock.GetUtcNow();
        try
        {
            token.Revoke(actor.Id, now);
            await tokens.UpdateAsync(token, ct);
        }
        catch (IdentityDomainException e) when (e.Code == IdentityErrorCodes.TokenAlreadyRevoked)
        {
            return new RevokeTokenResult(e.Code);
        }
        catch (IdentityConcurrencyException)
        {
            return new RevokeTokenResult(IdentityErrorCodes.ConcurrentUpdate);
        }

        await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.User(actor.Id.Value), IdentityAuditActions.TokenRevoked, AuditOutcome.Succeeded, null,
            token.Id.Value, new Dictionary<string, string> { ["prefix"] = token.Prefix.Value, ["owner"] = token.OwnerUserId.Value.ToString() }, sourceAddress), CancellationToken.None);
        await events.PublishAsync(new TokenRevoked(token.Id.Value, token.OwnerUserId.Value), CancellationToken.None);
        return new RevokeTokenResult(null);
    }
}

/// <summary><c>PATCH /api/tokens/{id}</c>: only the owner changes a Token; to anybody else it does not exist.</summary>
public sealed class UpdateToken(IUserRepository users, ITokenStore tokens, IAuditLog audit, TimeProvider clock)
{
    private const string Operation = "token.update";

    public async Task<RevokeTokenResult> ExecuteAsync(Guid actorUserId, Guid tokenId, bool requireOutOfBandApproval, string? sourceAddress,
        CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        var token = actor is null ? null : await tokens.FindByIdAsync(new TokenId(tokenId), ct);
        if (token is null || token.OwnerUserId != actor!.Id || token.IsRevoked)
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.TokenNotFound, Operation, tokenId, sourceAddress, ct);
            return new RevokeTokenResult(IdentityErrorCodes.TokenNotFound);
        }

        token.SetRequireOutOfBandApproval(requireOutOfBandApproval);
        try
        {
            await tokens.UpdateAsync(token, ct);
        }
        catch (IdentityConcurrencyException)
        {
            return new RevokeTokenResult(IdentityErrorCodes.ConcurrentUpdate);
        }

        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(actor.Id.Value), IdentityAuditActions.TokenUpdated,
            AuditOutcome.Succeeded, null, token.Id.Value, new Dictionary<string, string>
            {
                ["requireOutOfBandApproval"] = token.RequireOutOfBandApproval ? "true" : "false",
            }, sourceAddress), CancellationToken.None);
        return new RevokeTokenResult(null);
    }
}

internal static class TokenManagementSupport
{
    /// <summary>The denial code, or null, of <paramref name="actor"/> seeing or revoking the Tokens of <paramref name="owner"/> (a different user).</summary>
    public static async Task<string?> EvaluateAsync(IAdministrationScope scope, User actor, User owner, CancellationToken ct) =>
        UserManagementPolicy.Evaluate(new UserManagementActor(actor.Id, actor.Role), new UserManagementTarget(owner.Id, owner.Role, owner.Status),
            UserOperation.ManageTokens, activeSuperadminCount: 0,
            targetAssigned: await UserManagementSupport.IsAssignedAsync(scope, actor, owner.Id, ct)).DeniedCode;
}
