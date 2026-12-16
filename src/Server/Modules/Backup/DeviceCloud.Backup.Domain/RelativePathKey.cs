namespace DeviceCloud.Backup.Domain;

public sealed record RelativePathKey
{
    public string NormalizedSource => throw new NotImplementedException();
    public IReadOnlyList<string> Segments => throw new NotImplementedException();
    public string Value => throw new NotImplementedException();

    public static IReadOnlyList<string> Split(string relativePath, PathLimits? limits = null) => throw new NotImplementedException();

    public static RelativePathKey Create(string normalizedSource, string relativePath, Func<string, string> normalizeSegment,
        PathLimits? limits = null) => throw new NotImplementedException();
}
