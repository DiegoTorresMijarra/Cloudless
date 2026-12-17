namespace DeviceCloud.Backup.Domain;

/// <summary>
/// The filters of a Job or a source (backup.md section 2.2). The server only checks their syntax; the agent applies them.
/// </summary>
public sealed record JobFilters
{
    public const int MaxPatterns = 50;
    public const int MaxPatternLength = 256;

    private JobFilters() { }

    public static JobFilters None { get; } = new();
    public IReadOnlyList<string> Include { get; private init; } = [];
    public IReadOnlyList<string> Exclude { get; private init; } = [];
    public long? MaxFileSizeBytes { get; private init; }
    public bool ExcludeHidden { get; private init; }

    public static JobFilters Create(IEnumerable<string>? include = null, IEnumerable<string>? exclude = null, long? maxFileSizeBytes = null,
        bool excludeHidden = false)
    {
        if (maxFileSizeBytes is <= 0) throw Invalid("the maximum file size must be positive");
        return new JobFilters
        {
            Include = Patterns(include, "include"), Exclude = Patterns(exclude, "exclude"), MaxFileSizeBytes = maxFileSizeBytes,
            ExcludeHidden = excludeHidden,
        };
    }

    public bool Equals(JobFilters? other) =>
        other is not null && Include.SequenceEqual(other.Include) && Exclude.SequenceEqual(other.Exclude)
        && MaxFileSizeBytes == other.MaxFileSizeBytes && ExcludeHidden == other.ExcludeHidden;

    public override int GetHashCode()
    {
        var h = new HashCode();
        foreach (var p in Include) h.Add(p, StringComparer.Ordinal);
        h.Add('|');
        foreach (var p in Exclude) h.Add(p, StringComparer.Ordinal);
        h.Add(MaxFileSizeBytes);
        h.Add(ExcludeHidden);
        return h.ToHashCode();
    }

    private static IReadOnlyList<string> Patterns(IEnumerable<string>? source, string list)
    {
        var patterns = source?.ToList() ?? [];
        if (patterns.Count > MaxPatterns) throw Invalid($"at most {MaxPatterns} {list} patterns");
        foreach (var p in patterns)
        {
            if (string.IsNullOrWhiteSpace(p)) throw Invalid($"an {list} pattern is empty");
            if (p.Length > MaxPatternLength) throw Invalid($"an {list} pattern exceeds {MaxPatternLength} characters");
            if (p.Any(char.IsControl)) throw Invalid($"an {list} pattern has control characters");
            if (p.Contains("***", StringComparison.Ordinal)) throw Invalid($"malformed {list} pattern '{p}'");
        }
        return patterns.AsReadOnly();
    }

    private static BackupDomainException Invalid(string why) => new(BackupErrorCodes.InvalidFilter, why);
}
