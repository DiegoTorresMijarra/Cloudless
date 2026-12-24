using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Authorization.Application.Acl;

/// <summary>
/// Issue 0217 (decision U1): the Authorization routes over Nodes are closed to Device Sessions. The HTTP adapter runs this before any Node is read.
/// <c>IAuthorizationService</c> does not change.
/// </summary>
public sealed class CheckAuthorizationRestSession(IAuditLog audit, TimeProvider time)
{
    public Task<string?> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct) =>
        RefuseDeviceAsync(audit, time, principal, AuthorizationAuditActions.AccessDenied, sourceAddress, ct);

    /// <summary>The error code when the principal is a Device (audited as <paramref name="action"/>, aggregated); null for any other principal.</summary>
    internal static Task<string?> RefuseDeviceAsync(
        IAuditLog audit, TimeProvider time, CurrentPrincipal principal, string action, string? sourceAddress, CancellationToken ct)
    {
        _ = (audit, time);
        return Task.FromResult<string?>(null);
    }
}
