namespace DeviceCloud.Backup.Domain;

/// <summary>
/// The key of a path in the plan of a Run: the normalized source and the normalized segments (backup.md section 2.4). The normalization of a
/// segment is the Storage one, so the caller passes it in; the domain does not see Storage.
/// </summary>
public sealed record RelativePathKey
{
    private RelativePathKey() { }

    public string NormalizedSource { get; private init; } = "";
    public IReadOnlyList<string> Segments { get; private init; } = [];
    public string Value { get; private init; } = "";

    /// <summary>Splits a relative path by <c>/</c>; an empty, <c>.</c> or <c>..</c> segment or a limit exceeded is <c>invalid_path</c>.</summary>
    public static IReadOnlyList<string> Split(string relativePath, PathLimits? limits = null)
    {
        limits ??= new PathLimits();
        if (string.IsNullOrEmpty(relativePath)) throw Invalid("the path is empty");
        if (relativePath.Length > limits.PathMaxChars) throw Invalid($"the path exceeds {limits.PathMaxChars} characters");
        var segments = relativePath.Split('/');
        if (segments.Length > limits.PathMaxSegments) throw Invalid($"the path exceeds {limits.PathMaxSegments} segments");
        foreach (var s in segments)
            if (s.Length == 0 || s is "." or "..") throw Invalid("the path has an empty, '.' or '..' segment");
        return segments;
    }

    public static RelativePathKey Create(string normalizedSource, string relativePath, Func<string, string> normalizeSegment, PathLimits? limits = null)
    {
        var segments = Split(relativePath, limits);
        var normalized = segments.Select(normalizeSegment).ToList();
        return new RelativePathKey
        {
            NormalizedSource = normalizedSource, Segments = segments, Value = normalizedSource + "/" + string.Join('/', normalized),
        };
    }

    public bool Equals(RelativePathKey? other) => other is not null && Value == other.Value;
    public override int GetHashCode() => Value.GetHashCode(StringComparison.Ordinal);

    private static BackupDomainException Invalid(string why) => new(BackupErrorCodes.InvalidPath, why);
}
