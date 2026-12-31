using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using Microsoft.AspNetCore.DataProtection;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// <see cref="IConsentTickets"/> with Data Protection: nothing is stored; the pending request and its answer travel encrypted,
/// authenticated and with an expiry, each with its own purpose. The tickets are URL-safe.
/// </summary>
internal sealed class ConsentTickets(IDataProtectionProvider protection, TimeProvider clock) : IConsentTickets
{
    private static readonly TimeSpan RequestLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DecisionLifetime = TimeSpan.FromMinutes(2);

    private readonly IDataProtector _requests = protection.CreateProtector("DeviceCloud.Identity.ConsentRequest.v1");
    private readonly IDataProtector _decisions = protection.CreateProtector("DeviceCloud.Identity.ConsentDecision.v1");

    // ClientId cannot be rebuilt by System.Text.Json (struct with a validating constructor): the request travels as primitives.
    // One Host: the answered requests live in memory for as long as a ticket can, so a restart forgets them.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTimeOffset> _answered = new();

    // Single use goes by the id inside the ticket: the same ticket can be written in ways that still decrypt (a space, a padding).
    public bool TryConsume(string requestId)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (key, expires) in _answered)
            if (expires <= now)
                _answered.TryRemove(key, out _);
        return Read<RequestData>(_requests, requestId) is { } data && _answered.TryAdd(data.Id, now.AddMinutes(10));
    }

    public bool IsConsumed(string requestId) => Read<RequestData>(_requests, requestId) is { } data && _answered.ContainsKey(data.Id);

    public void Release(string requestId)
    {
        if (Read<RequestData>(_requests, requestId) is { } data)
            _answered.TryRemove(data.Id, out _);
    }

    public string IssueRequest(ConsentRequest request) => Issue(_requests, new RequestData(Guid.NewGuid(), request.UserId.Value, request.SecurityStamp,
        request.ClientId.Value, request.RedirectUri, request.Scopes, request.Query, request.Resource), RequestLifetime);

    public ConsentRequest? ReadRequest(string? ticket) => Read<RequestData>(_requests, ticket) is { } data
        ? new ConsentRequest(new UserId(data.UserId), data.SecurityStamp, new ClientId(data.ClientId), data.RedirectUri, data.Scopes, data.Query, data.Resource)
        : null;

    public string IssueDecision(ConsentDecision decision) => Issue(_decisions, decision, DecisionLifetime);

    public ConsentDecision? ReadDecision(string? ticket) => Read<ConsentDecision>(_decisions, ticket);

    private string Issue<T>(IDataProtector protector, T value, TimeSpan lifetime) =>
        protector.Protect(JsonSerializer.Serialize(new Ticket<T>(value, clock.GetUtcNow() + lifetime)));

    private T? Read<T>(IDataProtector protector, string? ticket) where T : class
    {
        if (string.IsNullOrEmpty(ticket))
            return null;
        try
        {
            var read = JsonSerializer.Deserialize<Ticket<T>>(protector.Unprotect(ticket));
            return read is not null && clock.GetUtcNow() < read.ExpiresAt ? read.Value : null;
        }
        catch (CryptographicException)
        {
            return null; // altered, truncated or not a ticket of this purpose
        }
    }

    private sealed record RequestData(Guid Id, Guid UserId, string SecurityStamp, string ClientId, string RedirectUri, IReadOnlyList<string> Scopes,
        string Query, string? Resource);

    private sealed record Ticket<T>(T Value, DateTimeOffset ExpiresAt);
}
