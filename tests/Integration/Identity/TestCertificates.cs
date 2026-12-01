using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Ephemeral certificates for the Data Protection ring (ADR-0046, issue 0022): the Host refuses to start without one,
/// so every test that registers the Identity module gets a throw-away PFX written to a temporary directory.
/// </summary>
internal static class TestCertificates
{
    private static readonly Lazy<string> Default = new(() => CreatePfx(NewDirectory()));

    /// <summary>Path of a valid certificate shared by the tests of this process.</summary>
    public static string DefaultPath => Default.Value;

    public static string NewDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dc-test-cert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>A self-signed RSA certificate in a PFX without password (the shape ADR-0046 decides, with a smaller key for speed).</summary>
    public static string CreatePfx(string directory, string name = "dataprotection.pfx", int rsaBits = 2048)
    {
        using var rsa = RSA.Create(rsaBits);
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, SelfSigned(rsa).Export(X509ContentType.Pfx));
        return path;
    }

    /// <summary>A valid RSA certificate whose expiry date has already passed (issue 0448: expiry has no effect).</summary>
    public static string CreateExpiredPfx(string directory, string name = "expired.pfx")
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=DeviceCloud Data Protection", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, critical: false));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-3), DateTimeOffset.UtcNow.AddDays(-1));
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx));
        return path;
    }

    /// <summary>Base64 of the public certificate, as Data Protection writes it in the <c>X509Certificate</c> element of each key.</summary>
    public static string RawDataBase64(string pfxPath)
    {
        using var cert = X509CertificateLoader.LoadPkcs12FromFile(pfxPath, null);
        return Convert.ToBase64String(cert.RawData);
    }

    /// <summary>A PFX that carries only the public part (no private key).</summary>
    public static string CreatePublicOnlyPfx(string directory, string name = "public-only.pfx")
    {
        using var rsa = RSA.Create(2048);
        using var full = SelfSigned(rsa);
        using var publicOnly = X509CertificateLoader.LoadCertificate(full.RawData);
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, publicOnly.Export(X509ContentType.Pfx));
        return path;
    }

    /// <summary>A PFX with an ECDSA key: valid for TLS, not usable to encrypt the ring.</summary>
    public static string CreateEcdsaPfx(string directory, string name = "ecdsa.pfx")
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=DeviceCloud test", ecdsa, HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx));
        return path;
    }

    public static string Thumbprint(string pfxPath)
    {
        using var cert = X509CertificateLoader.LoadPkcs12FromFile(pfxPath, null);
        return cert.Thumbprint;
    }

    private static X509Certificate2 SelfSigned(RSA rsa)
    {
        var request = new CertificateRequest("CN=DeviceCloud Data Protection", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, critical: false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(100));
    }

    /// <summary>Points the Host at a certificate (the shared valid one unless <paramref name="path"/> is given).</summary>
    public static IWebHostBuilder UseDataProtectionCertificate(this IWebHostBuilder builder, string? path = null) =>
        builder.UseSetting("DataProtection:CertificatePath", path ?? DefaultPath);
}
