using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Ports;

/// <summary>An authorization request waiting for the user's consent: what was shown and to whom.</summary>
/// <param name="Query">The query string of <c>/connect/authorize</c> exactly as it arrived, without the leading <c>?</c>.</param>
public sealed record ConsentRequest(UserId UserId, string SecurityStamp, ClientId ClientId, string RedirectUri, IReadOnlyList<string> Scopes, string Query, string? Resource = null);

/// <summary>The answer of a user to one exact authorization request.</summary>
public sealed record ConsentDecision(UserId UserId, string QueryHash, bool Approved)
{
    public static string HashOf(string query) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(query)));
}

/// <summary>
/// Tamper-proof, short-lived tickets of the consent round trip. A ticket that was altered, has expired or belongs to the other
/// purpose reads as <c>null</c>.
/// </summary>
public interface IConsentTickets
{
    /// <summary>Takes the request: false if it was already answered. <see cref="Release"/> gives it back when the answer was refused.</summary>
    bool TryConsume(string requestId);

    void Release(string requestId);

    /// <summary>Whether the request of this ticket has already been answered.</summary>
    bool IsConsumed(string requestId);

    string IssueRequest(ConsentRequest request);

    ConsentRequest? ReadRequest(string? requestId);

    string IssueDecision(ConsentDecision decision);

    ConsentDecision? ReadDecision(string? token);
}
