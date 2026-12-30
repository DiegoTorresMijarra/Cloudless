using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Identity.Application.Clients;

public sealed record ConnectionClientView(string ClientId, string DisplayName, string RedirectHost);

/// <summary>One AI connection of the signed-in user (identity.md 15.5).</summary>
public sealed record ConnectionView(Guid GrantId, ConnectionClientView Client, IReadOnlyList<Guid> ScopeNodeIds, IReadOnlyList<string> ScopeActions,
    IReadOnlyList<ConsentNodeView> Nodes, bool RequireOutOfBandApproval, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? LastUsedAt,
    int ActiveSessions, int Version);

public sealed record UpdateConnectionResult(string? ErrorCode, int Version = 0, Guid? NodeId = null);

public sealed class ListConnections(IClientGrantRepository grants, IIdentityProvider provider, IUserRepository users, IStorageQueries storage,
    IAuthorizationService authorization)
{
    public async Task<IReadOnlyList<ConnectionView>> ExecuteAsync(Guid userId, CancellationToken ct)
    {
        var user = new UserId(userId);
        var live = await grants.ListActiveByUserAsync(user, ct);
        if (live.Count == 0 || await users.GetAsync(user, ct) is not { } account)
            return [];
        var clients = (await provider.ListClientsAsync(ct)).ToDictionary(c => c.ClientId.Value);
        var sessions = (await provider.ListSessionsAsync(
                new SessionQuery { UserId = user, Kinds = [SessionKind.OAuthClient], Status = SessionStatus.Active }, ct))
            .Where(s => s.GrantId is not null).CountBy(s => s.GrantId!.Value).ToDictionary();

        var views = new List<ConnectionView>(live.Count);
        foreach (var grant in live.OrderBy(g => g.CreatedAt))
        {
            var client = clients.GetValueOrDefault(grant.ClientId);
            views.Add(new ConnectionView(grant.Id.Value,
                new ConnectionClientView(grant.ClientId, client?.DisplayName ?? grant.ClientId,
                    client?.RedirectUris is [var redirect, ..] ? DescribeConsent.RedirectHost(redirect) : ""),
                [.. grant.Scope.ScopeNodeIds], [.. grant.Scope.ScopeActions.Select(a => a.Value)],
                await GrantNodes.DescribeAsync(storage, authorization, account, grant.Scope.ScopeNodeIds, ct),
                grant.RequireOutOfBandApproval, grant.CreatedAt, grant.UpdatedAt, grant.LastUsedAt,
                sessions.GetValueOrDefault(grant.Id.Value), grant.Version));
        }
        return views;
    }
}

/// <summary>Changes the scope of a grant with the rules of the consent; the Sessions read it on their next request.</summary>
public sealed class UpdateConnection(IClientGrantRepository grants, ApproveClientGrant approve, IAuditLog audit, TimeProvider clock)
{
    public async Task<UpdateConnectionResult> ExecuteAsync(Guid userId, Guid grantId, ConsentScope scope, string? sourceAddress, CancellationToken ct)
    {
        var user = new UserId(userId);
        var grant = await grants.GetAsync(new ClientGrantId(grantId), ct);
        if (grant is not null && grant.UserId != user)
            await AccessDenied.RecordAsync(audit, clock, user.Value, IdentityErrorCodes.GrantNotFound, "client_grant.update", grantId,
                sourceAddress, ct);
        if (grant is null || grant.UserId != user || grant.IsRevoked)
            return new(IdentityErrorCodes.GrantNotFound);
        if (scope.IfMatch is not { } version)
            return new(IdentityErrorCodes.GrantVersionRequired);

        // No OAuth scopes here: the ones granted by the consent stay as they are.
        var result = await approve.ExecuteAsync(user, new ClientId(grant.ClientId), [], scope with { OnlyGrantId = grantId }, sourceAddress, ct);
        return result.ErrorCode is { } code ? new(code, NodeId: result.NodeId) : new(null, version + 1);
    }
}

public sealed class RevokeConnection(IClientGrantRepository grants, RevokeClientGrant revoke, IAuditLog audit, TimeProvider clock)
{
    private const string Reason = "user_revoked";

    /// <summary>The error code, or null when the connection has been revoked by this call.</summary>
    public async Task<string?> ExecuteAsync(Guid userId, Guid grantId, string? sourceAddress, CancellationToken ct)
    {
        var user = new UserId(userId);
        var grant = await grants.GetAsync(new ClientGrantId(grantId), ct);
        if (grant is null)
            return IdentityErrorCodes.GrantNotFound;
        if (grant.UserId != user)
        {
            await AccessDenied.RecordAsync(audit, clock, user.Value, IdentityErrorCodes.GrantNotFound, "client_grant.revoke", grantId,
                sourceAddress, ct);
            return IdentityErrorCodes.GrantNotFound;
        }

        var wasRevoked = grant.IsRevoked;
        // A revocation cut off before its audit record is finished by the retry.
        if (!wasRevoked || grant.RevocationAuditedAt is null)
            await revoke.ExecuteAsync(grantId, user, Reason, sourceAddress, ct);
        return wasRevoked ? IdentityErrorCodes.GrantNotFound : null;
    }
}
