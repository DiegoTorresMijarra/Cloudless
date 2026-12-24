using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Storage.Application.Authorization;

/// <summary>
/// Issue 0217 (decision U1, storage.md 13.1): the REST API of Storage is closed to Device Sessions. The agent works through the Backup protocol and
/// the upload adapters, whose facades keep accepting a Device; only the use cases that nothing but the REST API calls refuse it.
/// </summary>
public static class DeviceSessionRefusal
{
    /// <summary>
    /// The error code for a Device principal, or null. The denial is audited without Node or target: it is decided before any of them is read, so
    /// it reveals nothing, and repeated attempts aggregate into one entry.
    /// </summary>
    public static Task<string?> CheckAsync(IAuditLog audit, TimeProvider time, CurrentPrincipal principal, string? sourceAddress, CancellationToken ct) =>
        principal.Type != PrincipalType.Device ? Task.FromResult<string?>(null) : Refuse(audit, time, principal, sourceAddress, ct);

    private static async Task<string?> Refuse(IAuditLog audit, TimeProvider time, CurrentPrincipal principal, string? sourceAddress, CancellationToken ct)
    {
        var code = StorageAuthorizationErrorCodes.SessionKindNotAllowed;
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.AccessDenied,
            AuditOutcome.Denied, null, null, new Dictionary<string, string> { ["reason"] = code }, sourceAddress), ct);
        return code;
    }
}

/// <summary>The check the HTTP adapter runs over the route groups of Storage before anything is resolved.</summary>
public sealed class CheckStorageRestSession(IAuditLog audit, TimeProvider time)
{
    public Task<string?> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct) =>
        DeviceSessionRefusal.CheckAsync(audit, time, principal, sourceAddress, ct);
}
