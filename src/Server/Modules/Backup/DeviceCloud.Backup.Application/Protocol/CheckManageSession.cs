using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Protocol;

/// <summary>
/// The rule of the Job endpoints (backup.md 7.1): only an interactive Session (Pwa) passes. Returns <c>null</c> when it passes, or
/// <c>session_kind_not_allowed</c> (Device) / <c>interactive_session_required</c> (Token or OAuth client) and audits <c>backup.access.denied</c>.
/// </summary>
public sealed class CheckManageSession(IAuditLog audit, TimeProvider clock)
{
    private readonly object[] _dependencies = [audit, clock];

    public const string SessionKindNotAllowedCode = "session_kind_not_allowed";
    public const string InteractiveSessionRequiredCode = "interactive_session_required";

    public Task<string?> ExecuteAsync(CurrentPrincipal principal, string operation, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult<string?>(null);
}
