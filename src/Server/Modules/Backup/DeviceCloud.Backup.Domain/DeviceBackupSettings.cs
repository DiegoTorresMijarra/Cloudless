namespace DeviceCloud.Backup.Domain;

/// <summary>
/// Per-Device Backup settings (backup.md 15.1). Without a row the Device has no upload bandwidth limit and the version is 0; every change
/// increases <see cref="Version"/>, which is the revision of <c>If-Match</c>.
/// </summary>
public sealed class DeviceBackupSettings
{
    public const long MinUploadBandwidthLimitBytesPerSecond = 65_536;
    public const long MaxUploadBandwidthLimitBytesPerSecond = 1_073_741_824;

    public DeviceId DeviceId { get; set; }
    public UserId UserId { get; set; }
    public long? UploadBandwidthLimitBytesPerSecond { get; set; }
    public int Version { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public UserId UpdatedByUserId { get; set; }

    /// <summary><c>null</c> means "no limit"; a value must be within the range of the specification.</summary>
    public static bool IsValidUploadLimit(long? bytesPerSecond) =>
        bytesPerSecond is null or (>= MinUploadBandwidthLimitBytesPerSecond and <= MaxUploadBandwidthLimitBytesPerSecond);
}
