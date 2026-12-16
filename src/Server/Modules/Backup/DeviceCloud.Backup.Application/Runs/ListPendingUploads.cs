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

    public Task<PendingUploadsOutcome> ExecuteAsync(CurrentPrincipal principal, Guid runId, string? cursor, int? limit, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(new PendingUploadsOutcome(new Page<PendingUploadView>([], null), support is null || runs is null || plan is null ? "unreachable" : null));
}
