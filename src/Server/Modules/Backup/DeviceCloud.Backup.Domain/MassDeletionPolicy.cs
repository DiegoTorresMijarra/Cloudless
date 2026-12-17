namespace DeviceCloud.Backup.Domain;

/// <summary>
/// The mass-deletion rule of a Run in <c>propagate</c> mode (backup.md section 2.7, Q75): a Run is massive when it deletes more than
/// <see cref="MaxFiles"/> files in total, or when, in some source with at least <see cref="MinSourceFiles"/> active files, it deletes strictly
/// more than <see cref="MaxPercent"/> percent of them.
/// </summary>
public sealed record MassDeletionPolicy(int MaxFiles = 100, int MaxPercent = 20, int MinSourceFiles = 50)
{
    public bool IsMassive(IReadOnlyDictionary<string, long> activeFilesBySource, IReadOnlyDictionary<string, int> deletionsBySource)
    {
        long total = 0;
        foreach (var (source, deleted) in deletionsBySource)
        {
            total += deleted;
            if (!activeFilesBySource.TryGetValue(source, out var active) || active < MinSourceFiles) continue;
            if (deleted * 100L > active * MaxPercent) return true;
        }
        return total > MaxFiles;
    }
}
