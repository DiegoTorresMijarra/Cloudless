namespace DeviceCloud.Backup.Application.Ports;

/// <summary>Names of the unique indexes the use cases translate into error codes (the adapter creates them with these names).</summary>
public static class BackupConstraints
{
    public const string JobName = "UX_backup_jobs_DeviceId_NormalizedName";
    public const string SourceName = "UX_job_sources_DeviceRootNodeId_NormalizedName";
}
