using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>One source of a Job with what the agent remembers of it.</summary>
/// <param name="Filters">The ones in force for the source: its own, or those of the Job.</param>
/// <param name="IndexGeneration">The current generation of the index.</param>
/// <param name="Previous">The stored state of the source, or null if it is new.</param>
/// <param name="Index">The stored index entries of the source.</param>
public sealed record SourceScanRequest(
    Guid JobId,
    int SourcePosition,
    string SourceName,
    string ClientPath,
    Guid DeviceRootNodeId,
    DeleteMode DeleteMode,
    AgentFilters? Filters,
    ScanLimits Limits,
    int IndexGeneration,
    SourceState? Previous,
    IReadOnlyList<IndexEntry> Index,
    PartialScan? Partial = null);

/// <summary>
/// What the run of one source may do. The caller removes <paramref name="ForgottenPaths"/> from the index before it
/// stores anything else, and checks <paramref name="DeletionCandidates"/> with <see cref="DeletionVerifier"/> just
/// before sending them.
/// </summary>
/// <param name="State">The state to store. <c>LastProbe</c> is the outcome of the probe of the root.</param>
/// <param name="ForgottenPaths">Index entries to drop without reporting a deletion.</param>
/// <param name="Note">What <c>status</c> has to explain about the source, if anything.</param>
public sealed record SourceScanResult(
    SourceState State,
    IReadOnlyList<ScanCandidate> Candidates,
    IReadOnlyList<string> SeenPaths,
    IReadOnlyList<string> ForgottenPaths,
    IReadOnlyList<IndexEntry> DeletionCandidates,
    IReadOnlyList<ScanIssue> Issues,
    StatusNote? Note)
{
    /// <summary>How the walk went; null when the source was not scanned.</summary>
    public ScanCoverage? Coverage { get; init; }
}

/// <summary>What to do with the stored sources when the sources of a Job change. Neither reports deletions.</summary>
public sealed record SourceChanges(
    IReadOnlyList<(string From, string To)> Renamed,
    IReadOnlyList<string> Removed);
