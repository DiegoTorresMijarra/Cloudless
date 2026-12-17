using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>Starts a maintenance job outside its schedule: returns the id of its record, or null if the kind is already running (lock taken).</summary>
public interface IMaintenanceLauncher
{
    Task<Guid?> StartAsync(string kindName, CancellationToken ct);
}

/// <summary>The records of the jobs as the superadmin reads them.</summary>
public sealed record MaintenanceRunView(Guid Id, string Kind, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status, string Stats);

/// <summary>
/// Issue 0123 (backup.md 6.12): <c>POST/GET /api/admin/backup/maintenance</c>. Only the superadmin may use it (<c>superadmin_required</c>, audited as
/// <c>backup.access.denied</c>); the interactive-session check is that of the endpoint. The kind is the kebab-case name of <see cref="BackupMaintenanceKind"/>.
/// </summary>
public sealed class MaintenanceAdministration(IMaintenanceLauncher launcher, IBackupMaintenanceRuns records, IAuditLog audit, TimeProvider clock)
{
    public const string SuperadminRequired = "superadmin_required";
    public const string KindNotFound = "maintenance_kind_not_found";
    public const string AlreadyRunning = "maintenance_already_running";
    public const int PerKind = 10;

    private static readonly IReadOnlyDictionary<string, BackupMaintenanceKind> Kinds = new Dictionary<string, BackupMaintenanceKind>(StringComparer.Ordinal)
    {
        ["abandon-runs"] = BackupMaintenanceKind.AbandonRuns,
        ["reconcile-devices"] = BackupMaintenanceKind.ReconcileDevices,
        ["reconcile-reservations"] = BackupMaintenanceKind.ReconcileReservations,
        ["detect-overdue"] = BackupMaintenanceKind.DetectOverdue,
        ["purge-run-entries"] = BackupMaintenanceKind.PurgeRunEntries,
        ["expire-pending-deletions"] = BackupMaintenanceKind.ExpirePendingDeletions,
    };

    public static string NameOf(BackupMaintenanceKind kind) => Kinds.First(k => k.Value == kind).Key;

    public async Task<JobOutcome<Guid>> RunNowAsync(CurrentPrincipal principal, string kind, string? sourceAddress, CancellationToken ct)
    {
        if (await DenyAsync(principal, "maintenance.run", sourceAddress, ct) is { } code) return JobOutcome.Fail<Guid>(code);
        if (!Kinds.TryGetValue(kind ?? "", out var value)) return JobOutcome.Fail<Guid>(KindNotFound);
        var id = await launcher.StartAsync(NameOf(value), ct);
        return id is { } started ? JobOutcome.Ok(started) : JobOutcome.Fail<Guid>(AlreadyRunning);
    }

    public async Task<JobOutcome<IReadOnlyList<MaintenanceRunView>>> ListAsync(CurrentPrincipal principal, string? kind, string? sourceAddress, CancellationToken ct)
    {
        if (await DenyAsync(principal, "maintenance.list", sourceAddress, ct) is { } code) return JobOutcome.Fail<IReadOnlyList<MaintenanceRunView>>(code);
        BackupMaintenanceKind? filter = null;
        if (!string.IsNullOrEmpty(kind))
        {
            if (!Kinds.TryGetValue(kind, out var value)) return JobOutcome.Fail<IReadOnlyList<MaintenanceRunView>>(KindNotFound);
            filter = value;
        }
        var list = await records.ListLatestAsync(filter, PerKind, ct);
        return JobOutcome.Ok<IReadOnlyList<MaintenanceRunView>>([.. list.Select(r => new MaintenanceRunView(r.Id, NameOf(r.Kind), r.StartedAt, r.FinishedAt, r.Status.ToString(), r.Stats))]);
    }

    private async Task<string?> DenyAsync(CurrentPrincipal principal, string operation, string? sourceAddress, CancellationToken ct)
    {
        if (principal.Role == GlobalRole.Superadmin) return null;
        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(principal.UserId), BackupAuditActions.AccessDenied, AuditOutcome.Denied,
            null, null, new Dictionary<string, string> { ["reason"] = SuperadminRequired, ["operation"] = operation }, sourceAddress), ct);
        return SuperadminRequired;
    }
}
