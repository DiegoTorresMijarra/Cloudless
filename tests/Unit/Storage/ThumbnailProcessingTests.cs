using CsCheck;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0066, application layer (ADR-0017): <c>ProcessThumbnails</c> with fakes of the index, the queue, the engine and the generator.</summary>
public class ThumbnailProcessingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private sealed class Rig
    {
        public GcFakeBlobIndex Index { get; } = new();
        public GcFakeBlobStore Store { get; } = new();
        public FakeTimeProvider Time { get; } = new(Start);
        public ScriptedGenerator Generator { get; } = new();
        public AbandonedDecodes Abandoned { get; } = new();
        public FakeThumbnailRepository Repository { get; }
        public FakeIngestion Ingestion { get; }
        public ProcessThumbnails Process { get; }
        public CollectGarbage Gc { get; }
        private int _seed;

        public Rig(int timeoutSeconds = 60)
        {
            Repository = new FakeThumbnailRepository(Index, Time);
            Ingestion = new FakeIngestion(Index, Store, Time);
            var settings = new FixedStorageSettings(new StorageSettingsSnapshot { Thumbnails = new ThumbnailSettings { TimeoutSeconds = timeoutSeconds } });
            Process = new ProcessThumbnails(Repository, Index, Store, Ingestion, Generator, new FakeUnitOfWork(), settings, Time, Abandoned);
            Gc = new CollectGarbage(Index, Store, new FakeUnitOfWork(), new FixedStorageSettings(), [], new FakeAuditLog(), Time) { MarkBatchSize = 2 };
        }

        public BlobHash NewOrigin(bool queued = true)
        {
            var hash = new BlobHash((++_seed).ToString("x").PadLeft(64, '0'));
            Index.Rows[hash] = new BlobRecord(hash, 64, Start, Start, 1, BlobState.Present, null, null);
            Index.Refs[hash] = 1;
            Store.Objects.Add(hash);
            if (queued)
                Repository.EnqueueAsync(hash, Time.GetUtcNow(), default).GetAwaiter().GetResult();
            return hash;
        }
    }

    // Escenario: el decode se cuelga
    [Fact]
    public async Task A_decode_that_never_ends_frees_the_loop_counts_an_attempt_keeps_the_file_and_blocks_the_next_claim_until_it_ends()
    {
        var rig = new Rig(timeoutSeconds: 1);
        var first = rig.NewOrigin();
        var second = rig.NewOrigin();
        var hang = new TaskCompletionSource<ThumbnailResult?>();
        string? file = null;
        rig.Generator.Behavior = (stream, _) =>
        {
            file = ((FileStream)stream).Name; // the token is ignored: a native decoder cannot be interrupted
            return hang.Task;
        };

        var outcome = await rig.Process.RunOnceAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(ThumbnailRunOutcome.Retry, outcome);
        var task = rig.Index.Tasks[first];
        Assert.Equal((ThumbnailStatus.Pending, 1, "timeout"), (task.Status, task.Attempts, task.LastError));
        Assert.Equal(1, rig.Abandoned.Count);
        Assert.True(File.Exists(file), "the temporary file must stay while the abandoned decode reads it");

        // Another task is due, but nobody takes it while the abandoned decode is still running (a second image in memory).
        Assert.Equal(ThumbnailRunOutcome.Idle, await rig.Process.RunOnceAsync(CancellationToken.None));
        Assert.Equal(ThumbnailStatus.Pending, rig.Index.Tasks[second].Status);
        Assert.Equal(0, rig.Index.Tasks[second].Attempts);

        rig.Generator.Behavior = null;
        hang.SetResult(null);
        await WaitUntilAsync(() => rig.Abandoned.Count == 0);
        await WaitUntilAsync(() => !File.Exists(file));
        Assert.Equal(ThumbnailRunOutcome.Ready, await rig.Process.RunOnceAsync(CancellationToken.None));
        Assert.Equal(ThumbnailStatus.Ready, rig.Index.Tasks[second].Status);
    }

    // Escenario: un apagado durante la generacion no consume intento
    [Fact]
    public async Task A_shutdown_during_the_generation_gives_the_task_back_without_spending_an_attempt()
    {
        var rig = new Rig();
        var origin = rig.NewOrigin();
        using var stop = new CancellationTokenSource();
        rig.Generator.Behavior = async (_, ct) =>
        {
            await stop.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Process.RunOnceAsync(stop.Token));

        var task = rig.Index.Tasks[origin];
        Assert.Equal((ThumbnailStatus.Pending, 0, null), (task.Status, task.Attempts, task.NextAttemptAt));
    }

    // Escenario: el origen ya no esta Present
    [Theory]
    [InlineData(BlobState.Deleting)]
    [InlineData(BlobState.Pending)]
    public async Task A_task_whose_origin_is_not_Present_is_discarded_instead_of_left_Failed(BlobState state)
    {
        var rig = new Rig();
        var origin = rig.NewOrigin();
        rig.Index.Rows[origin] = rig.Index.Rows[origin] with { State = state };

        Assert.Equal(ThumbnailRunOutcome.Discarded, await rig.Process.RunOnceAsync(CancellationToken.None));

        Assert.False(rig.Index.Tasks.ContainsKey(origin));
        Assert.Equal(0, rig.Generator.Calls);
    }

    // Escenario: el GC barre un WebP recien guardado antes del registro
    [Fact]
    public async Task A_WebP_swept_between_its_storage_and_the_registration_makes_the_attempt_retry_without_an_unexpected_error()
    {
        var rig = new Rig();
        var origin = rig.NewOrigin();
        var armed = true;
        rig.Ingestion.AfterStore = _ =>
        {
            if (!armed)
                return;
            armed = false;
            rig.Gc.ExecuteAsync(CancellationToken.None).GetAwaiter().GetResult(); // marks the WebP
            rig.Time.Advance(TimeSpan.FromDays(8));
            rig.Gc.ExecuteAsync(CancellationToken.None).GetAwaiter().GetResult(); // sweeps it
        };

        var outcome = await rig.Process.RunOnceAsync(CancellationToken.None);

        Assert.Equal(ThumbnailRunOutcome.Retry, outcome);
        Assert.Empty(rig.Index.Thumbs);
        Assert.Equal("thumbnail_blob_unavailable", rig.Index.Tasks[origin].LastError);
    }

    // Escenario: el origen se barre mientras se genera (y el registro se descarta)
    [Fact]
    public async Task An_origin_swept_while_generating_leaves_no_thumbnail_row_and_does_not_stall_the_collector()
    {
        var rig = new Rig();
        var origin = rig.NewOrigin();
        rig.Index.Refs[origin] = 0;
        await rig.Gc.ExecuteAsync(CancellationToken.None); // marks it
        rig.Time.Advance(TimeSpan.FromDays(8));
        rig.Generator.Behavior = async (_, _) =>
        {
            Assert.Equal(0, (await rig.Gc.ExecuteAsync(CancellationToken.None)).Failed);
            return null;
        };

        var outcome = await rig.Process.RunOnceAsync(CancellationToken.None);

        Assert.Equal(ThumbnailRunOutcome.Discarded, outcome);
        Assert.Empty(rig.Index.Thumbs);
        Assert.False(rig.Index.Rows.ContainsKey(origin));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(25);
        Assert.True(condition(), "the condition was not met in time");
    }

    // ---- The model of the issue's property criterion ----

    private const int Origins = 2;
    private static readonly TimeSpan[] Jumps = [TimeSpan.FromMinutes(1), TimeSpan.FromHours(2), TimeSpan.FromDays(3), TimeSpan.FromDays(8)];
    private static readonly string[] Kinds = ["Upload", "Upload", "Unref", "Unref", "Gc", "Gc", "Run", "Run", "Run", "RunDuringGc", "RunSweepDuringGeneration", "RunSweepAfterStore", "Clock", "Clock"];

    public sealed record Op(string Kind, int Blob, int Arg)
    {
        public override string ToString() => $"{Kind}(b{Blob},{Arg})";
    }

    private static readonly Gen<List<Op>> ScriptGen =
        Gen.Select(Gen.Int[0, Kinds.Length - 1], Gen.Int[0, Origins - 1], Gen.Int[0, 3]).Select((k, b, a) => new Op(Kinds[k], b, a)).List[0, 40];

    private static int Cases() =>
        int.TryParse(Environment.GetEnvironmentVariable("DC_PROPERTY_CASES"), out var n) && n > 0 ? n : 300;

    private static string? Seed => Environment.GetEnvironmentVariable("DC_PROPERTY_SEED") is { Length: > 0 } s ? s : null;

    /// <summary>
    /// The thumbnails join the model of <c>CollectGarbagePropertyTests</c>: origins are uploaded and released, the worker generates, registers (also when
    /// the registration is discarded) and the collector sweeps the origin before, during or after the generation. Invariant after every step: no row of
    /// <c>thumbnails</c> points to a Blob that is absent or not <c>Present</c>, and the collector never fails (a row that points to a Blob being deleted
    /// would stall it through the foreign key).
    /// </summary>
    [Trait("Category", "Property")]
    [Fact]
    public async Task No_thumbnail_row_ever_points_to_a_Blob_that_is_absent_or_not_Present_whatever_the_interleaving()
    {
        await ScriptGen.SampleAsync(RunAsync, iter: Cases(), seed: Seed, threads: 1, print: s => string.Join("; ", s), writeLine: Console.WriteLine);
    }

    private static async Task RunAsync(List<Op> script)
    {
        var rig = new Rig();
        var failures = 0;

        async Task CollectAsync() => failures += (await rig.Gc.ExecuteAsync(CancellationToken.None)).Failed;

        async Task SweepAsync()
        {
            await CollectAsync();
            rig.Time.Advance(TimeSpan.FromDays(8));
            await CollectAsync();
        }

        void Invariant(string after)
        {
            foreach (var (origin, webp) in rig.Index.Thumbs)
            {
                Assert.True(rig.Index.Rows.TryGetValue(origin, out var o) && o.State == BlobState.Present, $"a thumbnail row points to the origin {origin.Value[^3..]} that is not Present after {after}");
                Assert.True(rig.Index.Rows.TryGetValue(webp, out var w) && w.State == BlobState.Present, $"a thumbnail row points to the WebP {webp.Value[^3..]} that is not Present after {after}");
                Assert.True(rig.Store.Objects.Contains(webp), $"the WebP {webp.Value[^3..]} of a thumbnail row has no object after {after}");
            }
            Assert.Equal(0, failures);
            // The registration must notice by itself that a Blob is gone; relying on the foreign key to throw would be an unexpected error of the task.
            Assert.DoesNotContain(rig.Index.Tasks.Values, t => t.LastError is { } e && e.StartsWith("error:", StringComparison.Ordinal));
        }

        foreach (var op in script)
        {
            var hash = new BlobHash((op.Blob + 1).ToString("x").PadLeft(64, '0'));
            switch (op.Kind)
            {
                case "Upload":
                    if (!rig.Index.Rows.ContainsKey(hash))
                    {
                        rig.Index.Rows[hash] = new BlobRecord(hash, 64, rig.Time.GetUtcNow(), rig.Time.GetUtcNow(), 0, BlobState.Present, null, null);
                        rig.Store.Objects.Add(hash);
                    }
                    if (rig.Index.Rows[hash].State == BlobState.Present)
                    {
                        rig.Index.Refs[hash] = rig.Index.Refs.GetValueOrDefault(hash) + 1;
                        rig.Index.Rows[hash] = rig.Index.Rows[hash] with { OrphanedAt = null };
                        await rig.Repository.EnqueueAsync(hash, rig.Time.GetUtcNow(), default);
                    }
                    break;
                case "Unref":
                    if (rig.Index.Refs.GetValueOrDefault(hash) > 0)
                        rig.Index.Refs[hash]--;
                    break;
                case "Gc":
                    await CollectAsync();
                    break;
                case "Run":
                    await rig.Process.RunOnceAsync(CancellationToken.None);
                    break;
                case "RunDuringGc":
                    // The sweep runs while the image is decoded: a pass only marks, the sweep needs the grace period.
                    rig.Generator.Behavior = async (_, _) => { await CollectAsync(); return null; };
                    await rig.Process.RunOnceAsync(CancellationToken.None);
                    break;
                case "RunSweepDuringGeneration":
                    rig.Generator.Behavior = async (_, _) => { await SweepAsync(); return null; };
                    await rig.Process.RunOnceAsync(CancellationToken.None);
                    break;
                case "RunSweepAfterStore":
                    // The sweep runs after the first WebP was stored and before the registration (the WebP has no reference yet).
                    var armed = true;
                    rig.Ingestion.AfterStore = _ =>
                    {
                        if (!armed)
                            return;
                        armed = false;
                        SweepAsync().GetAwaiter().GetResult();
                    };
                    await rig.Process.RunOnceAsync(CancellationToken.None);
                    break;
                case "Clock":
                    rig.Time.Advance(Jumps[op.Arg]);
                    break;
            }
            rig.Generator.Behavior = null;
            rig.Ingestion.AfterStore = null;
            Invariant(op.ToString());
        }

        // Whatever is left unreferenced ends collected: the origins first, then their WebPs, one pass of mark and sweep each.
        for (var i = 0; i < 4; i++)
        {
            rig.Time.Advance(TimeSpan.FromDays(8));
            await CollectAsync();
            Invariant($"final pass {i}");
        }
        Assert.DoesNotContain(rig.Index.Rows.Values, r => r.State != BlobState.Present);
        Assert.All(rig.Index.Rows.Keys, k => Assert.True(rig.Index.Refs.GetValueOrDefault(k) > 0 || rig.Index.Thumbs.Any(t => t.Webp == k), $"the Blob {k.Value[^3..]} is left without references"));
        Assert.True(rig.Store.Objects.ToHashSet().SetEquals(rig.Index.Rows.Keys), "the engine and the index disagree at the end");
    }
}
