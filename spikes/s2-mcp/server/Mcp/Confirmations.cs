using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace S2.McpServer.Mcp;

/// <summary>Lets a test hold two redemptions of the same token right before either consumes it.</summary>
public interface IRedemptionGate
{
    Task WaitAsync(CancellationToken cancellationToken);
}

public sealed class OpenRedemptionGate : IRedemptionGate
{
    public Task WaitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <param name="ApprovalId">Null for the MRTR requestState; the approval request for the fallback layer.</param>
public sealed record Confirmation(
    string Jti, string Owner, string Tool, string ParamsHash, DateTimeOffset ExpiresAt, string? ApprovalId);

/// <summary>
/// Signed, short lived, one use token (approvals.md 6.6). The key and the consumed identifiers live in
/// memory: restarting the spike invalidates every token. Production persists the consumption.
/// </summary>
public sealed class ConfirmationTokens(TimeProvider clock)
{
    public static readonly TimeSpan MrtrLifetime = TimeSpan.FromMinutes(5);

    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    private readonly ConcurrentDictionary<string, DateTimeOffset> consumed = new();

    public static string HashParameters<T>(T parameters) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parameters)));

    public string Issue(string owner, string tool, string paramsHash, TimeSpan lifetime, string? approvalId = null)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Confirmation(
            Guid.NewGuid().ToString("N"), owner, tool, paramsHash, clock.GetUtcNow() + lifetime, approvalId));
        return Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(key, payload));
    }

    /// <summary>Everything but the one use, which <see cref="TryConsume"/> decides atomically.</summary>
    public (Confirmation? Confirmation, string? Reason) Check(
        string token, string owner, string tool, string paramsHash, bool approval)
    {
        var confirmation = Read(token);
        var reason = confirmation switch
        {
            null => "bad_signature",
            _ when clock.GetUtcNow() > confirmation.ExpiresAt => "expired",
            _ when confirmation.Owner != owner => "other_credential",
            _ when confirmation.Tool != tool => "other_tool",
            _ when confirmation.ParamsHash != paramsHash => "params_changed",
            // A requestState must never work as the token of an approval, or the model could approve itself.
            _ when (confirmation.ApprovalId is not null) != approval => "wrong_layer",
            _ when consumed.ContainsKey(confirmation.Jti) => "replayed",
            _ => null,
        };
        return reason is null ? (confirmation, null) : (null, reason);
    }

    public bool TryConsume(Confirmation confirmation) => consumed.TryAdd(confirmation.Jti, confirmation.ExpiresAt);

    private Confirmation? Read(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 2 || !Base64Url.IsValid(parts[0]) || !Base64Url.IsValid(parts[1]))
        {
            return null;
        }

        var payload = Base64Url.DecodeFromChars(parts[0]);
        return CryptographicOperations.FixedTimeEquals(
            HMACSHA256.HashData(key, payload), Base64Url.DecodeFromChars(parts[1]))
            ? JsonSerializer.Deserialize<Confirmation>(payload)
            : null;
    }
}
