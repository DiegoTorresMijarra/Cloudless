using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>What the Job use cases share: the owner check, the building of the domain objects, the placement of the DeviceRoot and the audit.</summary>
public sealed class JobSupport(IIdentityQueries identity, IAuthorizationService authorization, IStorageQueries storage, IStorageIngestion ingestion,
    IDeviceRootProvisioning roots, IBackupSettings settings, IAuditLog audit, TimeProvider clock)
{
    private readonly object[] _dependencies = [identity, authorization, storage, ingestion, roots, settings, audit, clock];
}
