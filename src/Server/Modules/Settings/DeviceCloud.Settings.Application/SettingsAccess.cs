using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Settings.Contracts;

namespace DeviceCloud.Settings.Application;

/// <summary>The policy of every Settings operation: the superadmin in a Pwa Session (settings.md 6).</summary>
public sealed class SettingsAccess(IAuditLog audit, TimeProvider clock)
{
    /// <summary><c>null</c> when the principal passes; otherwise the error code, and the denial is audited.</summary>
    public async Task<string?> CheckAsync(CurrentPrincipal principal, string operation, string? sourceAddress, CancellationToken ct)
    {
        var code = Refusal(principal);
        if (code is null)
            return null;

        var auditPrincipal = principal.Type switch
        {
            PrincipalType.Device => AuditPrincipal.Device(principal.PrincipalId, principal.UserId),
            PrincipalType.Token => AuditPrincipal.Token(principal.PrincipalId, principal.UserId),
            _ => AuditPrincipal.User(principal.UserId),
        };
        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), auditPrincipal, SettingsAuditActions.AccessDenied, AuditOutcome.Denied,
            null, null, new Dictionary<string, string> { ["reason"] = code, ["operation"] = operation }, sourceAddress), ct);
        return code;
    }

    private static string? Refusal(CurrentPrincipal principal)
    {
        if (principal.Type != PrincipalType.User || principal.SessionKind != SessionKind.Pwa)
            return principal.Type == PrincipalType.Device
                ? SettingsErrorCodes.SessionKindNotAllowed
                : SettingsErrorCodes.InteractiveSessionRequired;
        return principal.Role == GlobalRole.Superadmin ? null : SettingsErrorCodes.SuperadminRequired;
    }
}
