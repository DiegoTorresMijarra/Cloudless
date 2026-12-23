using System.Security.Cryptography;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Infrastructure.Releases;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Contract.Tests;

/// <summary>A catalogue with version 1.5.0: one good package, one whose content does not match and one whose file is missing.</summary>
public abstract class IAgentReleaseCatalogContractTests
{
    protected const string Good = "devicecloud-agent-1.5.0-win-x64.msi";
    protected const string Altered = "devicecloud-agent_1.5.0_amd64.deb";
    protected const string Missing = "devicecloud-agent-1.5.0.x86_64.rpm";
    protected static readonly byte[] Content = [1, 2, 3, 4, 5];

    protected abstract IAgentReleaseCatalog Create();

    protected static string Hash(byte[] content) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content));

    [Fact]
    public async Task Only_the_packages_that_match_are_listed_and_the_others_are_reported()
    {
        var snapshot = await Create().GetAsync(default);

        Assert.Equal("1.5.0", snapshot.Version);
        Assert.Equal([Good], snapshot.Packages.Select(p => p.FileName));
        Assert.Equal([(Altered, "mismatch"), (Missing, "missing")], snapshot.Exclusions.Select(e => (e.FileName, e.Reason)));
    }

    [Fact]
    public async Task A_listed_package_and_its_signature_open_with_their_hash()
    {
        var catalog = Create();
        var package = Assert.Single((await catalog.GetAsync(default)).Packages);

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
        foreach (var name in new[] { Good, Altered, Missing })
            Write(name + ".minisig", [7]);
        var entries = string.Join(",", new[] { Good, Altered, Missing }.Select(name =>
            $$"""{"product":"devicecloud-agent-pc","os":"linux","arch":"x64","kind":"deb","fileName":"{{name}}","size":{{Content.Length}},"sha256":"{{Hash(Content)}}","signatureFileName":"{{name}}.minisig"}"""));
        File.WriteAllText(Path.Combine(_directory.FullName, FileSystemAgentReleaseCatalog.ManifestFileName),
            $$"""{"version":"1.5.0","publishedAt":"2026-11-20T10:00:00Z","protocol":{"current":1,"minimum":1},"packages":[{{entries}}]}""");
    }

    private void Write(string name, byte[] content) => File.WriteAllBytes(Path.Combine(_directory.FullName, name), content);

    protected override IAgentReleaseCatalog Create() => new FileSystemAgentReleaseCatalog(
        Options.Create(new AgentReleaseOptions { PackagesPath = _directory.FullName }), NullLogger<FileSystemAgentReleaseCatalog>.Instance);

    public void Dispose() => _directory.Delete(recursive: true);
}
