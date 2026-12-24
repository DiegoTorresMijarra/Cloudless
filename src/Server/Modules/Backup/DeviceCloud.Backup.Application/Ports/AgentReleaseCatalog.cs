namespace DeviceCloud.Backup.Application.Ports;

public sealed record AgentReleaseProtocolInfo(int Current, int Minimum);

/// <summary>An installer of the catalogue. <paramref name="Sha256"/> is <c>sha256:</c> followed by 64 hex digits. The last three fields are only for
/// <c>kind: "apk"</c> (backup.md 16.2).</summary>
public sealed record AgentReleasePackage(
    string Product, string Os, string Arch, string Kind, string FileName, long Size, string Sha256, string SignatureFileName,
    int? AndroidVersionCode = null, int? AndroidMinSdk = null, string? SigningCertificateSha256 = null);

/// <summary>An entry of the manifest left out of the catalogue: <c>missing</c>, <c>mismatch</c> or <c>invalid</c>.</summary>
public sealed record AgentPackageExclusion(string FileName, string Reason);

public sealed record AgentReleaseSnapshot(
    string? Version, DateTimeOffset? PublishedAt, AgentReleaseProtocolInfo? Protocol, IReadOnlyList<AgentReleasePackage> Packages,
    IReadOnlyList<AgentPackageExclusion> Exclusions, string? SigningPublicKey);

/// <summary>A readable, seekable file of the catalogue; the caller disposes <paramref name="Content"/>.</summary>
public sealed record AgentPackageContent(Stream Content, string Sha256);

/// <summary>Issue 0181 (backup.md 15.3): the installers the server offers.</summary>
public interface IAgentReleaseCatalog
{
    Task<AgentReleaseSnapshot> GetAsync(CancellationToken ct);

    /// <summary>A package or signature named exactly like one of the catalogue; null for any other name.</summary>
    Task<AgentPackageContent?> OpenPackageAsync(string fileName, CancellationToken ct);
}
