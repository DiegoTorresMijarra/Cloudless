namespace DeviceCloud.Backup.Domain;

public sealed record JobFilters
{
    public const int MaxPatterns = 50;
    public const int MaxPatternLength = 256;
    public static JobFilters None => throw new NotImplementedException();
    public IReadOnlyList<string> Include => throw new NotImplementedException();
    public IReadOnlyList<string> Exclude => throw new NotImplementedException();
    public long? MaxFileSizeBytes => throw new NotImplementedException();
    public bool ExcludeHidden => throw new NotImplementedException();

    public static JobFilters Create(IEnumerable<string>? include = null, IEnumerable<string>? exclude = null, long? maxFileSizeBytes = null,
        bool excludeHidden = false) => throw new NotImplementedException();
}
