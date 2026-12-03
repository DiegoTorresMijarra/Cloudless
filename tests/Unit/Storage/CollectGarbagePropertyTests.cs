using CsCheck;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>
/// Issue 0064, domain layer (ADR-0017): the fast variant of the garbage collector model against in-memory fakes of the index and the engine, run on every
/// commit. A script is one interleaving of the steps of up to three slow writers (reserve, PUT, confirm), commits and releases of references, stray
/// objects, crashed deletions, GC passes and clock jumps. Invariant after every step: a Blob that a Version references is <c>Present</c> and its object is
/// in the engine. At the end, two passes over twice the grace period leave nothing without references. Cases: <c>DC_PROPERTY_CASES</c>; a failure prints
/// the CsCheck seed (replay with <c>DC_PROPERTY_SEED</c> or <c>CsCheck_Seed</c>).
/// </summary>
[Trait("Category", "Property")]
public class CollectGarbagePropertyTests
{
    private const int Blobs = 2;
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan[] Jumps = [TimeSpan.FromMinutes(1), TimeSpan.FromHours(2), TimeSpan.FromDays(3), TimeSpan.FromDays(8)];

    private static readonly string[] Kinds =
        ["WriterStep", "WriterStep", "WriterStep", "Commit", "Commit", "Unref", "Stray", "Gc", "Gc", "GcRace", "GcCrash", "Clock", "Clock"];

    public sealed record Op(string Kind, int Blob, int Arg)
    {
        public override string ToString() => $"{Kind}(b{Blob},{Arg})";
    }

    private static readonly Gen<List<Op>> ScriptGen =
        Gen.Select(Gen.Int[0, Kinds.Length - 1], Gen.Int[0, Blobs - 1], Gen.Int[0, 3]).Select((k, b, a) => new Op(Kinds[k], b, a)).List[0, 40];

    private static int Cases() =>
        int.TryParse(Environment.GetEnvironmentVariable("DC_PROPERTY_CASES"), out var n) && n > 0 ? n : 300;

    private static string? Seed => Environment.GetEnvironmentVariable("DC_PROPERTY_SEED") is { Length: > 0 } s ? s : null;

    private static BlobHash HashOf(int b) => new((b + 1).ToString("x").PadLeft(64, '0'));

    [Fact]
    public async Task The_collector_never_deletes_a_referenced_Blob_and_collects_every_orphan_whatever_the_interleaving()
    {
        await ScriptGen.SampleAsync(RunAsync, iter: Cases(), seed: Seed, threads: 1, print: s => string.Join("; ", s), writeLine: Console.WriteLine);
    }

    private static async Task RunAsync(List<Op> script)
    {
        var index = new GcFakeBlobIndex();
        var store = new GcFakeBlobStore();
        var time = new FakeTimeProvider(Start);
        var gc = new CollectGarbage(index, store, new FakeUnitOfWork(), new FixedStorageSettings(), [], new FakeAuditLog(), time) { MarkBatchSize = 2 };
        var writers = new int[Blobs]; // 0 idle, 1 reserved, 2 uploaded

        void Invariant(string after)
        {
            for (var b = 0; b < Blobs; b++)
            {
                var h = HashOf(b);
                if (index.Refs.GetValueOrDefault(h) == 0)
                    continue;
                Assert.True(index.Rows.TryGetValue(h, out var row) && row.State == BlobState.Present, $"referenced b{b} is not Present after {after}");
                Assert.True(store.Objects.Contains(h), $"referenced b{b} has no object after {after}");
            }
        }

        foreach (var op in script)
        {
            var h = HashOf(op.Blob);
            switch (op.Kind)
            {
                case "WriterStep":
                    switch (writers[op.Blob])
                    {
                        case 0:
                            var reservation = await index.ReserveAsync(h, 10, time.GetUtcNow(), CancellationToken.None);
                            writers[op.Blob] = reservation == BlobReservation.Reserved ? 1 : 0;
                            break;
                        case 1:
                            store.Objects.Add(h);
                            writers[op.Blob] = 2;
                            break;
                        default:
                            await index.ConfirmAsync(h, time.GetUtcNow(), CancellationToken.None, 10);
                            writers[op.Blob] = 0;
                            break;
                    }
                    break;
                case "Commit":
                    // A commit references a Blob only if it is Present (checked under the row lock in the real implementation).
                    if (index.Rows.TryGetValue(h, out var row) && row.State == BlobState.Present)
                    {
                        index.Refs[h] = index.Refs.GetValueOrDefault(h) + 1;
                        if (op.Arg % 2 == 0) index.Rows[h] = row with { OrphanedAt = null }; // odd: the mark survives (stale candidate; the recount under the lock is the defense)
                    }
                    break;
                case "Unref":
                    if (index.Refs.GetValueOrDefault(h) > 0)
                        index.Refs[h]--;
                    break;
                case "Stray":
                    store.Objects.Add(h);
                    break;
                case "Gc":
                    await gc.ExecuteAsync(CancellationToken.None);
                    break;
                case "GcRace":
                    // A commit that deduplicates the Blob lands between the sweep listing it and TryBeginDelete (the race of storage.md 6.9).
                    var armed = true;
                    index.BeforeBeginDelete = hash =>
                    {
                        if (armed && hash == h && index.Rows.TryGetValue(hash, out var racing) && racing.State == BlobState.Present)
                            index.Refs[hash] = index.Refs.GetValueOrDefault(hash) + 1;
                        armed = false;
                    };
                    await gc.ExecuteAsync(CancellationToken.None);
                    index.BeforeBeginDelete = null;
                    break;
                case "GcCrash":
                    store.FailDeletes = true;
                    await gc.ExecuteAsync(CancellationToken.None);
                    store.FailDeletes = false;
                    break;
                case "Clock":
                    time.Advance(Jumps[op.Arg]);
                    break;
            }
            Invariant(op.ToString());
        }

        time.Advance(TimeSpan.FromDays(8));
        var first = await gc.ExecuteAsync(CancellationToken.None);
        Invariant("final pass 1");
        time.Advance(TimeSpan.FromDays(8));
        var second = await gc.ExecuteAsync(CancellationToken.None);
        Invariant("final pass 2");

        Assert.Equal(0, first.Failed + second.Failed);
        Assert.DoesNotContain(index.Rows.Values, r => r.State != BlobState.Present);
        Assert.DoesNotContain(index.Rows.Keys, k => index.Refs.GetValueOrDefault(k) == 0);
        Assert.Empty(index.Strays);
        Assert.True(store.Objects.ToHashSet().SetEquals(index.Rows.Keys), "the engine and the index disagree at the end");
        Assert.All(index.Rows.Values, r => Assert.Equal(index.Refs.GetValueOrDefault(r.Hash), r.RefCount));
    }
}
