using System.Security.Cryptography;
using System.Text.Json;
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

/// <summary>
/// Issue 0181: <see cref="IAgentReleaseCatalog"/> over <c>Agent:PackagesPath</c> and its <c>release-manifest.json</c>. The manifest is read and the
/// hashes are computed once, so a change in the directory needs a restart. Only the names validated then can be opened.
/// </summary>
public sealed partial class FileSystemAgentReleaseCatalog(IOptions<AgentReleaseOptions> options, ILogger<FileSystemAgentReleaseCatalog> logger) : IAgentReleaseCatalog
{
    public const string ManifestFileName = "release-manifest.json";

    private const string HashPrefix = "sha256:";

    private readonly object _gate = new();
    private Task<Validated>? _validation;

    private sealed record FileEntry(long Size, string Sha256);

    private sealed record Validated(AgentReleaseSnapshot Snapshot, IReadOnlyDictionary<string, FileEntry> Files);

    private sealed record Manifest(string? Version, DateTimeOffset? PublishedAt, AgentReleaseProtocolInfo? Protocol, List<AgentReleasePackage?>? Packages);

    /// <summary>Starts the validation of the manifest and its hashes in the background; it runs once.</summary>
    public void Start() => _ = Validation();

    public async Task<AgentReleaseSnapshot> GetAsync(CancellationToken ct) => (await Validation().WaitAsync(ct)).Snapshot;

    public async Task<AgentPackageContent?> OpenPackageAsync(string fileName, CancellationToken ct)
    {
        var validated = await Validation().WaitAsync(ct);
        if (!validated.Files.TryGetValue(fileName, out var entry)) return null;
        try
        {
            var stream = Open(Path.Combine(options.Value.PackagesPath, fileName));
            if (stream.Length == entry.Size) return new AgentPackageContent(stream, entry.Sha256);
            await stream.DisposeAsync();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogUnreadable(logger, e, fileName);
        }
        return null;
    }

    private Task<Validated> Validation()
    {
        lock (_gate)
            return _validation ??= Task.Run(ValidateAsync);
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);

    private async Task<Validated> ValidateAsync()
    {
        var key = string.IsNullOrWhiteSpace(options.Value.SigningPublicKey) ? null : options.Value.SigningPublicKey;
        var files = new Dictionary<string, FileEntry>(StringComparer.Ordinal);
        var exclusions = new List<AgentPackageExclusion>();
        var empty = new AgentReleaseSnapshot(null, null, null, [], exclusions, key);

        var path = Path.Combine(options.Value.PackagesPath, ManifestFileName);
        Manifest? manifest;
        try
        {
            if (!File.Exists(path)) return new Validated(empty, files);
            await using var stream = Open(path);
            manifest = await JsonSerializer.DeserializeAsync<Manifest>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            LogBadManifest(logger, e, path);
            manifest = null;
        }
        if (manifest is not { Version.Length: > 0, Packages: not null })
        {
            exclusions.Add(new AgentPackageExclusion(ManifestFileName, "invalid"));
            LogExcluded(logger, ManifestFileName, "invalid");
            return new Validated(empty, files);
        }

        var packages = new List<AgentReleasePackage>();
        foreach (var package in manifest.Packages)
        {
            var reason = await CheckAsync(package, files);
            if (reason is null)
            {
                packages.Add(package!);
                continue;
            }
            var name = package?.FileName ?? ManifestFileName;
            exclusions.Add(new AgentPackageExclusion(name, reason));
            LogExcluded(logger, name, reason);
        }
        return new Validated(empty with
        {
            Version = manifest.Version, PublishedAt = manifest.PublishedAt, Protocol = manifest.Protocol, Packages = packages,
        }, files);
    }

    /// <summary>Returns null when the package and its signature are good, and then adds both to <paramref name="files"/>.</summary>
    private async Task<string?> CheckAsync(AgentReleasePackage? package, Dictionary<string, FileEntry> files)
    {
        if (package is null || string.IsNullOrEmpty(package.Product) || string.IsNullOrEmpty(package.Os) || string.IsNullOrEmpty(package.Arch)
            || string.IsNullOrEmpty(package.Kind) || !IsPlainName(package.FileName) || !IsPlainName(package.SignatureFileName)
            || package.FileName == package.SignatureFileName || files.ContainsKey(package.FileName) || files.ContainsKey(package.SignatureFileName)
            || package.Sha256 is null || !package.Sha256.StartsWith(HashPrefix, StringComparison.Ordinal))
            return "invalid";
        // The Android app checks the certificate of the APK and its versionCode before installing it (backup.md 16).
        if (package.Kind == "apk" && (package.AndroidVersionCode is null || string.IsNullOrEmpty(package.SigningCertificateSha256)))
            return "invalid";

        try
        {
            var file = await HashAsync(package.FileName);
            var signature = await HashAsync(package.SignatureFileName);
            if (file is null || signature is null) return "missing";
            if (file.Size != package.Size || !string.Equals(file.Sha256, package.Sha256, StringComparison.Ordinal)) return "mismatch";
            files.Add(package.FileName, file);
            files.Add(package.SignatureFileName, signature);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogUnreadable(logger, e, package.FileName);
            return "missing";
        }
    }

    private async Task<FileEntry?> HashAsync(string fileName)
    {
        var path = Path.Combine(options.Value.PackagesPath, fileName);
        if (!File.Exists(path)) return null;
        await using var stream = Open(path);
        var hash = await SHA256.HashDataAsync(stream);
        return new FileEntry(stream.Length, HashPrefix + Convert.ToHexStringLower(hash));
    }

    private static bool IsPlainName(string? name) =>
        !string.IsNullOrEmpty(name) && name is not ("." or ".." or ManifestFileName) && name.IndexOfAny(['/', '\\', '\0']) < 0;

    [LoggerMessage(Level = LogLevel.Error, Message = "Agent package {FileName} is left out of the catalogue: {Reason}")]
    private static partial void LogExcluded(ILogger logger, string fileName, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "The agent release manifest {Path} cannot be read")]
    private static partial void LogBadManifest(ILogger logger, Exception error, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Agent package {FileName} cannot be read")]
    private static partial void LogUnreadable(ILogger logger, Exception error, string fileName);
}
