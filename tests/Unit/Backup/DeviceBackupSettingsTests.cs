using Xunit;
using DeviceCloud.Backup.Domain;

namespace DeviceCloud.Unit.Tests.Backup;

/// <summary>Issue 0179, domain layer: the range of the upload bandwidth limit.</summary>
public sealed class DeviceBackupSettingsTests
{
    [Theory]
    [InlineData(65_536L)]
    [InlineData(2_097_152L)]
    [InlineData(1_073_741_824L)]
    [InlineData(null)]
    public void A_limit_within_the_range_or_no_limit_is_valid(long? value) => Assert.True(DeviceBackupSettings.IsValidUploadLimit(value));

    [Theory]
    [InlineData(65_535L)]
    [InlineData(1_000L)]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(1_073_741_825L)]
    [InlineData(long.MaxValue)]
    public void A_limit_outside_the_range_is_invalid(long value) => Assert.False(DeviceBackupSettings.IsValidUploadLimit(value));
}
