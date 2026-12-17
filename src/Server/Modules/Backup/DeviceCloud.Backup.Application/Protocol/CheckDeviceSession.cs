using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Protocol;

/// <summary>
/// The <c>DeviceSession</c> rule of the backup protocol (protocolo-backup.md section 2): only a Device Session passes.
/// Returns <c>null</c> when it passes, or <see cref="DeviceSessionRequiredCode"/> and audits the denial as <c>backup.access.denied</c>.
/// </summary>
public sealed class CheckDeviceSession(IAuditLog audit, TimeProvider clock)
{
    /// <summary>Wire value of <c>ProtocolErrorCodes.DeviceSessionRequired</c> (the Application layer does not reference the shared wire contracts).</summary>
    public const string DeviceSessionRequiredCode = "device_session_required";

    public async Task<string?> ExecuteAsync(CurrentPrincipal principal, string operation, string? sourceAddress, CancellationToken ct)
    {
        if (principal.Type == PrincipalType.Device && principal.SessionKind == SessionKind.Device)
            return null;

        var auditPrincipal = principal.Type switch
        {
            PrincipalType.Device => AuditPrincipal.Device(principal.PrincipalId, principal.UserId),
            PrincipalType.Token => AuditPrincipal.Token(principal.PrincipalId, principal.UserId),
            _ => AuditPrincipal.User(principal.UserId),
        };
        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), auditPrincipal, BackupAuditActions.AccessDenied, AuditOutcome.Denied,
            null, null, new Dictionary<string, string> { ["reason"] = DeviceSessionRequiredCode, ["operation"] = operation }, sourceAddress), ct);
        return DeviceSessionRequiredCode;
    }
}
