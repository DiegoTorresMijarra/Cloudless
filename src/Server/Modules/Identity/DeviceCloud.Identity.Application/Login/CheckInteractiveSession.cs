using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Application.Login;

/// <summary>
/// The <c>InteractiveSession</c> rule (D2): only a Pwa Session passes. Returns <c>null</c> when it passes, or the error code
/// (<c>session_kind_not_allowed</c> for a Device, <c>interactive_session_required</c> for a Token or an OAuthClient) and audits the denial.
/// </summary>
public sealed class CheckInteractiveSession(IAuditLog audit, TimeProvider clock)
{
    public async Task<string?> ExecuteAsync(CurrentPrincipal principal, string operation, string? sourceAddress, CancellationToken ct)
    {
        if (principal.Type == PrincipalType.User && principal.SessionKind == SessionKind.Pwa)
            return null;

        var code = principal.Type == PrincipalType.Device
            ? IdentityErrorCodes.SessionKindNotAllowed
            : IdentityErrorCodes.InteractiveSessionRequired;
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
