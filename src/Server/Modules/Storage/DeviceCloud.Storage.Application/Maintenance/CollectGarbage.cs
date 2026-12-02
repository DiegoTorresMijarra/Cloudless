using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Maintenance;

/// <summary>
/// What a pass of <see cref="CollectGarbage"/> did. <see cref="Failed"/> counts the Blobs (and phases) that broke off: the next pass retries them.
/// <see cref="Drift"/> is the number of rows whose <c>RefCount</c> was wrong and was corrected.
/// </summary>
public sealed record GarbageCollectionResult(
    int Marked,
    int Unmarked,
    int Drift,
    int BlobsDeleted,
    long BytesFreed,
    int AbandonedDeleted,
    int StraysNoted,
    int StraysDeleted,
    int ResumedDeletions,
    int HoldFailures,
    int Failed,
    string? Interruption = null,
    IReadOnlyList<Exception>? Errors = null);

/// <summary>
/// The garbage collector of Blobs (issue 0063, storage.md 6.9): mark and sweep that recalculates the references from the Versions, with a grace period,
/// the abandoned reservations, the stray objects of the engine and the deletions that a crash left half done. Every change of a row of the index is a
/// short transaction on that row (<see cref="IBlobIndex"/> locks it, counts again and only then moves it to <c>Deleting</c>); the engine is never called
/// inside a transaction. A Blob that fails does not stop the others: its row stays <c>Deleting</c> and the next pass resumes it.
/// </summary>
public sealed class CollectGarbage(
    IBlobIndex blobs,
    IBlobStore store,
    IStorageUnitOfWork unitOfWork,
    IStorageSettings settings,
    IEnumerable<IBlobHoldProvider> holds,
    IAuditLog audit,
    TimeProvider time)
{
    private readonly IReadOnlyList<IBlobHoldProvider> _holds = holds.ToList();

    /// <summary>How many rows each mark transaction looks at.</summary>
    public int MarkBatchSize { get; init; } = 500;

    /// <summary>How long the engine has to delete one object, at most (see <see cref="EffectiveDeleteTimeout"/>). A timeout, like any cancellation that does not come from the caller, fails that Blob only.</summary>
    public TimeSpan DeleteTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>The limit actually applied: never more than a quarter of <c>BlobGcResumeAfter</c>, so that a resumption cannot overlap a deletion still running.</summary>
    public TimeSpan EffectiveDeleteTimeout => TimeSpan.FromTicks(Math.Min(DeleteTimeout.Ticks, settings.Current.BlobGcResumeAfter.Ticks / 4));

    /// <summary>How many engine hashes are checked against the index at a time.</summary>
    private const int StrayBatchSize = 500;

    private sealed class Tally
    {
        public int Marked, Unmarked, Drift, Deleted, Abandoned, StraysNoted, StraysDeleted, Resumed, HoldFailures, Failed;
        public long Bytes;
        public List<Exception> Errors { get; } = [];

        public void Fail(Exception e)
        {
            Failed++;
            Errors.Add(e);
        }
    }

    public async Task<GarbageCollectionResult> ExecuteAsync(CancellationToken ct)
    {
        var tally = new Tally();
        string? interruption = null;
        try
        {
            var snapshot = settings.Current;
            var now = time.GetUtcNow();
            var grace = snapshot.BlobGcGracePeriod;
            BlobHeldCheck? isHeld = _holds.Count == 0 ? null : (hash, token) => IsHeldAsync(hash, tally, token);

            await PhaseAsync(() => ResumeStalledAsync(now - snapshot.BlobGcResumeAfter, tally, ct), tally, ct);
            await PhaseAsync(() => MarkAsync(now, isHeld, tally, ct), tally, ct);
            await PhaseAsync(() => SweepAsync(now - grace, now, isHeld, tally, ct), tally, ct);
            await PhaseAsync(() => AbandonedAsync(now - grace, now, tally, ct), tally, ct);
            await PhaseAsync(() => StraysAsync(now - grace, now, tally, ct), tally, ct);
        }
        catch (Exception e)
        {
            // Cancelled or broken between phases: what was committed stays done, so it is reported and not lost with the exception.
            interruption = ct.IsCancellationRequested ? "cancelled" : "unexpected";
            if (!ct.IsCancellationRequested)
                tally.Errors.Add(e);
        }

        var result = new GarbageCollectionResult(tally.Marked, tally.Unmarked, tally.Drift, tally.Deleted, tally.Bytes, tally.Abandoned, tally.StraysNoted,
            tally.StraysDeleted, tally.Resumed, tally.HoldFailures, tally.Failed, interruption, tally.Errors.Count == 0 ? null : tally.Errors);
        await RecordAsync(result);
        return result;
    }

    /// <summary>A phase that fails (the store is unreachable, retries exhausted) does not skip the next ones; only cancellation requested by the caller does.</summary>
    private static async Task PhaseAsync(Func<Task> phase, Tally tally, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            await phase();
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            tally.Fail(e);
        }
    }

    /// <summary>A provider that fails keeps the Blob (safe mode, section 17): nothing is marked or deleted on its account.</summary>
    private async Task<bool> IsHeldAsync(BlobHash hash, Tally tally, CancellationToken ct)
    {
        foreach (var provider in _holds)
        {
            try
            {
                if (await provider.IsHeldAsync(hash.Value, ct))
                    return true;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                tally.HoldFailures++;
                return true;
            }
        }
        return false;
    }

    // ---- crashed deletions ----

    private async Task ResumeStalledAsync(DateTimeOffset deletingBefore, Tally tally, CancellationToken ct)
    {
        await foreach (var hash in blobs.ListStalledDeletionsAsync(deletingBefore, ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // A Deleting row has no references and never returns to Present: repeating the idempotent deletion is safe.
                await FinishDeletionAsync(hash, ct);
                tally.Resumed++;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                tally.Fail(e);
            }
        }
    }

    // ---- mark ----

    private async Task MarkAsync(DateTimeOffset now, BlobHeldCheck? isHeld, Tally tally, CancellationToken ct)
    {
        BlobHash? after = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var last = after;
            var batch = await unitOfWork.ExecuteAsync(token => blobs.MarkAsync(last, MarkBatchSize, now, token, isHeld), ct);
            tally.Marked += batch.Marked;
            tally.Unmarked += batch.Unmarked;
            tally.Drift += batch.Drift;
            if (batch.Last is null)
                return;
            after = batch.Last;
        }
    }

    // ---- sweep ----

    private async Task SweepAsync(DateTimeOffset orphanedBefore, DateTimeOffset now, BlobHeldCheck? isHeld, Tally tally, CancellationToken ct)
    {
        await foreach (var hash in blobs.ListSweepCandidatesAsync(orphanedBefore, ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var size = (await blobs.GetAsync(hash, ct))?.Size ?? 0;
                if (!await unitOfWork.ExecuteAsync(token => blobs.TryBeginDeleteAsync(hash, orphanedBefore, now, token, isHeld), ct))
                    continue;
                await FinishDeletionAsync(hash, ct);
                tally.Deleted++;
                tally.Bytes += size;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                tally.Fail(e);
            }
        }
    }

    private async Task AbandonedAsync(DateTimeOffset reservedBefore, DateTimeOffset now, Tally tally, CancellationToken ct)
    {
        await foreach (var hash in blobs.ListAbandonedReservationsAsync(reservedBefore, ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!await unitOfWork.ExecuteAsync(token => blobs.TryBeginDeleteAbandonedAsync(hash, reservedBefore, now, token), ct))
                    continue;
                await FinishDeletionAsync(hash, ct);
                tally.Abandoned++;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                tally.Fail(e);
            }
        }
    }

    // ---- stray objects ----

    private async Task StraysAsync(DateTimeOffset seenBefore, DateTimeOffset now, Tally tally, CancellationToken ct)
    {
        // A writer reserves before it uploads, so an object that exists has a row (even Pending): only the ones without any row are noted.
        var batch = new List<BlobHash>(StrayBatchSize);
        await foreach (var hash in store.ListAsync(ct))
        {
            batch.Add(hash);
            if (batch.Count >= StrayBatchSize)
                await NoteAsync(batch, now, tally, ct);
        }
        if (batch.Count > 0)
            await NoteAsync(batch, now, tally, ct);

        await foreach (var hash in blobs.ListStrayCandidatesAsync(seenBefore, ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!await unitOfWork.ExecuteAsync(token => blobs.TryClaimStrayAsync(hash, seenBefore, now, token), ct))
                    continue;
                await FinishDeletionAsync(hash, ct);
                tally.StraysDeleted++;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                tally.Fail(e);
            }
        }
    }

    private async Task NoteAsync(List<BlobHash> batch, DateTimeOffset now, Tally tally, CancellationToken ct)
    {
        var hashes = batch.ToList();
        batch.Clear();
        ct.ThrowIfCancellationRequested();
        try
        {
            tally.StraysNoted += await unitOfWork.ExecuteAsync(token => blobs.RecordStraysAsync(hashes, now, token), ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            tally.Fail(e);
        }
    }

    // ---- the deletion itself ----

    /// <summary>
    /// The row is <c>Deleting</c> (committed): delete the object (idempotent, with a time limit) and then the row. Once the object is gone the row is removed
    /// even if the pass is being cancelled, because a <c>Deleting</c> row without object would only wait for the next pass.
    /// </summary>
    private async Task FinishDeletionAsync(BlobHash hash, CancellationToken ct)
    {
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limit.CancelAfter(EffectiveDeleteTimeout);
            await store.DeleteAsync(hash, limit.Token);
        }
        await unitOfWork.ExecuteAsync(token => Complete(hash, token), CancellationToken.None);
    }

    private async Task<int> Complete(BlobHash hash, CancellationToken ct)
    {
        await blobs.CompleteDeleteAsync(hash, ct);
        return 0;
    }

    // ---- audit ----

    private async Task RecordAsync(GarbageCollectionResult r)
    {
        var worked = r.Marked + r.Unmarked + r.Drift + r.BlobsDeleted + r.AbandonedDeleted + r.StraysNoted + r.StraysDeleted + r.ResumedDeletions + r.Failed + r.HoldFailures > 0;
        if (!worked && r.Interruption is null)
            return;
        var ok = r.Failed == 0 && r.Interruption is null;
        try
        {
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.GcCompleted,
                ok ? AuditOutcome.Succeeded : AuditOutcome.Failed, null, null, new Dictionary<string, string>
                {
                    ["marked"] = Text(r.Marked),
                    ["unmarked"] = Text(r.Unmarked),
                    ["drift"] = Text(r.Drift),
                    ["blobsDeleted"] = Text(r.BlobsDeleted),
                    ["bytesFreed"] = Text(r.BytesFreed),
                    ["abandonedDeleted"] = Text(r.AbandonedDeleted),
                    ["straysNoted"] = Text(r.StraysNoted),
                    ["straysDeleted"] = Text(r.StraysDeleted),
                    ["resumedDeletions"] = Text(r.ResumedDeletions),
                    ["holdFailures"] = Text(r.HoldFailures),
                    ["failed"] = Text(r.Failed),
                    ["interruption"] = r.Interruption ?? "none",
                }, null), CancellationToken.None);
        }
        catch (Exception)
        {
            // The pass is done and its statistics are stored in the MaintenanceRun: a failing audit must not turn it into a failure.
        }
    }

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary><see cref="CollectGarbage"/> as a maintenance job (<c>gc</c>).</summary>
public sealed class GcMaintenanceJob(CollectGarbage gc) : IMaintenanceJob
{
    public MaintenanceKind Kind => MaintenanceKind.BlobGc;

    public async Task<MaintenanceJobResult> RunAsync(CancellationToken ct)
    {
        var r = await gc.ExecuteAsync(ct);
        return new MaintenanceJobResult(new Dictionary<string, long>
        {
            ["marked"] = r.Marked,
            ["unmarked"] = r.Unmarked,
            ["drift"] = r.Drift,
            ["blobsDeleted"] = r.BlobsDeleted,
            ["bytesFreed"] = r.BytesFreed,
            ["abandonedDeleted"] = r.AbandonedDeleted,
            ["straysNoted"] = r.StraysNoted,
            ["straysDeleted"] = r.StraysDeleted,
            ["resumedDeletions"] = r.ResumedDeletions,
            ["holdFailures"] = r.HoldFailures,
            ["failed"] = r.Failed,
        }, r.Interruption ?? (r.Failed > 0 ? "partial_failure" : null), r.Errors);
    }
}
