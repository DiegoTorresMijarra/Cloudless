using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Unit.Tests.Identity;

internal sealed class FakeClientGrants : IClientGrantRepository
{
    public List<ClientGrant> Stored { get; } = [];

    public ClientGrant Seed(UserId user, ClientId client, DateTimeOffset now, Guid[]? nodes = null, string[]? actions = null)
    {
        var grant = ClientGrant.Create(ClientGrantId.New(), user, client.Value, nodes ?? [Guid.NewGuid()], actions ?? ["read"],
            ["dc.mcp"], requireOutOfBandApproval: true, maxNodes: 50, now);
        Stored.Add(grant);
        return grant;
    }

    /// <summary>Runs right after a grant is stored, to force what happens at that instant.</summary>
    public Action? OnSaved { get; set; }

    /// <summary>Runs right before an update is written, to force what happens at that instant.</summary>
    public Action? OnUpdating { get; set; }

    public int Touches { get; private set; }

    public Task<ClientGrant?> GetAsync(ClientGrantId id, CancellationToken ct) => Task.FromResult(Stored.SingleOrDefault(g => g.Id == id));

    public Task<ClientGrant?> GetActiveAsync(UserId userId, string clientId, CancellationToken ct) =>
        Task.FromResult(Stored.SingleOrDefault(g => g.UserId == userId && g.ClientId == clientId && !g.IsRevoked));

    public Task<IReadOnlyList<ClientGrant>> ListActiveByUserAsync(UserId userId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ClientGrant>>([.. Stored.Where(g => g.UserId == userId && !g.IsRevoked)]);

    public Task<IReadOnlyList<ClientGrant>> ListToRevokeByClientAsync(string clientId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ClientGrant>>([.. Stored.Where(g => g.ClientId == clientId && (!g.IsRevoked || g.RevocationAuditedAt is null))]);

    public async Task<bool> AddAsync(ClientGrant grant, CancellationToken ct)
    {
        if (await GetActiveAsync(grant.UserId, grant.ClientId, ct) is not null) return false;
        Stored.Add(grant);
        OnSaved?.Invoke();
        return true;
    }

    public Task<bool> UpdateIfVersionAsync(ClientGrant grant, int expectedVersion, CancellationToken ct)
    {
        OnUpdating?.Invoke();
        return Task.FromResult(!grant.IsRevoked);
    }

    public Task<bool> RevokeAsync(ClientGrantId id, UserId by, DateTimeOffset now, CancellationToken ct)
    {
        if (Stored.SingleOrDefault(g => g.Id == id) is not { IsRevoked: false } grant) return Task.FromResult(false);
        typeof(ClientGrant).GetProperty(nameof(ClientGrant.RevokedAt))!.SetValue(grant, now);
        typeof(ClientGrant).GetProperty(nameof(ClientGrant.RevokedByUserId))!.SetValue(grant, by);
        return Task.FromResult(true);
    }

    public Task MarkRevocationAuditedAsync(ClientGrantId id, DateTimeOffset now, CancellationToken ct)
    {
        typeof(ClientGrant).GetProperty(nameof(ClientGrant.RevocationAuditedAt))!.SetValue(Stored.Single(g => g.Id == id), now);
        return Task.CompletedTask;
    }

    public Task TouchLastUsedAsync(ClientGrantId id, DateTimeOffset now, CancellationToken ct)
    {
        Touches++;
        typeof(ClientGrant).GetProperty(nameof(ClientGrant.LastUsedAt))!.SetValue(Stored.Single(g => g.Id == id), now);
        return Task.CompletedTask;
    }
}

internal sealed class FakeGrantEvents : IIdentityEventPublisher
{
    public List<IIdentityEvent> Published { get; } = [];

    public Task PublishAsync(IIdentityEvent integrationEvent, CancellationToken ct)
    {
        Published.Add(integrationEvent);
        return Task.CompletedTask;
    }
}
