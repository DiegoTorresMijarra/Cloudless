using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>An active quota reservation of a Run (backup.md 14.1). It never carries a client path.</summary>
public sealed record ActiveReservationView(
    Guid RunId, Guid? JobId, string? JobName, Guid? DeviceId, string? DeviceName, Guid UserId, string? UserName, Guid SpaceId, string SpaceName,
    string RunState, DateTimeOffset? StartedAt, DateTimeOffset? LastActivityAt, long ReservedBytes, long RemainingBytes, DateTimeOffset ExpiresAt);

public sealed record ActiveReservationTotals(long RemainingBytes);

public sealed record ActiveReservationsView(IReadOnlyList<ActiveReservationView> Items, ActiveReservationTotals Totals);

/// <summary>
/// Issue 0149 (backup.md 14.1, Q84): the active Runs that hold quota, for the superadmin.
/// </summary>
public sealed class ListActiveReservations(
    IStorageQueries storage, IBackupRunRepository runs, IBackupJobRepository jobs, IIdentityQueries identity, IAuditLog audit, TimeProvider clock)
{
    public Task<JobOutcome<ActiveReservationsView>> ExecuteAsync(
        CurrentPrincipal principal, Guid? spaceId, Guid? userId, string? sourceAddress, CancellationToken ct)
    {
        _ = (storage, runs, jobs, identity, audit, clock);
        return Task.FromResult(JobOutcome.Ok(new ActiveReservationsView([], new(0))));
    }
}
