using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Storage.Application.Ports;
using Microsoft.AspNetCore.DataProtection;

namespace DeviceCloud.Storage.Infrastructure;

/// <summary>
/// Cursors encrypted and authenticated with Data Protection (storage.md 12.2). The purpose of the protector is the route; user, query,
/// position and expiry travel inside, so nothing of them can be read or changed by the caller.
/// </summary>
public sealed class DataProtectionCursorProtector(IDataProtectionProvider provider, TimeProvider time) : ICursorProtector
{
    private sealed record Payload(Guid U, string Q, string P, DateTimeOffset E);

    public string Protect(CursorPurpose purpose, Guid userId, string query, string position, TimeSpan lifetime)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Payload(userId, query, position, time.GetUtcNow() + lifetime));
        return Base64Url.EncodeToString(For(purpose).Protect(payload));
    }

    public string? Unprotect(CursorPurpose purpose, Guid userId, string query, string cursor)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<Payload>(For(purpose).Unprotect(Base64Url.DecodeFromChars(cursor)));
            return payload is not null && payload.U == userId && payload.Q == query && payload.E > time.GetUtcNow() ? payload.P : null;
        }
        catch (Exception e) when (e is FormatException or CryptographicException or JsonException)
        {
            return null;
        }
    }

    private IDataProtector For(CursorPurpose purpose) => provider.CreateProtector("DeviceCloud.Storage.Cursor", purpose.ToString());
}
