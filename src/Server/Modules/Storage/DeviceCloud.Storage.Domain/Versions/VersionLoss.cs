namespace DeviceCloud.Storage.Domain;

/// <summary>The Versions that an admission would make a File lose (storage.md 14.1, U2). Pure.</summary>
public static class VersionLoss
{
    /// <summary>
    /// The Version that a disabled policy replaces and the non-current Versions that retention would purge after the admission and would not purge
    /// without it.
    /// </summary>
    public static IReadOnlyList<FileVersion> Of(IReadOnlyCollection<FileVersion> existing, VersionAdmission admission, VersioningPolicy policy, DateTimeOffset now)
    {
        if (admission.Stored is not { } stored)
            return [];
        var demoted = admission.Demoted.ToDictionary(v => v.Id);
        var after = existing.Where(v => v.Id != admission.Replaced?.Id).Select(v => demoted.GetValueOrDefault(v.Id) ?? v).Append(stored).ToList();
        var already = RetentionEvaluator.Purgeable(existing, policy, now).Select(v => v.Id).ToHashSet();
        var lost = RetentionEvaluator.Purgeable(after, policy, now).Where(v => !already.Contains(v.Id)).ToList();
        if (admission.Replaced is { } replaced)
            lost.Add(replaced);
        return lost;
    }
}
