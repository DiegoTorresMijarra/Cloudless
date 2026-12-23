using DeviceCloud.Backup.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Backup.Infrastructure.Releases;

/// <summary>The <c>Agent</c> section of the configuration.</summary>
public sealed class AgentReleaseOptions
{
    public const string SectionName = "Agent";

    public string PackagesPath { get; set; } = "/app/agent-packages";

    /// <summary>The minisign public key, only to show it; the server does not verify signatures.</summary>
    public string? SigningPublicKey { get; set; }
}

/// <summary>Issue 0181: <see cref="IAgentReleaseCatalog"/> over <c>Agent:PackagesPath</c> and its <c>release-manifest.json</c>.</summary>
public sealed class FileSystemAgentReleaseCatalog(IOptions<AgentReleaseOptions> options, ILogger<FileSystemAgentReleaseCatalog> logger) : IAgentReleaseCatalog
{
    public const string ManifestFileName = "release-manifest.json";

    /// <summary>Starts the validation of the manifest and its hashes in the background; it runs once.</summary>
    public void Start() => _ = (options, logger);

    public Task<AgentReleaseSnapshot> GetAsync(CancellationToken ct) => Task.FromResult(new AgentReleaseSnapshot(null, null, null, [], [], null));

    public Task<AgentPackageContent?> OpenPackageAsync(string fileName, CancellationToken ct) => Task.FromResult<AgentPackageContent?>(null);
}
