using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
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
/// Issue 0149 (backup.md 14.1, Q84): the active quota reservations held by Runs, for the superadmin (otherwise <c>superadmin_required</c>, audited as
/// <c>backup.access.denied</c>; the interactive-session check is that of the endpoint). Reading is not audited. A reservation whose Run has finished or does
/// not exist is <c>orphan</c>: <c>ReconcileReservations</c> releases it on its next pass.
/// </summary>
public sealed class ListActiveReservations(
    IStorageQueries storage, IBackupRunRepository runs, IBackupJobRepository jobs, IIdentityQueries identity, IAuditLog audit, TimeProvider clock)
{
    public const string Orphan = "orphan";
    private const string InvalidQuery = "invalid_query";

    public async Task<JobOutcome<ActiveReservationsView>> ExecuteAsync(
        CurrentPrincipal principal, Guid? spaceId, Guid? userId, string? sourceAddress, CancellationToken ct)
    {
        if (principal.Role != GlobalRole.Superadmin)
        {
            await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(principal.UserId), BackupAuditActions.AccessDenied, AuditOutcome.Denied,
                null, null, new Dictionary<string, string> { ["reason"] = MaintenanceAdministration.SuperadminRequired, ["operation"] = "reservations.list" },
                sourceAddress), ct);
            return JobOutcome.Fail<ActiveReservationsView>(MaintenanceAdministration.SuperadminRequired);
        }
        if (spaceId is not null && userId is not null) return JobOutcome.Fail<ActiveReservationsView>(InvalidQuery);

        var reservations = (await storage.ListActiveQuotaReservationsByScopeAsync(spaceId, userId, ct))
            .Where(r => r.HolderKind == RunTerminator.HolderKind)
            .OrderByDescending(r => r.RemainingBytes).ThenBy(r => r.HolderId)
            .ToList();
        var items = new List<ActiveReservationView>(reservations.Count);
        foreach (var reservation in reservations) items.Add(await ViewAsync(reservation, ct));
        return JobOutcome.Ok(new ActiveReservationsView(items, new(items.Sum(i => i.RemainingBytes))));
    }

    private async Task<ActiveReservationView> ViewAsync(ActiveQuotaReservationDetail reservation, CancellationToken ct)
    {
        var run = await runs.GetAsync(new BackupRunId(reservation.HolderId), ct);
        var job = run is null ? null : await jobs.GetAsync(run.JobId, ct);
        var device = run is null ? null : await identity.GetDeviceSummaryAsync(run.DeviceId.Value, ct);
        var user = await identity.GetUserSummaryAsync(reservation.UserId, ct);
        return new ActiveReservationView(
            reservation.HolderId, run?.JobId.Value, job?.Name, run?.DeviceId.Value, device?.Name, reservation.UserId, user?.UserName, reservation.SpaceId,
            reservation.SpaceName, run is { IsActive: true } ? RunViews.Snake(run.State.ToString()) : Orphan, run?.StartedAt, run?.LastActivityAt,
            reservation.ReservedBytes, reservation.RemainingBytes, reservation.ExpiresAt);
    }
}
