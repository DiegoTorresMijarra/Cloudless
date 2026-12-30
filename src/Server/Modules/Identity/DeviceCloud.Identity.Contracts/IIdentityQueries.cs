namespace DeviceCloud.Identity.Contracts;

/// <summary>Status of a user as other modules see it. Same values as the domain enum, which Contracts cannot reference.</summary>
public enum IdentityUserStatus { PendingActivation = 0, Active = 1, Deactivated = 2 }

/// <summary>Status of a Device: <c>Revoked</c> if revoked, <c>RelinkRequired</c> if it has no credential, else <c>Active</c>.</summary>
public enum IdentityDeviceStatus { Active = 0, RelinkRequired = 1, Revoked = 2 }

/// <summary>Platform of a Device.</summary>
public enum IdentityDevicePlatform { Android = 0, Windows = 1, Linux = 2 }

/// <summary>A user as seen by other modules (identity.md 3.4).</summary>
public sealed record IdentityUserSummary(Guid Id, string UserName, string DisplayName, GlobalRole Role, IdentityUserStatus Status, Guid? CreatedByUserId);

/// <summary>A Device as seen by other modules (identity.md 3.4).</summary>
public sealed record IdentityDeviceSummary(Guid Id, Guid UserId, string Name, IdentityDevicePlatform Platform, IdentityDeviceStatus Status, DateTimeOffset? RelinkedAt = null);

/// <summary>Filters of <see cref="IIdentityQueries.ListUsersAsync"/>; they combine with AND. Results are ordered by user name; <c>Take</c> is capped at 500.</summary>
public sealed record IdentityUserFilter(IdentityUserStatus? Status = null, GlobalRole? Role = null, Guid? CreatedByUserId = null, int Skip = 0, int Take = 100);

/// <summary>
/// Read-only facade that other modules inject (identity.md 3.4, issue 0048). It is not reachable over HTTP, so it checks no permission:
/// the caller is a module, not a principal.
/// </summary>
public interface IIdentityQueries
{
    /// <summary>Null if the user does not exist.</summary>
    Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct);

    /// <summary>True only for a user in status <see cref="IdentityUserStatus.Active"/>.</summary>
    Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct);

    /// <summary>True if the Session exists, is not revoked and its user is <see cref="IdentityUserStatus.Active"/> (issue 0141). Read without locks.</summary>
    Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct);

    /// <summary>
    /// The current principal of an AI credential that is still valid (Token of kind <c>ai</c> neither revoked nor expired, or live client
    /// grant; owner <c>Active</c>), else null. A client grant gives a <c>User</c> principal of kind <c>OAuthClient</c> without Session.
    /// </summary>
    Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct);

    /// <summary>
    /// The name a person knows an AI credential by: the name of the Token or the display name of the authorized client. Also for a
    /// revoked or expired Token, a revoked grant and a disabled client; null if it does not exist. Never a secret.
    /// </summary>
    Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct);

    /// <summary>The owner of the Device (also if it is revoked); null if the Device does not exist.</summary>
    Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct);

    /// <summary>Null if the Device does not exist.</summary>
    Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct);

    /// <summary>Users by name, paginated, for the reconciliation of the consumers (also by role and by creator).</summary>
    Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct);

    /// <summary>Devices that are not revoked (<c>Active</c> and <c>RelinkRequired</c>: a Device waiting to relink keeps its DeviceRoot), by link date then id.</summary>
    Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct);

    /// <summary>Every device, the revoked ones included, in the same order as <see cref="ListActiveDevicesAsync"/> (health panel of Backup, issue 0150).</summary>
    Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct);
}
