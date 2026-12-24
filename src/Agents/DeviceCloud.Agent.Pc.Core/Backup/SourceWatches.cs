using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

public sealed record SourceWatchOptions
{
    public TimeSpan FullScanMaxAge { get; init; } = TimeSpan.FromHours(24);

    /// <summary>More folders than this to list, and the whole source is scanned.</summary>
    public int MaxDirtyDirectories { get; init; } = 1000;

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMinutes(1);

    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>What a partial scan may rely on: the folders to list and the root they belong to.</summary>
public sealed record PartialScan(ScanScope Scope, RootIdentity Root, string? Device);

/// <param name="Partial">Whether only a part of the tree was listed.</param>
public sealed record ScanCoverage(bool Partial, bool Complete, RootIdentity? Root, string? Device);

/// <summary>One scan of one source, from before it starts until its plan is saved.</summary>
public sealed class WatchTicket
{
    public PartialScan? Partial { get; init; }
}

/// <summary>The watchers of the sources and what each one has seen since the last full scan. All of it in memory.</summary>
public sealed class SourceWatches(IChangeWatcher watcher, TimeProvider time, SourceWatchOptions? options = null) : IDisposable
{
    private readonly IChangeWatcher _watcher = watcher;
    private readonly TimeProvider _time = time;
    private readonly SourceWatchOptions _options = options ?? new();

    /// <summary>Watches the sources of these jobs and stops watching the others.</summary>
    public void Sync(IReadOnlyList<AgentJob> jobs)
    {
    }

    /// <summary>Called before the scan: the watcher is alive from here on.</summary>
    public WatchTicket Begin(SourceScanRequest request, bool fullRequired) => new();

    /// <summary>Called once the plan made with the scan is saved. Without it, what was dirty stays dirty.</summary>
    public void Commit(WatchTicket ticket, SourceScanResult result)
    {
    }

    public void Dispose()
    {
    }
}
