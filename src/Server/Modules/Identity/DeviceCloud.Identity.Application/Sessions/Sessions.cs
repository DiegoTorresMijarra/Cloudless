using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Sessions;

/// <summary>A Session of the user as the PWA lists it (<c>GET /api/me/sessions</c>). <c>Kind</c> is <c>pwa</c>, <c>device</c> or <c>oauth_client</c>.</summary>
public sealed record OwnSession(Guid Id, string Kind, string ClientId, Guid? DeviceId, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, bool Current);

/// <summary>Names of a <see cref="SessionKind"/> on the wire, shared with the <c>dc_kind</c> claim and the audit details.</summary>
internal static class SessionKinds
{
    public static string Name(SessionKind kind) => kind switch
    {
        SessionKind.Pwa => IdentityClaims.KindPwa,
        SessionKind.Device => IdentityClaims.KindDevice,
        _ => IdentityClaims.KindOAuthClient,
    };
}

public sealed class ListOwnSessions(IIdentityProvider provider)
{
    /// <summary>
    /// The active Sessions of the user (the Sessions of their Devices included), the current one marked. A Session that never issued
    /// a token (an abandoned <c>/connect/authorize</c>) is left out.
    /// </summary>
    public async Task<IReadOnlyList<OwnSession>> ExecuteAsync(Guid userId, Guid? currentSessionId, CancellationToken ct)
    {
        var sessions = await provider.ListSessionsAsync(
            new SessionQuery { UserId = new UserId(userId), Status = SessionStatus.Active, WithTokensOnly = true }, ct);
        return sessions
            .OrderByDescending(s => s.CreatedAt)
            .Select(s => new OwnSession(s.Id.Value, SessionKinds.Name(s.Kind), s.ClientId.Value, s.DeviceId?.Value, s.CreatedAt, s.LastUsedAt,
                s.Id.Value == currentSessionId))
            .ToList();
    }
}

/// <summary>
/// Revokes one of the user's own Sessions. <c>false</c> is <c>session_not_found</c>: it does not exist, is not the user's or is a
/// Device Session (a Device is cut with <c>RevokeDevice</c>, which keeps its state coherent; decision of the agent).
/// </summary>
public sealed class RevokeOwnSession(IIdentityProvider provider, IAuditLog audit, TimeProvider clock)
{
    public async Task<bool> ExecuteAsync(Guid userId, Guid sessionId, string? sourceAddress, CancellationToken ct)
    {
        var sessions = await provider.ListSessionsAsync(
            new SessionQuery { UserId = new UserId(userId), Status = SessionStatus.Active, Kinds = [SessionKind.Pwa, SessionKind.OAuthClient] }, ct);
        var session = sessions.FirstOrDefault(s => s.Id.Value == sessionId);
        if (session is null)
            return false;

        if (!await provider.RevokeSessionAsync(session.Id, ct))
            return false;
        await SessionAudit.RevokedAsync(audit, clock, AuditPrincipal.User(userId), session.Id, session.Kind, "user_request", sourceAddress, ct);
        return true;
    }
}

/// <summary>Closes the current Session (<c>POST /api/auth/logout</c>).</summary>
public sealed class Logout(IIdentityProvider provider, IAuditLog audit, TimeProvider clock)
{
    public async Task ExecuteAsync(Guid userId, Guid sessionId, string? sourceAddress, CancellationToken ct)
    {
        var id = new SessionId(sessionId);
        await provider.RevokeSessionAsync(id, ct);
        await SessionAudit.RevokedAsync(audit, clock, AuditPrincipal.User(userId), id, null, "logout", sourceAddress, ct);
    }
}

internal static class SessionAudit
{
    public static Task RevokedAsync(IAuditLog audit, TimeProvider clock, AuditPrincipal principal, SessionId session, SessionKind? kind,
        string reason, string? sourceAddress, CancellationToken ct)
    {
        var details = new Dictionary<string, string> { ["reason"] = reason };
        if (kind is { } k) details["kind"] = SessionKinds.Name(k);
        return audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), principal, IdentityAuditActions.SessionRevoked, AuditOutcome.Succeeded,
            null, session.Value, details, sourceAddress), ct);
    }
}
