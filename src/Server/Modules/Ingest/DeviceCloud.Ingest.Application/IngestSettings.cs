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
    public int InteractiveBatchMaxItems { get; init; } = 500;
    public int MaxRegisteredUploadsPerUser { get; init; } = 2000;
    /// <summary>tus and <c>/api/uploads/*</c> requests of a user per minute, PATCH excluded (ingest.md 12.4). Configuration only.</summary>
    public int InteractiveTusRequestsPerMinute { get; init; } = 600;
    public TimeSpan InteractiveGrantMaxAge { get; init; } = TimeSpan.FromHours(24);
    public IngestMaintenanceIntervals Maintenance { get; init; } = new();
    public IngestRetrySettings TransactionRetry { get; init; } = new(3, TimeSpan.FromMilliseconds(50));
}

/// <summary>The ranges of the business settings of Ingest (settings.md 2), shared by the catalog and the startup validation.</summary>
public static class IngestBusinessRanges
{
    private const long MiB = IngestSettingsSnapshot.MiB, GiB = IngestSettingsSnapshot.GiB, TiB = IngestSettingsSnapshot.TiB;

    public static readonly (long Min, long Max) MaxFileBytes = (MiB, TiB);
    public static readonly (long Min, long Max) MaxPatchBytes = (MiB, 512 * MiB);
    public static readonly (TimeSpan Min, TimeSpan Max) UploadInactivityExpiry = (TimeSpan.FromHours(1), TimeSpan.FromDays(7));
    public static readonly (int Min, int Max) MaxConcurrentPatches = (1, 32);
    public static readonly (int Min, int Max) MaxOpenUploads = (1, 64);
    public static readonly (long Min, long Max) MaxStagedBytes = (GiB, TiB);
}

/// <summary>The rules between the business settings of Ingest (settings.md 2).</summary>
public static class IngestCrossRules
{
    public sealed record Broken(string Rule, string Message, string Smaller, string Larger);

    public static IEnumerable<Broken> Check(long maxFileBytes, long maxPatchBytes, long maxStagedPerDevice, long maxStagedPerUser)
    {
        if (maxPatchBytes > maxFileBytes)
            yield return new("MaxPatchBytes \u2264 MaxFileBytes", "El tama\u00f1o m\u00e1ximo por PATCH no puede superar el tama\u00f1o m\u00e1ximo de fichero.", "MaxPatchBytes", "MaxFileBytes");
        if (maxFileBytes > maxStagedPerDevice)
            yield return new("MaxFileBytes \u2264 MaxStagedBytesPerDevice", "El tama\u00f1o m\u00e1ximo de fichero no puede superar los bytes en staging por dispositivo.", "MaxFileBytes", "MaxStagedBytesPerDevice");
        if (maxFileBytes > maxStagedPerUser)
            yield return new("MaxFileBytes \u2264 MaxStagedBytesPerUser", "El tama\u00f1o m\u00e1ximo de fichero no puede superar los bytes en staging por usuario.", "MaxFileBytes", "MaxStagedBytesPerUser");
    }
}

/// <summary>Range checks of ingest.md section 8. Every message names the setting as <c>Ingest:Name</c>.</summary>
public static class IngestSettingsValidator
{
    /// <param name="includeBusiness">False when Settings holds the business values: it validates them itself (settings.md 7.1).</param>
    public static IReadOnlyList<string> Validate(IngestSettingsSnapshot s, bool includeBusiness = true)
    {
        var errors = new List<string>();
        const long GiB = IngestSettingsSnapshot.GiB;
        if (includeBusiness)
            ValidateBusiness(errors, s);
        Range(errors, "StagingMinFreeBytes", s.StagingMinFreeBytes, 1, 100 * GiB);
        if (string.IsNullOrWhiteSpace(s.StagingRootPath)) errors.Add("Ingest:Staging:RootPath must not be empty.");
        Range(errors, "FinalizeLease", s.FinalizeLease, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(60));
        Range(errors, "StoreRetryAttempts", s.StoreRetryAttempts, 0, 10);
        Range(errors, "StoreRetryBaseDelay", s.StoreRetryBaseDelay, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(1));
        Range(errors, "ReservationHorizon", s.ReservationHorizon, TimeSpan.FromHours(1), TimeSpan.FromHours(48));
        Range(errors, "ReservationExtendInterval", s.ReservationExtendInterval, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(120));
        Range(errors, "StagingOrphanAge", s.StagingOrphanAge, TimeSpan.FromMinutes(5), TimeSpan.FromDays(7));
        Range(errors, "UploadGrantMaxAge", s.UploadGrantMaxAge, TimeSpan.FromDays(1), TimeSpan.FromDays(30));
        Range(errors, "InteractiveBatchMaxItems", s.InteractiveBatchMaxItems, 10, 5000);
        Range(errors, "InteractiveTusRequestsPerMinute", s.InteractiveTusRequestsPerMinute, 60, 60_000);
        Range(errors, "MaxRegisteredUploadsPerUser", s.MaxRegisteredUploadsPerUser, 100, 100_000);
        Range(errors, "InteractiveGrantMaxAge", s.InteractiveGrantMaxAge, TimeSpan.FromHours(1), TimeSpan.FromDays(7));
        Range(errors, "Maintenance:ExpireInactiveUploadsInterval", s.Maintenance.ExpireInactiveUploads, TimeSpan.FromMinutes(1), TimeSpan.FromHours(24));
        Range(errors, "Maintenance:CleanStagingInterval", s.Maintenance.CleanStaging, TimeSpan.FromMinutes(1), TimeSpan.FromHours(24));
        Range(errors, "TransactionRetry:MaxAttempts", s.TransactionRetry.MaxAttempts, 1, 10);
        return errors;
    }

    private static void ValidateBusiness(List<string> errors, IngestSettingsSnapshot s)
    {
        Range(errors, "MaxFileBytes", s.MaxFileBytes, IngestBusinessRanges.MaxFileBytes);
        Range(errors, "MaxPatchBytes", s.MaxPatchBytes, IngestBusinessRanges.MaxPatchBytes);
        Range(errors, "UploadInactivityExpiry", s.UploadInactivityExpiry, IngestBusinessRanges.UploadInactivityExpiry);
        Range(errors, "MaxConcurrentPatchesPerDevice", s.MaxConcurrentPatchesPerDevice, IngestBusinessRanges.MaxConcurrentPatches);
        Range(errors, "MaxOpenUploadsPerDevice", s.MaxOpenUploadsPerDevice, IngestBusinessRanges.MaxOpenUploads);
        Range(errors, "MaxStagedBytesPerDevice", s.MaxStagedBytesPerDevice, IngestBusinessRanges.MaxStagedBytes);
        Range(errors, "MaxConcurrentPatchesPerUser", s.MaxConcurrentPatchesPerUser, IngestBusinessRanges.MaxConcurrentPatches);
        Range(errors, "MaxOpenUploadsPerUser", s.MaxOpenUploadsPerUser, IngestBusinessRanges.MaxOpenUploads);
        Range(errors, "MaxStagedBytesPerUser", s.MaxStagedBytesPerUser, IngestBusinessRanges.MaxStagedBytes);
        foreach (var broken in IngestCrossRules.Check(s.MaxFileBytes, s.MaxPatchBytes, s.MaxStagedBytesPerDevice, s.MaxStagedBytesPerUser))
            errors.Add($"Ingest:{broken.Smaller} must not be greater than Ingest:{broken.Larger} ({broken.Rule}).");
    }

    private static void Range<T>(List<string> errors, string name, T value, (T Min, T Max) range) where T : IComparable<T> =>
        Range(errors, name, value, range.Min, range.Max);

    private static void Range<T>(List<string> errors, string name, T value, T min, T max) where T : IComparable<T>
    {
        if (value.CompareTo(min) < 0 || value.CompareTo(max) > 0)
            errors.Add(string.Create(CultureInfo.InvariantCulture, $"Ingest:{name} must be between {min} and {max} (was {value})."));
    }
}
