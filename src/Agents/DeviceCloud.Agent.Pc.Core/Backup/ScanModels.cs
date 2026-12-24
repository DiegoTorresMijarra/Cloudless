using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>Values of agente-pc.md section 15.</summary>
public sealed record ScanOptions
{
    public int HashParallelism { get; init; } = 1;

    /// <summary>How many times a file that changes while it is read is read before it is given up on.</summary>
    public int HashRereadAttempts { get; init; } = 3;
}

/// <summary>The limits the server publishes that the scan applies (<c>ProtocolLimits</c>).</summary>
public sealed record ScanLimits(long MaxFileBytes, int PathMaxChars = 1024, int PathMaxSegments = 64);

/// <summary>
/// What a partial scan lists, as paths relative to the root ("" is the root). The index entries it does not list count
/// as seen.
/// </summary>
/// <param name="Directories">Folders whose files are examined.</param>
/// <param name="Subtrees">Folders examined with everything that hangs from them.</param>
public sealed record ScanScope(IReadOnlyCollection<string> Directories, IReadOnlyCollection<string> Subtrees);

/// <summary>One source of a Job. <paramref name="Filters"/> are the ones in force for it: its own, or those of the Job. <paramref name="Probe"/> is
/// the probe of the root if the caller already has it. With <paramref name="Scope"/> only a part of the tree is listed.</summary>
public sealed record ScanRequest(
    Guid JobId,
    string SourceName,
    LocalPath Root,
    AgentFilters? Filters,
    ScanLimits Limits,
    IReadOnlyList<IndexEntry> Index,
    SourceRootProbe? Probe = null,
    ScanScope? Scope = null);

/// <summary>A new or changed file, already hashed. <paramref name="MTimeUtc"/> is truncated to milliseconds.</summary>
public sealed record ScanCandidate(
    string RelativePath,
    FsEntry Entry,
    long Size,
    DateTimeOffset MTimeUtc,
    FileId? FileIdentity,
    string Sha256);

/// <summary>Something left out of the run that the user is told about. <paramref name="Code"/> is one of <c>ClientIssueCodes</c>.</summary>
public sealed record ScanIssue(string Code, string RelativePath);

/// <summary>What a scan of one source found. Relative paths use '/'; the empty path is the source itself.</summary>
/// <param name="Candidates">The files to send, ordered by path.</param>
/// <param name="SeenPaths">Every file that is there and takes part: unchanged, candidate or left out with an issue.</param>
/// <param name="ForgottenPaths">Index entries that no longer take part. They are dropped without reporting a deletion.</param>
/// <param name="IncompleteDirectories">Folders whose content is not known, so nothing under them can be taken as deleted.</param>
/// <param name="Issues">What could not be backed up.</param>
/// <param name="EntriesFound">Entries listed under the root, before filtering.</param>
public sealed record ScanResult(
    IReadOnlyList<ScanCandidate> Candidates,
    IReadOnlyList<string> SeenPaths,
    IReadOnlyList<string> ForgottenPaths,
    IReadOnlyList<string> IncompleteDirectories,
    IReadOnlyList<ScanIssue> Issues,
    int EntriesFound)
{
    public bool IsComplete => IncompleteDirectories.Count == 0;
}
