namespace DeviceCloud.Backup.Domain;

/// <summary>A folder of the device that a Job backs up (backup.md section 2.2). Names reach the domain already validated and normalized.</summary>
public sealed record JobSource
{
    private JobSource() { }

    public string Name { get; private init; } = "";
    public string NormalizedName { get; private init; } = "";
    public string ClientPath { get; private init; } = "";
    public JobFilters? Filters { get; private init; }

    public static JobSource Create(string name, string normalizedName, string clientPath, JobFilters? filters = null)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(normalizedName)) throw new BackupDomainException(BackupErrorCodes.InvalidName, "the source name is empty");
        if (string.IsNullOrWhiteSpace(clientPath)) throw new BackupDomainException(BackupErrorCodes.InvalidPath, "the client path of the source is empty");
        return new JobSource { Name = name, NormalizedName = normalizedName, ClientPath = clientPath, Filters = filters };
    }

    /// <summary>A Job has at least one source and at most <see cref="JobLimits.MaxSourcesPerJob"/>, with distinct normalized names.</summary>
    public static void EnsureValidSet(IReadOnlyCollection<JobSource> sources, JobLimits limits)
    {
        if (sources.Count == 0) throw new BackupDomainException(BackupErrorCodes.InvalidName, "a Job needs at least one source");
        if (sources.Count > limits.MaxSourcesPerJob) throw new BackupDomainException(BackupErrorCodes.TooManySources, $"at most {limits.MaxSourcesPerJob} sources");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in sources)
            if (!seen.Add(s.NormalizedName)) throw new BackupDomainException(BackupErrorCodes.SourceNameTaken, $"the source name '{s.Name}' is repeated");
    }
}
