using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Identity.Application.Clients;

/// <summary>A client did not authenticate at the token or revocation endpoint (identity.md 15.9).</summary>
#pragma warning disable CS9113 // skeleton
public sealed class RecordClientAuthenticationFailure(IIdentityProvider provider, IAuditLog audit, TimeProvider clock)
{
    public Task ExecuteAsync(string? clientId, string? sourceAddress) => Task.CompletedTask;
}
