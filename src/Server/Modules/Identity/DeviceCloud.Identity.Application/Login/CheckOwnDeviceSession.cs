using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Identity.Application.Login;

/// <summary>
/// The <c>DeviceSession</c> rule of the endpoints of Identity (identity.md 13.1): only a Device Session passes. Returns <c>null</c>
/// when it passes, or <c>device_session_required</c> and audits the denial.
/// </summary>
public sealed class CheckOwnDeviceSession(IAuditLog audit, TimeProvider clock)
{
    public async Task<string?> ExecuteAsync(CurrentPrincipal principal, string operation, string? sourceAddress, CancellationToken ct)
    {
        if (principal is { Type: PrincipalType.Device, SessionKind: SessionKind.Device, SessionId: not null })
            return null;

        const string code = IdentityErrorCodes.DeviceSessionRequired;
        var auditPrincipal = principal.Type switch
        {
            PrincipalType.Device => AuditPrincipal.Device(principal.PrincipalId, principal.UserId),
            PrincipalType.Token => AuditPrincipal.Token(principal.PrincipalId, principal.UserId),
            _ => AuditPrincipal.User(principal.UserId),
        };
        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), auditPrincipal, IdentityAuditActions.AccessDenied, AuditOutcome.Denied,
            null, null, new Dictionary<string, string> { ["reason"] = code, ["operation"] = operation }, sourceAddress), ct);
        return code;
    }
}
