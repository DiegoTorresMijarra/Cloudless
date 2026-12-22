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
    public int MaxConcurrentPatchesPerUser { get; init; } = 4;
    public int MaxOpenUploadsPerUser { get; init; } = 8;
    public long MaxStagedBytesPerUser { get; init; } = 20 * GiB;
    public TimeSpan FinalizeLease { get; init; } = TimeSpan.FromMinutes(5);
    public int StoreRetryAttempts { get; init; } = 3;
    /// <summary>First wait between the retries of <c>StoreBlobAsync</c>; it grows by 4 each time (1, 4 and 16 s).</summary>
    public TimeSpan StoreRetryBaseDelay { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>How long a quota reservation lasts after Ingest extends it: Backup's <c>RunInactivityTimeout + ReservationExpiryMargin</c> (6 h + 1 h). The Host composes it from the Backup settings; it is not an Ingest setting of its own.</summary>
    public TimeSpan ReservationHorizon { get; init; } = TimeSpan.FromHours(7);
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
        var errors = new List<string>();
        const long MiB = IngestSettingsSnapshot.MiB, GiB = IngestSettingsSnapshot.GiB, TiB = IngestSettingsSnapshot.TiB;
        Range(errors, "MaxFileBytes", s.MaxFileBytes, MiB, TiB);
        Range(errors, "MaxPatchBytes", s.MaxPatchBytes, 1, 512 * MiB);
        Range(errors, "UploadInactivityExpiry", s.UploadInactivityExpiry, TimeSpan.FromHours(1), TimeSpan.FromDays(7));
        Range(errors, "MaxConcurrentPatchesPerDevice", s.MaxConcurrentPatchesPerDevice, 1, 32);
        Range(errors, "StagingMinFreeBytes", s.StagingMinFreeBytes, 1, 100 * GiB);
        if (string.IsNullOrWhiteSpace(s.StagingRootPath)) errors.Add("Ingest:Staging:RootPath must not be empty.");
        Range(errors, "MaxOpenUploadsPerDevice", s.MaxOpenUploadsPerDevice, 1, 64);
        Range(errors, "MaxStagedBytesPerDevice", s.MaxStagedBytesPerDevice, GiB, TiB);
        Range(errors, "FinalizeLease", s.FinalizeLease, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(60));
        Range(errors, "StoreRetryAttempts", s.StoreRetryAttempts, 0, 10);
        Range(errors, "StoreRetryBaseDelay", s.StoreRetryBaseDelay, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(1));
        Range(errors, "ReservationHorizon", s.ReservationHorizon, TimeSpan.FromHours(1), TimeSpan.FromHours(48));
        Range(errors, "ReservationExtendInterval", s.ReservationExtendInterval, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(120));
        Range(errors, "StagingOrphanAge", s.StagingOrphanAge, TimeSpan.FromMinutes(5), TimeSpan.FromDays(7));
        Range(errors, "UploadGrantMaxAge", s.UploadGrantMaxAge, TimeSpan.FromDays(1), TimeSpan.FromDays(30));
        Range(errors, "Maintenance:ExpireInactiveUploadsInterval", s.Maintenance.ExpireInactiveUploads, TimeSpan.FromMinutes(1), TimeSpan.FromHours(24));
        Range(errors, "Maintenance:CleanStagingInterval", s.Maintenance.CleanStaging, TimeSpan.FromMinutes(1), TimeSpan.FromHours(24));
        Range(errors, "TransactionRetry:MaxAttempts", s.TransactionRetry.MaxAttempts, 1, 10);
        return errors;
    }

    private static void Range<T>(List<string> errors, string name, T value, T min, T max) where T : IComparable<T>
    {
        if (value.CompareTo(min) < 0 || value.CompareTo(max) > 0)
            errors.Add(string.Create(CultureInfo.InvariantCulture, $"Ingest:{name} must be between {min} and {max} (was {value})."));
    }
}
