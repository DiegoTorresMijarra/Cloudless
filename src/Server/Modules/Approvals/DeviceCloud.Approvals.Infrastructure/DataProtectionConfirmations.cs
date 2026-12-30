using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using Microsoft.AspNetCore.DataProtection;

namespace DeviceCloud.Approvals.Infrastructure;

/// <summary>Confirmation tokens encrypted and authenticated with Data Protection; the expiry travels inside, so that an
/// expired token and a forged one are told apart.</summary>
public sealed class DataProtectionConfirmations(IDataProtectionProvider provider) : IConfirmationProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("DeviceCloud.Approvals.Confirmation.v1");

    public string Protect(ConfirmationPayload payload, TimeSpan lifetime) => Base64Url.EncodeToString(
        _protector.Protect(JsonSerializer.SerializeToUtf8Bytes(new UnprotectedConfirmation(payload, payload.IssuedAt + lifetime))));

    public UnprotectedConfirmation? Unprotect(string token)
    {
        try
        {
            return JsonSerializer.Deserialize<UnprotectedConfirmation>(_protector.Unprotect(Base64Url.DecodeFromChars(token)));
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return null;
        }
    }
}
