using System.Security.Cryptography;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Infrastructure.Releases;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Contract.Tests;

/// <summary>A catalogue with version 1.5.0: a good package, one whose content does not match, one whose file is missing, a good APK and two incomplete ones.</summary>
public abstract class IAgentReleaseCatalogContractTests
{
    protected const string Good = "devicecloud-agent-1.5.0-win-x64.msi";
    protected const string Altered = "devicecloud-agent_1.5.0_amd64.deb";
    protected const string Missing = "devicecloud-agent-1.5.0.x86_64.rpm";
    protected const string Apk = "devicecloud-android-1.5.0.apk";
    protected const string ApkWithoutCertificate = "devicecloud-android-1.5.0-nocert.apk";
    protected const string ApkWithoutVersionCode = "devicecloud-android-1.5.0-nocode.apk";
    protected const string Certificate = "AA:BB:CC";
    protected static readonly byte[] Content = [1, 2, 3, 4, 5];

    protected abstract IAgentReleaseCatalog Create();

    protected static string Hash(byte[] content) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content));

    [Fact]
    public async Task Only_the_packages_that_match_are_listed_and_the_others_are_reported()
    {
        var snapshot = await Create().GetAsync(default);

        Assert.Equal("1.5.0", snapshot.Version);
        Assert.Equal([Good, Apk], snapshot.Packages.Select(p => p.FileName));
        Assert.Equal([(Altered, "mismatch"), (Missing, "missing"), (ApkWithoutCertificate, "invalid"), (ApkWithoutVersionCode, "invalid")],
            snapshot.Exclusions.Select(e => (e.FileName, e.Reason)));
    }

    [Fact]
    public async Task An_apk_is_listed_with_its_Android_fields()
    {
        var apk = (await Create().GetAsync(default)).Packages.Single(p => p.FileName == Apk);

        Assert.Equal(("apk", "universal", (int?)10500, (int?)29, Certificate),
            (apk.Kind, apk.Arch, apk.AndroidVersionCode, apk.AndroidMinSdk, apk.SigningCertificateSha256));
    }

    [Fact]
    public async Task A_listed_package_and_its_signature_open_with_their_hash()
    {
        var catalog = Create();
        var package = (await catalog.GetAsync(default)).Packages.Single(p => p.FileName == Good);

        var opened = await catalog.OpenPackageAsync(package.FileName, default);
        var signature = await catalog.OpenPackageAsync(package.SignatureFileName, default);

        Assert.NotNull(opened);
        Assert.NotNull(signature);
        using var buffer = new MemoryStream();
        await using (opened.Content)
            await opened.Content.CopyToAsync(buffer);
        await signature.Content.DisposeAsync();
        Assert.Equal(Content, buffer.ToArray());
        Assert.Equal(package.Sha256, opened.Sha256);
    }

    [Theory]
    [InlineData(Altered)]
    [InlineData(Missing)]
    [InlineData(ApkWithoutCertificate)]
    [InlineData(ApkWithoutVersionCode)]
    [InlineData("release-manifest.json")]
    [InlineData("../release-manifest.json")]
    [InlineData("otro.msi")]
    [InlineData("")]
    public async Task Any_other_name_opens_nothing(string fileName)
    {
        Assert.Null(await Create().OpenPackageAsync(fileName, default));
    }
}

public sealed class FileSystemAgentReleaseCatalogContractTests : IAgentReleaseCatalogContractTests, IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("agent-contract-");

    public FileSystemAgentReleaseCatalogContractTests()
    {
        Write(Good, Content);
        Write(Altered, [9, 9, 9, 9, 9]);
        foreach (var name in new[] { Apk, ApkWithoutCertificate, ApkWithoutVersionCode })
            Write(name, Content);
        foreach (var name in new[] { Good, Altered, Missing, Apk, ApkWithoutCertificate, ApkWithoutVersionCode })
            Write(name + ".minisig", [7]);
        var entries = string.Join(",", new[] { Good, Altered, Missing }.Select(name =>
            $$"""{"product":"devicecloud-agent-pc","os":"linux","arch":"x64","kind":"deb","fileName":"{{name}}","size":{{Content.Length}},"sha256":"{{Hash(Content)}}","signatureFileName":"{{name}}.minisig"}"""));
        string ApkEntry(string name, string android) =>
            $$"""{"product":"devicecloud-android","os":"android","arch":"universal","kind":"apk","fileName":"{{name}}","size":{{Content.Length}},"sha256":"{{Hash(Content)}}","signatureFileName":"{{name}}.minisig",{{android}}}""";
        entries = string.Join(",", entries,
            ApkEntry(Apk, $"\"androidVersionCode\":10500,\"androidMinSdk\":29,\"signingCertificateSha256\":\"{Certificate}\""),
            ApkEntry(ApkWithoutCertificate, "\"androidVersionCode\":10500,\"androidMinSdk\":29"),
            ApkEntry(ApkWithoutVersionCode, $"\"androidMinSdk\":29,\"signingCertificateSha256\":\"{Certificate}\""));
        File.WriteAllText(Path.Combine(_directory.FullName, FileSystemAgentReleaseCatalog.ManifestFileName),
            $$"""{"version":"1.5.0","publishedAt":"2026-11-20T10:00:00Z","protocol":{"current":1,"minimum":1},"packages":[{{entries}}]}""");
    }

    private void Write(string name, byte[] content) => File.WriteAllBytes(Path.Combine(_directory.FullName, name), content);

    protected override IAgentReleaseCatalog Create() => new FileSystemAgentReleaseCatalog(
        Options.Create(new AgentReleaseOptions { PackagesPath = _directory.FullName }), NullLogger<FileSystemAgentReleaseCatalog>.Instance);

    public void Dispose() => _directory.Delete(recursive: true);
}
