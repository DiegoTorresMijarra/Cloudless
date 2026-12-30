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
/// Ends a grant and the Sessions of its user with its client. The grant goes first: from that instant no Session of the pair is accepted,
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
        if (await grants.RevokeAsync(grant.Id, by, clock.GetUtcNow(), ct))
        {
            await ClientGrantAudit.RevokedAsync(audit, clock, principal, grant.Id, reason, sourceAddress, CancellationToken.None);
            await events.PublishAsync(new ClientGrantRevoked(grant.Id.Value, grant.UserId.Value, grant.ClientId), CancellationToken.None);
        }

        // A grant given again after this one keeps its Sessions.
        if (await grants.GetActiveAsync(grant.UserId, grant.ClientId, CancellationToken.None) is not null)
            return true;

        var sessions = await provider.ListSessionsAsync(
            new SessionQuery { UserId = grant.UserId, ClientId = new ClientId(grant.ClientId), Status = SessionStatus.Active }, CancellationToken.None);
        foreach (var session in sessions)
        {
            await provider.RevokeSessionAsync(session.Id, CancellationToken.None);
            await SessionAudit.RevokedAsync(audit, clock, principal, session.Id, session.Kind, "client_grant_revoked", sourceAddress,
                CancellationToken.None);
        }
        return true;
    }
}
