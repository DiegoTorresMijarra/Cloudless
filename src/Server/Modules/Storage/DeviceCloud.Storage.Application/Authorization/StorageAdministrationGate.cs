using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Storage.Application.Authorization;

/// <summary>
/// Policy of the global operations of Storage over the administration scope (issue 0081, authorization.md 7.5 and 12.2; replaces the role-based
/// <see cref="StorageAdministrationPolicy.Evaluate"/> for create, quota, delete and reassign). An interactive Session is needed first; the
/// <c>superadmin</c> manages everything; an <c>admin</c> only what <see cref="IAdministrationScope"/> says (Spaces and users assigned to them,
/// Q52, Q53); any other role manages nothing. The gate is pure: callers audit the denials.
/// </summary>
public sealed class StorageAdministrationGate(IAdministrationScope scope)
{
    /// <summary>Session and role only: may this principal administer anything at all? Checked first, so nothing about users or Spaces leaks to who may not.</summary>
    public ManagementDecision ForRole(CurrentPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Type != PrincipalType.User || principal.SessionKind != SessionKind.Pwa)
            return ManagementDecision.InteractiveSessionRequired;
        return principal.Role is GlobalRole.Superadmin or GlobalRole.Admin ? ManagementDecision.Allowed : ManagementDecision.NotManageable;
    }

    /// <summary>An existing Space: the superadmin always, an admin when it is assigned to them or its owner is.</summary>
    public async Task<ManagementDecision> ForSpaceAsync(CurrentPrincipal principal, Guid spaceId, CancellationToken ct) =>
        ForRole(principal) is var role && role != ManagementDecision.Allowed ? role
        : principal.Role == GlobalRole.Superadmin || await scope.CanAdministerSpaceAsync(principal, spaceId, ct) ? ManagementDecision.Allowed
        : ManagementDecision.NotManageable;

    /// <summary>A user: the superadmin always, an admin when the user is assigned to them.</summary>
    public async Task<ManagementDecision> ForUserAsync(CurrentPrincipal principal, Guid userId, CancellationToken ct) =>
        ForRole(principal) is var role && role != ManagementDecision.Allowed ? role
        : principal.Role == GlobalRole.Superadmin || await scope.CanManageUserAsync(principal, userId, ct) ? ManagementDecision.Allowed
        : ManagementDecision.NotManageable;

    /// <summary>The owner of a Space about to be created: an admin may be the owner themselves or an assigned user.</summary>
    public async Task<ManagementDecision> ForNewSpaceOwnerAsync(CurrentPrincipal principal, Guid ownerUserId, CancellationToken ct) =>
        ForRole(principal) is var role && role != ManagementDecision.Allowed ? role
        : principal.Role == GlobalRole.Superadmin || ownerUserId == principal.UserId || await scope.CanManageUserAsync(principal, ownerUserId, ct)
            ? ManagementDecision.Allowed
            : ManagementDecision.NotManageable;
}
