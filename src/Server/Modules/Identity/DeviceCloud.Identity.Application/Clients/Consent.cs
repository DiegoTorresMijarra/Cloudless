using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Identity.Application.Clients;

public sealed record ConsentUserView(Guid Id, string UserName);

public sealed record ConsentRegistrarView(string UserName, string DisplayName);

public sealed record ConsentClientView(string ClientId, string DisplayName, string RedirectHost, ConsentRegistrarView? RegisteredBy,
    DateTimeOffset RegisteredAt);

/// <summary>A folder of the grant in force. One that is gone or that the user can no longer read carries only its id.</summary>
public sealed record ConsentNodeView(Guid Id, string? Name = null, string? Path = null, bool? Missing = null);

public sealed record ConsentGrantView(IReadOnlyList<Guid> ScopeNodeIds, IReadOnlyList<string> ScopeActions, int Version,
    bool RequireOutOfBandApproval, IReadOnlyList<ConsentNodeView> Nodes);

public sealed record ConsentDescription(string? ErrorCode, ConsentClientView? Client = null, IReadOnlyList<string>? Scopes = null,
    ConsentUserView? User = null, ConsentGrantView? ExistingGrant = null, string? Resource = null);

public sealed record GrantConsentResult(string? ErrorCode, string? RedirectUri = null, Guid? NodeId = null);

internal static class PendingConsent
{
    /// <summary>The request, only for the user it was shown to (with the same credentials) and while its client is enabled.</summary>
    public static async Task<(ConsentRequest Request, OAuthClientDescriptor Client)?> FindAsync(IIdentityProvider provider,
        IConsentTickets tickets, UserId user, string securityStamp, string? requestId, CancellationToken ct)
    {
        if (tickets.ReadRequest(requestId) is not { } request || request.UserId != user
            || !string.Equals(request.SecurityStamp, securityStamp, StringComparison.Ordinal))
            return null;
        var client = (await provider.ListClientsAsync(ct)).FirstOrDefault(c => c.ClientId == request.ClientId);
        return client is { DisabledAt: null } ? (request, client) : null;
    }
}

/// <summary>What the consent screen shows about a pending authorization request of the signed-in user.</summary>
public sealed class DescribeConsent(IIdentityProvider provider, IConsentTickets tickets, IUserRepository users,
    IClientGrantRepository grants, IStorageQueries storage, IAuthorizationService authorization)
{
    public async Task<ConsentDescription> ExecuteAsync(UserId user, string securityStamp, string? requestId, CancellationToken ct)
    {
        if (await PendingConsent.FindAsync(provider, tickets, user, securityStamp, requestId, ct) is not var (request, client)
            || tickets.IsConsumed(requestId!)
            || await users.GetAsync(user, ct) is not { } account)
            return new(IdentityErrorCodes.ConsentRequestInvalid);
        var registrar = client.CreatedByUserId is { } by ? await users.GetAsync(new UserId(by), ct) : null;
        var grant = await grants.GetActiveAsync(user, client.ClientId.Value, ct);
        return new(null,
            new ConsentClientView(client.ClientId.Value, client.DisplayName, RedirectHost(request.RedirectUri),
                registrar is null ? null : new ConsentRegistrarView(registrar.UserName.Value, registrar.DisplayName), client.CreatedAt),
            request.Scopes,
            new ConsentUserView(user.Value, account.UserName.Value),
            grant is null ? null : await DescribeGrantAsync(account, grant, ct),
            request.Resource);
    }

    /// <summary>The domain in ASCII, so that a look-alike name is not shown as the one it imitates, and the port.</summary>
    internal static string RedirectHost(string redirectUri)
    {
        var uri = new Uri(redirectUri);
        var host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost;
        return uri.IsDefaultPort ? host : $"{host}:{uri.Port}";
    }

    private async Task<ConsentGrantView> DescribeGrantAsync(User account, ClientGrant grant, CancellationToken ct) =>
        new([.. grant.Scope.ScopeNodeIds], [.. grant.Scope.ScopeActions.Select(a => a.Value)], grant.Version, grant.RequireOutOfBandApproval,
            await GrantNodes.DescribeAsync(storage, authorization, account, grant.Scope.ScopeNodeIds, ct));
}

/// <summary>The Nodes of a grant as their owner sees them now, for the consent screen and the connections.</summary>
internal static class GrantNodes
{
    public static async Task<IReadOnlyList<ConsentNodeView>> DescribeAsync(IStorageQueries storage, IAuthorizationService authorization,
        User account, IEnumerable<Guid> nodeIds, CancellationToken ct)
    {
        var principal = new CurrentPrincipal(PrincipalType.User, account.Id.Value, account.Id.Value,
            UserManagementSupport.ToContracts(account.Role), null, null, SessionKind.Pwa);
        var nodes = new List<ConsentNodeView>();
        foreach (var id in nodeIds)
            nodes.Add(await DescribeNodeAsync(storage, authorization, principal, id, ct));
        return nodes;
    }

    /// <summary><c>/a/…/b</c>: each run of ancestors the user cannot read is one <c>…</c>, as in the breadcrumbs (storage.md 12.2).</summary>
    private static async Task<ConsentNodeView> DescribeNodeAsync(IStorageQueries storage, IAuthorizationService authorization,
        CurrentPrincipal principal, Guid nodeId, CancellationToken ct)
    {
        if (await storage.GetNodeLocationAsync(nodeId, ct) is not { State: StorageNodeState.Active }
            || !await CanReadAsync(authorization, principal, nodeId, ct))
            return new(nodeId, Missing: true);
        var chain = await storage.GetAncestorIdsAsync(nodeId, ct);
        var names = await storage.GetNodeNamesAsync([.. chain], ct);
        var segments = new List<string>(chain.Count);
        var previousHidden = false;
        foreach (var id in chain.Reverse())
        {
            var visible = id == nodeId || await CanReadAsync(authorization, principal, id, ct);
            if (visible || !previousHidden)
                segments.Add(visible ? names.GetValueOrDefault(id, "…") : "…");
            previousHidden = !visible;
        }
        return new(nodeId, names.GetValueOrDefault(nodeId), "/" + string.Join('/', segments));
    }

    private static async Task<bool> CanReadAsync(IAuthorizationService authorization, CurrentPrincipal principal, Guid nodeId, CancellationToken ct) =>
        await authorization.AuthorizeAsync(principal, NodeActions.Read, nodeId, ct) is AuthorizationDecision.Allowed;
}

/// <summary>Records the answer to a pending request and returns where the browser resumes the authorization.</summary>
public sealed class GrantConsent(IIdentityProvider provider, IConsentTickets tickets, ApproveClientGrant approveGrant, IAuditLog audit,
    TimeProvider clock, IUserRepository users, RevokeClientGrant revokeGrant, IClientGrantRepository grants)
{
    /// <summary>Parameter of <c>/connect/authorize</c> that carries the answer back.</summary>
    public const string AnswerParameter = "dc_consent";

    public async Task<GrantConsentResult> ExecuteAsync(UserId user, string securityStamp, string? requestId, bool approve,
        ConsentScope scope, string? sourceAddress, CancellationToken ct)
    {
        if (await PendingConsent.FindAsync(provider, tickets, user, securityStamp, requestId, ct) is not var (request, client)
            || !tickets.TryConsume(requestId!))
            return new(IdentityErrorCodes.ConsentRequestInvalid);
        var answered = false;
        try
        {
            if (!approve)
            {
                await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(user.Value), IdentityAuditActions.ConsentDenied,
                    AuditOutcome.Denied, null, Guid.TryParse(client.ClientId.Value, out var target) ? target : null,
                    new Dictionary<string, string> { ["clientId"] = client.ClientId.Value }, sourceAddress), CancellationToken.None);
            }
            else if (await approveGrant.ExecuteAsync(user, client.ClientId, request.Scopes, scope, sourceAddress, ct)
                is { ErrorCode: { } code } refused)
            {
                return new(code, NodeId: refused.NodeId);
            }
            else if (await EndedMeanwhileAsync(user, client.ClientId, sourceAddress))
            {
                return new(IdentityErrorCodes.ConsentRequestInvalid);
            }

            var answer = tickets.IssueDecision(new ConsentDecision(user, ConsentDecision.HashOf(request.Query), approve));
            answered = true;
            return new(null, $"/connect/authorize?{request.Query}&{AnswerParameter}={Uri.EscapeDataString(answer)}");
        }
        finally
        {
            // A refused approval leaves the ticket usable, so the user can correct what was marked.
            if (!answered)
                tickets.Release(requestId!);
        }
    }

    /// <summary>
    /// The client can be disabled, or the user deactivated, between the first check and the write of the grant, after whoever did it
    /// listed the grants to revoke. Checked again once it is stored: then nothing is answered and the grant is revoked.
    /// </summary>
    private async Task<bool> EndedMeanwhileAsync(UserId user, ClientId clientId, string? sourceAddress)
    {
        var client = (await provider.ListClientsAsync(CancellationToken.None)).FirstOrDefault(c => c.ClientId == clientId);
        var account = await users.GetAsync(user, CancellationToken.None);
        var reason = client is not { DisabledAt: null } ? "client_disabled"
            : account is not { Status: UserStatus.Active } ? "user_deactivated"
            : null;
        if (reason is null)
            return false;
        if (await grants.GetActiveAsync(user, clientId.Value, CancellationToken.None) is { } grant)
            await revokeGrant.ExecuteAsync(grant.Id.Value, user, reason, sourceAddress, CancellationToken.None);
        return true;
    }
}
