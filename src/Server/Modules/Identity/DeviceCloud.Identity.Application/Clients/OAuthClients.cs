#pragma warning disable CS9113 // skeleton (red commit): the parameters are used by the implementation
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Identity.Application.Clients;

/// <summary>A client as the administration screens show it. <c>CreatedAt</c> is <c>null</c> for first-party clients.</summary>
public sealed record OAuthClientView(string ClientId, string DisplayName, string Kind, IReadOnlyList<string> RedirectUris,
    IReadOnlyList<string> AllowedScopes, DateTimeOffset? CreatedAt, DateTimeOffset? DisabledAt);

public sealed record RegisterOAuthClientResult(string? ErrorCode, string? ClientId);

public sealed record ListOAuthClientsResult(string? ErrorCode, IReadOnlyList<OAuthClientView> Clients);

public sealed class RegisterOAuthClient(IIdentityProvider provider, CheckGlobalRole roles, IAuditLog audit, TimeProvider clock)
{
    public Task<RegisterOAuthClientResult> ExecuteAsync(CurrentPrincipal actor, string? displayName, IReadOnlyList<string>? redirectUris,
        IReadOnlyList<string>? allowedScopes, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(new RegisterOAuthClientResult(null, null));
}

public sealed class UpdateOAuthClient(IIdentityProvider provider, CheckGlobalRole roles, IAuditLog audit, TimeProvider clock)
{
    public Task<string?> ExecuteAsync(CurrentPrincipal actor, string clientId, string? displayName, IReadOnlyList<string>? redirectUris,
        IReadOnlyList<string>? allowedScopes, string? sourceAddress, CancellationToken ct) => Task.FromResult<string?>(null);
}

public sealed class DisableOAuthClient(IIdentityProvider provider, CheckGlobalRole roles, IAuditLog audit, TimeProvider clock)
{
    public Task<string?> ExecuteAsync(CurrentPrincipal actor, string clientId, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult<string?>(null);
}

public sealed class ListOAuthClients(IIdentityProvider provider, CheckGlobalRole roles)
{
    public Task<ListOAuthClientsResult> ExecuteAsync(CurrentPrincipal actor, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(new ListOAuthClientsResult(null, []));
}
