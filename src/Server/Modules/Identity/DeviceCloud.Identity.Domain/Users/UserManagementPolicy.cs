using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Domain;

public enum UserOperation
{
    UpdateProfile,
    ReissueActivationInvitation,
    IssuePasswordReset,
    Unlock,
    ChangeRole,
    Deactivate,
    Reactivate,
    /// <summary>List or revoke the Tokens a user owns (issue 0031).</summary>
    ManageTokens,
    /// <summary>List, rename or revoke the Devices a user owns (issue 0029).</summary>
    ManageDevices,
    /// <summary>Read the detail of a user (<c>GetUser</c>, issue 0080).</summary>
    View,
}

public readonly record struct UserManagementActor(UserId Id, GlobalRole Role);

public readonly record struct UserManagementTarget(UserId Id, GlobalRole Role, UserStatus Status);

/// <summary>Result of a policy evaluation: allowed, or denied with a code of <see cref="DomainErrorCodes"/>.</summary>
public readonly record struct PolicyDecision(string? DeniedCode)
{
    public static readonly PolicyDecision Allowed = new((string?)null);
    public bool IsAllowed => DeniedCode is null;
    public static PolicyDecision Deny(string code) => new(code);
}

/// <summary>
/// Truth table of who may do what to whom (identity.md 2.3 and Q19/Q20). Pure: the number of active superadmins is
/// received as a parameter. Provisional <c>admin</c> rule until E3: an admin manages only <c>user</c> targets and never
/// changes roles.
/// </summary>
public static class UserManagementPolicy
{
    /// <summary>Whether <paramref name="actor"/> may create a user with <paramref name="newUserRole"/>.</summary>
    public static PolicyDecision EvaluateCreate(GlobalRole actor, GlobalRole newUserRole) => actor switch
    {
        GlobalRole.Superadmin => PolicyDecision.Allowed,
        GlobalRole.Admin when newUserRole == GlobalRole.User => PolicyDecision.Allowed,
        _ => PolicyDecision.Deny(DomainErrorCodes.RoleNotAssignable),
    };

    /// <param name="activeSuperadminCount">How many superadmins are currently <see cref="UserStatus.Active"/>.</param>
    /// <param name="newRole">The role being assigned; required for <see cref="UserOperation.ChangeRole"/>.</param>
    /// <param name="targetAssigned">
    /// Whether the target is assigned to the actor (issue 0080; the Application layer asks <c>IAdministrationScope</c>). Only the <c>admin</c>
    /// actor is judged by it: without assignment it is <c>user_not_manageable</c>. Defaults to true so callers that do not apply it keep their rule.
    /// </param>
    /// <remarks>
    /// Order of the checks: the self-protection rules first (a sole superadmin hitting themselves gets
    /// <c>cannot_change_own_role</c> or <c>cannot_deactivate_self</c>), then last superadmin (defense for the other
    /// paths), then manageability by role.
    /// </remarks>
    public static PolicyDecision Evaluate(UserManagementActor actor, UserManagementTarget target,
        UserOperation operation, int activeSuperadminCount, GlobalRole? newRole = null, bool targetAssigned = true)
    {
        if (operation == UserOperation.ChangeRole && newRole is null)
            throw new ArgumentException("ChangeRole needs the new role.", nameof(newRole));

        var isSelf = actor.Id == target.Id;

        // Self-protection first (user decision): nobody changes their own role or deactivates themselves.
        if (isSelf && operation == UserOperation.ChangeRole)
            return PolicyDecision.Deny(DomainErrorCodes.CannotChangeOwnRole);
        if (isSelf && operation == UserOperation.Deactivate)
            return PolicyDecision.Deny(DomainErrorCodes.CannotDeactivateSelf);

        // The last active superadmin can be neither demoted nor deactivated.
        var wouldRemoveSuperadmin =
            target is { Role: GlobalRole.Superadmin, Status: UserStatus.Active }
            && (operation == UserOperation.Deactivate
                || (operation == UserOperation.ChangeRole && newRole != GlobalRole.Superadmin));
        if (wouldRemoveSuperadmin && activeSuperadminCount <= 1)
            return PolicyDecision.Deny(DomainErrorCodes.LastSuperadmin);

        // Anyone may edit their own profile.
        if (isSelf && operation is UserOperation.UpdateProfile or UserOperation.View)
            return PolicyDecision.Allowed;

        return actor.Role switch
        {
            GlobalRole.Superadmin => PolicyDecision.Allowed,
            GlobalRole.Admin when operation != UserOperation.ChangeRole && target.Role == GlobalRole.User && targetAssigned =>
                PolicyDecision.Allowed,
            _ => PolicyDecision.Deny(DomainErrorCodes.UserNotManageable),
        };
    }
}
