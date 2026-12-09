using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Authorization.Contracts;

/// <summary>
/// The Spaces and users an admin manages (authorization.md 3.3). <see cref="SpaceIds"/> are the Spaces assigned explicitly united with the active Spaces
/// whose current owner is an assigned user (Q53, computed on the call); <see cref="UserIds"/> are the assigned users who still have role <c>user</c>.
/// </summary>
public sealed record AdministrationScopeSnapshot(IReadOnlyList<Guid> SpaceIds, IReadOnlyList<Guid> UserIds)
{
    public static AdministrationScopeSnapshot Empty { get; } = new([], []);
}

/// <summary>
/// Scope of the admin for Identity (user management) and Storage (global operations on Spaces). It needs an interactive session
/// (<c>Pwa</c>): the scope never applies to Tokens, OAuth client Sessions or Devices (ADR-0023). It does not replace the role rules of Identity.
/// </summary>
public interface IAdministrationScope
{
    /// <summary>The superadmin, or an admin with the Space assigned (explicitly or, dynamically, through its current owner assigned as a user; Q53).</summary>
    Task<bool> CanAdministerSpaceAsync(CurrentPrincipal principal, Guid spaceId, CancellationToken ct);

    /// <summary>The superadmin, or an admin with an assignment over a user whose current role is <c>user</c>.</summary>
    Task<bool> CanManageUserAsync(CurrentPrincipal principal, Guid userId, CancellationToken ct);

    /// <summary>Empty if the user is not an admin. Only <c>Active</c> Spaces.</summary>
    Task<AdministrationScopeSnapshot> GetScopeAsync(Guid adminUserId, CancellationToken ct);
}
