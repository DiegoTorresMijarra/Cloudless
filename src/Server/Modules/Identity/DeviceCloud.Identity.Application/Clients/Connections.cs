using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Storage.Contracts;

#pragma warning disable CS9113 // skeleton

namespace DeviceCloud.Identity.Application.Clients;

public sealed record ConnectionClientView(string ClientId, string DisplayName, string RedirectHost);

/// <summary>One AI connection of the signed-in user (identity.md 15.5).</summary>
public sealed record ConnectionView(Guid GrantId, ConnectionClientView Client, IReadOnlyList<Guid> ScopeNodeIds, IReadOnlyList<string> ScopeActions,
    IReadOnlyList<ConsentNodeView> Nodes, bool RequireOutOfBandApproval, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? LastUsedAt,
    int ActiveSessions, int Version);

public sealed record UpdateConnectionResult(string? ErrorCode, int Version = 0, Guid? NodeId = null);

public sealed class ListConnections(IClientGrantRepository grants, IIdentityProvider provider, IUserRepository users, IStorageQueries storage,
    IAuthorizationService authorization)
{
    public Task<IReadOnlyList<ConnectionView>> ExecuteAsync(UserId user, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ConnectionView>>([]);
}

public sealed class UpdateConnection(IClientGrantRepository grants, ApproveClientGrant approve, IAuditLog audit, TimeProvider clock)
{
    public Task<UpdateConnectionResult> ExecuteAsync(UserId user, Guid grantId, ConsentScope scope, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(new UpdateConnectionResult(null));
}

public sealed class RevokeConnection(IClientGrantRepository grants, RevokeClientGrant revoke, IAuditLog audit, TimeProvider clock)
{
    public Task<string?> ExecuteAsync(UserId user, Guid grantId, string? sourceAddress, CancellationToken ct) => Task.FromResult<string?>(null);
}
