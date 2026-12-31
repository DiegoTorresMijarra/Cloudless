using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Client registry and Sessions in memory, with the two first-party clients already there.</summary>
internal sealed class FakeIdentityProvider : IIdentityProvider
{
    public List<OAuthClientDescriptor> Clients { get; } =
    [
        new(new ClientId("devicecloud-pwa"), "PWA", OAuthClientKind.FirstPartyPwa, ["https://nube.example.org/auth/callback"], ["openid", "dc.api"], false, DateTimeOffset.MinValue, null),
        new(new ClientId("devicecloud-agent"), "Agent", OAuthClientKind.FirstPartyAgent, [], ["openid", "dc.api"], false, DateTimeOffset.MinValue, null),
    ];

    public const string NewClientId = "0b9e1f6a3c2d4e5f8a7b6c5d4e3f2a1b";

    public List<SessionInfo> Sessions { get; } = [];

    public List<string> Writes { get; } = [];

    public OAuthClientDescriptor AddThirdParty(string id = "third", params string[] redirectUris)
    {
        var client = new OAuthClientDescriptor(new ClientId(id), "Claude Desktop", OAuthClientKind.ThirdParty,
            redirectUris.Length > 0 ? redirectUris : ["http://127.0.0.1/callback"], ["openid", "dc.api"], true, DateTimeOffset.UnixEpoch, null);
        Clients.Add(client);
        return client;
    }

    public Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SessionInfo>>([.. Sessions.Where(s => (query.ClientId is null || s.ClientId == query.ClientId)
            && (query.UserId is null || s.UserId == query.UserId) && (query.Kinds is null || query.Kinds.Contains(s.Kind))
            && (query.Status is null || s.Status == query.Status))]);

    public Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var index = Sessions.FindIndex(s => s.Id == id && s.Status == SessionStatus.Active);
        if (index < 0)
            return Task.FromResult(false);
        Sessions[index] = Sessions[index] with { Status = SessionStatus.Revoked };
        return Task.FromResult(true);
    }

    /// <summary>Runs inside <see cref="DisableClientAsync"/>, to interrupt the caller there.</summary>
    public Action? WhileDisabling { get; set; }

    /// <summary>The next write of a client finds that somebody else wrote it first.</summary>
    public bool ConcurrentWrite { get; set; }

    public Task MarkDisableAuditedAsync(ClientId clientId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var index = Clients.FindIndex(c => c.ClientId == clientId);
        Clients[index] = Clients[index] with { DisableAudited = true };
        return Task.CompletedTask;
    }

    public Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct) => throw new NotSupportedException();

    public Action? AfterRegister { get; set; }

    public OAuthClientRegistration? LastRegistration { get; private set; }

    public Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration registration, CancellationToken ct)
    {
        Writes.Add("register");
        var client = new OAuthClientDescriptor(new ClientId(NewClientId), registration.DisplayName, OAuthClientKind.ThirdParty,
            registration.RedirectUris, registration.AllowedScopes, registration.RequireConsent, DateTimeOffset.UnixEpoch, null)
        {
            Confidential = registration.ClientSecret is not null,
            SecretRotatedAt = registration.ClientSecret is null ? null : DateTimeOffset.UnixEpoch,
        };
        LastRegistration = registration;
        Clients.Add(client);
        AfterRegister?.Invoke();
        return Task.FromResult(client);
    }

    public Task UpdateClientAsync(ClientId clientId, OAuthClientUpdate update, CancellationToken ct)
    {
        if (ConcurrentWrite)
            throw new IdentityConcurrencyException("The client was changed meanwhile.");
        Writes.Add("update");
        var index = Clients.FindIndex(c => c.ClientId == clientId);
        var c = Clients[index];
        Clients[index] = c with
        {
            DisplayName = update.DisplayName ?? c.DisplayName,
            RedirectUris = update.RedirectUris ?? c.RedirectUris,
            AllowedScopes = update.AllowedScopes ?? c.AllowedScopes,
        };
        return Task.CompletedTask;
    }

    /// <summary>The secret stored by the last rotation.</summary>
    public string? RotatedSecret { get; private set; }

    /// <summary>Runs once the rotation is stored, to interrupt the caller there.</summary>
    public Action? AfterRotate { get; set; }

    public Task<ClientSecretRotation> RotateClientSecretAsync(ClientId clientId, string secret, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ConcurrentWrite)
            throw new IdentityConcurrencyException("The client was changed meanwhile.");
        Writes.Add("rotate");
        RotatedSecret = secret;
        var at = DateTimeOffset.UnixEpoch.AddDays(1);
        var index = Clients.FindIndex(c => c.ClientId == clientId);
        Clients[index] = Clients[index] with { SecretRotatedAt = at };
        List<SessionInfo> revoked = [];
        for (var i = 0; i < Sessions.Count; i++)
        {
            if (Sessions[i].ClientId != clientId || Sessions[i].Status != SessionStatus.Active)
                continue;
            revoked.Add(Sessions[i]);
            Sessions[i] = Sessions[i] with { Status = SessionStatus.Revoked };
        }
        AfterRotate?.Invoke();
        return Task.FromResult(new ClientSecretRotation(at, revoked));
    }

    public Task DisableClientAsync(ClientId clientId, CancellationToken ct)
    {
        Writes.Add("disable");
        WhileDisabling?.Invoke();
        var index = Clients.FindIndex(c => c.ClientId == clientId);
        Clients[index] = Clients[index] with { DisabledAt = DateTimeOffset.UnixEpoch };
        for (var i = 0; i < Sessions.Count; i++)
            if (Sessions[i].ClientId == clientId)
                Sessions[i] = Sessions[i] with { Status = SessionStatus.Revoked };
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<OAuthClientDescriptor>>([.. Clients]);
}
