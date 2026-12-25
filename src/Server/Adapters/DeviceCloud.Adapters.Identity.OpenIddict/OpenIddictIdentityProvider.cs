using System.Text.Json;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// <see cref="IIdentityProvider"/> over the OpenIddict stores (identity.md 3.2). A Session is an authorization entry; its family
/// is the tokens of that entry. Revoking a Session revokes the entry and every token of it, so that the access tokens of the
/// family stop working at once (the validation checks the entry). The management of clients is issue 0032.
/// </summary>
internal sealed class OpenIddictIdentityProvider(OidcDbContext db) : IIdentityProvider
{
    public async Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct)
    {
        var authorizations = db.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().AsNoTracking();
        if (query.UserId is { } user)
        {
            var subject = user.Value.ToString();
            authorizations = authorizations.Where(a => a.Subject == subject);
        }
        if (query.SessionId is { } only)
            authorizations = authorizations.Where(a => a.Id == only.Value);
        if (query.ExceptSessionId is { } except)
            authorizations = authorizations.Where(a => a.Id != except.Value);
        if (query.Status is { } status)
            authorizations = status == SessionStatus.Active
                ? authorizations.Where(a => a.Status == Statuses.Valid)
                : authorizations.Where(a => a.Status != Statuses.Valid);
        if (query.WithTokensOnly)
            authorizations = authorizations.Where(a => db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>()
                .Any(t => t.Authorization!.Id == a.Id && (t.Type == TokenTypeIdentifiers.AccessToken || t.Type == TokenTypeIdentifiers.RefreshToken)));

        var rows = await authorizations
            .Select(a => new { a.Id, a.Subject, a.Status, a.CreationDate, a.Properties, ClientId = a.Application!.ClientId })
            .ToListAsync(ct);
        if (query.ClientId is { } client)
            rows = rows.Where(r => r.ClientId == client.Value).ToList();

        var lastUsed = await LastUsedAsync(rows.Select(r => r.Id).ToList(), ct);
        var sessions = new List<SessionInfo>(rows.Count);
        foreach (var row in rows)
        {
            if (!Guid.TryParse(row.Subject, out var userId) || row.ClientId is null)
                continue; // not a Session of this product

            var (kind, device) = ReadProperties(row.Properties, row.ClientId);
            if (query.Kinds is { } kinds && !kinds.Contains(kind))
                continue;
            if (query.DeviceId is { } wanted && device != wanted)
                continue;

            var created = row.CreationDate is { } c ? new DateTimeOffset(DateTime.SpecifyKind(c, DateTimeKind.Utc)) : DateTimeOffset.MinValue;
            sessions.Add(new SessionInfo(new SessionId(row.Id), kind, new UserId(userId), device, new ClientId(row.ClientId), created,
                lastUsed.TryGetValue(row.Id, out var used) ? used : null,
                row.Status == Statuses.Valid ? SessionStatus.Active : SessionStatus.Revoked, null));
        }
        return sessions;
    }

    public async Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct)
    {
        var revoked = await db.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>()
            .Where(a => a.Id == id.Value && a.Status == Statuses.Valid)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, Statuses.Revoked), ct);
        // The tokens go even when the entry was already revoked: a family never keeps a live token behind a revoked Session.
        await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>()
            .Where(t => t.Authorization!.Id == id.Value && t.Status != Statuses.Revoked)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, Statuses.Revoked), ct);
        return revoked > 0;
    }

    public async Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct)
    {
        // Only the active ones are left to revoke; the list is materialized before revoking anything.
        var sessions = await ListSessionsAsync(new SessionQuery
        {
            UserId = query.UserId, Kinds = query.Kinds, DeviceId = query.DeviceId, ClientId = query.ClientId,
            ExceptSessionId = query.ExceptSessionId, Status = SessionStatus.Active,
        }, ct);

        var count = 0;
        foreach (var session in sessions)
            if (await RevokeSessionAsync(session.Id, ct))
                count++;
        return count;
    }

    public Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration registration, CancellationToken ct) =>
        throw new NotImplementedException("The management of OAuth clients is issue 0032.");

    public Task UpdateClientAsync(ClientId clientId, OAuthClientUpdate update, CancellationToken ct) =>
        throw new NotImplementedException("The management of OAuth clients is issue 0032.");

    public Task DisableClientAsync(ClientId clientId, CancellationToken ct) =>
        throw new NotImplementedException("The management of OAuth clients is issue 0032.");

    public Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct) =>
        throw new NotImplementedException("The management of OAuth clients is issue 0032.");

    /// <summary>The last use of a Session is the newest token issued for it (every refresh issues one).</summary>
    private async Task<Dictionary<Guid, DateTimeOffset>> LastUsedAsync(IReadOnlyCollection<Guid> sessions, CancellationToken ct)
    {
        if (sessions.Count == 0)
            return [];
        var newest = await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().AsNoTracking()
            .Where(t => t.Authorization != null && sessions.Contains(t.Authorization.Id) && t.CreationDate != null)
            .GroupBy(t => t.Authorization!.Id)
            .Select(g => new { Session = g.Key, At = g.Max(t => t.CreationDate) })
            .ToListAsync(ct);
        return newest.Where(n => n.At is not null)
            .ToDictionary(n => n.Session, n => new DateTimeOffset(DateTime.SpecifyKind(n.At!.Value, DateTimeKind.Utc)));
    }

    private static (SessionKind Kind, DeviceId? Device) ReadProperties(string? properties, string clientId)
    {
        var fallback = clientId is FirstPartyClients.Pwa or FirstPartyClients.Android ? SessionKind.Pwa : clientId == FirstPartyClients.Agent ? SessionKind.Device : SessionKind.OAuthClient;
        if (string.IsNullOrEmpty(properties))
            return (fallback, null);

        using var document = JsonDocument.Parse(properties);
        var kind = document.RootElement.TryGetProperty(SessionClaims.KindProperty, out var k) ? SessionClaims.ParseKind(k.GetString()) : null;
        DeviceId? device = document.RootElement.TryGetProperty(SessionClaims.DeviceProperty, out var d) && Guid.TryParse(d.GetString(), out var id)
            ? new DeviceId(id)
            : null;
        return (kind ?? fallback, device);
    }
}
