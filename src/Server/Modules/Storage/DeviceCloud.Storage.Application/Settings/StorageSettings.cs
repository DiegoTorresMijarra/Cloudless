using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Settings;

/// <summary>Default versioning policy as configured (validated by <see cref="StorageSettingsValidator"/>).</summary>
public sealed record DefaultVersioningSettings(bool Enabled = true, int? MaxVersions = 10, int? MaxAgeDays = 90)
{
    /// <summary>The domain policy; only call it on validated settings.</summary>
    public VersioningPolicy ToPolicy() => VersioningPolicy.Create(Enabled, MaxVersions, MaxAgeDays);
}

public sealed record TransactionRetrySettings(int MaxAttempts = 3, TimeSpan BaseDelay = default)
{
    public TimeSpan BaseDelay { get; init; } = BaseDelay == default ? TimeSpan.FromMilliseconds(50) : BaseDelay;
}

public sealed record ThumbnailSettings
{
    public long MaxSourceBytes { get; init; } = 256L * 1024 * 1024;
    public long MaxSourcePixels { get; init; } = 100_000_000;
    public int TimeoutSeconds { get; init; } = 60;
    public int MaxAttempts { get; init; } = 3;
    public int Concurrency { get; init; } = 1;

    /// <summary>HEIC through Magick.NET (decision of the user on spike 0065). Off: HEIC has no thumbnail (<c>Unsupported</c>) and never fails.</summary>
    public bool HeicEnabled { get; init; } = true;
}

/// <summary>Intervals of the maintenance jobs (storage.md section 6.13).</summary>
public sealed record MaintenanceSettings
{
    public TimeSpan RunRetentionInterval { get; init; } = TimeSpan.FromHours(24);
    public TimeSpan PurgeExpiredTrashInterval { get; init; } = TimeSpan.FromHours(24);
    public TimeSpan CollectGarbageInterval { get; init; } = TimeSpan.FromHours(24);
    public TimeSpan RecomputeUsageInterval { get; init; } = TimeSpan.FromDays(7);
    public TimeSpan ReconcileWithIdentityInterval { get; init; } = TimeSpan.FromHours(24);
    public TimeSpan ProcessSpaceDeletionInterval { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Polling interval of <c>ProcessThumbnails</c> (continuous job, 5 s by default).</summary>
    public TimeSpan ProcessThumbnailsPollInterval { get; init; } = TimeSpan.FromSeconds(5);
}

public enum BlobStoreProvider
{
    FileSystem,
    S3,
}

/// <summary>Which <c>IBlobStore</c> adapter runs and where (ADR-0005). Credentials never live here: they come from environment variables (0012).</summary>
public sealed record BlobStoreSettings
{
    public BlobStoreProvider Provider { get; init; } = BlobStoreProvider.FileSystem;
    public string FileSystemRootPath { get; init; } = "/data/blobs";
    public string S3Endpoint { get; init; } = "";
    public string S3Bucket { get; init; } = "";
    public string S3Profile { get; init; } = "";
}

/// <summary>Limits of a zip download (consumed by issue 0142).</summary>
public sealed record ZipSettings(long MaxBytes = 20L * 1024 * 1024 * 1024, int MaxFiles = 10_000);

/// <summary>
/// Immutable view of the Storage settings (storage.md section 8). Defaults are the documented ones; use cases read
/// <see cref="IStorageSettings.Current"/> every time.
/// </summary>
public sealed record StorageSettingsSnapshot
{
    /// <summary>Warning threshold of quotas, fixed (decision of the user, Q3): not a setting.</summary>
    public const int QuotaWarningPercent = 80;

    public DefaultVersioningSettings DefaultVersioning { get; init; } = new();
    public int DefaultTrashDays { get; init; } = 30;
    public TimeSpan BlobGcGracePeriod { get; init; } = TimeSpan.FromDays(7);
    public TimeSpan BlobGcResumeAfter { get; init; } = TimeSpan.FromHours(1);
    public TransactionRetrySettings TransactionRetry { get; init; } = new();

    /// <summary>Attempts of an operation that took the tree lock of a Space the Node has since left (storage.md 12.11.1).</summary>
    public int TreeLockRevalidationAttempts { get; init; } = 3;

    /// <summary>Quota given to a new user; null means no limit.</summary>
    public long? DefaultUserQuotaBytes { get; init; }

    public ZipSettings Zip { get; init; } = new();

    public int MaxNodeDepth { get; init; } = 128;
    public int ListPageMaxSize { get; init; } = 500;
    public ThumbnailSettings Thumbnails { get; init; } = new();
    public MaintenanceSettings Maintenance { get; init; } = new();
    public BlobStoreSettings BlobStore { get; init; } = new();
}

/// <summary>Port: the Storage settings read from configuration (Q17).</summary>
public interface IStorageSettings
{
    StorageSettingsSnapshot Current { get; }
}

/// <summary>Range validation of the settings. Messages name the setting as <c>Storage:Name</c> and give the allowed range.</summary>
public static class StorageSettingsValidator
{
    public static readonly IReadOnlyList<string> BlobStoreProviders = [nameof(BlobStoreProvider.FileSystem), nameof(BlobStoreProvider.S3)];

    public static IReadOnlyList<string> Validate(StorageSettingsSnapshot s)
    {
        var errors = new List<string>();

        var v = s.DefaultVersioning;
        if (v.MaxVersions is < VersioningPolicy.MinVersions or > VersioningPolicy.MaxVersionsLimit)
            errors.Add($"Storage:DefaultVersioning:MaxVersions must be between {VersioningPolicy.MinVersions} and {VersioningPolicy.MaxVersionsLimit} or empty for no limit (got {v.MaxVersions}).");
        if (v.MaxAgeDays is < VersioningPolicy.MinAgeDays or > VersioningPolicy.MaxAgeDaysLimit)
            errors.Add($"Storage:DefaultVersioning:MaxAgeDays must be between {VersioningPolicy.MinAgeDays} and {VersioningPolicy.MaxAgeDaysLimit} or empty for no limit (got {v.MaxAgeDays}).");

        Range(errors, "DefaultTrashDays", s.DefaultTrashDays, Space.MinTrashDays, Space.MaxTrashDays);
        Range(errors, "BlobGcGracePeriod", s.BlobGcGracePeriod, TimeSpan.FromDays(1), TimeSpan.FromDays(90));
        Range(errors, "BlobGcResumeAfter", s.BlobGcResumeAfter, TimeSpan.FromMinutes(5), TimeSpan.FromDays(7));
        Range(errors, "TransactionRetry:MaxAttempts", s.TransactionRetry.MaxAttempts, 1, 10);
        Range(errors, "TreeLockRevalidationAttempts", s.TreeLockRevalidationAttempts, 1, 10);
        Range(errors, "TransactionRetry:BaseDelay", s.TransactionRetry.BaseDelay, TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(1000));
        if (s.DefaultUserQuotaBytes is < 0)
            errors.Add($"Storage:DefaultUserQuotaBytes must be 0 or more, or empty for no limit (got {s.DefaultUserQuotaBytes}).");
        Range(errors, "MaxNodeDepth", s.MaxNodeDepth, 16, 512);
        Range(errors, "ListPageMaxSize", s.ListPageMaxSize, 50, 5000);

        var t = s.Thumbnails;
        Positive(errors, "Thumbnails:MaxSourceBytes", t.MaxSourceBytes);
        Positive(errors, "Thumbnails:MaxSourcePixels", t.MaxSourcePixels);
        Positive(errors, "Thumbnails:TimeoutSeconds", t.TimeoutSeconds);
        Positive(errors, "Thumbnails:MaxAttempts", t.MaxAttempts);
        Range(errors, "Thumbnails:Concurrency", t.Concurrency, 1, 64);

        var m = s.Maintenance;
        var min = TimeSpan.FromMinutes(1);
        var max = TimeSpan.FromDays(30);
        Range(errors, "Maintenance:RunRetentionInterval", m.RunRetentionInterval, min, max);
        Range(errors, "Maintenance:PurgeExpiredTrashInterval", m.PurgeExpiredTrashInterval, min, max);
        Range(errors, "Maintenance:CollectGarbageInterval", m.CollectGarbageInterval, min, max);
        Range(errors, "Maintenance:RecomputeUsageInterval", m.RecomputeUsageInterval, min, max);
        Range(errors, "Maintenance:ReconcileWithIdentityInterval", m.ReconcileWithIdentityInterval, min, max);
        Range(errors, "Maintenance:ProcessSpaceDeletionInterval", m.ProcessSpaceDeletionInterval, min, max);
        Range(errors, "Maintenance:ProcessThumbnailsPollInterval", m.ProcessThumbnailsPollInterval, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5));

        var b = s.BlobStore;
        if (!Enum.IsDefined(b.Provider))
            errors.Add($"Storage:BlobStore:Provider must be one of {string.Join(", ", BlobStoreProviders)}.");
        else if (b.Provider == BlobStoreProvider.FileSystem && string.IsNullOrWhiteSpace(b.FileSystemRootPath))
            errors.Add("Storage:BlobStore:FileSystem:RootPath must not be empty when Provider is FileSystem.");
        else if (b.Provider == BlobStoreProvider.S3)
        {
            if (!Uri.TryCreate(b.S3Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https"))
                errors.Add("Storage:BlobStore:S3:Endpoint must be an absolute http or https URL when Provider is S3.");
            if (string.IsNullOrWhiteSpace(b.S3Bucket))
                errors.Add("Storage:BlobStore:S3:Bucket must not be empty when Provider is S3.");
        }

        return errors;
    }

    private static void Range(List<string> errors, string name, TimeSpan value, TimeSpan min, TimeSpan max)
    {
        if (value < min || value > max)
            errors.Add($"Storage:{name} must be between {min} and {max} (got {value}).");
    }

    private static void Range(List<string> errors, string name, int value, int min, int max)
    {
        if (value < min || value > max)
            errors.Add($"Storage:{name} must be between {min} and {max} (got {value}).");
    }

    private static void Positive(List<string> errors, string name, long value)
    {
        if (value < 1)
            errors.Add($"Storage:{name} must be 1 or more (got {value}).");
    }
}
