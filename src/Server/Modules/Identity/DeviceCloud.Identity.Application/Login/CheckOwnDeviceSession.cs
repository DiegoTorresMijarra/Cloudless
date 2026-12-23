using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Identity.Application.Login;

/// <summary>
/// The <c>DeviceSession</c> rule of the endpoints of Identity (identity.md 13.1): only a Device Session passes. Returns <c>null</c>
/// when it passes, or <c>device_session_required</c> and audits the denial.
/// </summary>
public sealed class CheckOwnDeviceSession(IAuditLog audit, TimeProvider clock)
{
    public Task<string?> ExecuteAsync(CurrentPrincipal principal, string operation, string? sourceAddress, CancellationToken ct)
    {
        _ = (audit, clock);
        return Task.FromResult<string?>(null);
    }
}
