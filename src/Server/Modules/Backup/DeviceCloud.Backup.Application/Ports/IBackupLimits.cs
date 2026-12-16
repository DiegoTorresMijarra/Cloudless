namespace DeviceCloud.Backup.Application.Ports;

/// <summary>
/// Limits owned by other modules that the validation of a manifest needs (Ingest <c>MaxFileBytes</c>, Storage <c>MaxNodeDepth</c>). Backup.Application
/// does not reference their settings, so the Host implements this port.
/// </summary>
public interface IBackupLimits
{
    long MaxFileBytes { get; }
    int MaxNodeDepth { get; }
}
