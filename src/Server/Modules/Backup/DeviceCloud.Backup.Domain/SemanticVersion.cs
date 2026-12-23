namespace DeviceCloud.Backup.Domain;

/// <summary>A SemVer 2.0 version, only to tell whether one is newer than another. Build metadata is ignored.</summary>
public sealed class SemanticVersion : IComparable<SemanticVersion>
{
    private SemanticVersion()
    {
    }

    public static bool TryParse(string? text, out SemanticVersion? version)
    {
        version = null;
        return false;
    }

    public int CompareTo(SemanticVersion? other) => 0;

    /// <summary>True when both are versions and <paramref name="candidate"/> has higher precedence than <paramref name="current"/>.</summary>
    public static bool IsNewer(string? candidate, string? current) => false;
}
