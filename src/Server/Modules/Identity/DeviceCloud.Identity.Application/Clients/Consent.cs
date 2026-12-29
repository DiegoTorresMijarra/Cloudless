#pragma warning disable CS9113 // skeleton (red commit): the parameters are used by the implementation
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Clients;

public sealed record ConsentClientView(string ClientId, string DisplayName, string RedirectHost);

public sealed record ConsentDescription(string? ErrorCode, ConsentClientView? Client = null, IReadOnlyList<string>? Scopes = null);

public sealed record GrantConsentResult(string? ErrorCode, string? RedirectUri = null);

/// <summary>What the consent screen shows about a pending authorization request of the signed-in user.</summary>
public sealed class DescribeConsent(IIdentityProvider provider, IConsentTickets tickets)
{
    public Task<ConsentDescription> ExecuteAsync(UserId user, string securityStamp, string? requestId, CancellationToken ct) =>
        Task.FromResult(new ConsentDescription(null));
}

/// <summary>Records the answer to a pending request and returns where the browser resumes the authorization.</summary>
public sealed class GrantConsent(IIdentityProvider provider, IConsentTickets tickets)
{
    public Task<GrantConsentResult> ExecuteAsync(UserId user, string securityStamp, string? requestId, bool approve, CancellationToken ct) =>
        Task.FromResult(new GrantConsentResult(null));
}
