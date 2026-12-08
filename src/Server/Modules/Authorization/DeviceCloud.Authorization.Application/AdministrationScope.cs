using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Authorization.Application;

/// <summary>
/// <see cref="IAdministrationScope"/> (authorization.md 3.3, issue 0079). The assignment of a user covers their Spaces only while that user has role
/// <c>user</c>, and the Spaces of the user are read from Storage on each call: nothing about them is stored (Q53).
/// </summary>
public sealed class AdministrationScope(
    IStorageQueries storage,
    IIdentityQueries identity,
    IAdminAssignmentRepository assignments,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationRequestCache cache) : IAdministrationScope
{
    public async Task<bool> CanAdministerSpaceAsync(CurrentPrincipal principal, Guid spaceId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!IsInteractive(principal))
            return false;
        if (principal.Role == GlobalRole.Superadmin)
            return true;
        if (principal.Role != GlobalRole.Admin)
            return false;

        if (await cache.GetOrAddAsync("assignment", (principal.UserId, AdminTargetType.Space, spaceId),
                () => assignments.ExistsAsync(principal.UserId, AssignmentTarget.Space(spaceId), ct)))
            return true;

        var space = await storage.GetSpaceSummaryAsync(spaceId, ct);
        return space is not null && await IsAssignedUserAsync(principal.UserId, space.OwnerUserId, ct);
    }

    public async Task<bool> CanManageUserAsync(CurrentPrincipal principal, Guid userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!IsInteractive(principal))
            return false;
        if (principal.Role == GlobalRole.Superadmin)
            return true;
        return principal.Role == GlobalRole.Admin && await IsAssignedUserAsync(principal.UserId, userId, ct);
    }

    public async Task<AdministrationScopeSnapshot> GetScopeAsync(Guid adminUserId, CancellationToken ct)
    {
        if (await identity.GetUserSummaryAsync(adminUserId, ct) is not { Role: GlobalRole.Admin })
            return AdministrationScopeSnapshot.Empty;

        var stored = await unitOfWork.ReadSnapshotAsync(token => assignments.GetScopeAsync(adminUserId, token), ct);
        var users = new List<Guid>();
        foreach (var userId in stored.UserIds)
            if (await identity.GetUserSummaryAsync(userId, ct) is { Role: GlobalRole.User })
                users.Add(userId);

        var spaces = new HashSet<Guid>(await storage.ListSpaceIdsOwnedByAsync(users, ct));
        foreach (var spaceId in stored.SpaceIds)
            if (await storage.GetSpaceSummaryAsync(spaceId, ct) is { State: StorageSpaceState.Active })
                spaces.Add(spaceId);

        return new AdministrationScopeSnapshot(spaces.Order().ToList(), users.Order().ToList());
    }

    /// <summary>Interactive sessions only: never a Token, an OAuth client Session or a Device (ADR-0023).</summary>
    private static bool IsInteractive(CurrentPrincipal p) =>
        p.Type == PrincipalType.User && (p.SessionKind is null || p.SessionKind == SessionKind.Pwa);

    private async Task<bool> IsAssignedUserAsync(Guid admin, Guid userId, CancellationToken ct)
    {
        var isUser = await cache.GetOrAddAsync("owner-role", userId,
            async () => await identity.GetUserSummaryAsync(userId, ct) is { Role: GlobalRole.User });
        return isUser && await cache.GetOrAddAsync("assignment", (admin, AdminTargetType.User, userId),
            () => assignments.ExistsAsync(admin, AssignmentTarget.User(userId), ct));
    }
}
