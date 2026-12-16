using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>
/// Issue 0122 (backup.md 6.11): reacts to <c>DeviceRevoked</c> and <c>UserDeactivated</c> by ending the active Runs as Cancelled.
/// Each Run goes through <see cref="RunTerminator"/>, which is idempotent, so a repeated or lost-then-repaired event changes nothing twice.
/// </summary>
public sealed class DeviceCutHandlers(IBackupRunRepository runs, RunTerminator terminator)
    : IIdentityEventHandler<DeviceRevoked>, IIdentityEventHandler<UserDeactivated>
{
    public async Task HandleAsync(DeviceRevoked @event, CancellationToken ct) =>
        await CutAsync(await Snapshot(runs.ListActiveByDeviceAsync(new DeviceId(@event.DeviceId), ct), ct), EndReasons.DeviceRevoked, ct);

    public async Task HandleAsync(UserDeactivated @event, CancellationToken ct) =>
        await CutAsync(await Snapshot(runs.ListActiveByUserAsync(new UserId(@event.UserId), ct), ct), EndReasons.UserDeactivated, ct);

    private static async Task<List<Guid>> Snapshot(IAsyncEnumerable<BackupRun> source, CancellationToken ct)
    {
        var ids = new List<Guid>();
        await foreach (var run in source.WithCancellation(ct)) ids.Add(run.Id.Value);
        return ids;
    }

    /// <summary>One Run failing to end does not stop the others; the next ReconcileDevices pass retries it.</summary>
    private async Task CutAsync(List<Guid> ids, string reason, CancellationToken ct)
    {
        foreach (var id in ids)
        {
            try
            {
                await terminator.TerminateAsync(id, reason, AuditPrincipal.System, null, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Left for ReconcileDevices.
            }
        }
    }
}
