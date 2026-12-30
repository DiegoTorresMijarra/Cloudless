using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Clients;

public sealed record ConsentClientView(string ClientId, string DisplayName, string RedirectHost);

public sealed record ConsentDescription(string? ErrorCode, ConsentClientView? Client = null, IReadOnlyList<string>? Scopes = null);

public sealed record GrantConsentResult(string? ErrorCode, string? RedirectUri = null);

internal static class PendingConsent
{
    /// <summary>The request, only for the user it was shown to (with the same credentials) and while its client is enabled.</summary>
    public static async Task<(ConsentRequest Request, OAuthClientDescriptor Client)?> FindAsync(IIdentityProvider provider,
        IConsentTickets tickets, UserId user, string securityStamp, string? requestId, CancellationToken ct)
    {
        if (tickets.ReadRequest(requestId) is not { } request || request.UserId != user
            || !string.Equals(request.SecurityStamp, securityStamp, StringComparison.Ordinal))
            return null;
        var client = (await provider.ListClientsAsync(ct)).FirstOrDefault(c => c.ClientId == request.ClientId);
        return client is { DisabledAt: null } ? (request, client) : null;
    }
}

/// <summary>What the consent screen shows about a pending authorization request of the signed-in user.</summary>
public sealed class DescribeConsent(IIdentityProvider provider, IConsentTickets tickets)
{
    public async Task<ConsentDescription> ExecuteAsync(UserId user, string securityStamp, string? requestId, CancellationToken ct)
    {
        if (await PendingConsent.FindAsync(provider, tickets, user, securityStamp, requestId, ct) is not var (request, client))
            return new(IdentityErrorCodes.ConsentRequestInvalid);
        return new(null,
            new ConsentClientView(client.ClientId.Value, client.DisplayName, new Uri(request.RedirectUri).Authority),
            request.Scopes);
    }
}

/// <summary>Records the answer to a pending request and returns where the browser resumes the authorization.</summary>
public sealed class GrantConsent(IIdentityProvider provider, IConsentTickets tickets)
{
    /// <summary>Parameter of <c>/connect/authorize</c> that carries the answer back.</summary>
    public const string AnswerParameter = "dc_consent";

    public async Task<GrantConsentResult> ExecuteAsync(UserId user, string securityStamp, string? requestId, bool approve, CancellationToken ct)
    {
        if (await PendingConsent.FindAsync(provider, tickets, user, securityStamp, requestId, ct) is not var (request, _))
            return new(IdentityErrorCodes.ConsentRequestInvalid);
        var answer = tickets.IssueDecision(new ConsentDecision(user, ConsentDecision.HashOf(request.Query), approve));
        return new(null, $"/connect/authorize?{request.Query}&{AnswerParameter}={Uri.EscapeDataString(answer)}");
    }
}
