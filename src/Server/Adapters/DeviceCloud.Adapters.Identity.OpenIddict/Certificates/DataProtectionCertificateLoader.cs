using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DeviceCloud.Adapters.Identity.OpenIddict.Certificates;

/// <summary>The installation certificate cannot be used; the Host must not start (ADR-0046). <see cref="Code"/> is the error code.</summary>
public sealed class DataProtectionCertificateException(string code, string path, string detail, Exception? inner = null)
    : Exception($"{code}: {detail} (DataProtection certificate path: {path})", inner)
{
    public const string Missing = "certificate_missing";
    public const string Invalid = "certificate_invalid";
    public const string Exists = "certificate_exists";

    public string Code { get; } = code;
    public string Path { get; } = path;
}

/// <summary>Loads the PFX that protects the Data Protection ring (ADR-0046, issue 0022).</summary>
public static class DataProtectionCertificateLoader
{
    public const string DefaultPath = "/run/secrets/dataprotection_cert";

    /// <summary>
    /// A file that does not exist or cannot be read is <c>certificate_missing</c>; a file that is not a PFX, has no private
    /// key or is not RSA is <c>certificate_invalid</c>. The certificate does not need to be in the X509 store.
    /// </summary>
    public static X509Certificate2 Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new DataProtectionCertificateException(DataProtectionCertificateException.Missing, path ?? "", "no certificate path is configured; set DataProtection:CertificatePath");
        if (!File.Exists(path))
            throw new DataProtectionCertificateException(DataProtectionCertificateException.Missing, path, "the certificate file does not exist");

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DataProtectionCertificateException(DataProtectionCertificateException.Missing, path, "the certificate file cannot be read", e);
        }

        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadPkcs12(bytes, null, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (CryptographicException e)
        {
            throw new DataProtectionCertificateException(DataProtectionCertificateException.Invalid, path, "the file is not a PFX without password", e);
        }

        if (!certificate.HasPrivateKey)
        {
            certificate.Dispose();
            throw new DataProtectionCertificateException(DataProtectionCertificateException.Invalid, path, "the certificate has no private key");
        }

        using var rsa = certificate.GetRSAPrivateKey();
        if (rsa is null)
        {
            certificate.Dispose();
            throw new DataProtectionCertificateException(DataProtectionCertificateException.Invalid, path, "the certificate key is not RSA");
        }

        return certificate;
    }
}
