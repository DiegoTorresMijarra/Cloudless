using DeviceCloud.Ingest.Application;
using Xunit;

namespace DeviceCloud.Unit.Tests.Ingest;

/// <summary>Issue 0107: defaults and ranges of ingest.md section 8.</summary>
public class IngestSettingsTests
{
    private const long MiB = IngestSettingsSnapshot.MiB;
    private const long GiB = IngestSettingsSnapshot.GiB;

    [Fact]
    public void The_defaults_are_valid_and_match_the_documentation()
    {
        var s = new IngestSettingsSnapshot();

        Assert.Empty(IngestSettingsValidator.Validate(s));
        Assert.Equal(10 * GiB, s.MaxFileBytes);
        Assert.Equal(64 * MiB, s.MaxPatchBytes);
        Assert.Equal(TimeSpan.FromHours(24), s.UploadInactivityExpiry);
        Assert.Equal(4, s.MaxConcurrentPatchesPerDevice);
        Assert.Equal(5 * GiB, s.StagingMinFreeBytes);
        Assert.Equal(8, s.MaxOpenUploadsPerDevice);
        Assert.Equal(20 * GiB, s.MaxStagedBytesPerDevice);
        Assert.Equal(TimeSpan.FromMinutes(5), s.FinalizeLease);
        Assert.Equal(3, s.StoreRetryAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), s.ReservationExtendInterval);
        Assert.Equal(TimeSpan.FromSeconds(1), s.StoreRetryBaseDelay);
        Assert.Equal(TimeSpan.FromHours(7), s.ReservationHorizon);
        Assert.Equal(TimeSpan.FromHours(1), s.StagingOrphanAge);
        Assert.Equal(TimeSpan.FromDays(7), s.UploadGrantMaxAge);
        Assert.Equal(TimeSpan.FromMinutes(15), s.Maintenance.ExpireInactiveUploads);
        Assert.Equal(TimeSpan.FromHours(1), s.Maintenance.CleanStaging);
    }

    public static TheoryData<string, IngestSettingsSnapshot> OutOfRange => new()
    {
        { "MaxFileBytes", new() { MaxFileBytes = 0 } },
        { "MaxFileBytes", new() { MaxFileBytes = IngestSettingsSnapshot.TiB + 1 } },
        { "MaxPatchBytes", new() { MaxPatchBytes = 0 } },
        { "MaxPatchBytes", new() { MaxPatchBytes = 513 * MiB } },
        { "UploadInactivityExpiry", new() { UploadInactivityExpiry = TimeSpan.FromMinutes(59) } },
        { "UploadInactivityExpiry", new() { UploadInactivityExpiry = TimeSpan.FromDays(8) } },
        { "MaxConcurrentPatchesPerDevice", new() { MaxConcurrentPatchesPerDevice = 0 } },
        { "MaxConcurrentPatchesPerDevice", new() { MaxConcurrentPatchesPerDevice = 33 } },
        { "StagingMinFreeBytes", new() { StagingMinFreeBytes = 0 } },
        { "MaxOpenUploadsPerDevice", new() { MaxOpenUploadsPerDevice = 65 } },
        { "MaxStagedBytesPerDevice", new() { MaxStagedBytesPerDevice = GiB - 1 } },
        { "FinalizeLease", new() { FinalizeLease = TimeSpan.FromMinutes(61) } },
        { "StoreRetryAttempts", new() { StoreRetryAttempts = -1 } },
        { "StoreRetryAttempts", new() { StoreRetryAttempts = 11 } },
        { "ReservationExtendInterval", new() { ReservationExtendInterval = TimeSpan.FromMinutes(121) } },
        { "StoreRetryBaseDelay", new() { StoreRetryBaseDelay = TimeSpan.Zero } },
        { "ReservationHorizon", new() { ReservationHorizon = TimeSpan.FromHours(49) } },
        { "StagingOrphanAge", new() { StagingOrphanAge = TimeSpan.FromMinutes(4) } },
        { "UploadGrantMaxAge", new() { UploadGrantMaxAge = TimeSpan.FromDays(31) } },
        { "Maintenance:ExpireInactiveUploadsInterval", new() { Maintenance = new() { ExpireInactiveUploads = TimeSpan.FromSeconds(30) } } },
        { "Maintenance:CleanStagingInterval", new() { Maintenance = new() { CleanStaging = TimeSpan.FromDays(2) } } },
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_value_out_of_range_is_reported_with_the_name_of_the_setting(string name, IngestSettingsSnapshot snapshot)
    {
        var errors = IngestSettingsValidator.Validate(snapshot);

        Assert.Contains(errors, e => e.StartsWith($"Ingest:{name} must be between", StringComparison.Ordinal));
    }

    [Fact]
    public void The_bounds_themselves_are_valid()
    {
        // MaxPatchBytes cannot exceed MaxFileBytes (settings.md 2), so each end of the two ranges is checked on its own.
        Assert.Empty(IngestSettingsValidator.Validate(new() { MaxFileBytes = MiB, MaxPatchBytes = MiB, MaxOpenUploadsPerDevice = 64, StoreRetryAttempts = 0 }));
        Assert.Empty(IngestSettingsValidator.Validate(new() { MaxPatchBytes = 512 * MiB }));
    }
}
