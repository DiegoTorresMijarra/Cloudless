using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Contracts.Backup.V1;
using Microsoft.Extensions.FileSystemGlobbing;

namespace DeviceCloud.Agent.Pc.Core.Backup.Filters;

/// <summary>
/// The include and exclude rules of a Job or of one of its sources (agente-pc.md 4.3). Paths are relative to the source,
/// with '/'. A platform whose names ignore case is Windows: its patterns ignore it too and its attributes can hide.
/// </summary>
public sealed class JobFilterMatcher
{
    private const string FictitiousRoot = "/";

    private readonly PathRules _rules;
    private readonly PatternSet _include;
    private readonly PatternSet _exclude;
    private readonly long? _maxFileSizeBytes;
    private readonly bool _excludeHidden;

    public JobFilterMatcher(AgentFilters? filters, PathRules rules)
    {
        _rules = rules;
        _include = new PatternSet(filters?.Include ?? [], rules);
        _exclude = new PatternSet(filters?.Exclude ?? [], rules);
        _maxFileSizeBytes = filters?.MaxFileSizeBytes;
        _excludeHidden = filters?.ExcludeHidden ?? false;
    }

    /// <summary>The filters of a source replace those of the Job.</summary>
    public static JobFilterMatcher For(AgentJob job, AgentJobSource source, PathRules rules) =>
        new(source.Filters ?? job.Filters, rules);

    /// <summary>Whether a folder, and so everything under it, is left out. Include patterns say nothing about folders.</summary>
    public bool IsDirectoryExcluded(string relativePath, FsEntryAttributes attributes = FsEntryAttributes.None)
    {
        if (IsHidden(attributes))
            return true;

        // The folder and every folder above it.
        for (var end = relativePath.IndexOf('/', StringComparison.Ordinal);
             ;
             end = relativePath.IndexOf('/', end + 1))
        {
            var prefix = end < 0 ? relativePath : relativePath[..end];
            var name = prefix.AsSpan(prefix.LastIndexOf('/') + 1);
            if ((_excludeHidden && name.StartsWith(".")) || _exclude.Matches(prefix))
                return true;
            if (end < 0)
                return false;
        }
    }

    public bool IsFileIncluded(string relativePath, long size = 0, FsEntryAttributes attributes = FsEntryAttributes.None) =>
        // What leaves a folder out leaves out a file of the same name, and both apply along the whole path.
        !IsDirectoryExcluded(relativePath, attributes)
        && !(size > _maxFileSizeBytes)
        && (_include.IsEmpty || _include.Matches(relativePath));

    private bool IsHidden(FsEntryAttributes attributes) =>
        _excludeHidden && !_rules.CaseSensitive && (attributes & (FsEntryAttributes.Hidden | FsEntryAttributes.System)) != 0;

    private sealed class PatternSet
    {
        private readonly Matcher? _library;
        private readonly SegmentGlob[] _own;
        private readonly SegmentGlob[] _ownForBackslash;

        public PatternSet(IReadOnlyList<string> patterns, PathRules rules)
        {
            IsEmpty = patterns.Count == 0;
            var ignoreCase = !rules.CaseSensitive;
            var plain = patterns.Where(p => !p.Contains('?', StringComparison.Ordinal)).ToList();
            if (plain.Count > 0)
            {
                _library = new Matcher(ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
                _library.AddIncludePatterns(plain);
            }

            _own = patterns.Except(plain).Select(p => SegmentGlob.Parse(p, ignoreCase)).ToArray();
            // Where '\' is part of a name, the library would take it for a separator.
            _ownForBackslash = rules.Separator == '\\'
                ? []
                : patterns.Select(p => SegmentGlob.Parse(p, ignoreCase)).ToArray();
        }

        public bool IsEmpty { get; }

        public bool Matches(string relativePath)
        {
            if (_ownForBackslash.Length > 0 && relativePath.Contains('\\', StringComparison.Ordinal))
                return _ownForBackslash.Any(g => g.IsMatch(relativePath));

            return _own.Any(g => g.IsMatch(relativePath))
                || (_library?.Match(FictitiousRoot, [relativePath]).HasMatches ?? false);
        }
    }
}
