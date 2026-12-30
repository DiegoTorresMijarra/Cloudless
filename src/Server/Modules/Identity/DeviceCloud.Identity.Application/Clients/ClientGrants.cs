using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Sessions;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Clients;

internal static class ClientGrantAudit
{
    public static Task RevokedAsync(IAuditLog audit, TimeProvider clock, AuditPrincipal principal, ClientGrantId grant, string reason,
        string? sourceAddress, CancellationToken ct) =>
        audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), principal, IdentityAuditActions.ClientGrantRevoked, AuditOutcome.Succeeded, null,
            grant.Value, new Dictionary<string, string> { ["reason"] = reason }, sourceAddress), ct);
}

/// <summary>
/// Ends a grant and the Sessions opened under it. The grant goes first: from that instant none of its Sessions is accepted,
/// whatever happens next. Running it again completes an interrupted revocation.
/// </summary>
public sealed class RevokeClientGrant(IClientGrantRepository grants, IIdentityProvider provider, IIdentityEventPublisher events, IAuditLog audit,
    TimeProvider clock)
{
    public async Task<bool> ExecuteAsync(Guid grantId, UserId by, string reason, string? sourceAddress, CancellationToken ct)
    {
        var grant = await grants.GetAsync(new ClientGrantId(grantId), ct);
        if (grant is null)
            return false;

        var principal = AuditPrincipal.User(by.Value);
        var revokedNow = await grants.RevokeAsync(grant.Id, by, clock.GetUtcNow(), ct);
        // A revocation interrupted before it was audited and published is completed by the retry; a finished one is not repeated.
        if (revokedNow || grant is { IsRevoked: true, RevocationAuditedAt: null })
        {
            var author = grant.RevokedByUserId is { } first ? AuditPrincipal.User(first.Value) : principal;
            await ClientGrantAudit.RevokedAsync(audit, clock, author, grant.Id, reason, sourceAddress, CancellationToken.None);
            await events.PublishAsync(new ClientGrantRevoked(grant.Id.Value, grant.UserId.Value, grant.ClientId), CancellationToken.None);
            await grants.MarkRevocationAuditedAsync(grant.Id, clock.GetUtcNow(), CancellationToken.None);
        }

        // Only the Sessions opened under this grant: those of a grant given again afterwards are left alone.
        var sessions = (await provider.ListSessionsAsync(
                new SessionQuery { UserId = grant.UserId, ClientId = new ClientId(grant.ClientId), Status = SessionStatus.Active }, CancellationToken.None))
            .Where(s => s.GrantId == grant.Id.Value);
        foreach (var session in sessions)
        {
            await provider.RevokeSessionAsync(session.Id, CancellationToken.None);
            await SessionAudit.RevokedAsync(audit, clock, principal, session.Id, session.Kind, "client_grant_revoked", sourceAddress,
                CancellationToken.None);
        }
        return true;
    }
}
