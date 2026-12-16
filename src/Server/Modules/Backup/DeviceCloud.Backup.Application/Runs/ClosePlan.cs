using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>What the Agent declares when it closes the plan (protocolo-backup.md 4.6).</summary>
public sealed record ClosePlanCommand(int BatchCount, int EntryCount, int DeletionCount);

public sealed record PlanCounts(int BatchCount, int EntryCount, int DeletionCount);

public sealed record ShortfallView(string Scope, long RequiredBytes, long AvailableBytes, long MissingBytes);

/// <summary>The phase after the close: <c>linking</c> (or <c>uploading</c> when a repeat arrives later) with the progress of the links.</summary>
public sealed record ClosePlanView(string Phase, int? Linked, int? Remaining);

/// <summary>
/// The result of the close: the view, or a code with its details (<c>plan_incomplete</c> carries both counts, <c>quota_exceeded</c> its shortfalls).
/// </summary>
public sealed record ClosePlanOutcome(ClosePlanView? Value, string? Code, PlanCounts? Expected = null, PlanCounts? Received = null, IReadOnlyList<ShortfallView>? Shortfalls = null)
{
    public bool IsOk => Code is null;
    public static ClosePlanOutcome Ok(ClosePlanView view) => new(view, null);
    public static ClosePlanOutcome Fail(string code) => new(null, code);
}

/// <summary>Issue 0113: closes the plan and reserves the quota of the whole Run (backup.md 6.5 and 6.14).</summary>
public sealed class ClosePlan(JobSupport support, IBackupRunRepository runs, IRunPlanRepository plan, IBackupUnitOfWork unitOfWork,
    IStorageIngestion ingestion, RunTerminator terminator)
{
    public Task<ClosePlanOutcome> ExecuteAsync(CurrentPrincipal principal, Guid runId, ClosePlanCommand command, string? sourceAddress, CancellationToken ct)
    {
        _ = (support, runs, plan, unitOfWork, ingestion, terminator);
        return Task.FromResult(ClosePlanOutcome.Fail("not_implemented"));
    }
}
