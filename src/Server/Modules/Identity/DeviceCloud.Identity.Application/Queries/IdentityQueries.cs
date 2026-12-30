using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;
using DomainRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Identity.Application.Queries;

/// <summary>Implementation of <see cref="IIdentityQueries"/> (issue 0048): read-only, maps the domain to the types of Contracts.</summary>
public sealed class IdentityQueries(IUserRepository users, IDeviceRepository devices, IDeviceDirectory directory, IIdentityProvider provider,
    ITokenStore tokens, TimeProvider clock) : IIdentityQueries
{
    /// <summary>Largest page a consumer can ask for.</summary>
    public const int MaxTake = 500;

    public async Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) =>
        await users.GetUntrackedAsync(new UserId(userId), ct) is { } user ? ToSummary(user) : null;

    public async Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) =>
        await users.GetUntrackedAsync(new UserId(userId), ct) is { Status: UserStatus.Active };

    public async Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) =>
        (await provider.ListSessionsAsync(new SessionQuery { SessionId = new SessionId(sessionId), Status = SessionStatus.Active }, ct)).Count == 1;

    /// <summary>Client grants have no principal until they are stored (issue 0259).</summary>
    public async Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct)
    {
        if (credential.Type != AiCredentialType.Token) return null;
        if (await tokens.FindByIdAsync(new TokenId(credential.Id), ct) is not { Kind: TokenKind.Ai } token || !token.IsUsable(clock.GetUtcNow()))
            return null;
        if (await users.GetUntrackedAsync(token.OwnerUserId, ct) is not { Status: UserStatus.Active } owner) return null;

        // Until a Token stores its own option (0259), an ai Token requires out of band approval, which is its default (U3).
        return new CurrentPrincipal(PrincipalType.Token, token.Id.Value, owner.Id.Value, UserManagementSupport.ToContracts(owner.Role),
            new Contracts.TokenScope(token.Scope.ScopeNodeIds, [.. token.Scope.ScopeActions.Select(a => a.Value)]), null, null)
        {
            TokenKind = TokenCredentialKind.Ai,
            CredentialExpiresAt = token.ExpiresAt,
            RequireOutOfBandApproval = true,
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
