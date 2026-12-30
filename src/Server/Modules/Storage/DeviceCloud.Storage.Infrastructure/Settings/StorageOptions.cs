using System.Text.Json;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Storage.Application.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Storage.Infrastructure.Settings;

public sealed class DefaultVersioningOptions
{
    public bool Enabled { get; set; } = true;
    public int? MaxVersions { get; set; } = 10;
    public int? MaxAgeDays { get; set; } = 90;
}

public sealed class TransactionRetryOptions
{
    public int MaxAttempts { get; set; } = 3;
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(50);
}

public sealed class ThumbnailOptions
{
    public long MaxSourceBytes { get; set; } = new ThumbnailSettings().MaxSourceBytes;
    public long MaxSourcePixels { get; set; } = new ThumbnailSettings().MaxSourcePixels;
    public int TimeoutSeconds { get; set; } = new ThumbnailSettings().TimeoutSeconds;
    public int MaxAttempts { get; set; } = new ThumbnailSettings().MaxAttempts;
    public int Concurrency { get; set; } = new ThumbnailSettings().Concurrency;
    public bool HeicEnabled { get; set; } = new ThumbnailSettings().HeicEnabled;
}

public sealed class MaintenanceOptions
{
    public TimeSpan RunRetentionInterval { get; set; } = new MaintenanceSettings().RunRetentionInterval;
    public TimeSpan PurgeExpiredTrashInterval { get; set; } = new MaintenanceSettings().PurgeExpiredTrashInterval;
    public TimeSpan CollectGarbageInterval { get; set; } = new MaintenanceSettings().CollectGarbageInterval;
    public TimeSpan RecomputeUsageInterval { get; set; } = new MaintenanceSettings().RecomputeUsageInterval;
    public TimeSpan ReconcileWithIdentityInterval { get; set; } = new MaintenanceSettings().ReconcileWithIdentityInterval;
    public TimeSpan ProcessSpaceDeletionInterval { get; set; } = new MaintenanceSettings().ProcessSpaceDeletionInterval;
    public TimeSpan ProcessThumbnailsPollInterval { get; set; } = new MaintenanceSettings().ProcessThumbnailsPollInterval;
}

public sealed class ZipOptions
{
    public long MaxBytes { get; set; } = new ZipSettings().MaxBytes;
    public int MaxFiles { get; set; } = new ZipSettings().MaxFiles;
    public int MaxConcurrentPerUser { get; set; } = new ZipSettings().MaxConcurrentPerUser;
    public int MaxConcurrentGlobal { get; set; } = new ZipSettings().MaxConcurrentGlobal;
    public int MaxScan { get; set; } = new ZipSettings().MaxScan;
    public int RecheckEveryFiles { get; set; } = new ZipSettings().RecheckEveryFiles;
    public long RecheckEveryBytes { get; set; } = new ZipSettings().RecheckEveryBytes;
}

public sealed class FileSystemBlobStoreOptions
{
    public string RootPath { get; set; } = new BlobStoreSettings().FileSystemRootPath;
}

public sealed class S3BlobStoreSettingsOptions
{
    public string Endpoint { get; set; } = "";
    public string Bucket { get; set; } = "";
    public string Profile { get; set; } = "";
}

public sealed class BlobStoreOptions
{
    /// <summary>A string, not an enum, so that an unknown name reaches the validator instead of failing the binding.</summary>
    public string Provider { get; set; } = nameof(BlobStoreProvider.FileSystem);

    public FileSystemBlobStoreOptions FileSystem { get; set; } = new();
    public S3BlobStoreSettingsOptions S3 { get; set; } = new();
}

public sealed class MetadataOptions
{
    public int MaxHeaderBytes { get; set; } = new DeviceCloud.Storage.Application.Nodes.ImageMetadataSettings().MaxHeaderBytes;
}

public sealed class HealthOptions
{
    public int FreeSpaceWarnPercent { get; set; } = new HealthSettings().FreeSpaceWarnPercent;
}

public sealed class CursorOptions
{
    public TimeSpan Lifetime { get; set; } = new StorageSettingsSnapshot().CursorLifetime;
}

public sealed class ContentTicketOptions
{
    public TimeSpan IdleTimeout { get; set; } = new ContentTicketSettings().IdleTimeout;
    public TimeSpan InlineMaxLifetime { get; set; } = new ContentTicketSettings().InlineMaxLifetime;
    public TimeSpan AttachmentStartTimeout { get; set; } = new ContentTicketSettings().AttachmentStartTimeout;
    public int MaxPerSession { get; set; } = new ContentTicketSettings().MaxPerSession;
}

/// <summary>
/// The <c>Storage</c> section of the configuration (environment variables <c>Storage__...</c>, Q17). Defaults are those of
/// storage.md section 8; the Host binds it and the module validates it at startup (issue 0043).
/// </summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    public DefaultVersioningOptions DefaultVersioning { get; set; } = new();
    public int DefaultTrashDays { get; set; } = new StorageSettingsSnapshot().DefaultTrashDays;
    public TimeSpan BlobGcGracePeriod { get; set; } = new StorageSettingsSnapshot().BlobGcGracePeriod;
    public TimeSpan BlobGcResumeAfter { get; set; } = new StorageSettingsSnapshot().BlobGcResumeAfter;
    public TransactionRetryOptions TransactionRetry { get; set; } = new();
    public int TreeLockRevalidationAttempts { get; set; } = new StorageSettingsSnapshot().TreeLockRevalidationAttempts;
    public long? DefaultUserQuotaBytes { get; set; }
    public int MaxNodeDepth { get; set; } = new StorageSettingsSnapshot().MaxNodeDepth;
    public int CrossSpaceMoveMaxNodes { get; set; } = new StorageSettingsSnapshot().CrossSpaceMoveMaxNodes;
    public int ListPageMaxSize { get; set; } = new StorageSettingsSnapshot().ListPageMaxSize;
    public int ListFilterMaxScan { get; set; } = new StorageSettingsSnapshot().ListFilterMaxScan;
    public int RestoreListingMaxScan { get; set; } = new StorageSettingsSnapshot().RestoreListingMaxScan;
    public int SearchMaxScan { get; set; } = new StorageSettingsSnapshot().SearchMaxScan;
    public int SearchMinChars { get; set; } = new StorageSettingsSnapshot().SearchMinChars;
    public CursorOptions Cursor { get; set; } = new();
    public ZipOptions Zip { get; set; } = new();
    public ContentTicketOptions ContentTicket { get; set; } = new();
    public ThumbnailOptions Thumbnails { get; set; } = new();
    public MaintenanceOptions Maintenance { get; set; } = new();
    public BlobStoreOptions BlobStore { get; set; } = new();
    public HealthOptions Health { get; set; } = new();
    public MetadataOptions Metadata { get; set; } = new();

    public StorageSettingsSnapshot ToSnapshot() => new()
    {
        DefaultVersioning = new(DefaultVersioning.Enabled, DefaultVersioning.MaxVersions, DefaultVersioning.MaxAgeDays),
        DefaultTrashDays = DefaultTrashDays,
        BlobGcGracePeriod = BlobGcGracePeriod,
        BlobGcResumeAfter = BlobGcResumeAfter,
        TransactionRetry = new(TransactionRetry.MaxAttempts, TransactionRetry.BaseDelay),
        TreeLockRevalidationAttempts = TreeLockRevalidationAttempts,
        DefaultUserQuotaBytes = DefaultUserQuotaBytes,
        Zip = new(Zip.MaxBytes, Zip.MaxFiles)
        {
            MaxConcurrentPerUser = Zip.MaxConcurrentPerUser,
            MaxConcurrentGlobal = Zip.MaxConcurrentGlobal,
            MaxScan = Zip.MaxScan,
            RecheckEveryFiles = Zip.RecheckEveryFiles,
            RecheckEveryBytes = Zip.RecheckEveryBytes,
        },
        MaxNodeDepth = MaxNodeDepth,
        CrossSpaceMoveMaxNodes = CrossSpaceMoveMaxNodes,
        ListPageMaxSize = ListPageMaxSize,
        ListFilterMaxScan = ListFilterMaxScan,
        RestoreListingMaxScan = RestoreListingMaxScan,
        SearchMaxScan = SearchMaxScan,
        SearchMinChars = SearchMinChars,
        CursorLifetime = Cursor.Lifetime,
        ContentTicket = new()
        {
            IdleTimeout = ContentTicket.IdleTimeout,
            InlineMaxLifetime = ContentTicket.InlineMaxLifetime,
            AttachmentStartTimeout = ContentTicket.AttachmentStartTimeout,
            MaxPerSession = ContentTicket.MaxPerSession,
        },
        Thumbnails = new()
        {
            MaxSourceBytes = Thumbnails.MaxSourceBytes,
            MaxSourcePixels = Thumbnails.MaxSourcePixels,
            TimeoutSeconds = Thumbnails.TimeoutSeconds,
            MaxAttempts = Thumbnails.MaxAttempts,
            Concurrency = Thumbnails.Concurrency,
            HeicEnabled = Thumbnails.HeicEnabled,
        },
        Maintenance = new()
        {
            RunRetentionInterval = Maintenance.RunRetentionInterval,
            PurgeExpiredTrashInterval = Maintenance.PurgeExpiredTrashInterval,
            CollectGarbageInterval = Maintenance.CollectGarbageInterval,
            RecomputeUsageInterval = Maintenance.RecomputeUsageInterval,
            ReconcileWithIdentityInterval = Maintenance.ReconcileWithIdentityInterval,
            ProcessSpaceDeletionInterval = Maintenance.ProcessSpaceDeletionInterval,
            ProcessThumbnailsPollInterval = Maintenance.ProcessThumbnailsPollInterval,
        },
        Health = new() { FreeSpaceWarnPercent = Health.FreeSpaceWarnPercent },
        Metadata = new(Metadata.MaxHeaderBytes),
        BlobStore = new()
        {
            // An unknown name maps to an undefined value, which the validator rejects naming the admitted providers.
            Provider = Enum.TryParse<BlobStoreProvider>(BlobStore.Provider, ignoreCase: true, out var provider) && Enum.IsDefined(provider)
                ? provider
                : (BlobStoreProvider)(-1),
            FileSystemRootPath = BlobStore.FileSystem.RootPath,
            S3Endpoint = BlobStore.S3.Endpoint,
            S3Bucket = BlobStore.S3.Bucket,
            S3Profile = BlobStore.S3.Profile,
        },
    };
}

/// <summary>Range validation at startup; every failure names the setting as <c>Storage:Name</c>.</summary>
public sealed class StorageOptionsValidator(IServiceProviderIsService? services = null) : IValidateOptions<StorageOptions>
{
    public ValidateOptionsResult Validate(string? name, StorageOptions options)
    {
        var errors = StorageSettingsValidator.Validate(options.ToSnapshot(), includeBusiness: services?.IsService(typeof(ISettingsReader)) != true);
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>Adapter of <see cref="IStorageSettings"/>: business values from Settings, the rest from <see cref="IOptionsMonitor{TOptions}"/>.</summary>
public sealed class StorageSettings(IOptionsMonitor<StorageOptions> options, ISettingsReader? business = null) : IStorageSettings
{
    private readonly BusinessSettingsCache<StorageOptions, StorageSettingsSnapshot> _cache = new(business, o => o.ToSnapshot(), Overlay);

    public StorageSettingsSnapshot Current => _cache.Get(options.CurrentValue);

    private static StorageSettingsSnapshot Overlay(StorageSettingsSnapshot s, ISettingsSnapshot b) => s with
    {
        DefaultVersioning = Versioning(b.GetJson("Storage:DefaultVersioning")),
        DefaultTrashDays = b.GetInt32("Storage:DefaultTrashDays"),
        DefaultUserQuotaBytes = b.GetOptionalInt64("Storage:DefaultUserQuotaBytes"),
        Zip = s.Zip with { MaxBytes = b.GetInt64("Storage:Zip:MaxBytes"), MaxFiles = b.GetInt32("Storage:Zip:MaxFiles") },
    };

    private static DefaultVersioningSettings Versioning(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        int? Optional(string name) => root.GetProperty(name) is { ValueKind: JsonValueKind.Number } value ? value.GetInt32() : null;
        return new(root.GetProperty("Enabled").GetBoolean(), Optional("MaxVersions"), Optional("MaxAgeDays"));
    }
}
