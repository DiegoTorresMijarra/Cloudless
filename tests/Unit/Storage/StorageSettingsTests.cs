using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Infrastructure.Settings;
using Xunit;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Infrastructure;
using DeviceCloud.Storage.Infrastructure.Imaging;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0043: defaults and ranges of the Storage settings (storage.md section 8).</summary>
public class StorageSettingsTests
{
    private static StorageSettingsSnapshot Valid => new();

    private static IReadOnlyList<string> Errors(StorageSettingsSnapshot s) => StorageSettingsValidator.Validate(s);

    // Escenario: valores por defecto
    [Fact]
    public void Defaults_are_valid_and_match_the_documented_values()
    {
        var s = Valid;
        Assert.Empty(Errors(s));
        Assert.True(s.DefaultVersioning.Enabled);
        Assert.Equal(10, s.DefaultVersioning.MaxVersions);
        Assert.Equal(90, s.DefaultVersioning.MaxAgeDays);
        Assert.Equal(30, s.DefaultTrashDays);
        Assert.Equal(TimeSpan.FromDays(7), s.BlobGcGracePeriod);
        Assert.Equal(TimeSpan.FromHours(1), s.BlobGcResumeAfter);
        Assert.Equal(3, s.TransactionRetry.MaxAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(50), s.TransactionRetry.BaseDelay);
        Assert.Null(s.DefaultUserQuotaBytes);
        Assert.Equal(128, s.MaxNodeDepth);
        Assert.Equal(3, s.TreeLockRevalidationAttempts);
        Assert.Equal(500, s.ListPageMaxSize);
        Assert.Equal(256L * 1024 * 1024, s.Thumbnails.MaxSourceBytes);
        Assert.Equal(100_000_000, s.Thumbnails.MaxSourcePixels);
        Assert.Equal(60, s.Thumbnails.TimeoutSeconds);
        Assert.Equal(3, s.Thumbnails.MaxAttempts);
        Assert.Equal(1, s.Thumbnails.Concurrency);
        Assert.True(s.Thumbnails.HeicEnabled);
        Assert.Equal(TimeSpan.FromHours(24), s.Maintenance.RunRetentionInterval);
        Assert.Equal(TimeSpan.FromDays(7), s.Maintenance.RecomputeUsageInterval);
        Assert.Equal(TimeSpan.FromMinutes(5), s.Maintenance.ProcessSpaceDeletionInterval);
        Assert.Equal(TimeSpan.FromSeconds(5), s.Maintenance.ProcessThumbnailsPollInterval);
        Assert.Equal(BlobStoreProvider.FileSystem, s.BlobStore.Provider);
        Assert.Equal("/data/blobs", s.BlobStore.FileSystemRootPath);
        Assert.Equal(80, StorageSettingsSnapshot.QuotaWarningPercent);
    }

    public static TheoryData<string, StorageSettingsSnapshot> OutOfRange => new()
    {
        { "Storage:DefaultVersioning:MaxVersions", Valid with { DefaultVersioning = new(true, 0, 90) } },
        { "Storage:DefaultVersioning:MaxVersions", Valid with { DefaultVersioning = new(true, 1001, 90) } },
        { "Storage:DefaultVersioning:MaxAgeDays", Valid with { DefaultVersioning = new(true, 10, 0) } },
        { "Storage:DefaultVersioning:MaxAgeDays", Valid with { DefaultVersioning = new(true, 10, 3651) } },
        { "Storage:DefaultTrashDays", Valid with { DefaultTrashDays = 0 } },
        { "Storage:DefaultTrashDays", Valid with { DefaultTrashDays = 3651 } },
        { "Storage:BlobGcGracePeriod", Valid with { BlobGcGracePeriod = TimeSpan.Zero } },
        { "Storage:BlobGcGracePeriod", Valid with { BlobGcGracePeriod = TimeSpan.FromDays(91) } },
        { "Storage:BlobGcResumeAfter", Valid with { BlobGcResumeAfter = TimeSpan.FromMinutes(4) } },
        { "Storage:BlobGcResumeAfter", Valid with { BlobGcResumeAfter = TimeSpan.FromDays(8) } },
        { "Storage:TransactionRetry:MaxAttempts", Valid with { TransactionRetry = new(0, TimeSpan.FromMilliseconds(50)) } },
        { "Storage:TransactionRetry:MaxAttempts", Valid with { TransactionRetry = new(11, TimeSpan.FromMilliseconds(50)) } },
        { "Storage:TransactionRetry:BaseDelay", Valid with { TransactionRetry = new(3, TimeSpan.FromMilliseconds(9)) } },
        { "Storage:TransactionRetry:BaseDelay", Valid with { TransactionRetry = new(3, TimeSpan.FromMilliseconds(1001)) } },
        { "Storage:DefaultUserQuotaBytes", Valid with { DefaultUserQuotaBytes = -1 } },
        { "Storage:TreeLockRevalidationAttempts", Valid with { TreeLockRevalidationAttempts = 0 } },
        { "Storage:TreeLockRevalidationAttempts", Valid with { TreeLockRevalidationAttempts = 11 } },
        { "Storage:MaxNodeDepth", Valid with { MaxNodeDepth = 15 } },
        { "Storage:MaxNodeDepth", Valid with { MaxNodeDepth = 513 } },
        { "Storage:ListFilterMaxScan", Valid with { ListFilterMaxScan = 499 } },
        { "Storage:ListFilterMaxScan", Valid with { ListFilterMaxScan = 50_001 } },
        { "Storage:SearchMaxScan", Valid with { SearchMaxScan = 199 } },
        { "Storage:SearchMaxScan", Valid with { SearchMaxScan = 20_001 } },
        { "Storage:SearchMinChars", Valid with { SearchMinChars = 2 } },
        { "Storage:SearchMinChars", Valid with { SearchMinChars = 11 } },
        { "Storage:Cursor:Lifetime", Valid with { CursorLifetime = TimeSpan.FromMinutes(4) } },
        { "Storage:Cursor:Lifetime", Valid with { CursorLifetime = TimeSpan.FromHours(25) } },
        { "Storage:ListPageMaxSize", Valid with { ListPageMaxSize = 49 } },
        { "Storage:ListPageMaxSize", Valid with { ListPageMaxSize = 5001 } },
        { "Storage:Thumbnails:MaxSourceBytes", Valid with { Thumbnails = new() { MaxSourceBytes = 0 } } },
        { "Storage:Thumbnails:MaxSourcePixels", Valid with { Thumbnails = new() { MaxSourcePixels = 0 } } },
        { "Storage:Thumbnails:TimeoutSeconds", Valid with { Thumbnails = new() { TimeoutSeconds = 0 } } },
        { "Storage:Thumbnails:MaxAttempts", Valid with { Thumbnails = new() { MaxAttempts = 0 } } },
        { "Storage:Thumbnails:Concurrency", Valid with { Thumbnails = new() { Concurrency = 0 } } },
        { "Storage:Maintenance:RunRetentionInterval", Valid with { Maintenance = new() { RunRetentionInterval = TimeSpan.FromSeconds(59) } } },
        { "Storage:Maintenance:CollectGarbageInterval", Valid with { Maintenance = new() { CollectGarbageInterval = TimeSpan.FromDays(31) } } },
        { "Storage:Maintenance:ProcessThumbnailsPollInterval", Valid with { Maintenance = new() { ProcessThumbnailsPollInterval = TimeSpan.FromMilliseconds(999) } } },
        { "Storage:Maintenance:ProcessThumbnailsPollInterval", Valid with { Maintenance = new() { ProcessThumbnailsPollInterval = TimeSpan.FromMinutes(6) } } },
        { "Storage:BlobStore:FileSystem:RootPath", Valid with { BlobStore = new() { FileSystemRootPath = " " } } },
        { "Storage:BlobStore:S3:Endpoint", Valid with { BlobStore = new() { Provider = BlobStoreProvider.S3, S3Endpoint = "not a url", S3Bucket = "x" } } },
        { "Storage:BlobStore:S3:Bucket", Valid with { BlobStore = new() { Provider = BlobStoreProvider.S3, S3Endpoint = "http://s3:8333", S3Bucket = "" } } },
    };

    // Escenario: valor fuera de rango
    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_value_out_of_range_is_rejected_naming_the_setting(string setting, StorageSettingsSnapshot snapshot)
    {
        var errors = Errors(snapshot);
        Assert.Contains(errors, e => e.Contains(setting, StringComparison.Ordinal));
    }

    [Fact]
    public void The_limits_themselves_are_accepted()
    {
        var s = Valid with
        {
            DefaultVersioning = new(true, 1000, 3650),
            DefaultTrashDays = 1,
            BlobGcGracePeriod = TimeSpan.FromDays(1),
            BlobGcResumeAfter = TimeSpan.FromDays(7),
            TransactionRetry = new(10, TimeSpan.FromMilliseconds(1000)),
            DefaultUserQuotaBytes = 0,
            MaxNodeDepth = 16,
            ListPageMaxSize = 5000,
        };
        Assert.Empty(Errors(s));
        Assert.Empty(Errors(Valid with { DefaultVersioning = new(true, 1, 1), MaxNodeDepth = 512, ListPageMaxSize = 50 }));
        Assert.Empty(Errors(Valid with { DefaultVersioning = new(false, null, null) }));
    }

    // Escenario: proveedor desconocido
    [Fact]
    public void An_unknown_provider_stops_the_host_listing_the_admitted_ones()
    {
        var options = new StorageOptions { BlobStore = { Provider = "Ftp" } };
        var result = new StorageOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Storage:BlobStore:Provider", result.FailureMessage);
        Assert.Contains("FileSystem", result.FailureMessage);
        Assert.Contains("S3", result.FailureMessage);
    }

    [Fact]
    public void Options_bind_to_a_valid_snapshot_and_a_zero_grace_period_is_rejected_with_range()
    {
        Assert.True(new StorageOptionsValidator().Validate(null, new StorageOptions()).Succeeded);

        var result = new StorageOptionsValidator().Validate(null, new StorageOptions { BlobGcGracePeriod = TimeSpan.Zero });
        Assert.True(result.Failed);
        Assert.Contains("Storage:BlobGcGracePeriod", result.FailureMessage);
        Assert.Contains("1.00:00:00", result.FailureMessage);
        Assert.Contains("90.00:00:00", result.FailureMessage);
    }

    [Fact]
    public void The_provider_name_is_case_insensitive()
    {
        var options = new StorageOptions { BlobStore = { Provider = "filesystem" } };
        Assert.True(new StorageOptionsValidator().Validate(null, options).Succeeded);
        Assert.Equal(BlobStoreProvider.FileSystem, options.ToSnapshot().BlobStore.Provider);
    }

    // Issue 0279: Storage:Metadata:MaxHeaderBytes (storage.md 14.3).
    [Theory]
    [InlineData(64 * 1024, true)]
    [InlineData(16 * 1024 * 1024, true)]
    [InlineData(64 * 1024 - 1, false)]
    [InlineData(16 * 1024 * 1024 + 1, false)]
    public void The_header_limit_of_the_metadata_has_a_range(int bytes, bool valid)
    {
        var errors = Errors(Valid with { Metadata = new(bytes) });

        Assert.Equal(valid, errors.Count == 0);
        if (!valid)
            Assert.Contains("Storage:Metadata:MaxHeaderBytes", Assert.Single(errors));
    }

    [Fact]
    public void The_module_uses_the_real_reader_with_the_configured_limit()
    {
        var services = new ServiceCollection();
        services.AddStorageModule();
        services.Configure<StorageOptions>(o => o.Metadata.MaxHeaderBytes = 128 * 1024);
        services.AddStoragePersistence(o => o.ConnectionString = "Host=localhost;Database=x;Username=x;Password=x");

        Assert.Equal(typeof(ExifImageMetadataReader), Assert.Single(services, d => d.ServiceType == typeof(IImageMetadataReader)).ImplementationType);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Equal(128 * 1024, scope.ServiceProvider.GetRequiredService<ImageMetadataSettings>().MaxHeaderBytes);
    }
}
