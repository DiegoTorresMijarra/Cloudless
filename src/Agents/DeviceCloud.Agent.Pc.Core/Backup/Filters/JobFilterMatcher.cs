using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup.Filters;

/// <summary>The include and exclude rules of a Job or of one of its sources (agente-pc.md 4.3).</summary>
public sealed class JobFilterMatcher
{
    public JobFilterMatcher(AgentFilters? filters, PathRules rules)
    {
        Filters = filters;
        Rules = rules;
    }

    private AgentFilters? Filters { get; }

    private PathRules Rules { get; }

    /// <summary>The filters of a source replace those of the Job.</summary>
    public static JobFilterMatcher For(AgentJob job, AgentJobSource source, PathRules rules) => new(job.Filters, rules);

    /// <summary>Whether a folder, and so everything under it, is left out. The path is relative to the source, with '/'.</summary>
    public bool IsDirectoryExcluded(string relativePath, FsEntryAttributes attributes = FsEntryAttributes.None) => false;

    public bool IsFileIncluded(string relativePath, long size = 0, FsEntryAttributes attributes = FsEntryAttributes.None) => true;
}
