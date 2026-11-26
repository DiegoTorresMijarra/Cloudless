using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeviceCloud.Adapters.Identity.OpenIddict.Certificates;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0022 / ADR-0046: which certificate files are usable to encrypt the Data Protection ring.</summary>
public sealed class DataProtectionCertificateLoaderTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "dc-unit-cert-" + Guid.NewGuid().ToString("N"));

    public DataProtectionCertificateLoaderTests() => Directory.CreateDirectory(directory);

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private static X509Certificate2 Rsa(int bits = 2048)
    {
        using var rsa = RSA.Create(bits);
        var request = new CertificateRequest("CN=test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void A_pfx_with_an_RSA_private_key_loads_without_the_x509_store()
    {
        using var source = Rsa();
        var path = Write("ok.pfx", source.Export(X509ContentType.Pfx));

        using var loaded = DataProtectionCertificateLoader.Load(path);

        Assert.True(loaded.HasPrivateKey);
        Assert.Equal(source.Thumbprint, loaded.Thumbprint);
    }

    [Fact]
    public void A_missing_file_is_certificate_missing_and_names_the_path()
    {
        var path = Path.Combine(directory, "nope.pfx");

        var error = Assert.Throws<DataProtectionCertificateException>(() => DataProtectionCertificateLoader.Load(path));

        Assert.Equal("certificate_missing", error.Code);
        Assert.Contains(path, error.Message);
        Assert.Contains("certificate_missing", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_path_is_certificate_missing(string path) =>
        Assert.Equal("certificate_missing", Assert.Throws<DataProtectionCertificateException>(() => DataProtectionCertificateLoader.Load(path)).Code);

    [Fact]
    public void A_directory_instead_of_a_file_is_certificate_missing() =>
        Assert.Equal("certificate_missing", Assert.Throws<DataProtectionCertificateException>(() => DataProtectionCertificateLoader.Load(directory)).Code);

    [Fact]
    public void A_file_that_is_not_a_pfx_is_certificate_invalid()
    {
        var path = Write("garbage.pfx", "not a pfx"u8.ToArray());

        var error = Assert.Throws<DataProtectionCertificateException>(() => DataProtectionCertificateLoader.Load(path));

        Assert.Equal("certificate_invalid", error.Code);
        Assert.Contains(path, error.Message);
    }

    [Fact]
    public void A_certificate_without_private_key_is_certificate_invalid()
    {
        using var source = Rsa();
        using var publicOnly = X509CertificateLoader.LoadCertificate(source.RawData);
        var path = Write("public.pfx", publicOnly.Export(X509ContentType.Pfx));

        Assert.Equal("certificate_invalid", Assert.Throws<DataProtectionCertificateException>(() => DataProtectionCertificateLoader.Load(path)).Code);
    }

    [Fact]
    public void An_ECDSA_certificate_is_certificate_invalid()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var cert = new CertificateRequest("CN=ec", ecdsa, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        var path = Write("ec.pfx", cert.Export(X509ContentType.Pfx));

        Assert.Equal("certificate_invalid", Assert.Throws<DataProtectionCertificateException>(() => DataProtectionCertificateLoader.Load(path)).Code);
    }

    [Fact]
    public void The_default_path_is_the_one_of_the_ADR() =>
        Assert.Equal("/run/secrets/dataprotection_cert", DataProtectionCertificateLoader.DefaultPath);
}
