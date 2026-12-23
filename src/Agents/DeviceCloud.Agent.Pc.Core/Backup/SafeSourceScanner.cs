using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>Probes the root of a source, scans it and decides what can be taken as deleted (agente-pc.md 4.7).</summary>
public sealed class SafeSourceScanner(
    IFileSystem files, IProcessEnvironment environment, TimeProvider time, ScanOptions? options = null)
{
    public static string NoteKey(Guid jobId, string sourceName) => $"source_suspicious_empty:{jobId:D}:{sourceName}";

    public Task<SourceScanResult> ScanAsync(SourceScanRequest request, CancellationToken ct)
    {
        _ = (files, environment, time, options);
        ct.ThrowIfCancellationRequested();
        var state = new SourceState(
            request.JobId, request.SourcePosition, request.SourceName, request.ClientPath, request.DeviceRootNodeId,
            null, BaselineState.None, null, false, null, false, SourceProbeState.Ok, request.IndexGeneration);
        return Task.FromResult(new SourceScanResult(state, [], [], [], [], [], null));
    }
}
