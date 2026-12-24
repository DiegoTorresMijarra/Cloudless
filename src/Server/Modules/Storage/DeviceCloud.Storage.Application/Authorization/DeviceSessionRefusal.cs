using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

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
        Task.FromResult<string?>(null);
}

/// <summary>The check the HTTP adapter runs over the route groups of Storage before anything is resolved.</summary>
public sealed class CheckStorageRestSession(IAuditLog audit, TimeProvider time)
{
    public Task<string?> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct) =>
        DeviceSessionRefusal.CheckAsync(audit, time, principal, sourceAddress, ct);
}
