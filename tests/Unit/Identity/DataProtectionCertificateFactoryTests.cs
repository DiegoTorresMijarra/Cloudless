using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeviceCloud.Adapters.Identity.OpenIddict.Certificates;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0448 / ADR-0046 point 2: the installation certificate of the Data Protection ring.</summary>
public sealed class DataProtectionCertificateFactoryTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "dc-unit-certgen-" + Guid.NewGuid().ToString("N"));

    public DataProtectionCertificateFactoryTests() => Directory.CreateDirectory(directory);

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(directory))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(directory, recursive: true);
    }

    private string PathOf(string name = "dataprotection.pfx") => Path.Combine(directory, name);

    // Escenario: generar el certificado en la instalación (capa unitaria: algoritmo, tamaño, uso, validez y clave privada)
    [Fact]
    public void The_certificate_is_a_self_signed_RSA_3072_PFX_without_password_with_its_private_key()
    {
        var path = PathOf();

        DataProtectionCertificateFactory.Create(path);

        Assert.True(File.Exists(path), "the PFX was not written");
        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(path, null); // no password
        Assert.True(certificate.HasPrivateKey);
        using var rsa = certificate.GetRSAPrivateKey();
        Assert.NotNull(rsa);
        Assert.Equal(3072, rsa.KeySize);
        Assert.Equal("CN=DeviceCloud Data Protection", certificate.Subject);
        Assert.Equal(certificate.Subject, certificate.Issuer);
        var usage = certificate.Extensions.OfType<X509KeyUsageExtension>().Single();
        Assert.True(usage.KeyUsages.HasFlag(X509KeyUsageFlags.KeyEncipherment), usage.KeyUsages.ToString());
    }

    [Fact]
    public void The_certificate_is_valid_for_100_years_from_now()
    {
        var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var path = PathOf();

        var created = DataProtectionCertificateFactory.Create(path, new FixedClock(now));

        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(path, null);
        Assert.True(certificate.NotBefore.ToUniversalTime() <= now.UtcDateTime, $"NotBefore {certificate.NotBefore:O}");
        Assert.Equal(now.AddYears(100).UtcDateTime.Date, certificate.NotAfter.ToUniversalTime().Date);
        Assert.Equal(now.AddYears(100).UtcDateTime.Date, created.NotAfter.UtcDateTime.Date);
    }

    [Fact]
    public void The_result_carries_the_SHA1_thumbprint_and_the_SHA256_of_the_file()
    {
        var path = PathOf();

        var created = DataProtectionCertificateFactory.Create(path);

        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(path, null);
        Assert.Equal(certificate.Thumbprint, created.Sha1Thumbprint);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), created.Sha256FileHash);
        Assert.Equal(path, created.Path);
    }

    [Fact]
    public void The_generated_certificate_is_accepted_by_the_loader_of_the_Host()
    {
        var path = PathOf();
        DataProtectionCertificateFactory.Create(path);

        using var loaded = DataProtectionCertificateLoader.Load(path);

        Assert.True(loaded.HasPrivateKey);
    }

    [Fact]
    public void Two_certificates_are_different()
    {
        var first = DataProtectionCertificateFactory.Create(PathOf("a.pfx"));
        var second = DataProtectionCertificateFactory.Create(PathOf("b.pfx"));

        Assert.NotEqual(first.Sha1Thumbprint, second.Sha1Thumbprint);
    }

    [Fact]
    public void The_file_is_readable_only_by_its_owner()
    {
        if (OperatingSystem.IsWindows()) return; // the server runs on Linux; Unix modes do not exist on Windows
        var path = PathOf();

        DataProtectionCertificateFactory.Create(path);

        Assert.True(File.Exists(path), "the PFX was not written");
        Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(path));
    }

    // Escenario: no sobrescribir
    [Fact]
    public void An_existing_file_is_never_overwritten_and_the_error_is_certificate_exists()
    {
        var path = PathOf();
        File.WriteAllText(path, "an existing certificate");
        var before = File.ReadAllBytes(path);

        var error = Record.Exception(() => DataProtectionCertificateFactory.Create(path));

        var refused = Assert.IsType<DataProtectionCertificateException>(error);
        Assert.Equal("certificate_exists", refused.Code);
        Assert.Equal(path, refused.Path);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void A_directory_that_does_not_exist_is_reported_and_nothing_is_created()
    {
        var path = Path.Combine(directory, "missing", "dataprotection.pfx");

        var error = Record.Exception(() => DataProtectionCertificateFactory.Create(path));

        Assert.IsType<DirectoryNotFoundException>(error);
        Assert.False(File.Exists(path));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
