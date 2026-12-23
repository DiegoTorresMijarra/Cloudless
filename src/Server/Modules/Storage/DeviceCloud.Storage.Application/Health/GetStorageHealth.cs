using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Storage.Application.Health;

public sealed record BlobStoreHealth(string Provider, long? TotalBytes, long? FreeBytes, bool Warn);

public sealed record MaintenanceLastRun(DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status);

public sealed record MaintenanceHealth(string Kind, MaintenanceLastRun? LastRun, bool Running);

public sealed record ThumbnailBacklogHealth(int Pending, int Failed);

public sealed record StorageHealthView(BlobStoreHealth BlobStore, IReadOnlyList<MaintenanceHealth> Maintenance, ThumbnailBacklogHealth Thumbnails);

/// <summary>Issue 0150 (storage.md 12.7): the Storage panel. Only a superadmin in the PWA reads it; a refusal is audited, a read is not.</summary>
public sealed class GetStorageHealth(
    IStorageSettings settings, IBlobStoreCapacityProbe capacity, IMaintenanceRunRepository runs, IThumbnailRepository thumbnails, IAuditLog audit, TimeProvider time)
{
    public const string Operation = "health.get";

    public async Task<StorageHealthView> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct)
    {
        await DemandAsync(principal, sourceAddress, ct);

        var current = settings.Current;
        var volume = await capacity.GetAsync(ct);
        var warn = volume is not null && (decimal)volume.FreeBytes * 100 < (decimal)volume.TotalBytes * current.Health.FreeSpaceWarnPercent;

        var maintenance = new List<MaintenanceHealth>();
        foreach (var kind in Enum.GetValues<MaintenanceKind>())
        {
            var last = (await runs.ListAsync(kind, 1, ct)).FirstOrDefault();
            maintenance.Add(new MaintenanceHealth(MaintenanceAdministration.NameOf(kind),
                last is null ? null : new MaintenanceLastRun(last.StartedAt, last.FinishedAt, last.Status.ToString()),
                last?.Status == MaintenanceStatus.Running));
        }

        var backlog = await thumbnails.CountBacklogAsync(ct);
        return new StorageHealthView(
            new BlobStoreHealth(current.BlobStore.Provider.ToString(), volume?.TotalBytes, volume?.FreeBytes, warn),
            maintenance,
            new ThumbnailBacklogHealth(backlog.Pending, backlog.Failed));
    }

    private async Task DemandAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct)
    {
        var code = principal.Type != PrincipalType.User || principal.SessionKind != SessionKind.Pwa
            ? StorageAdministrationPolicy.InteractiveSessionRequiredCode
            : principal.Role != GlobalRole.Superadmin ? MaintenanceAdministration.SuperadminRequired : null;
        if (code is null) return;

        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.AccessDenied,
            AuditOutcome.Denied, null, null, new Dictionary<string, string> { ["operation"] = Operation, ["error"] = code }, sourceAddress), ct);
        throw new SpaceException(code);
    }
}
