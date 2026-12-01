using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Storage.Application.Authorization;

public enum ManagementDecision { Allowed, InteractiveSessionRequired, NotManageable }

/// <summary>
/// Policy of the global operations of Storage (create Spaces, quotas, change owner, delete Spaces, reassign a user's Spaces), which do not depend
/// on a Node (storage.md 5.1, decision local): they need an interactive Session and a global role. <c>superadmin</c> over everything;
/// <c>admin</c> over their own Spaces and over those of users with role <c>user</c>. E3 swaps it for <c>IAdministrationScope</c> (0081, 0082).
/// </summary>
public static class StorageAdministrationPolicy
{
    public const string InteractiveSessionRequiredCode = "interactive_session_required";

    /// <param name="ownerUserId">Owner of the Space (or the user being managed).</param>
    /// <param name="ownerRole">Global role of that owner.</param>
    public static ManagementDecision Evaluate(CurrentPrincipal principal, Guid ownerUserId, GlobalRole ownerRole)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Type != PrincipalType.User || principal.SessionKind != SessionKind.Pwa)
            return ManagementDecision.InteractiveSessionRequired;

        return principal.Role switch
        {
            GlobalRole.Superadmin => ManagementDecision.Allowed,
            GlobalRole.Admin when ownerUserId == principal.UserId || ownerRole == GlobalRole.User => ManagementDecision.Allowed,
            _ => ManagementDecision.NotManageable,
        };
    }

    /// <summary>Error code of a refusal: <c>space_not_manageable</c> or <c>user_not_manageable</c>, or <c>interactive_session_required</c>.</summary>
    public static string ErrorCode(ManagementDecision decision, bool forSpace) => decision switch
    {
        ManagementDecision.InteractiveSessionRequired => InteractiveSessionRequiredCode,
        ManagementDecision.NotManageable => forSpace ? StorageAuthorizationErrorCodes.SpaceNotManageable : StorageAuthorizationErrorCodes.UserNotManageable,
        _ => throw new ArgumentOutOfRangeException(nameof(decision), decision, "Allowed has no error code."),
    };
}
