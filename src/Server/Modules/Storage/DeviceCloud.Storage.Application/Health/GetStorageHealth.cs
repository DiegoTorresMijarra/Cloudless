using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;

namespace DeviceCloud.Storage.Application.Health;

public sealed record BlobStoreHealth(string Provider, long? TotalBytes, long? FreeBytes, bool Warn);

public sealed record MaintenanceLastRun(DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status);

public sealed record MaintenanceHealth(string Kind, MaintenanceLastRun? LastRun, bool Running);

public sealed record ThumbnailBacklogHealth(int Pending, int Failed);

public sealed record StorageHealthView(BlobStoreHealth BlobStore, IReadOnlyList<MaintenanceHealth> Maintenance, ThumbnailBacklogHealth Thumbnails);

/// <summary>Issue 0150 (storage.md 12.7).</summary>
#pragma warning disable CS9113 // skeleton
public sealed class GetStorageHealth(
    IStorageSettings settings, IBlobStoreCapacityProbe capacity, IMaintenanceRunRepository runs, IThumbnailRepository thumbnails, IAuditLog audit, TimeProvider time)
{
    public const string Operation = "health.get";

    public Task<StorageHealthView> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(new StorageHealthView(new BlobStoreHealth("", null, null, false), [], new ThumbnailBacklogHealth(0, 0)));
}
