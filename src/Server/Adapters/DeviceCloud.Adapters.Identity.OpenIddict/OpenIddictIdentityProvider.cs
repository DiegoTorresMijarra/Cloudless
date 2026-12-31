using System.Text.Json;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// <see cref="IIdentityProvider"/> over the OpenIddict stores (identity.md 3.2). A Session is an authorization entry; its family
/// is the tokens of that entry. Revoking a Session revokes the entry and every token of it, so that the access tokens of the
/// family stop working at once (the validation checks the entry). Clients are OpenIddict applications (see <see cref="ThirdPartyClients"/>).
/// </summary>
internal sealed class OpenIddictIdentityProvider(OidcDbContext db, IOpenIddictApplicationManager applications, TimeProvider clock)
    : IIdentityProvider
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
            .Select(a => new { a.Id, a.Subject, a.Status, a.CreationDate, a.Properties, a.Scopes, ClientId = a.Application!.ClientId })
            .ToListAsync(ct);
        if (query.ClientId is { } client)
            rows = rows.Where(r => r.ClientId == client.Value).ToList();

        var lastUsed = await LastUsedAsync(rows.Select(r => r.Id).ToList(), ct);
        var sessions = new List<SessionInfo>(rows.Count);
        foreach (var row in rows)
        {
            if (!Guid.TryParse(row.Subject, out var userId) || row.ClientId is null)
                continue; // not a Session of this product

            var (kind, device, grant) = ReadProperties(row.Properties, row.ClientId);
            if (query.Kinds is { } kinds && !kinds.Contains(kind))
                continue;
            if (query.DeviceId is { } wanted && device != wanted)
                continue;

            var created = row.CreationDate is { } c ? new DateTimeOffset(DateTime.SpecifyKind(c, DateTimeKind.Utc)) : DateTimeOffset.MinValue;
            sessions.Add(new SessionInfo(new SessionId(row.Id), kind, new UserId(userId), device, new ClientId(row.ClientId), created,
                lastUsed.TryGetValue(row.Id, out var used) ? used : null,
                row.Status == Statuses.Valid ? SessionStatus.Active : SessionStatus.Revoked, null)
            {
                Scopes = row.Scopes is null ? [] : JsonSerializer.Deserialize<string[]>(row.Scopes) ?? [],
                GrantId = grant,
            });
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

    public async Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration registration, CancellationToken ct)
    {
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = Guid.NewGuid().ToString("N"),
            DisplayName = registration.DisplayName,
            ClientType = registration.ClientSecret is null ? ClientTypes.Public : ClientTypes.Confidential,
            // The manager stores only its hash.
            ClientSecret = registration.ClientSecret,
            ConsentType = registration.RequireConsent ? ConsentTypes.Explicit : ConsentTypes.Implicit,
        };
        descriptor.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
        ThirdPartyClients.Apply(descriptor, registration.RedirectUris, registration.AllowedScopes);
        descriptor.Properties[FirstPartyClients.KindProperty] = ThirdPartyClients.Value(ThirdPartyClients.KindThirdParty);
        descriptor.Properties[ThirdPartyClients.CreatedAtProperty] = ThirdPartyClients.Value(clock.GetUtcNow());
        if (registration.CreatedByUserId is { } createdBy)
            descriptor.Properties[ThirdPartyClients.CreatedByProperty] = JsonSerializer.SerializeToElement(createdBy);
        var application = await applications.CreateAsync(descriptor, ct);
        return (await DescribeAsync(application, ct))!;
    }

    public async Task UpdateClientAsync(ClientId clientId, OAuthClientUpdate update, CancellationToken ct)
    {
        var (application, descriptor) = await ThirdPartyAsync(clientId, ct);
        var current = (await DescribeAsync(application, ct))!;
        descriptor.DisplayName = update.DisplayName ?? current.DisplayName;
        ThirdPartyClients.Apply(descriptor, update.RedirectUris ?? current.RedirectUris, update.AllowedScopes ?? current.AllowedScopes);
        try
        {
            await applications.UpdateAsync(application, descriptor, ct);
        }
        catch (OpenIddictExceptions.ConcurrencyException e)
        {
            throw new IdentityConcurrencyException("The client was changed meanwhile.", e);
        }
    }

    public async Task<ClientSecretRotation> RotateClientSecretAsync(ClientId clientId, string secret, CancellationToken ct)
    {
        // The manager and the revocations share this context, so one transaction covers the hash and the Sessions.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (application, descriptor) = await ThirdPartyAsync(clientId, ct);
        if (descriptor.Properties.ContainsKey(ThirdPartyClients.DisabledAtProperty))
            throw new IdentityConcurrencyException("The client was disabled meanwhile.");
        var now = clock.GetUtcNow();
        descriptor.ClientSecret = secret;
        descriptor.Properties[ThirdPartyClients.SecretRotatedAtProperty] = ThirdPartyClients.Value(now);
        try
        {
            await applications.UpdateAsync(application, descriptor, ct);
        }
        catch (OpenIddictExceptions.ConcurrencyException e)
        {
            throw new IdentityConcurrencyException("The client was changed meanwhile.", e);
        }

        var sessions = await ListSessionsAsync(new SessionQuery { ClientId = clientId, Status = SessionStatus.Active }, ct);
        foreach (var session in sessions)
            await RevokeSessionAsync(session.Id, ct);
        await transaction.CommitAsync(CancellationToken.None);
        return new ClientSecretRotation(now, sessions);
    }

    public async Task DisableClientAsync(ClientId clientId, CancellationToken ct)
    {
        // The mark goes first: nothing new is issued from here on, and then what already exists is revoked, whoever is waiting.
        await SetOnceAsync(clientId, ThirdPartyClients.DisabledAtProperty, ct);
        await RevokeSessionsAsync(new SessionQuery { ClientId = clientId }, CancellationToken.None);
    }

    public Task MarkDisableAuditedAsync(ClientId clientId, CancellationToken ct) =>
        SetOnceAsync(clientId, ThirdPartyClients.DisableAuditedProperty, ct);

    /// <summary>Writes a timestamp property that is not there yet, reading again when somebody else wrote the client meanwhile.</summary>
    private async Task SetOnceAsync(ClientId clientId, string property, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var (application, descriptor) = await ThirdPartyAsync(clientId, ct);
            if (descriptor.Properties.ContainsKey(property))
                return;
            descriptor.Properties[property] = ThirdPartyClients.Value(clock.GetUtcNow());
            try
            {
                await applications.UpdateAsync(application, descriptor, ct);
                return;
            }
            catch (OpenIddictExceptions.ConcurrencyException) when (attempt < 5)
            {
                db.ChangeTracker.Clear(); // otherwise the next read returns the stale tracked entity
            }
        }
    }

    public async Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct)
    {
        var all = new List<object>();
        await foreach (var application in applications.ListAsync(cancellationToken: ct))
            all.Add(application);

        var clients = new List<OAuthClientDescriptor>(all.Count);
        foreach (var application in all)
            if (await DescribeAsync(application, ct) is { } client)
                clients.Add(client);
        return clients;
    }

    private async Task<(object Application, OpenIddictApplicationDescriptor Descriptor)> ThirdPartyAsync(ClientId clientId, CancellationToken ct)
    {
        var application = await applications.FindByClientIdAsync(clientId.Value, ct);
        if (application is null || !(await ThirdPartyClients.StateOfAsync(applications, application, ct)).ThirdParty)
            throw new InvalidOperationException($"There is no third-party client '{clientId.Value}'.");
        var descriptor = new OpenIddictApplicationDescriptor();
        await applications.PopulateAsync(descriptor, application, ct);
        return (application, descriptor);
    }

    /// <summary><c>null</c> for an application that is not a client of this product (it has no kind).</summary>
    private async Task<OAuthClientDescriptor?> DescribeAsync(object application, CancellationToken ct)
    {
        var descriptor = new OpenIddictApplicationDescriptor();
        await applications.PopulateAsync(descriptor, application, ct);
        if (descriptor.ClientId is not { } id || !descriptor.Properties.TryGetValue(FirstPartyClients.KindProperty, out var stored))
            return null;

        var kind = stored.GetString() == ThirdPartyClients.KindThirdParty ? OAuthClientKind.ThirdParty
            : id == FirstPartyClients.Agent ? OAuthClientKind.FirstPartyAgent : OAuthClientKind.FirstPartyPwa;
        return new OAuthClientDescriptor(new ClientId(id), descriptor.DisplayName ?? id, kind,
            [.. descriptor.RedirectUris.Select(u => u.OriginalString)],
            [.. descriptor.Permissions.Where(p => p.StartsWith(Permissions.Prefixes.Scope, StringComparison.Ordinal))
                .Select(p => p[Permissions.Prefixes.Scope.Length..])],
            descriptor.ConsentType == ConsentTypes.Explicit,
            Date(descriptor, ThirdPartyClients.CreatedAtProperty) ?? DateTimeOffset.MinValue,
            Date(descriptor, ThirdPartyClients.DisabledAtProperty))
        {
            Confidential = descriptor.ClientType == ClientTypes.Confidential,
            SecretRotatedAt = descriptor.ClientType == ClientTypes.Confidential
                ? Date(descriptor, ThirdPartyClients.SecretRotatedAtProperty) ?? Date(descriptor, ThirdPartyClients.CreatedAtProperty)
                : null,
            DisableAudited = descriptor.Properties.ContainsKey(ThirdPartyClients.DisableAuditedProperty),
            CreatedByUserId = descriptor.Properties.TryGetValue(ThirdPartyClients.CreatedByProperty, out var by) ? by.GetGuid() : null,
        };
    }

    private static DateTimeOffset? Date(OpenIddictApplicationDescriptor descriptor, string property) =>
        descriptor.Properties.TryGetValue(property, out var value) ? value.GetDateTimeOffset() : null;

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

    private static (SessionKind Kind, DeviceId? Device, Guid? Grant) ReadProperties(string? properties, string clientId)
    {
        var fallback = clientId is FirstPartyClients.Pwa or FirstPartyClients.Android ? SessionKind.Pwa : clientId == FirstPartyClients.Agent ? SessionKind.Device : SessionKind.OAuthClient;
        if (string.IsNullOrEmpty(properties))
            return (fallback, null, null);

        using var document = JsonDocument.Parse(properties);
        var kind = document.RootElement.TryGetProperty(SessionClaims.KindProperty, out var k) ? SessionClaims.ParseKind(k.GetString()) : null;
        DeviceId? device = document.RootElement.TryGetProperty(SessionClaims.DeviceProperty, out var d) && Guid.TryParse(d.GetString(), out var id)
            ? new DeviceId(id)
            : null;
        Guid? grant = document.RootElement.TryGetProperty(SessionClaims.GrantProperty, out var g) && Guid.TryParse(g.GetString(), out var grantId)
            ? grantId
            : null;
        return (kind ?? fallback, device, grant);
    }
}
