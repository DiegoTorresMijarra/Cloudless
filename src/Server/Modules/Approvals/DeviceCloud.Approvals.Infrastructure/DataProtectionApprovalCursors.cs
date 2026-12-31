using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Approvals.Application.Ports;
using Microsoft.AspNetCore.DataProtection;

namespace DeviceCloud.Approvals.Infrastructure;

/// <summary>Cursors encrypted and authenticated with Data Protection; the user and the query are part of the purpose.</summary>
public sealed class DataProtectionApprovalCursors(IDataProtectionProvider provider) : IApprovalCursorProtector
{
    public string Protect(Guid userId, string query, string position) =>
        Base64Url.EncodeToString(For(userId, query).Protect(Encoding.UTF8.GetBytes(position)));

    public string? Unprotect(Guid userId, string query, string cursor)
    {
        try
        {
            return Encoding.UTF8.GetString(For(userId, query).Unprotect(Base64Url.DecodeFromChars(cursor)));
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return null;
        }
    }

    private IDataProtector For(Guid userId, string query) =>
        provider.CreateProtector("DeviceCloud.Approvals.Cursor", userId.ToString("N"), query);
}
