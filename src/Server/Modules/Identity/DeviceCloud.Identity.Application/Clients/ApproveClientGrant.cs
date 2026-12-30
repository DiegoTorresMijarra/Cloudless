using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Application.Clients;

/// <summary>What the user marked on the consent screen (identity.md 15.2), as it arrives.</summary>
public sealed record ConsentScope(IReadOnlyList<string>? ScopeNodeIds, IReadOnlyList<string>? ScopeActions,
    bool? RequireOutOfBandApproval = null, int? IfMatch = null)
{
    /// <summary>Set when a grant is changed by id (15.5): it must still be the one in force, and none is ever created.</summary>
    public Guid? OnlyGrantId { get; init; }
}

public sealed record ApproveClientGrantResult(string? ErrorCode, Guid? NodeId = null);

/// <summary>Creates or widens the grant of a user for a client, validated with the permissions of this instant (issue 0260).</summary>
public sealed class ApproveClientGrant(IClientGrantRepository grants, IUserRepository users, ITokenScopeValidator scopes,
    IAuthorizationService authorization, IIdentitySettings settings, IAuditLog audit, TimeProvider clock)
{
    public async Task<ApproveClientGrantResult> ExecuteAsync(UserId userId, ClientId clientId, IReadOnlyList<string> grantedScopes,
        ConsentScope scope, string? sourceAddress, CancellationToken ct)
    {
        if (await users.GetAsync(userId, ct) is not { } user)
            return new(IdentityErrorCodes.ConsentRequestInvalid);

        var nodes = new List<Guid>();
        foreach (var text in scope.ScopeNodeIds ?? [])
        {
            if (!Guid.TryParse(text, out var node))
                return new(IdentityErrorCodes.InvalidScope);
            nodes.Add(node);
        }

        var now = clock.GetUtcNow();
        var maxNodes = settings.Current.ClientGrantMaxNodes;
        ClientGrant candidate;
        try
        {
            candidate = ClientGrant.Create(ClientGrantId.New(), userId, clientId.Value, nodes, scope.ScopeActions ?? [], grantedScopes,
                scope.RequireOutOfBandApproval ?? false, maxNodes, now);
        }
        catch (IdentityDomainException e)
        {
            return new(e.Code);
        }

        var principal = new CurrentPrincipal(PrincipalType.User, userId.Value, userId.Value, UserManagementSupport.ToContracts(user.Role),
            null, null, SessionKind.Pwa);
        switch (await scopes.ValidateAsync(principal, candidate.Scope.ScopeNodeIds, ct))
        {
            case TokenScopeValidation.InvalidScope invalid:
                return await RefuseAsync(principal, invalid.NodeId, IdentityErrorCodes.InvalidScope, scope, sourceAddress, ct);
            case TokenScopeValidation.Denied denied:
                return await RefuseAsync(principal, denied.NodeId, IdentityErrorCodes.NodeActionDenied, scope, sourceAddress, ct);
        }

        var existing = await grants.GetActiveAsync(userId, clientId.Value, ct);
        if (scope.OnlyGrantId is { } only && existing?.Id.Value != only)
            return new(IdentityErrorCodes.GrantNotFound);
        // Widening a grant in force needs the version the user saw: a stale tab must not remove what was set since.
        if (scope.IfMatch is { } expected ? existing?.Version != expected : existing is not null)
            return new(IdentityErrorCodes.GrantVersionMismatch);

        if (existing is null)
        {
            // False: another consent created the grant in between, and this user never saw it.
            if (!await grants.AddAsync(candidate, ct))
                return new(IdentityErrorCodes.GrantVersionMismatch);
            await RecordAsync(candidate, IdentityAuditActions.ClientGrantCreated, Details(candidate), now, sourceAddress);
            return new(null);
        }

        var version = existing.Version;
        var previousNodes = Join(existing.Scope.ScopeNodeIds);
        var previousActions = Join(existing.Scope.ScopeActions.Select(a => a.Value));
        var previousOutOfBand = existing.RequireOutOfBandApproval;
        var previousScopes = Join(existing.GrantedScopes);
        existing.Update(nodes, scope.ScopeActions!, grantedScopes, scope.RequireOutOfBandApproval ?? previousOutOfBand, maxNodes, now);
        if (!await grants.UpdateIfVersionAsync(existing, version, ct))
            return new(IdentityErrorCodes.GrantVersionMismatch);
        var details = Details(existing);
        details["previousScopeNodeIds"] = previousNodes;
        details["previousScopeActions"] = previousActions;
        details["previousRequireOutOfBandApproval"] = previousOutOfBand ? "true" : "false";
        details["previousGrantedScopes"] = previousScopes;
        await RecordAsync(existing, IdentityAuditActions.ClientGrantUpdated, details, now, sourceAddress);
        return new(null);
    }

    /// <summary>A Node the user cannot read answers exactly like one that does not exist (Q90).</summary>
    private async Task<ApproveClientGrantResult> RefuseAsync(CurrentPrincipal principal, Guid nodeId, string code, ConsentScope scope,
        string? sourceAddress, CancellationToken ct)
    {
        if (await authorization.AuthorizeAsync(principal, NodeActions.Read, nodeId, ct) is not AuthorizationDecision.Allowed)
            return new(IdentityErrorCodes.NodeNotFound, nodeId);
        if (code == IdentityErrorCodes.NodeActionDenied)
            await AccessDenied.RecordAsync(audit, clock, principal.UserId, code,
                scope.OnlyGrantId is null ? "client_grant.consent" : "client_grant.update", nodeId, sourceAddress, ct);
        return new(code, nodeId);
    }

    private static string Join<T>(IEnumerable<T> values) => string.Join(' ', values);

    private static Dictionary<string, string> Details(ClientGrant grant) => new()
    {
        ["clientId"] = grant.ClientId,
        ["grantedScopes"] = Join(grant.GrantedScopes),
        ["scopeNodeIds"] = Join(grant.Scope.ScopeNodeIds),
        ["scopeActions"] = Join(grant.Scope.ScopeActions.Select(a => a.Value)),
        ["requireOutOfBandApproval"] = grant.RequireOutOfBandApproval ? "true" : "false",
    };

    private Task RecordAsync(ClientGrant grant, string action, Dictionary<string, string> details, DateTimeOffset now, string? sourceAddress) =>
        audit.RecordAsync(new AuditRecord(now, AuditPrincipal.User(grant.UserId.Value), action, AuditOutcome.Succeeded, null, grant.Id.Value,
            details, sourceAddress), CancellationToken.None);
}
