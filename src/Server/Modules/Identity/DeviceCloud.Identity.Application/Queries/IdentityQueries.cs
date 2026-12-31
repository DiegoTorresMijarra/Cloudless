using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;
using DomainRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Identity.Application.Queries;

/// <summary>Implementation of <see cref="IIdentityQueries"/> (issue 0048): read-only, maps the domain to the types of Contracts.</summary>
public sealed class IdentityQueries(IUserRepository users, IDeviceRepository devices, IDeviceDirectory directory, IIdentityProvider provider,
    ITokenStore tokens, TimeProvider clock, IClientGrantRepository grants) : IIdentityQueries
{
    /// <summary>Largest page a consumer can ask for.</summary>
    public const int MaxTake = 500;

    public async Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) =>
        await users.GetUntrackedAsync(new UserId(userId), ct) is { } user ? ToSummary(user) : null;

    public async Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) =>
        await users.GetUntrackedAsync(new UserId(userId), ct) is { Status: UserStatus.Active };

    public async Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) =>
        (await provider.ListSessionsAsync(new SessionQuery { SessionId = new SessionId(sessionId), Status = SessionStatus.Active }, ct)).Count == 1;

    /// <summary>Who an AI credential acts as now; <c>null</c> when it, or its user, is no longer usable.</summary>
    public async Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct)
    {
        if (credential.Type == AiCredentialType.ClientGrant) return await GrantPrincipalAsync(new ClientGrantId(credential.Id), ct);
        if (credential.Type != AiCredentialType.Token) return null;
        if (await tokens.FindByIdAsync(new TokenId(credential.Id), ct) is not { Kind: TokenKind.Ai } token || !token.IsUsable(clock.GetUtcNow()))
            return null;
        if (await users.GetUntrackedAsync(token.OwnerUserId, ct) is not { Status: UserStatus.Active } owner) return null;

        return new CurrentPrincipal(PrincipalType.Token, token.Id.Value, owner.Id.Value, UserManagementSupport.ToContracts(owner.Role),
            new Contracts.TokenScope(token.Scope.ScopeNodeIds, [.. token.Scope.ScopeActions.Select(a => a.Value)]), null, null)
        {
            TokenKind = TokenCredentialKind.Ai,
            CredentialExpiresAt = token.ExpiresAt,
            RequireOutOfBandApproval = token.RequireOutOfBandApproval,
        };
    }

    public async Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct)
    {
        if (credential.Type == AiCredentialType.Token) return (await tokens.FindByIdAsync(new TokenId(credential.Id), ct))?.Name;
        if (credential.Type != AiCredentialType.ClientGrant || await grants.GetAsync(new ClientGrantId(credential.Id), ct) is not { } grant)
            return null;

        return (await provider.ListClientsAsync(ct)).FirstOrDefault(c => c.ClientId.Value == grant.ClientId)?.DisplayName;
    }

    private async Task<CurrentPrincipal?> GrantPrincipalAsync(ClientGrantId id, CancellationToken ct)
    {
        if (await grants.GetAsync(id, ct) is not { IsRevoked: false } grant) return null;
        if (await users.GetUntrackedAsync(grant.UserId, ct) is not { Status: UserStatus.Active } user) return null;
        // A disabling of the client cut halfway leaves the grant alive: the client has to be able to act as an AI still.
        if (!(await provider.ListClientsAsync(ct)).Any(c => c.ClientId.Value == grant.ClientId && c.DisabledAt is null
                && c.AllowedScopes.Contains(McpResources.Scope))) return null;

        return new CurrentPrincipal(PrincipalType.User, user.Id.Value, user.Id.Value, UserManagementSupport.ToContracts(user.Role),
            new Contracts.TokenScope(grant.Scope.ScopeNodeIds, [.. grant.Scope.ScopeActions.Select(a => a.Value)]), null, SessionKind.OAuthClient)
        {
            ClientId = grant.ClientId,
            GrantId = grant.Id.Value,
            RequireOutOfBandApproval = grant.RequireOutOfBandApproval,
        };
    }

    public async Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) =>
        await devices.GetAsync(new DeviceId(deviceId), ct) is { } device ? device.UserId.Value : null;

    public async Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) =>
        await devices.GetAsync(new DeviceId(deviceId), ct) is { } device ? ToSummary(device) : null;

    public async Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct)
    {
        var query = new UserQuery(
            filter.Role is { } role ? ToDomain(role) : null,
            filter.Status is { } status ? (UserStatus)(int)status : null,
            Math.Max(0, filter.Skip), Math.Clamp(filter.Take, 0, MaxTake), null,
            filter.CreatedByUserId is { } creator ? new UserId(creator) : null);
        return (await users.ListAsync(query, ct)).Select(ToSummary).ToList();
    }

    public async Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) =>
        (await directory.ListNotRevokedAsync(Math.Max(0, skip), Math.Clamp(take, 0, MaxTake), ct)).Select(ToSummary).ToList();

    public async Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) =>
        (await directory.ListAllAsync(Math.Max(0, skip), Math.Clamp(take, 0, MaxTake), ct)).Select(ToSummary).ToList();

    private static IdentityUserSummary ToSummary(User user) =>
        new(user.Id.Value, user.UserName.Value, user.DisplayName, UserManagementSupport.ToContracts(user.Role),
            (IdentityUserStatus)(int)user.Status, user.CreatedByUserId?.Value);

    private static IdentityDeviceSummary ToSummary(Device device) =>
        new(device.Id.Value, device.UserId.Value, device.Name, (IdentityDevicePlatform)(int)device.Platform, (IdentityDeviceStatus)(int)device.Status, device.RelinkedAt);

    private static DomainRole ToDomain(ContractsRole role) => role switch
    {
        ContractsRole.Superadmin => DomainRole.Superadmin,
        ContractsRole.Admin => DomainRole.Admin,
        _ => DomainRole.User,
    };
}
