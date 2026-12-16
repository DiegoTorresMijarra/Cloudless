namespace DeviceCloud.Backup.Domain;

public sealed record MassDeletionPolicy(int MaxFiles = 100, int MaxPercent = 20, int MinSourceFiles = 50)
{
    public bool IsMassive(IReadOnlyDictionary<string, long> activeFilesBySource, IReadOnlyDictionary<string, int> deletionsBySource) =>
        throw new NotImplementedException();
}
