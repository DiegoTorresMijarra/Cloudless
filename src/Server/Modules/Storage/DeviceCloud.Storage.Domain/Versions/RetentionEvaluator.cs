namespace DeviceCloud.Storage.Domain;

/// <summary>Decides which Versions retention purges (storage.md section 2.5). Never the current one.</summary>
public static class RetentionEvaluator
{
    /// <summary>
    /// The non-current Versions to purge: position (by order key, newest first, 1-based) above <c>MaxVersions</c>, or
    /// <c>SupersededAt &lt;= now - MaxAgeDays</c>; all of them when the policy is disabled.
    /// </summary>
    public static IReadOnlyList<FileVersion> Purgeable(IReadOnlyCollection<FileVersion> versions, VersioningPolicy policy, DateTimeOffset now)
    {
        var nonCurrent = versions.Where(v => !v.IsCurrent).ToList();
        if (!policy.Enabled) return nonCurrent;

        nonCurrent.Sort((a, b) => FileVersion.CompareByKey(b, a)); // newest first
        var purge = new List<FileVersion>();
        for (var i = 0; i < nonCurrent.Count; i++)
        {
            var version = nonCurrent[i];
            var tooMany = policy.MaxVersions is { } max && i + 1 > max;
            var tooOld = policy.MaxAgeDays is { } days && version.SupersededAt is { } superseded && superseded <= now.AddDays(-days);
            if (tooMany || tooOld) purge.Add(version);
        }

        return purge;
    }
}
