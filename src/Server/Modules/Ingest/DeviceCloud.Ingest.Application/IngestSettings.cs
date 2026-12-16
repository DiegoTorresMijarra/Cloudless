using System.Globalization;

namespace DeviceCloud.Ingest.Application;

public sealed record IngestRetrySettings(int MaxAttempts, TimeSpan BaseDelay);

public sealed record IngestMaintenanceIntervals
{
    public TimeSpan ExpireInactiveUploads { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan CleanStaging { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>The settings of ingest.md section 8 with their defaults.</summary>
public sealed record IngestSettingsSnapshot
{
    public const long MiB = 1024L * 1024;
    public const long GiB = 1024L * MiB;
    public const long TiB = 1024L * GiB;

    public long MaxFileBytes { get; init; } = 10 * GiB;
    public long MaxPatchBytes { get; init; } = 64 * MiB;
    public TimeSpan UploadInactivityExpiry { get; init; } = TimeSpan.FromHours(24);
    public int MaxConcurrentPatchesPerDevice { get; init; } = 4;
    public long StagingMinFreeBytes { get; init; } = 5 * GiB;
    public string StagingRootPath { get; init; } = "/data/staging";
    public int MaxOpenUploadsPerDevice { get; init; } = 8;
    public long MaxStagedBytesPerDevice { get; init; } = 20 * GiB;
    public TimeSpan FinalizeLease { get; init; } = TimeSpan.FromMinutes(5);
    public int StoreRetryAttempts { get; init; } = 3;
    public TimeSpan ReservationExtendInterval { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan StagingOrphanAge { get; init; } = TimeSpan.FromHours(1);
    public TimeSpan UploadGrantMaxAge { get; init; } = TimeSpan.FromDays(7);
    public IngestMaintenanceIntervals Maintenance { get; init; } = new();
    public IngestRetrySettings TransactionRetry { get; init; } = new(3, TimeSpan.FromMilliseconds(50));
}

/// <summary>Range checks of ingest.md section 8. Every message names the setting as <c>Ingest:Name</c>.</summary>
public static class IngestSettingsValidator
{
    public static IReadOnlyList<string> Validate(IngestSettingsSnapshot s)
    {
        _ = s; // red-commit skeleton
        var errors = new List<string>();
        return errors;
    }

    private static void Range<T>(List<string> errors, string name, T value, T min, T max) where T : IComparable<T>
    {
        if (value.CompareTo(min) < 0 || value.CompareTo(max) > 0)
            errors.Add(string.Create(CultureInfo.InvariantCulture, $"Ingest:{name} must be between {min} and {max} (was {value})."));
    }
}
