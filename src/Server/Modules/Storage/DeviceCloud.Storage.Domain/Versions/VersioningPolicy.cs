namespace DeviceCloud.Storage.Domain;

/// <summary>
/// Versioning policy of a Space or of a Folder override (storage.md section 2.5). A null limit means no limit by that criterion.
/// </summary>
public sealed record VersioningPolicy
{
    public const int MinVersions = 1, MaxVersionsLimit = 1000;
    public const int MinAgeDays = 1, MaxAgeDaysLimit = 3650;

    private VersioningPolicy(bool enabled, int? maxVersions, int? maxAgeDays)
    {
        Enabled = enabled;
        MaxVersions = maxVersions;
        MaxAgeDays = maxAgeDays;
    }

    public bool Enabled { get; }
    public int? MaxVersions { get; }
    public int? MaxAgeDays { get; }

    /// <summary>Enabled, 10 Versions, 90 days.</summary>
    public static VersioningPolicy Default { get; } = new(true, 10, 90);

    /// <summary>Builds a policy; fails with <c>invalid_policy</c> when a limit is out of range.</summary>
    public static VersioningPolicy Create(bool enabled, int? maxVersions, int? maxAgeDays)
    {
        if (maxVersions is < MinVersions or > MaxVersionsLimit)
            throw new StorageDomainException(StorageErrorCodes.InvalidPolicy, $"MaxVersions is between {MinVersions} and {MaxVersionsLimit}.");
        if (maxAgeDays is < MinAgeDays or > MaxAgeDaysLimit)
            throw new StorageDomainException(StorageErrorCodes.InvalidPolicy, $"MaxAgeDays is between {MinAgeDays} and {MaxAgeDaysLimit}.");
        return new VersioningPolicy(enabled, maxVersions, maxAgeDays);
    }
}

/// <summary>A Folder or DeviceRoot ancestor and the override it carries, if any.</summary>
public readonly record struct AncestorOverride(NodeId NodeId, VersioningPolicy? Override);

/// <summary>The policy that applies to a File and where it comes from (<c>InheritedFromNodeId</c> is null when it is the Space's).</summary>
public readonly record struct EffectivePolicy(VersioningPolicy Policy, NodeId? InheritedFromNodeId);

public static class EffectivePolicyResolver
{
    /// <summary>
    /// The override of the nearest ancestor that has one, or the Space's policy. The override replaces the whole policy
    /// (section 2.5). <paramref name="ancestorsNearestFirst"/> starts at the File's parent.
    /// </summary>
    public static EffectivePolicy Resolve(VersioningPolicy spacePolicy, IEnumerable<AncestorOverride> ancestorsNearestFirst)
    {
        foreach (var ancestor in ancestorsNearestFirst)
            if (ancestor.Override is not null)
                return new EffectivePolicy(ancestor.Override, ancestor.NodeId);
        return new EffectivePolicy(spacePolicy, null);
    }
}

public static class PolicyChange
{
    /// <summary>
    /// True when <paramref name="next"/> keeps less history than <paramref name="previous"/>: turning versioning off, or lowering
    /// a limit (a limit that was null and now is set counts as lower). It asks for confirmation (section 2.5).
    /// </summary>
    public static bool IsStricter(VersioningPolicy previous, VersioningPolicy next)
    {
        if (!previous.Enabled) return false;
        if (!next.Enabled) return true;
        return Lower(previous.MaxVersions, next.MaxVersions) || Lower(previous.MaxAgeDays, next.MaxAgeDays);
    }

    private static bool Lower(int? previous, int? next) =>
        next is not null && (previous is null || next < previous);
}
