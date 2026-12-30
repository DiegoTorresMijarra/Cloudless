using DeviceCloud.Host.Approvals;
using DeviceCloud.Host.Audit;
using DeviceCloud.Host.Backup;
using DeviceCloud.Host.Identity;
using DeviceCloud.Host.Ingest;
using DeviceCloud.Host.Mcp;
using DeviceCloud.Host.Settings;
using DeviceCloud.Host.Storage;

namespace DeviceCloud.Host.Composition;

public static class ModuleComposition
{
    /// <summary>
    /// Registers the modules of the server. Kept apart from <c>Program</c> so that a fast test can validate the container
    /// with and without a database (issue 0290).
    /// </summary>
    public static WebApplicationBuilder AddDeviceCloudModules(this WebApplicationBuilder builder)
    {
        builder.AddIdentityModule(); // may throw DataProtectionCertificateException (ADR-0046)
        builder.AddAuditModule();
        builder.AddClientGrantMigration();
        builder.AddSettingsModule();
        builder.AddStorageModule();
        builder.AddBackupModule();
        builder.AddApprovalsModule();
        builder.AddIngestModule();
        builder.AddBlobStore();
        builder.AddAuthorizationModule();
        builder.AddDeviceCloudMcp();
        return builder;
    }
}
