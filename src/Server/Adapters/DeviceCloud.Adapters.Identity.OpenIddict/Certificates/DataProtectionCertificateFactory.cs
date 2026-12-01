using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DeviceCloud.Adapters.Identity.OpenIddict.Certificates;

/// <summary>A certificate written by <see cref="DataProtectionCertificateFactory"/>: where, and the fingerprints to note down with the copy.</summary>
/// <param name="Sha1Thumbprint">The thumbprint Data Protection stores in every key it encrypts (hex, upper case).</param>
/// <param name="Sha256FileHash">SHA-256 of the PFX file, to check a copy (hex, upper case).</param>
public sealed record CreatedDataProtectionCertificate(string Path, string Sha1Thumbprint, string Sha256FileHash, DateTimeOffset NotAfter);

/// <summary>
/// Creates the installation certificate of the Data Protection ring (ADR-0046 point 2, issue 0448): self-signed, RSA 3072,
/// <c>CN=DeviceCloud Data Protection</c>, key usage <c>KeyEncipherment</c>, valid for 100 years, in a PFX without password.
/// The file is created exclusively (an existing one is never overwritten: <c>certificate_exists</c>) with mode <c>0400</c>.
/// </summary>
public static class DataProtectionCertificateFactory
{
    public const int KeySize = 3072;
    public const string Subject = "CN=DeviceCloud Data Protection";
    public const int ValidityYears = 100;

    public static CreatedDataProtectionCertificate Create(string path, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if (File.Exists(path) || Directory.Exists(path))
            throw new DataProtectionCertificateException(DataProtectionCertificateException.Exists, path, "the file already exists and is never overwritten");

        using var rsa = RSA.Create(KeySize);
        var request = new CertificateRequest(Subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, critical: true));
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, 0, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        // NotBefore a little in the past so a host whose clock is slightly behind does not see a not-yet-valid certificate.
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(ValidityYears));
        var pfx = certificate.Export(X509ContentType.Pfx); // no password (ADR-0046 point 2)

        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead; // 0400: the handle opened here can still write it
        FileStream stream;
        try
        {
            stream = new FileStream(path, options);
        }
        catch (IOException e) when (e is not DirectoryNotFoundException && File.Exists(path))
        {
            // Created by someone else between the check and the exclusive open.
            throw new DataProtectionCertificateException(DataProtectionCertificateException.Exists, path, "the file already exists and is never overwritten", e);
        }

        try
        {
            using (stream)
                stream.Write(pfx);
        }
        catch
        {
            File.Delete(path); // ours, and incomplete: never leave half a certificate behind
            throw;
        }

        return new CreatedDataProtectionCertificate(path, certificate.Thumbprint, Convert.ToHexString(SHA256.HashData(pfx)),
            new DateTimeOffset(certificate.NotAfter.ToUniversalTime()));
    }
}
