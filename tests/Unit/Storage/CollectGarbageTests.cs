using System.Runtime.CompilerServices;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>An in-memory Blob index with the semantics of section 6.9: the references are counted from <see cref="Refs"/> (the Versions), never from <c>RefCount</c>.</summary>
internal sealed class GcFakeBlobIndex : IBlobIndex
{
    public Dictionary<BlobHash, BlobRecord> Rows { get; } = [];
    public Dictionary<BlobHash, int> Refs { get; } = [];
    public Dictionary<BlobHash, DateTimeOffset> Strays { get; } = [];
    public Action<BlobHash>? BeforeBeginDelete { get; set; }

    /// <summary>Issue 0066: the rows of <c>thumbnails</c> (origin, WebP) and the task queue. A WebP of a row is a reference, like a Version.</summary>
    public List<(BlobHash Origin, BlobHash Webp)> Thumbs { get; } = [];
    public Dictionary<BlobHash, DeviceCloud.Storage.Application.Ports.ThumbnailTask> Tasks { get; } = [];

    private long Count(BlobHash h) => Refs.GetValueOrDefault(h) + Thumbs.Count(t => t.Webp == h);

    public Task<BlobRecord?> GetAsync(BlobHash hash, CancellationToken ct) => Task.FromResult(Rows.GetValueOrDefault(hash));
    public Task<long> CountReferencesAsync(BlobHash hash, CancellationToken ct) => Task.FromResult(Count(hash));

    public Task<BlobReservation> ReserveAsync(BlobHash hash, long size, DateTimeOffset at, CancellationToken ct)
    {
        if (!Rows.TryGetValue(hash, out var row))
        {
            Rows[hash] = new BlobRecord(hash, size, at, null, 0, BlobState.Pending, null, null);
            return Task.FromResult(BlobReservation.Reserved);
        }
        return Task.FromResult(row.State switch
        {
            BlobState.Present => BlobReservation.AlreadyPresent,
            BlobState.Deleting => BlobReservation.Unavailable,
            _ => BlobReservation.Reserved,
        });
    }

    public Task<BlobConfirmation> ConfirmAsync(BlobHash hash, DateTimeOffset at, CancellationToken ct, long? verifiedSize = null)
    {
        if (!Rows.TryGetValue(hash, out var row) || row.State == BlobState.Deleting)
            return Task.FromResult(BlobConfirmation.Unavailable);
        Rows[hash] = row with { State = BlobState.Present, StoredAt = at, OrphanedAt = null };
        return Task.FromResult(BlobConfirmation.Confirmed);
    }

    public Task<BlobRecord?> LockAsync(BlobHash hash, CancellationToken ct) => Task.FromResult(Rows.GetValueOrDefault(hash));
    public Task<IReadOnlyList<BlobRecord>> LockManyAsync(IReadOnlyCollection<BlobHash> hashes, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<BlobRecord>>(hashes.Distinct().Where(Rows.ContainsKey).OrderBy(h => h.Value, StringComparer.Ordinal).Select(h => Rows[h]).ToList());
    public Task AddReferenceAsync(BlobHash hash, CancellationToken ct)
    {
        Rows[hash] = Rows[hash] with { RefCount = Rows[hash].RefCount + 1 };
        return Task.CompletedTask;
    }

    public Task RemoveReferenceAsync(BlobHash hash, CancellationToken ct) => throw new NotSupportedException();

    public async Task<MarkBatch> MarkAsync(BlobHash? after, int batchSize, DateTimeOffset now, CancellationToken ct, BlobHeldCheck? isHeld = null)
    {
        var batch = Rows.Values.Where(r => r.State == BlobState.Present && (after is null || string.CompareOrdinal(r.Hash.Value, after.Value.Value) > 0))
            .OrderBy(r => r.Hash.Value, StringComparer.Ordinal).Take(batchSize).ToList();
        int marked = 0, unmarked = 0, drift = 0;
        foreach (var r in batch)
        {
            var refs = Count(r.Hash) + (isHeld is not null && await isHeld(r.Hash, ct) ? 1 : 0);
            var row = r;
            if (row.RefCount != Count(r.Hash)) { row = row with { RefCount = Count(r.Hash) }; drift++; }
            if (refs == 0 && row.OrphanedAt is null) { row = row with { OrphanedAt = now }; marked++; }
            else if (refs > 0 && row.OrphanedAt is not null) { row = row with { OrphanedAt = null }; unmarked++; }
            Rows[r.Hash] = row;
        }
        return new MarkBatch(batch.Count == 0 ? null : batch[^1].Hash, batch.Count, marked, unmarked, drift);
    }

    private static async IAsyncEnumerable<BlobHash> Yield(IEnumerable<BlobHash> hashes, [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var h in hashes.ToList())
            yield return h;
        await Task.CompletedTask;
    }

    public IAsyncEnumerable<BlobHash> ListSweepCandidatesAsync(DateTimeOffset orphanedBefore, CancellationToken ct) =>
        Yield(Rows.Values.Where(r => r.State == BlobState.Present && r.OrphanedAt <= orphanedBefore).Select(r => r.Hash).OrderBy(h => h.Value, StringComparer.Ordinal));

    public async Task<bool> TryBeginDeleteAsync(BlobHash hash, DateTimeOffset orphanedBefore, DateTimeOffset now, CancellationToken ct, BlobHeldCheck? isHeld = null)
    {
        BeforeBeginDelete?.Invoke(hash);
        if (!Rows.TryGetValue(hash, out var row) || row.State != BlobState.Present || row.OrphanedAt is null || row.OrphanedAt > orphanedBefore)
            return false;
        if (Count(hash) > 0 || (isHeld is not null && await isHeld(hash, ct)))
        {
            Rows[hash] = row with { OrphanedAt = null };
            return false;
        }
        Rows[hash] = row with { State = BlobState.Deleting, DeletingSince = now };
        Thumbs.RemoveAll(t => t.Origin == hash);
        Tasks.Remove(hash);
        return true;
    }

    public Task CompleteDeleteAsync(BlobHash hash, CancellationToken ct)
    {
        if (Rows.TryGetValue(hash, out var row) && row.State == BlobState.Deleting)
        {
            // The foreign keys of the real tables (thumbnails.BlobHash is Restrict): a row that still points here would stall the collector for good.
            if (Thumbs.Any(t => t.Origin == hash))
                throw new InvalidOperationException($"A thumbnail row still points to the Blob {hash.Value} that is being deleted.");
            Tasks.Remove(hash);
            Rows.Remove(hash);
        }
        return Task.CompletedTask;
    }

    public IAsyncEnumerable<BlobHash> ListStalledDeletionsAsync(DateTimeOffset deletingBefore, CancellationToken ct) =>
        Yield(Rows.Values.Where(r => r.State == BlobState.Deleting && r.DeletingSince <= deletingBefore).Select(r => r.Hash));

    public IAsyncEnumerable<BlobHash> ListAbandonedReservationsAsync(DateTimeOffset reservedBefore, CancellationToken ct) =>
        Yield(Rows.Values.Where(r => r.State == BlobState.Pending && r.ReservedAt <= reservedBefore).Select(r => r.Hash));

    public Task<bool> TryBeginDeleteAbandonedAsync(BlobHash hash, DateTimeOffset reservedBefore, DateTimeOffset now, CancellationToken ct)
    {
        if (!Rows.TryGetValue(hash, out var row) || row.State != BlobState.Pending || row.ReservedAt > reservedBefore)
            return Task.FromResult(false);
        Rows[hash] = row with { State = BlobState.Deleting, DeletingSince = now };
        return Task.FromResult(true);
    }

    public Task<int> RecordStraysAsync(IReadOnlyCollection<BlobHash> hashes, DateTimeOffset now, CancellationToken ct)
    {
        var added = 0;
        foreach (var h in hashes.Where(h => !Rows.ContainsKey(h)))
            if (Strays.TryAdd(h, now))
                added++;
        return Task.FromResult(added);
    }

    public IAsyncEnumerable<BlobHash> ListStrayCandidatesAsync(DateTimeOffset seenBefore, CancellationToken ct) =>
        Yield(Strays.Where(s => s.Value <= seenBefore).Select(s => s.Key));

    public Task<bool> TryClaimStrayAsync(BlobHash hash, DateTimeOffset seenBefore, DateTimeOffset now, CancellationToken ct)
    {
        if (!Strays.TryGetValue(hash, out var seen) || seen > seenBefore)
            return Task.FromResult(false);
        Strays.Remove(hash);
        if (Rows.ContainsKey(hash))
            return Task.FromResult(false);
        Rows[hash] = new BlobRecord(hash, 0, now, null, 0, BlobState.Deleting, null, now);
        return Task.FromResult(true);
    }
}

internal sealed class GcFakeBlobStore : IBlobStore
{
    public HashSet<BlobHash> Objects { get; } = [];
    public bool FailDeletes { get; set; }
    public Action<BlobHash>? OnDelete { get; set; }

    /// <summary>Deleting these hashes never answers: it ends only when the token is cancelled (a hung engine).</summary>
    public HashSet<BlobHash> Hangs { get; } = [];

    public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => Task.FromResult(Objects.Contains(hash));
    public Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct) => throw new NotSupportedException();
    public Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct) =>
        Objects.Contains(hash) ? Task.FromResult<Stream>(new MemoryStream(new byte[64])) : throw new BlobNotFoundException(hash);

    public Task DeleteAsync(BlobHash hash, CancellationToken ct)
    {
        OnDelete?.Invoke(hash);
        if (Hangs.Contains(hash))
            return Task.Delay(Timeout.Infinite, ct);
        if (FailDeletes)
            throw new IOException("the engine is down");
        Objects.Remove(hash);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<BlobHash> ListAsync([EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var h in Objects.ToList())
            yield return h;
        await Task.CompletedTask;
    }
}

internal sealed class FakeHold(Func<string, bool> held) : IBlobHoldProvider
{
    public bool Fails { get; set; }
    public bool TimesOut { get; set; }

    public Task<bool> IsHeldAsync(string sha256, CancellationToken ct) =>
        TimesOut ? throw new TaskCanceledException("the provider timed out") :
        Fails ? throw new InvalidOperationException("the provider is down") : Task.FromResult(held(sha256));
}

/// <summary>Issue 0063 (storage.md 6.9), application layer (ADR-0017): <c>CollectGarbage</c> with fakes of the index and the engine and a controlled clock.</summary>
public class CollectGarbageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly GcFakeBlobIndex _index = new();
    private readonly GcFakeBlobStore _store = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly List<IBlobHoldProvider> _holds = [];
    private int _seed;

    private CollectGarbage Sut() =>
        new(_index, _store, _uow, new FixedStorageSettings(), _holds, _audit, _time) { MarkBatchSize = 2 };

    private BlobHash NewHash() => new((++_seed).ToString("x").PadLeft(64, '0'));

    /// <summary>A <c>Present</c> Blob whose object is in the engine.</summary>
    private BlobHash Present(int refs = 0, DateTimeOffset? orphanedAt = null, long refCount = -1, long size = 100)
    {
        var h = NewHash();
        _index.Rows[h] = new BlobRecord(h, size, Now.AddDays(-30), Now.AddDays(-30), refCount < 0 ? refs : refCount, BlobState.Present, orphanedAt, null);
        _index.Refs[h] = refs;
        _store.Objects.Add(h);
        return h;
    }

    private BlobHash Row(BlobState state, DateTimeOffset? reservedAt = null, DateTimeOffset? deletingSince = null, bool withObject = true)
    {
        var h = NewHash();
        _index.Rows[h] = new BlobRecord(h, 100, reservedAt ?? Now.AddDays(-30), null, 0, state, null, deletingSince);
        if (withObject) _store.Objects.Add(h);
        return h;
    }

    // ---- mark and sweep ----

    [Fact]
    public async Task An_orphan_is_marked_and_deleted_only_after_the_grace_period()
    {
        var h = Present();
        var first = await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Equal(1, first.Marked);
        Assert.Equal(Now, _index.Rows[h].OrphanedAt);
        Assert.Contains(h, _store.Objects);

        _time.Advance(TimeSpan.FromDays(8));
        var second = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(1, second.BlobsDeleted);
        Assert.Equal(100, second.BytesFreed);
        Assert.DoesNotContain(h, _store.Objects);
        Assert.False(_index.Rows.ContainsKey(h));
    }

    [Fact]
    public async Task Inside_the_grace_period_nothing_is_deleted()
    {
        var h = Present(orphanedAt: Now.AddDays(-6));
        var result = await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Equal(0, result.BlobsDeleted);
        Assert.Contains(h, _store.Objects);
        Assert.True(_index.Rows.ContainsKey(h));
    }

    [Fact]
    public async Task A_Blob_referenced_again_during_the_grace_period_is_unmarked_not_deleted()
    {
        var h = Present(orphanedAt: Now.AddDays(-3));
        _index.Refs[h] = 1; // a deduplicated Version was committed
        _time.Advance(TimeSpan.FromDays(5));

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(1, result.Unmarked);
        Assert.Equal(0, result.BlobsDeleted);
        Assert.Null(_index.Rows[h].OrphanedAt);
        Assert.Contains(h, _store.Objects);
    }

    [Fact]
    public async Task A_wrong_RefCount_is_corrected_and_the_Blob_is_not_marked()
    {
        var h = Present(refs: 1, refCount: 0);
        var result = await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Equal(0, result.Marked);
        Assert.Equal(1, result.Drift);
        Assert.Null(_index.Rows[h].OrphanedAt);
        Assert.Equal(1, _index.Rows[h].RefCount);
    }

    [Fact]
    public async Task Mark_walks_every_batch()
    {
        for (var i = 0; i < 5; i++) Present();
        var result = await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Equal(5, result.Marked);
    }

    [Fact]
    public async Task The_sweep_counts_the_references_again_under_the_lock()
    {
        var h = Present(orphanedAt: Now.AddDays(-8));
        _index.BeforeBeginDelete = _ => _index.Refs[h] = 1; // a commit lands between the listing and the lock
        var result = await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Equal(0, result.BlobsDeleted);
        Assert.Contains(h, _store.Objects);
        Assert.Null(_index.Rows[h].OrphanedAt);
    }

    [Fact]
    public async Task A_hold_counts_as_a_reference()
    {
        var held = Present();
        var free = Present();
        _holds.Add(new FakeHold(s => s == held.Value));
        await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Null(_index.Rows[held].OrphanedAt);
        Assert.NotNull(_index.Rows[free].OrphanedAt);
    }

    [Fact]
    public async Task A_failing_hold_provider_is_safe_mode_nothing_is_marked_or_deleted()
    {
        var h = Present(orphanedAt: Now.AddDays(-8));
        _holds.Add(new FakeHold(_ => false) { Fails = true });
        var result = await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Equal(0, result.BlobsDeleted);
        Assert.Contains(h, _store.Objects);
        Assert.True(result.HoldFailures > 0);
    }

    // ---- stray objects ----

    [Fact]
    public async Task A_stray_object_is_noted_and_deleted_after_the_grace_period()
    {
        var h = NewHash();
        _store.Objects.Add(h);
        var first = await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Equal(1, first.StraysNoted);
        Assert.Contains(h, _store.Objects);
        Assert.Equal(Now, _index.Strays[h]);

        _time.Advance(TimeSpan.FromDays(8));
        var second = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(1, second.StraysDeleted);
        Assert.DoesNotContain(h, _store.Objects);
        Assert.False(_index.Rows.ContainsKey(h));
        Assert.Empty(_index.Strays);
    }

    [Fact]
    public async Task A_stray_that_a_writer_reserves_in_time_is_not_deleted()
    {
        var h = NewHash();
        _store.Objects.Add(h);
        _index.Strays[h] = Now.AddDays(-8);
        await _index.ReserveAsync(h, 100, Now, CancellationToken.None); // StoreBlobAsync reserves before the sweep claims it

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(0, result.StraysDeleted);
        Assert.Contains(h, _store.Objects);
        Assert.Equal(BlobState.Pending, _index.Rows[h].State);
    }

    [Fact]
    public async Task A_recent_Pending_reservation_with_its_object_is_neither_stray_nor_deleted()
    {
        var h = Row(BlobState.Pending, reservedAt: Now.AddHours(-1));
        Present(orphanedAt: Now.AddDays(-8)); // something else is collected
        var result = await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Equal(1, result.BlobsDeleted);
        Assert.Contains(h, _store.Objects);
        Assert.Equal(BlobState.Pending, _index.Rows[h].State);
        Assert.Null(_index.Rows[h].OrphanedAt);
        Assert.Empty(_index.Strays);
        Assert.Equal(0, result.StraysNoted);
    }

    // ---- abandoned reservations ----

    [Fact]
    public async Task An_abandoned_reservation_is_deleted_and_a_late_confirmation_is_unavailable()
    {
        var h = Row(BlobState.Pending, reservedAt: Now.AddDays(-8));
        var result = await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Equal(1, result.AbandonedDeleted);
        Assert.DoesNotContain(h, _store.Objects);
        Assert.False(_index.Rows.ContainsKey(h));
        Assert.Equal(BlobConfirmation.Unavailable, await _index.ConfirmAsync(h, Now, CancellationToken.None));
    }

    // ---- engine failures and stalled deletions ----

    [Fact]
    public async Task When_the_engine_fails_the_row_stays_Deleting_and_the_next_pass_retries()
    {
        var h = Present(orphanedAt: Now.AddDays(-8));
        _store.FailDeletes = true;
        var failed = await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Equal(1, failed.Failed);
        Assert.NotNull(failed.Errors);
        Assert.Equal(BlobState.Deleting, _index.Rows[h].State);
        Assert.Contains(h, _store.Objects);

        // A new reservation of that hash is refused meanwhile, and so is any new reference (the row is Deleting).
        Assert.Equal(BlobReservation.Unavailable, await _index.ReserveAsync(h, 100, Now, CancellationToken.None));

        _store.FailDeletes = false;
        _time.Advance(TimeSpan.FromHours(2));
        var retried = await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Equal(1, retried.ResumedDeletions);
        Assert.DoesNotContain(h, _store.Objects);
        Assert.False(_index.Rows.ContainsKey(h));
    }

    [Fact]
    public async Task A_stalled_deletion_is_resumed_whichever_path_left_it()
    {
        var swept = Row(BlobState.Deleting, deletingSince: Now.AddHours(-2));
        var abandoned = Row(BlobState.Deleting, deletingSince: Now.AddHours(-2));
        var stray = Row(BlobState.Deleting, deletingSince: Now.AddHours(-2));
        var recent = Row(BlobState.Deleting, deletingSince: Now.AddMinutes(-10));

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(3, result.ResumedDeletions);
        foreach (var h in new[] { swept, abandoned, stray })
        {
            Assert.DoesNotContain(h, _store.Objects);
            Assert.False(_index.Rows.ContainsKey(h));
            Assert.Equal(BlobReservation.Reserved, await _index.ReserveAsync(h, 1, Now, CancellationToken.None));
        }
        Assert.True(_index.Rows.ContainsKey(recent)); // not yet: the process that marked it may still be deleting
        Assert.Contains(recent, _store.Objects);
    }

    [Fact]
    public async Task A_Blob_that_failed_does_not_stop_the_others()
    {
        var bad = Present(orphanedAt: Now.AddDays(-8));
        var good = Present(orphanedAt: Now.AddDays(-8));
        _store.OnDelete = h =>
        {
            if (h == bad) throw new IOException("only this one");
        };
        var result = await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Equal(1, result.Failed);
        Assert.Equal(1, result.BlobsDeleted);
        Assert.False(_index.Rows.ContainsKey(good));
    }

    // ---- audit and job ----

    [Fact]
    public async Task The_pass_is_audited_with_its_statistics()
    {
        Present();
        Present(refs: 1, refCount: 0);
        await Sut().ExecuteAsync(CancellationToken.None);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.GcCompleted, record.Action);
        Assert.Equal("1", record.Details["marked"]);
        Assert.Equal("1", record.Details["drift"]);
        Assert.Equal("0", record.Details["blobsDeleted"]);
    }

    [Fact]
    public async Task A_quiet_pass_is_not_audited()
    {
        await Sut().ExecuteAsync(CancellationToken.None);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task Cancellation_between_Blobs_is_reported_as_an_interruption_and_keeps_what_was_done()
    {
        var first = Present(orphanedAt: Now.AddDays(-8));
        Present(orphanedAt: Now.AddDays(-8));
        using var cts = new CancellationTokenSource();
        _store.OnDelete = _ => cts.Cancel();
        var result = await Sut().ExecuteAsync(cts.Token);
        Assert.Equal("cancelled", result.Interruption);
        Assert.False(_index.Rows.ContainsKey(first));
        Assert.Single(_audit.Records);
    }

    [Fact]
    public async Task The_maintenance_job_reports_failures_as_partial_failure()
    {
        Present(orphanedAt: Now.AddDays(-8));
        _store.FailDeletes = true;
        var job = new GcMaintenanceJob(Sut());
        var result = await job.RunAsync(CancellationToken.None);
        Assert.Equal(MaintenanceKind.BlobGc, job.Kind);
        Assert.Equal("partial_failure", result.ErrorCode);
        Assert.Equal(1, result.Stats["failed"]);
        Assert.NotNull(result.Errors);
    }

    // ---- a timeout of the engine is a failure of that Blob, not of the pass (review of 0063) ----

    [Fact]
    public async Task A_hung_engine_deletion_times_out_as_a_failure_of_that_Blob_and_the_rest_of_the_pass_completes()
    {
        var hung = Present(orphanedAt: Now.AddDays(-8));
        var fine = Present(orphanedAt: Now.AddDays(-8));
        var abandoned = Row(BlobState.Pending, reservedAt: Now.AddDays(-8));
        var stray = NewHash();
        _store.Objects.Add(stray);
        _store.Hangs.Add(hung);

        var result = await new CollectGarbage(_index, _store, _uow, new FixedStorageSettings(), _holds, _audit, _time)
            { MarkBatchSize = 2, DeleteTimeout = TimeSpan.FromMilliseconds(50) }.ExecuteAsync(CancellationToken.None);

        Assert.Null(result.Interruption);
        Assert.Equal(1, result.Failed);
        Assert.Single(result.Errors!);
        Assert.IsAssignableFrom<OperationCanceledException>(result.Errors![0]);
        Assert.Equal(BlobState.Deleting, _index.Rows[hung].State);
        Assert.False(_index.Rows.ContainsKey(fine));
        Assert.False(_index.Rows.ContainsKey(abandoned));
        Assert.Equal(1, result.BlobsDeleted);
        Assert.Equal(1, result.AbandonedDeleted);
        Assert.Equal(1, result.StraysNoted);
    }

    [Fact]
    public async Task A_provider_that_times_out_is_safe_mode_and_does_not_abort_the_pass()
    {
        var h = Present(orphanedAt: Now.AddDays(-8));
        _holds.Add(new FakeHold(_ => false) { TimesOut = true });

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Null(result.Interruption);
        Assert.True(result.HoldFailures >= 1);
        Assert.Equal(0, result.BlobsDeleted);
        Assert.Contains(h, _store.Objects);
    }

    [Fact]
    public void The_deletion_timeout_never_exceeds_a_quarter_of_the_resume_period()
    {
        var settings = new FixedStorageSettings(new StorageSettingsSnapshot { BlobGcResumeAfter = TimeSpan.FromMinutes(20) });

        // The default timeout is 5 minutes; with a resume period of 20 minutes the effective limit is 5, and with 5 minutes it must be 1 minute 15 s.
        var sut = new CollectGarbage(_index, _store, _uow, settings, _holds, _audit, _time) { DeleteTimeout = TimeSpan.FromHours(1) };
        Assert.Equal(TimeSpan.FromMinutes(5), sut.EffectiveDeleteTimeout);
        var tight = new CollectGarbage(_index, _store, _uow, new FixedStorageSettings(new StorageSettingsSnapshot { BlobGcResumeAfter = TimeSpan.FromMinutes(5) }), _holds, _audit, _time);
        Assert.Equal(TimeSpan.FromSeconds(75), tight.EffectiveDeleteTimeout);
    }
}
