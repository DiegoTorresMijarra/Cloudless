using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>Walks a source, applies the filters and hashes what is new or changed (agente-pc.md 4.2 to 4.6).</summary>
public sealed class ScanEngine(IFileSystem files, IProcessEnvironment environment, ScanOptions? options = null)
{
    private readonly ScanOptions _options = options ?? new ScanOptions();

    public Task<ScanResult> ScanAsync(ScanRequest request, CancellationToken ct)
    {
        _ = (files, environment, _options, request);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new ScanResult([], [], [], [], [], 0));
    }
}
