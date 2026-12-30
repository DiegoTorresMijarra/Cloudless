using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Identity.Application.Clients;

/// <summary>
/// <c>grant_migration</c> (issue 0259): the Sessions of third-party clients issued before grants existed, or left behind by a grant that
/// is gone, are closed with one aggregated audit entry. Running it again finds nothing. First-party Sessions are never touched.
/// </summary>
public sealed class RevokeSessionsWithoutGrant(IIdentityProvider provider, IClientGrantRepository grants, IAuditLog audit, TimeProvider clock)
{
    public async Task<int> ExecuteAsync(CancellationToken ct)
    {
        var sessions = await provider.ListSessionsAsync(
            new SessionQuery { Kinds = [SessionKind.OAuthClient], Status = SessionStatus.Active }, ct);
        var revoked = 0;
        try
        {
            foreach (var session in sessions)
            {
                if (await grants.GetActiveAsync(session.UserId, session.ClientId.Value, ct) is not null) continue;
                if (await provider.RevokeSessionAsync(session.Id, ct)) revoked++;
            }
        }
        finally
        {
            // What was closed is audited even when the pass stops halfway: the next one no longer finds it.
            if (revoked > 0)
                await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.System, IdentityAuditActions.SessionRevoked,
                    AuditOutcome.Succeeded, null, null,
                    new Dictionary<string, string>
                    {
                        ["reason"] = "grant_migration",
                        ["count"] = revoked.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    }, null), CancellationToken.None);
        }
        return revoked;
    }
}
