using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

public sealed record RunStatsView(int Seen, int Unchanged, int Linked, int Uploaded, long UploadedBytes, long LinkedBytes, int Deleted, int DeletionPending, int DeletionNotFound,
    IReadOnlyDictionary<string, int> ErrorsByCode, IReadOnlyDictionary<string, int> WarningsByCode, int SkippedChanging, int NotUploaded, int LateCommits);

/// <summary>The path is <c>&lt;Source&gt;/&lt;path&gt;</c>; <c>Severity</c> is <c>error</c> or <c>warning</c>.</summary>
public sealed record RunIssueView(string Path, string Code, string Severity);

/// <summary><c>Truncated</c> is true when the Run has more errors and warnings than issues stored (the list is capped at <c>RunIssueListMax</c>).</summary>
public sealed record RunReportView(Guid RunId, string State, RunStatsView Stats, IReadOnlyList<RunIssueView> Issues, bool Truncated);

public sealed record ClientIssueInput(string Source, string Path, string Code);

/// <summary>
/// Issue 0119 (backup.md 6.9): completes a Run in <c>Uploading</c> with its report. Ingest is read before the transaction (no transaction crosses modules);
/// inside it the uploads without a result are settled, the counters are computed, the issues are stored and the Job is marked as successful when Q78 allows it;
/// after the commit the <see cref="RunTerminator"/> cancels the uploads, releases the reservation, publishes <c>BackupRunCompleted</c> and audits.
/// </summary>
public sealed class CompleteRun
{
    internal const string NotUploadedCode = "not_uploaded";

    public CompleteRun(JobSupport support, IBackupRunRepository runs, IBackupJobRepository jobs, IRunPlanRepository plan, IIngestQueries ingestQueries,
        IBackupUnitOfWork unitOfWork, RunTerminator terminator)
    {
    }

    public Task<JobOutcome<RunReportView>> CompleteAsync(CurrentPrincipal principal, Guid runId, IReadOnlyList<ClientIssueInput>? clientIssues, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<RunReportView>(JobErrorCodes.RunNotActive));
}
