namespace DeviceCloud.Backup.Application.PendingDeletions;

public sealed record PendingDeletionSummary(Guid Id, string State, int FileCount, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? DecidedAt);

public sealed record PendingDeletionItemView(Guid NodeId, string Source, string Path);

public sealed record PendingDeletionDetail(PendingDeletionSummary Summary, IReadOnlyList<PendingDeletionItemView> Items);

public sealed record SkippedDeletion(Guid NodeId, string Reason);

public sealed record ConfirmResult(int Trashed, IReadOnlyList<SkippedDeletion> Skipped);

/// <summary>Outcomes saved in <c>PendingDeletionItem.Outcome</c> (backup.md 6.6).</summary>
internal static class DeletionOutcomes
{
    public const string Trashed = "trashed";
    public const string NotFound = "not_found";
    public const string OutsideSource = "outside_source";
    public const string SeenByLaterRun = "seen_by_later_run";
    public const string Denied = "denied";
    public const string NotAFile = "not_a_file";
    public const string Busy = "busy";
}
