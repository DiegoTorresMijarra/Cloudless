using DeviceCloud.Settings.Contracts;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Ingest.Infrastructure.Settings;

public sealed class IngestStagingOptions
{
    public string RootPath { get; set; } = new IngestSettingsSnapshot().StagingRootPath;
}

public sealed class IngestMaintenanceOptions
{
    public TimeSpan ExpireInactiveUploadsInterval { get; set; } = new IngestMaintenanceIntervals().ExpireInactiveUploads;
    public TimeSpan CleanStagingInterval { get; set; } = new IngestMaintenanceIntervals().CleanStaging;
}

public sealed class IngestTransactionRetryOptions
{
    public int MaxAttempts { get; set; } = 3;
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(50);
}

/// <summary>The <c>Ingest</c> section of the configuration (environment variables <c>Ingest__...</c>); defaults of ingest.md section 8.</summary>
public sealed class IngestOptions
{
    public const string SectionName = "Ingest";

    private static readonly IngestSettingsSnapshot D = new();

    public long MaxFileBytes { get; set; } = D.MaxFileBytes;
    public long MaxPatchBytes { get; set; } = D.MaxPatchBytes;
    public TimeSpan UploadInactivityExpiry { get; set; } = D.UploadInactivityExpiry;
    public int MaxConcurrentPatchesPerDevice { get; set; } = D.MaxConcurrentPatchesPerDevice;
    public long StagingMinFreeBytes { get; set; } = D.StagingMinFreeBytes;
    public IngestStagingOptions Staging { get; set; } = new();
    public int MaxOpenUploadsPerDevice { get; set; } = D.MaxOpenUploadsPerDevice;
    public long MaxStagedBytesPerDevice { get; set; } = D.MaxStagedBytesPerDevice;
    public int MaxConcurrentPatchesPerUser { get; set; } = D.MaxConcurrentPatchesPerUser;
    public int MaxOpenUploadsPerUser { get; set; } = D.MaxOpenUploadsPerUser;
    public long MaxStagedBytesPerUser { get; set; } = D.MaxStagedBytesPerUser;
    public TimeSpan FinalizeLease { get; set; } = D.FinalizeLease;
    public int StoreRetryAttempts { get; set; } = D.StoreRetryAttempts;
    public TimeSpan StoreRetryBaseDelay { get; set; } = D.StoreRetryBaseDelay;
    /// <summary>Composed by the Host (<c>Backup:RunInactivityTimeout + Backup:ReservationExpiryMargin</c>); any configured value is overwritten.</summary>
    public TimeSpan ReservationHorizon { get; set; } = D.ReservationHorizon;
    public TimeSpan ReservationExtendInterval { get; set; } = D.ReservationExtendInterval;
    public TimeSpan StagingOrphanAge { get; set; } = D.StagingOrphanAge;
    public TimeSpan UploadGrantMaxAge { get; set; } = D.UploadGrantMaxAge;
    public IngestMaintenanceOptions Maintenance { get; set; } = new();
    public IngestTransactionRetryOptions TransactionRetry { get; set; } = new();

    public IngestSettingsSnapshot ToSnapshot() => new()
    {
        MaxFileBytes = MaxFileBytes,
        MaxPatchBytes = MaxPatchBytes,
        UploadInactivityExpiry = UploadInactivityExpiry,
        MaxConcurrentPatchesPerDevice = MaxConcurrentPatchesPerDevice,
        StagingMinFreeBytes = StagingMinFreeBytes,
        StagingRootPath = Staging.RootPath,
        MaxOpenUploadsPerDevice = MaxOpenUploadsPerDevice,
        MaxStagedBytesPerDevice = MaxStagedBytesPerDevice,
        MaxConcurrentPatchesPerUser = MaxConcurrentPatchesPerUser,
        MaxOpenUploadsPerUser = MaxOpenUploadsPerUser,
        MaxStagedBytesPerUser = MaxStagedBytesPerUser,
        FinalizeLease = FinalizeLease,
        StoreRetryAttempts = StoreRetryAttempts,
        StoreRetryBaseDelay = StoreRetryBaseDelay,
        ReservationHorizon = ReservationHorizon,
        ReservationExtendInterval = ReservationExtendInterval,
        StagingOrphanAge = StagingOrphanAge,
        UploadGrantMaxAge = UploadGrantMaxAge,
        Maintenance = new()
        {
            ExpireInactiveUploads = Maintenance.ExpireInactiveUploadsInterval,
            CleanStaging = Maintenance.CleanStagingInterval,
        },
        TransactionRetry = new(TransactionRetry.MaxAttempts, TransactionRetry.BaseDelay),
    };
}

/// <summary>Range validation at startup; every failure names the setting as <c>Ingest:Name</c>.</summary>
public sealed class IngestOptionsValidator(IServiceProviderIsService? services = null) : IValidateOptions<IngestOptions>
{
    public ValidateOptionsResult Validate(string? name, IngestOptions options)
    {
        _ = services;
        var errors = IngestSettingsValidator.Validate(options.ToSnapshot());
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>Adapter of <see cref="IIngestSettings"/> over <see cref="IOptionsMonitor{TOptions}"/>.</summary>
public sealed class IngestSettings(IOptionsMonitor<IngestOptions> options, ISettingsReader? business = null) : IIngestSettings
{
    public IngestSettingsSnapshot Current => business is null ? options.CurrentValue.ToSnapshot() : options.CurrentValue.ToSnapshot();
}
