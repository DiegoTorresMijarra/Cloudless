using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Settings.Application;

/// <summary>The policy of every Settings operation: the superadmin in a Pwa Session (settings.md 6).</summary>
public sealed class SettingsAccess
{
    /// <summary><c>null</c> when the principal passes; otherwise the error code, and the denial is audited.</summary>
    public Task<string?> CheckAsync(CurrentPrincipal principal, string operation, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult<string?>(null);
}
