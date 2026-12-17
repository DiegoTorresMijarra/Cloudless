using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>What a <see cref="ReconcileDevices"/> pass did.</summary>
public sealed record ReconcileDevicesResult(int Devices, int Cut, int Errors);

/// <summary>
/// Issue 0122 (backup.md 6.11 and 6.12): for each Device with active Runs asks Identity once and ends the Runs that should not go on.
/// Revoked (or gone) Devices and deactivated owners end Cancelled, repairing lost events; a Device in relink_required, or relinked after
/// the Run started, ends Failed with <c>device_relink_required</c>. Idempotent; a Device that fails is counted and the pass goes on.
/// </summary>
public sealed class ReconcileDevices(IBackupRunRepository runs, IIdentityQueries identity, RunTerminator terminator)
{
    public async Task<ReconcileDevicesResult> ExecuteAsync(CancellationToken ct)
    {
        var active = new List<(Guid Id, Guid Device, Guid User, DateTimeOffset StartedAt)>();
        await foreach (var run in runs.ListActiveDevicesRunsAsync(ct).WithCancellation(ct))
            active.Add((run.Id.Value, run.DeviceId.Value, run.UserId.Value, run.StartedAt));

        int devices = 0, cut = 0, errors = 0;
        foreach (var group in active.GroupBy(r => r.Device))
        {
            devices++;
            try
            {
                var summary = await identity.GetDeviceSummaryAsync(group.Key, ct);
                foreach (var run in group)
                {
                    var reason = await ReasonAsync(summary, run.User, run.StartedAt, ct);
                    if (reason is null) continue;
                    if (await terminator.TerminateAsync(run.Id, reason, AuditPrincipal.System, null, ct)) cut++;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                errors++;
            }
        }
        return new ReconcileDevicesResult(devices, cut, errors);
    }

    private async Task<string?> ReasonAsync(IdentityDeviceSummary? summary, Guid user, DateTimeOffset startedAt, CancellationToken ct)
    {
        if (summary is null || summary.Status == IdentityDeviceStatus.Revoked) return EndReasons.DeviceRevoked;
        if (!await identity.IsUserActiveAsync(user, ct)) return EndReasons.UserDeactivated;
        if (summary.Status == IdentityDeviceStatus.RelinkRequired) return EndReasons.DeviceRelinkRequired;
        return summary.RelinkedAt is { } relinked && startedAt < relinked ? EndReasons.DeviceRelinkRequired : null;
    }
}
