using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

#pragma warning disable CS9113 // skeleton
namespace DeviceCloud.Identity.Application.Clients;

/// <summary>What the user marked on the consent screen (identity.md 15.2), as it arrives.</summary>
public sealed record ConsentScope(IReadOnlyList<string>? ScopeNodeIds, IReadOnlyList<string>? ScopeActions,
    bool? RequireOutOfBandApproval = null, int? IfMatch = null);

public sealed record ApproveClientGrantResult(string? ErrorCode, Guid? NodeId = null);

/// <summary>Creates or widens the grant of a user for a client, validated with the permissions of this instant (issue 0260).</summary>
public sealed class ApproveClientGrant(IClientGrantRepository grants, IUserRepository users, ITokenScopeValidator scopes,
    IAuthorizationService authorization, IIdentitySettings settings, IAuditLog audit, TimeProvider clock)
{
    public Task<ApproveClientGrantResult> ExecuteAsync(UserId userId, ClientId clientId, IReadOnlyList<string> grantedScopes,
        ConsentScope scope, string? sourceAddress, CancellationToken ct) => Task.FromResult(new ApproveClientGrantResult(null));
}
