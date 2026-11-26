using System.Security.Cryptography;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// The signing and encryption keys of the server. They are generated the first time and stored in <c>oidc_keys</c> with the
/// private part protected by Data Protection (whose ring is encrypted with the installation certificate, ADR-0046), so a
/// restart keeps the published keys and the tokens already issued.
/// </summary>
internal sealed class OidcServerKeyStore(IServiceScopeFactory scopes, IDataProtectionProvider protection, TimeProvider time)
{
    private const string ProtectorPurpose = "DeviceCloud.Identity.OidcServerKeys";
    private const int KeyBits = 2048;

    private readonly object gate = new();
    private SecurityKey? signing;
    private SecurityKey? encryption;

    public SecurityKey SigningKey => Load().signing;

    public SecurityKey EncryptionKey => Load().encryption;

    /// <summary>Loads (or creates) the keys. Blocking on purpose: it runs once, while OpenIddict builds its options.</summary>
    public void EnsureLoaded() => Load();

    private (SecurityKey signing, SecurityKey encryption) Load()
    {
        lock (gate)
        {
            if (signing is not null && encryption is not null)
                return (signing, encryption);

            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OidcDbContext>();
            var protector = protection.CreateProtector(ProtectorPurpose);
            signing = LoadOrCreate(db, protector, OidcServerKey.Signing);
            encryption = LoadOrCreate(db, protector, OidcServerKey.Encryption);
            return (signing, encryption);
        }
    }

    private SecurityKey LoadOrCreate(OidcDbContext db, IDataProtector protector, string purpose)
    {
        var row = db.ServerKeys.AsNoTracking().SingleOrDefault(k => k.Purpose == purpose);
        if (row is null)
        {
            using var rsa = RSA.Create(KeyBits);
            row = new OidcServerKey
            {
                Id = Guid.NewGuid(),
                Purpose = purpose,
                ProtectedPrivateKey = protector.Protect(Convert.ToBase64String(rsa.ExportPkcs8PrivateKey())),
                CreatedAt = time.GetUtcNow(),
            };
            db.ServerKeys.Add(row);
            db.SaveChanges();
        }

        var key = RSA.Create();
        key.ImportPkcs8PrivateKey(Convert.FromBase64String(protector.Unprotect(row.ProtectedPrivateKey)), out _);
        return new RsaSecurityKey(key) { KeyId = row.Id.ToString("N") };
    }
}
