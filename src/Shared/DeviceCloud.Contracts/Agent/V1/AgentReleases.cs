namespace DeviceCloud.Contracts.Agent.V1;

public sealed record AgentReleaseProtocolDto(int Current, int Minimum);

public sealed record AgentPackageDto(
    string Product, string Os, string Arch, string Kind, string FileName, long Size, string Sha256, string DownloadUrl, string SignatureUrl);

/// <summary>Body of <c>GET /api/agent-releases</c> (backup.md 15.3).</summary>
public sealed record AgentReleaseCatalog(
    string? Version, DateTimeOffset? PublishedAt, AgentReleaseProtocolDto? Protocol, IReadOnlyList<AgentPackageDto> Packages, string? SigningPublicKey);
