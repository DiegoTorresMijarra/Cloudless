namespace DeviceCloud.Backup.Domain;

public sealed record JobSource
{
    public string Name => throw new NotImplementedException();
    public string NormalizedName => throw new NotImplementedException();
    public string ClientPath => throw new NotImplementedException();
    public JobFilters? Filters => throw new NotImplementedException();

    public static JobSource Create(string name, string normalizedName, string clientPath, JobFilters? filters = null) =>
        throw new NotImplementedException();

    public static void EnsureValidSet(IReadOnlyCollection<JobSource> sources, JobLimits limits) => throw new NotImplementedException();
}
