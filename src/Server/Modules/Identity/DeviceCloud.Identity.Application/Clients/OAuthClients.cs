using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Sessions;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;

namespace DeviceCloud.Identity.Application.Clients;

/// <summary>A client as the administration screens show it. <c>CreatedAt</c> is <c>null</c> for first-party clients.</summary>
public sealed record OAuthClientView(string ClientId, string DisplayName, string Kind, IReadOnlyList<string> RedirectUris,
    IReadOnlyList<string> AllowedScopes, DateTimeOffset? CreatedAt, DateTimeOffset? DisabledAt)
{
    /// <summary><c>public</c> or <c>confidential</c>; it never changes.</summary>
    public string ClientType { get; init; } = "";

    public DateTimeOffset? SecretRotatedAt { get; init; }
}

public sealed record RegisterOAuthClientResult(string? ErrorCode, string? ClientId)
{
    /// <summary>What an <c>invalid_redirect_uri</c> refers to, when there is more to say.</summary>
    public string? Reason { get; init; }

    /// <summary>Only for a confidential client, and only in the answer of its registration.</summary>
    public string? ClientSecret { get; init; }

    public override string ToString() => $"{nameof(RegisterOAuthClientResult)} {{ ErrorCode = {ErrorCode}, ClientId = {ClientId} }}";
}

public sealed record UpdateOAuthClientResult(string? ErrorCode, string? Reason = null);

public sealed record ListOAuthClientsResult(string? ErrorCode, IReadOnlyList<OAuthClientView> Clients);

/// <summary>The rules of a third-party client (identity.md 6.8), the same when registering and when editing.</summary>
internal static class ThirdPartyClientRules
{
    public static (string? ErrorCode, OAuthClient? Client) Validate(string clientId, string? displayName,
        IReadOnlyList<string>? redirectUris, IReadOnlyList<string>? allowedScopes, DateTimeOffset now, UserId createdBy)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return (IdentityErrorCodes.InvalidDisplayName, null);
        try
        {
            return (null, OAuthClient.Register(clientId, displayName, OAuthClientKind.ThirdParty, redirectUris ?? [],
                allowedScopes ?? [], requireConsent: true, now, createdBy));
        }
        catch (IdentityDomainException e)
        {
            return (e.Code, null);
        }
    }

    /// <summary>The third-party client with that id, or why it cannot be changed.</summary>
    public static async Task<(string? ErrorCode, OAuthClientDescriptor? Client)> FindAsync(IIdentityProvider provider, string clientId, CancellationToken ct)
    {
        var client = (await provider.ListClientsAsync(ct)).FirstOrDefault(c => c.ClientId.Value == clientId);
        if (client is null)
            return (IdentityErrorCodes.ClientNotFound, null);
        return client.Kind == OAuthClientKind.ThirdParty ? (null, client) : (IdentityErrorCodes.ClientIsFirstParty, null);
    }

    public static Task AuditAsync(IAuditLog audit, TimeProvider clock, CurrentPrincipal actor, string action, ClientId client,
        string? sourceAddress, CancellationToken ct, IReadOnlyDictionary<string, string>? details = null) =>
        audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(actor.UserId), action, AuditOutcome.Succeeded,
            null, Guid.TryParse(client.Value, out var id) ? id : null, details ?? new Dictionary<string, string>(), sourceAddress), ct);

    /// <summary>The domain only admits plain HTTP towards a loopback address, which a confidential client may not use.</summary>
    public static bool HasLoopback(OAuthClient client) => client.RedirectUris.Any(u => u.IsLoopback);
}

public sealed class RegisterOAuthClient(IIdentityProvider provider, CheckGlobalRole roles, IAuditLog audit, TimeProvider clock,
    ISecretGenerator secrets)
{
    private const string Public = "public";
    private const string Confidential = "confidential";

    public Task<RegisterOAuthClientResult> ExecuteAsync(CurrentPrincipal actor, string? displayName, IReadOnlyList<string>? redirectUris,
        IReadOnlyList<string>? allowedScopes, string? sourceAddress, CancellationToken ct) =>
        ExecuteAsync(actor, displayName, redirectUris, allowedScopes, null, sourceAddress, ct);

    public async Task<RegisterOAuthClientResult> ExecuteAsync(CurrentPrincipal actor, string? displayName, IReadOnlyList<string>? redirectUris,
        IReadOnlyList<string>? allowedScopes, string? clientType, string? sourceAddress, CancellationToken ct)
    {
        if (await roles.ExecuteAsync(actor, ContractsRole.Superadmin, "oauth_client.register", sourceAddress, ct) is { } denied)
            return new(denied, null);
        if (clientType is not (null or Public or Confidential))
            return new(IdentityErrorCodes.InvalidRequest, null);

        // The id is assigned by the authorization server; this one only satisfies the validation.
        var (error, client) = ThirdPartyClientRules.Validate("pending", displayName, redirectUris, allowedScopes, clock.GetUtcNow(), new UserId(actor.UserId));
        if (client is null)
            return new(error, null);
        var confidential = clientType == Confidential;
        if (confidential && ThirdPartyClientRules.HasLoopback(client))
            return new(IdentityErrorCodes.InvalidRedirectUri, null) { Reason = IdentityErrorCodes.LoopbackNotAllowedForConfidential };

        var secret = confidential ? secrets.NewClientSecret() : null;
        var registered = await provider.RegisterClientAsync(new OAuthClientRegistration(client.DisplayName,
            [.. client.RedirectUris.Select(u => u.OriginalString)], client.AllowedScopes, client.RequireConsent, actor.UserId)
        { ClientSecret = secret }, ct);
        await ThirdPartyClientRules.AuditAsync(audit, clock, actor, IdentityAuditActions.OAuthClientRegistered, registered.ClientId,
            sourceAddress, CancellationToken.None, new Dictionary<string, string> { ["clientType"] = confidential ? Confidential : Public });
        return new(null, registered.ClientId.Value) { ClientSecret = secret };
    }
}

public sealed class UpdateOAuthClient(IIdentityProvider provider, CheckGlobalRole roles, IAuditLog audit, TimeProvider clock)
{
    public async Task<string?> ExecuteAsync(CurrentPrincipal actor, string clientId, string? displayName, IReadOnlyList<string>? redirectUris,
        IReadOnlyList<string>? allowedScopes, string? sourceAddress, CancellationToken ct) =>
        (await ExecuteAsync(actor, clientId, displayName, redirectUris, allowedScopes, null, sourceAddress, ct)).ErrorCode;

    public async Task<UpdateOAuthClientResult> ExecuteAsync(CurrentPrincipal actor, string clientId, string? displayName,
        IReadOnlyList<string>? redirectUris, IReadOnlyList<string>? allowedScopes, string? clientType, string? sourceAddress, CancellationToken ct)
    {
        if (await roles.ExecuteAsync(actor, ContractsRole.Superadmin, "oauth_client.update", sourceAddress, ct) is { } denied)
            return new(denied);

        var (notFound, existing) = await ThirdPartyClientRules.FindAsync(provider, clientId, ct);
        if (existing is null)
            return new(notFound);

        if (clientType is not null)
            return new(IdentityErrorCodes.ClientTypeImmutable);

        var (error, client) = ThirdPartyClientRules.Validate(clientId, displayName ?? existing.DisplayName,
            redirectUris ?? existing.RedirectUris, allowedScopes ?? existing.AllowedScopes, existing.CreatedAt, new UserId(actor.UserId));
        if (client is null)
            return new(error);
        if (existing.Confidential && ThirdPartyClientRules.HasLoopback(client))
            return new(IdentityErrorCodes.InvalidRedirectUri, IdentityErrorCodes.LoopbackNotAllowedForConfidential);

        try
        {
            await provider.UpdateClientAsync(existing.ClientId, new OAuthClientUpdate(client.DisplayName,
                [.. client.RedirectUris.Select(u => u.OriginalString)], client.AllowedScopes), ct);
        }
        catch (IdentityConcurrencyException)
        {
            return new(IdentityErrorCodes.ConcurrentUpdate);
        }
        // The change is written: nothing from here on can be cancelled halfway.
        await ThirdPartyClientRules.AuditAsync(audit, clock, actor, IdentityAuditActions.OAuthClientUpdated, existing.ClientId,
            sourceAddress, CancellationToken.None);

        // A Session that holds a scope the client no longer has is over. It is computed from what is stored, so saving again completes
        // an interrupted pass.
        var sessions = await provider.ListSessionsAsync(new SessionQuery { ClientId = existing.ClientId, Status = SessionStatus.Active },
            CancellationToken.None);
        foreach (var session in sessions.Where(s => s.Scopes.Except(client.AllowedScopes).Any()))
        {
            if (await provider.RevokeSessionAsync(session.Id, CancellationToken.None))
                await SessionAudit.RevokedAsync(audit, clock, AuditPrincipal.User(actor.UserId), session.Id, session.Kind,
                    "client_scopes_reduced", sourceAddress, CancellationToken.None);
        }
        return new(null);
    }
}

/// <summary>
/// Disabling is final: it revokes every Session of the client and admits no new authorization. Disabling again completes an interrupted
/// disabling: it revokes what is left and records the disabling if it was never recorded.
/// </summary>
public sealed class DisableOAuthClient(IIdentityProvider provider, CheckGlobalRole roles, IAuditLog audit, TimeProvider clock,
    IClientGrantRepository grants, IIdentityEventPublisher events)
{
    public async Task<string?> ExecuteAsync(CurrentPrincipal actor, string clientId, string? sourceAddress, CancellationToken ct)
    {
        if (await roles.ExecuteAsync(actor, ContractsRole.Superadmin, "oauth_client.disable", sourceAddress, ct) is { } denied)
            return denied;

        var (notFound, client) = await ThirdPartyClientRules.FindAsync(provider, clientId, ct);
        if (client is null)
            return notFound;

        var sessions = await provider.ListSessionsAsync(new SessionQuery { ClientId = client.ClientId, Status = SessionStatus.Active }, ct);
        await provider.DisableClientAsync(client.ClientId, ct);

        // Listed after the mark, so that a grant consented while disabling is revoked too. A retry finds the ones left.
        var clientIdValue = client.ClientId.Value;
        foreach (var grant in await grants.ListToRevokeByClientAsync(clientIdValue, CancellationToken.None))
        {
            var revokedNow = await grants.RevokeAsync(grant.Id, new UserId(actor.UserId), clock.GetUtcNow(), CancellationToken.None);
            if (!revokedNow && grant is not { IsRevoked: true, RevocationAuditedAt: null })
                continue;
            var author = grant.RevokedByUserId?.Value ?? actor.UserId;
            await ClientGrantAudit.RevokedAsync(audit, clock, AuditPrincipal.User(author), grant.Id, "client_disabled", sourceAddress,
                CancellationToken.None);
            await events.PublishAsync(new ClientGrantRevoked(grant.Id.Value, grant.UserId.Value, clientIdValue), CancellationToken.None);
            await grants.MarkRevocationAuditedAsync(grant.Id, clock.GetUtcNow(), CancellationToken.None);
        }

        if (!client.DisableAudited)
        {
            await events.PublishAsync(new OAuthClientDisabled(clientIdValue), CancellationToken.None);
            await ThirdPartyClientRules.AuditAsync(audit, clock, actor, IdentityAuditActions.OAuthClientDisabled, client.ClientId,
                sourceAddress, CancellationToken.None);
            await provider.MarkDisableAuditedAsync(client.ClientId, CancellationToken.None);
        }
        foreach (var session in sessions)
            await SessionAudit.RevokedAsync(audit, clock, AuditPrincipal.User(actor.UserId), session.Id, session.Kind, "client_disabled",
                sourceAddress, CancellationToken.None);
        return null;
    }
}

public sealed record RotateOAuthClientSecretResult(string? ErrorCode, string? ClientSecret = null, DateTimeOffset? RotatedAt = null)
{
    public override string ToString() => $"RotateOAuthClientSecretResult {{ ErrorCode = {ErrorCode}, RotatedAt = {RotatedAt:O} }}";
}

/// <summary>A new secret for a confidential client (identity.md 15.9); the old one stops working at once.</summary>
public sealed class RotateOAuthClientSecret(IIdentityProvider provider, CheckGlobalRole roles, IAuditLog audit, TimeProvider clock,
    ISecretGenerator secrets)
{
    public async Task<RotateOAuthClientSecretResult> ExecuteAsync(CurrentPrincipal actor, string clientId, string? sourceAddress,
        CancellationToken ct)
    {
        if (await roles.ExecuteAsync(actor, ContractsRole.Superadmin, "oauth_client.rotate_secret", sourceAddress, ct) is { } denied)
            return new(denied);

        var (notFound, client) = await ThirdPartyClientRules.FindAsync(provider, clientId, ct);
        if (client is null)
            return new(notFound);
        if (!client.Confidential)
            return new(IdentityErrorCodes.ClientNotConfidential);
        if (client.DisabledAt is not null)
            return new(IdentityErrorCodes.ClientDisabled);

        var secret = secrets.NewClientSecret();
        ClientSecretRotation rotation;
        try
        {
            rotation = await provider.RotateClientSecretAsync(client.ClientId, secret, ct);
        }
        catch (IdentityConcurrencyException)
        {
            return new(IdentityErrorCodes.ConcurrentUpdate);
        }

        // The rotation is committed: a caller that goes away does not leave it unaudited.
        await ThirdPartyClientRules.AuditAsync(audit, clock, actor, IdentityAuditActions.OAuthClientSecretRotated, client.ClientId,
            sourceAddress, CancellationToken.None);
        foreach (var session in rotation.RevokedSessions)
            await SessionAudit.RevokedAsync(audit, clock, AuditPrincipal.User(actor.UserId), session.Id, session.Kind,
                "client_secret_rotated", sourceAddress, CancellationToken.None);
        return new(null, secret, rotation.RotatedAt);
    }
}

public sealed class ListOAuthClients(IIdentityProvider provider, CheckGlobalRole roles)
{
    public async Task<ListOAuthClientsResult> ExecuteAsync(CurrentPrincipal actor, string? sourceAddress, CancellationToken ct)
    {
        if (await roles.ExecuteAsync(actor, ContractsRole.Superadmin, "oauth_client.list", sourceAddress, ct) is { } denied)
            return new(denied, []);

        var clients = await provider.ListClientsAsync(ct);
        return new(null, [.. clients.Select(c => new OAuthClientView(c.ClientId.Value, c.DisplayName, KindName(c.Kind), c.RedirectUris,
            c.AllowedScopes, c.Kind == OAuthClientKind.ThirdParty ? c.CreatedAt : null, c.DisabledAt)
        { ClientType = c.Confidential ? "confidential" : "public", SecretRotatedAt = c.SecretRotatedAt })]);
    }

    private static string KindName(OAuthClientKind kind) => kind switch
    {
        OAuthClientKind.FirstPartyPwa => "first_party_pwa",
        OAuthClientKind.FirstPartyAgent => "first_party_agent",
        _ => "third_party",
    };
}
