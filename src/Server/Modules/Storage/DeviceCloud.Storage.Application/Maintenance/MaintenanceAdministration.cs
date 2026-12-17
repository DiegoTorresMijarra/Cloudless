using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Storage.Application.Maintenance;

/// <summary>Where a manual run is handed over to be executed in the background after the request has been answered (the adapter lives in <c>DeviceCloud.Jobs</c>).</summary>
public interface IMaintenanceQueue
{
    void Enqueue(MaintenanceTicket ticket);
}

/// <summary>
/// <c>RunMaintenanceNow</c> and the list of runs (storage.md 9.3). Only a superadmin with an interactive session: every other principal is audited as
/// <c>storage.access.denied</c> and refused. Failures are <see cref="SpaceException"/>, the same type the other administration use cases raise.
/// </summary>
public sealed class MaintenanceAdministration(MaintenanceJobs jobs, IMaintenanceRunRepository runs, IMaintenanceQueue queue, IAuditLog audit, TimeProvider time)
{
    public const string SuperadminRequired = "superadmin_required";
    public const string KindNotFound = "maintenance_kind_not_found";
    public const string AlreadyRunning = "maintenance_already_running";

    /// <summary>How many runs the list returns at most.</summary>
    public const int ListLimit = 100;

    /// <summary>The kinds of the API with their names: the ones that can be run by hand.</summary>
    private static readonly Dictionary<string, MaintenanceKind> Kinds = new(StringComparer.Ordinal)
    {
        ["retention"] = MaintenanceKind.Retention,
        ["trash-purge"] = MaintenanceKind.TrashPurge,
        ["gc"] = MaintenanceKind.BlobGc,
        ["usage"] = MaintenanceKind.UsageRecompute,
        ["reconcile"] = MaintenanceKind.Reconcile,
        ["space-deletion"] = MaintenanceKind.SpaceDeletion,
        ["reservations"] = MaintenanceKind.QuotaReservations,
    };

    /// <summary>Starts the run and returns its id; the work itself goes to <see cref="IMaintenanceQueue"/>. <c>maintenance_already_running</c> if the kind is running.</summary>
    public async Task<Guid> RunNowAsync(CurrentPrincipal principal, string kind, string? sourceAddress, CancellationToken ct)
    {
        await RequireSuperadminAsync(principal, "maintenance.run", sourceAddress, ct);
        var parsed = Parse(kind);
        var ticket = await jobs.TryBeginAsync(parsed, ct) ?? throw new SpaceException(AlreadyRunning);
        try
        {
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), Authorization.NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.MaintenanceTriggered,
                AuditOutcome.Succeeded, null, ticket.RunId, new Dictionary<string, string> { ["kind"] = kind }, sourceAddress), ct);
            queue.Enqueue(ticket);
        }
        catch
        {
            // Nobody will execute it: give the lock back and do not leave a row Running.
            try
            {
                await runs.CompleteAsync(ticket.RunId, MaintenanceStatus.Failed, new Dictionary<string, long>(), "not_started", time.GetUtcNow(), CancellationToken.None);
            }
            catch (Exception)
            {
                // Best effort: the row left Running is failed as interrupted by the next run of the kind. The original failure is the one to report.
            }
            finally
            {
                await ticket.Lock.DisposeAsync();
            }
            throw;
        }
        return ticket.RunId;
    }

    /// <summary>The newest runs, of one kind or of all (<paramref name="kind"/> uses the API names).</summary>
    public async Task<IReadOnlyList<MaintenanceRun>> ListAsync(CurrentPrincipal principal, string? kind, string? sourceAddress, CancellationToken ct)
    {
        await RequireSuperadminAsync(principal, "maintenance.list", sourceAddress, ct);
        MaintenanceKind? parsed = kind is null ? null : Parse(kind);
        return await runs.ListAsync(parsed, ListLimit, ct);
    }

    /// <summary>The name of the kind in the API (the inverse of the names that <c>POST</c> accepts).</summary>
    public static string NameOf(MaintenanceKind kind) => Kinds.First(k => k.Value == kind).Key;

    private static MaintenanceKind Parse(string kind) =>
        Kinds.TryGetValue(kind, out var parsed) ? parsed : throw new SpaceException(KindNotFound);

    private async Task RequireSuperadminAsync(CurrentPrincipal principal, string operation, string? sourceAddress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        string? code = null;
        if (principal.Type != Identity.Contracts.PrincipalType.User || principal.SessionKind != SessionKind.Pwa)
            code = StorageAdministrationPolicy.InteractiveSessionRequiredCode;
        else if (principal.Role != GlobalRole.Superadmin)
            code = SuperadminRequired;
        if (code is null)
            return;

        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), Authorization.NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.AccessDenied,
            AuditOutcome.Denied, null, null, new Dictionary<string, string> { ["operation"] = operation, ["error"] = code }, sourceAddress), ct);
        throw new SpaceException(code);
    }
}
