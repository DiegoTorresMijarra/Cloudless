using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>One pending upload of a Run: the entry with the upload the Agent has to send (protocolo-backup.md 4.7).</summary>
public sealed record PendingUploadView(Guid EntryId, string Source, string Path, long Size, string Sha256, string UploadId);

/// <summary>The result of listing the pending uploads: a page, or a code (<c>run_not_found</c>, <c>invalid_cursor</c>).</summary>
public sealed record PendingUploadsOutcome(Page<PendingUploadView>? Value, string? Code)
{
    public bool IsOk => Code is null;
}

/// <summary>Issue 0114: lists the <c>upload</c> entries of a Run that are still to be sent, by cursor (backup.md 6.6).</summary>
public sealed class ListPendingUploads(JobSupport support, IBackupRunRepository runs, IRunPlanRepository plan)
{
    public const int MaxLimit = 1000;

    public async Task<PendingUploadsOutcome> ExecuteAsync(CurrentPrincipal principal, Guid runId, string? cursor, int? limit, string? sourceAddress, CancellationToken ct)
    {
        if (principal.Type != PrincipalType.Device) return new PendingUploadsOutcome(null, JobErrorCodes.InteractiveSessionRequired);
        var (found, code) = await RunAccess.FindAsync(support, runs, principal, runId, "runs.uploads", sourceAddress, ct);
        if (found is null) return new PendingUploadsOutcome(null, code);

        // The cursor is opaque for the Agent: the Seq of the last entry returned.
        long after = 0;
        if (cursor is not null && (!long.TryParse(cursor, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out after) || after < 0))
            return new PendingUploadsOutcome(null, "invalid_cursor");

        var take = Math.Clamp(limit ?? MaxLimit, 1, MaxLimit);
        var rows = await plan.ListPendingUploadsAsync(found.Id, after, take + 1, ct);
        var page = rows.Take(take).ToList();
        var items = page.Select(e => new PendingUploadView(e.EntryId.Value, e.SourceName, e.RelativePath, e.Size ?? 0, e.Sha256 ?? "", e.UploadId!.Value.Value)).ToList();
        var next = rows.Count > take ? page[^1].Seq.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        return new PendingUploadsOutcome(new Page<PendingUploadView>(items, next), null);
    }
}
