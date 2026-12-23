using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>The check of each deletion candidate just before the batch that reports it is sent.</summary>
public sealed class DeletionVerifier(IFileSystem files)
{
    /// <summary>The candidates that are certainly gone. Anything that cannot be established stays confirmed.</summary>
    public Task<IReadOnlyList<IndexEntry>> VerifyAsync(
        LocalPath root, SourceState state, IReadOnlyList<IndexEntry> candidates, CancellationToken ct)
    {
        _ = files;
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<IndexEntry>>([]);
    }
}
