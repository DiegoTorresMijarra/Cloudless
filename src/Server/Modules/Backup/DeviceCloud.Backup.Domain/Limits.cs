namespace DeviceCloud.Backup.Domain;

/// <summary>The settings of backup.md section 9 that the Job rules need (defaults are the documented ones).</summary>
public sealed record JobLimits(int MaxSourcesPerJob = 20, int MinIntervalMinutes = 15)
{
    public const int MaxIntervalMinutes = 43_200;
}

/// <summary>The path limits of backup.md section 2.4.</summary>
public sealed record PathLimits(int PathMaxChars = 1024, int PathMaxSegments = 64);
