using System.Text.Json.Serialization;

namespace DeviceCloud.Contracts.Agent.V1;

public sealed record AgentReleaseProtocolDto(int Current, int Minimum);

/// <summary>The Android fields are only for <c>kind: "apk"</c> and are left out of the JSON otherwise (backup.md 16.2).</summary>
public sealed record AgentPackageDto(
    string Product, string Os, string Arch, string Kind, string FileName, long Size, string Sha256, string DownloadUrl, string SignatureUrl,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AndroidVersionCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AndroidMinSdk = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SigningCertificateSha256 = null);

/// <summary>Body of <c>GET /api/agent-releases</c> (backup.md 15.3).</summary>
public sealed record AgentReleaseCatalog(
    string? Version, DateTimeOffset? PublishedAt, AgentReleaseProtocolDto? Protocol, IReadOnlyList<AgentPackageDto> Packages, string? SigningPublicKey);
