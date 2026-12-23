using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using CsCheck;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0064 (storage.md 6.9 and 10): model-based property test of the garbage collector against PostgreSQL and the file-system engine. Each case
/// is a script of up to three concurrent lanes of operations (uploads, commits, deletions of Versions, trash and purge, retention, mark, GC passes,
/// stray objects, slow writers, crashed deletions and clock jumps over and under the grace period). After the lanes the clock jumps and two passes
/// run; then the properties of the issue are checked. The number of cases is <c>DC_PROPERTY_CASES</c> (default <see cref="PropertySettings.DefaultCases"/>);
/// a failing case prints the CsCheck seed and the script, and <c>DC_PROPERTY_SEED</c> (or <c>CsCheck_Seed</c>) replays it.
/// Thread scheduling is not part of the seed: the script and its lane split are, and a violation of these properties is a bug whatever the interleaving.
/// </summary>
[Trait("Category", "Property")]
public sealed class CollectGarbageConcurrencyPropertyTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private const int Files = 3;
    private const int Blobs = 5;

    public sealed record Op(string Kind, int File, int Blob, int Arg)
    {
        public override string ToString() => $"{Kind}(f{File},b{Blob},{Arg})";
    }

    public sealed record Script(IReadOnlyList<Op> A, IReadOnlyList<Op> B, IReadOnlyList<Op> C)
    {
        public override string ToString() => $"A=[{string.Join("; ", A)}] B=[{string.Join("; ", B)}] C=[{string.Join("; ", C)}]";
    }

    private static readonly string[] Kinds =
    [
        "Store", "Store", "Commit", "Commit", "Commit", "CommitUpload", "CommitUpload", "DeleteVersion", "Trash", "Purge", "PurgeExpired", "Retention",
        "Mark", "Gc", "Gc", "Gc", "Stray", "SlowWrite", "SlowWrite", "CrashDelete", "Clock", "Clock", "Clock",
    ];

    private static readonly Gen<Op> OpGen =
        Gen.Select(Gen.Int[0, Kinds.Length - 1], Gen.Int[0, Files - 1], Gen.Int[0, Blobs - 1], Gen.Int[0, 3])
            .Select((k, f, b, a) => new Op(Kinds[k], f, b, a));

    private static readonly Gen<IReadOnlyList<Op>> LaneGen = OpGen.List[0, 8].Select(l => (IReadOnlyList<Op>)l);

    private static readonly Gen<Script> ScriptGen = Gen.Select(LaneGen, LaneGen, LaneGen).Select((a, b, c) => new Script(a, b, c));

    private static readonly TimeSpan[] Jumps = [TimeSpan.FromMinutes(1), TimeSpan.FromHours(2), TimeSpan.FromDays(3), TimeSpan.FromDays(8)];

    internal sealed class ShiftingClock(DateTimeOffset start) : TimeProvider
    {
        private long _ticks = start.UtcTicks;
        public DateTimeOffset Now => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>The file-system engine plus a one-shot failure per hash, a hook before each deletion and the check that nothing referenced is deleted.</summary>
    internal sealed class ProbeStore(IBlobStore inner) : IBlobStore
    {
        public ConcurrentDictionary<string, byte> Failing { get; } = new();
        public Func<BlobHash, Task>? BeforeDelete { get; set; }
        public Func<BlobHash, Task>? GuardDelete { get; set; }

        public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => inner.ExistsAsync(hash, ct);
        public Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct) => inner.PutAsync(hash, content, size, ct);
        public Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct) => inner.OpenReadAsync(hash, range, ct);
        public IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct) => inner.ListAsync(ct);

        public async Task DeleteAsync(BlobHash hash, CancellationToken ct)
        {
            if (BeforeDelete is { } before)
                await before(hash);
            if (GuardDelete is { } guard)
                await guard(hash);
            if (Failing.TryRemove(hash.Value, out _))
                throw new IOException("engine down");
            await inner.DeleteAsync(hash, ct);
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        public required StorageTestDatabase Db { get; init; }
        public required ShiftingClock Clock { get; init; }
        public required ProbeStore Store { get; init; }
        public required string Root { get; init; }
        public ConcurrentQueue<string> Violations { get; } = new();
        public int Cases;
        public int Stamp;

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private async Task<Rig> CreateRigAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "gc-prop-" + Guid.NewGuid().ToString("N"));
        var clock = new ShiftingClock(TreeDriver.Now);
        var store = new ProbeStore(new FileSystemBlobStore(root));
        var sink = new CollectGarbageIntegrationTests.Sink();
        var db = await fixture.CreateAsync(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new CollectGarbageIntegrationTests.AllowAll());
            services.AddSingleton<DeviceCloud.Authorization.Contracts.IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IAuditLog>(sink);
            services.AddSingleton<IStorageEventPublisher>(sink);
            services.AddSingleton<IBlobStore>(store);
            services.AddSingleton<IIdentityQueries>(new CollectGarbageIntegrationTests.NoIdentity());
        }, new TransactionRetrySettings(8, TimeSpan.FromMilliseconds(10)));
        var rig = new Rig { Db = db, Clock = clock, Store = store, Root = root };
        store.GuardDelete = async hash =>
        {
            // Nothing that a Version references may ever be deleted from the engine (property 1, checked at the moment of the deletion).
            var refs = await db.ScalarAsync<long>($"SELECT count(*) FROM storage.file_versions WHERE \"BlobHash\" = '{hash.Value}'::char(64)");
            if (refs > 0)
                rig.Violations.Enqueue($"the engine deleted {hash.Value}, referenced by {refs} Version(s)");
        };
        return rig;
    }

    // ---- one case ----

    private sealed class Case(Rig rig, TreeDriver tree, int id)
    {
        public Rig Rig { get; } = rig;
        public TreeDriver Tree { get; } = tree;
        public byte[][] Content { get; } = Enumerable.Range(0, Blobs).Select(b => Encoding.UTF8.GetBytes($"case{id}-blob{b}")).ToArray();
        public BlobHash[] Hashes { get; } = [];
        public ConcurrentDictionary<int, Guid> Nodes { get; } = new();
        public Guid Device { get; } = Guid.NewGuid();
        public BlobHash HashOf(int b) => new(Convert.ToHexStringLower(SHA256.HashData(Content[b])));
        public CurrentPrincipal DevicePrincipal => new(DeviceCloud.Identity.Contracts.PrincipalType.Device, Device, Tree.Owner.Value,
            GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
    }

    private static bool Expected(Exception e) =>
        e is NodeException or DeviceCloud.Storage.Domain.StorageDomainException or StorageBusyException ||
        (e is IOException io && io.Message == "engine down");

    private static async Task GuardedAsync(Rig rig, Op op, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception e) when (Expected(e))
        {
        }
        catch (Exception e)
        {
            rig.Violations.Enqueue($"unmapped failure in {op}: {e}");
        }
    }

    private static void Report(Rig rig, Op op, IEnumerable<Exception>? errors)
    {
        foreach (var e in errors ?? [])
            if (!Expected(e))
                rig.Violations.Enqueue($"unmapped failure in {op}: {e}");
    }

    private static Task ExecuteAsync(Case c, Op op) => GuardedAsync(c.Rig, op, async () =>
    {
        var rig = c.Rig;
        await using var scope = rig.Db.Scope();
        var sp = scope.ServiceProvider;
        var hash = c.HashOf(op.Blob);
        var bytes = c.Content[op.Blob];
        switch (op.Kind)
        {
            case "Store":
                await StoreAsync(c, sp, op, bytes, hash);
                break;
            case "Commit":
            case "CommitUpload":
                if (op.Kind == "CommitUpload")
                    await StoreAsync(c, sp, op, bytes, hash);
                var mtime = TreeDriver.Now.AddMinutes(Interlocked.Increment(ref rig.Stamp));
                var result = await sp.GetRequiredService<IStorageIngestion>().CommitVersionAsync(c.DevicePrincipal,
                    new CommitVersionRequest(c.Tree.Root.Id.Value, $"f{op.File}.txt", hash.Value, bytes.Length, mtime, c.Device), CancellationToken.None);
                switch (result)
                {
                    case CommitVersionResult.Created created:
                        c.Nodes[op.File] = created.NodeId;
                        break;
                    case CommitVersionResult.Invalid or CommitVersionResult.Denied:
                        rig.Violations.Enqueue($"{op}: unexpected {result}");
                        break;
                }
                break;
            case "DeleteVersion":
                if (!c.Nodes.TryGetValue(op.File, out var node))
                    break;
                var version = await rig.Db.ScalarAsync<Guid?>(
                    $"SELECT \"Id\" FROM storage.file_versions WHERE \"NodeId\" = '{node}' AND NOT \"IsCurrent\" ORDER BY \"SourceMTime\" LIMIT 1");
                if (version is { } v)
                    await sp.GetRequiredService<VersionManagement>().DeleteAsync(c.Tree.OwnerPrincipal, node, v, true, null, CancellationToken.None);
                break;
            case "Trash":
                if (c.Nodes.TryGetValue(op.File, out var toTrash))
                    await sp.GetRequiredService<NodeTrash>().TrashAsync(c.Tree.OwnerPrincipal, toTrash, null, CancellationToken.None);
                break;
            case "Purge":
                if (c.Nodes.TryGetValue(op.File, out var toPurge))
                    await sp.GetRequiredService<PurgeTrash>().PurgeNodeAsync(c.Tree.OwnerPrincipal, toPurge, true, null, CancellationToken.None);
                break;
            case "PurgeExpired":
                Report(rig, op, (await sp.GetRequiredService<PurgeTrash>().ExecuteExpiredAsync(CancellationToken.None)).Errors);
                break;
            case "Retention":
                var retention = await sp.GetRequiredService<RunRetention>().ExecuteAsync(CancellationToken.None);
                Report(rig, op, retention.Error is null ? null : [retention.Error]);
                break;
            case "Mark":
                await MarkOnlyAsync(sp, rig.Clock.GetUtcNow());
                break;
            case "Gc":
                Report(rig, op, (await sp.GetRequiredService<CollectGarbage>().ExecuteAsync(CancellationToken.None)).Errors);
                break;
            case "Stray":
                await rig.Store.PutAsync(hash, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
                break;
            case "SlowWrite":
                await SlowWriteAsync(c, sp, op, bytes, hash);
                break;
            case "CrashDelete":
                rig.Store.Failing.TryAdd(hash.Value, 0);
                break;
            case "Clock":
                rig.Clock.Advance(Jumps[op.Arg]);
                break;
        }
    });

    private static async Task StoreAsync(Case c, IServiceProvider sp, Op op, byte[] bytes, BlobHash hash)
    {
        var stored = await sp.GetRequiredService<IStorageIngestion>().StoreBlobAsync(hash.Value, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
        if (stored is BlobStoreResult.HashMismatch)
            c.Rig.Violations.Enqueue($"{op}: {stored}");
    }

    private static async Task MarkOnlyAsync(IServiceProvider sp, DateTimeOffset now)
    {
        var index = sp.GetRequiredService<IBlobIndex>();
        var uow = sp.GetRequiredService<IStorageUnitOfWork>();
        BlobHash? after = null;
        while (true)
        {
            var last = after;
            var batch = await uow.ExecuteAsync(ct => index.MarkAsync(last, 500, now, ct), CancellationToken.None);
            if (batch.Last is null)
                return;
            after = batch.Last;
        }
    }

    /// <summary>A writer that reserves, uploads and confirms with the clock and the other lanes moving between the steps (storage.md 6.9, point 4).</summary>
    private static async Task SlowWriteAsync(Case c, IServiceProvider sp, Op op, byte[] bytes, BlobHash hash)
    {
        var index = sp.GetRequiredService<IBlobIndex>();
        var uow = sp.GetRequiredService<IStorageUnitOfWork>();
        var reservation = await uow.ExecuteAsync(ct => index.ReserveAsync(hash, bytes.Length, c.Rig.Clock.GetUtcNow(), ct), CancellationToken.None);
        if (reservation != BlobReservation.Reserved)
            return;
        await Task.Yield();
        c.Rig.Clock.Advance(Jumps[op.Arg]);
        await c.Rig.Store.PutAsync(hash, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
        await Task.Yield();
        c.Rig.Clock.Advance(Jumps[(op.Arg + 2) % 4]);
        await uow.ExecuteAsync(ct => index.ConfirmAsync(hash, c.Rig.Clock.GetUtcNow(), ct, bytes.Length), CancellationToken.None);
    }

    private static async Task RunLaneAsync(Case c, IReadOnlyList<Op> lane, Task start)
    {
        await start;
        foreach (var op in lane)
            await ExecuteAsync(c, op);
    }

    private async Task RunCaseAsync(Rig rig, Script script)
    {
        var id = Interlocked.Increment(ref rig.Cases);
        while (rig.Violations.TryDequeue(out _))
        {
        }
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync($"S{id}");
        var c = new Case(rig, tree, id);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lanes = new[] { script.A, script.B, script.C }.Select(l => Task.Run(() => RunLaneAsync(c, l, gate.Task))).ToArray();
        gate.SetResult();
        await Task.WhenAll(lanes).WaitAsync(TimeSpan.FromMinutes(2));

        // Two passes with the clock moved twice the grace period (every Blob that stayed without references is then past it).
        rig.Store.Failing.Clear();
        var problems = new List<string>();
        rig.Clock.Advance(TimeSpan.FromDays(8));
        var firstPassAt = rig.Clock.Now;
        var first = await PassAsync(rig);
        // Property 5: no row stays Deleting longer than BlobGcResumeAfter plus a pass.
        var stalled = await rig.Db.ScalarAsync<long>(
            $"SELECT count(*) FROM storage.blobs WHERE \"State\" = 'Deleting' AND \"DeletingSince\" <= '{Sql(firstPassAt - TimeSpan.FromHours(1))}'");
        if (stalled > 0)
            problems.Add($"{stalled} row(s) stayed Deleting past BlobGcResumeAfter after a pass");
        rig.Clock.Advance(TimeSpan.FromDays(8));
        var second = await PassAsync(rig);
        foreach (var result in new[] { first, second })
            if (result.Failed > 0 || result.Errors is not null)
                problems.Add($"final GC pass failed: {string.Join(" | ", result.Errors?.Select(e => e.Message) ?? [])}");

        problems.AddRange(rig.Violations);
        problems.AddRange(await CheckFinalStateAsync(rig, c));
        Assert.True(problems.Count == 0, $"Violations:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
    }

    private static string Sql(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.ffffff", System.Globalization.CultureInfo.InvariantCulture) + "+00";

    private static async Task<GarbageCollectionResult> PassAsync(Rig rig)
    {
        await using var scope = rig.Db.Scope();
        return await scope.ServiceProvider.GetRequiredService<CollectGarbage>().ExecuteAsync(CancellationToken.None);
    }

    private static async Task<List<string>> ListAsync(StorageTestDatabase db, string sql)
    {
        var list = new List<string>();
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            list.Add(reader.GetString(0));
        return list;
    }

    private static async Task<List<string>> CheckFinalStateAsync(Rig rig, Case c)
    {
        var db = rig.Db;
        var problems = new List<string>();
        async Task Zero(string what, string sql)
        {
            var n = await db.ScalarAsync<long>(sql);
            if (n != 0)
                problems.Add($"{what}: {n}");
        }

        // (1, 2) every confirmed Version points at a Present Blob whose object exists and is whole.
        await Zero("Versions without a Present Blob row",
            "SELECT count(*) FROM storage.file_versions v LEFT JOIN storage.blobs b ON b.\"Hash\" = v.\"BlobHash\" WHERE b.\"State\" IS DISTINCT FROM 'Present'");
        foreach (var hash in await ListAsync(db, "SELECT DISTINCT \"BlobHash\" FROM storage.file_versions"))
        {
            try
            {
                await using var stream = await rig.Store.OpenReadAsync(new BlobHash(hash.Trim()), null, CancellationToken.None);
                var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream));
                if (actual != hash.Trim())
                    problems.Add($"Version of {hash} reads back as {actual}");
            }
            catch (Exception e)
            {
                problems.Add($"Version of {hash} is not readable: {e.GetType().Name}");
            }
        }

        // (3) liveness: nothing without references is left in the index or in the engine.
        await Zero("Blob rows without references",
            "SELECT count(*) FROM storage.blobs b WHERE NOT EXISTS (SELECT 1 FROM storage.file_versions v WHERE v.\"BlobHash\" = b.\"Hash\")");
        await Zero("Blob rows that are not Present", "SELECT count(*) FROM storage.blobs WHERE \"State\" <> 'Present'");
        await Zero("stray objects still noted", "SELECT count(*) FROM storage.stray_objects");
        var rows = (await ListAsync(db, "SELECT \"Hash\" FROM storage.blobs")).Select(h => h.Trim()).ToHashSet();
        var objects = new HashSet<string>();
        await foreach (var h in rig.Store.ListAsync(CancellationToken.None))
            objects.Add(h.Value);
        foreach (var extra in objects.Except(rows))
            problems.Add($"engine object without a row: {extra}");
        foreach (var missing in rows.Except(objects))
            problems.Add($"Present row without an object: {missing}");

        // (4) RefCount is what the Versions say.
        await Zero("Blobs whose RefCount differs from their Versions",
            "SELECT count(*) FROM storage.blobs b WHERE b.\"RefCount\" <> (SELECT count(*) FROM storage.file_versions v WHERE v.\"BlobHash\" = b.\"Hash\")");

        // Usage counters without drift.
        await using var scope = db.Scope();
        var usage = await scope.ServiceProvider.GetRequiredService<StorageQuotas>().RecomputeUsageAsync(CancellationToken.None);
        if (usage.Corrected != 0 || usage.Failed != 0)
            problems.Add($"RecomputeUsage corrected {usage.Corrected} and failed {usage.Failed}");
        return problems;
    }

    // ---- the properties ----

    [Fact]
    public async Task The_garbage_collector_never_loses_data_and_eventually_collects_with_concurrent_uploads()
    {
        await using var rig = await CreateRigAsync();
        await ScriptGen.SampleAsync(script => RunCaseAsync(rig, script), iter: PropertySettings.Cases(80), seed: PropertySettings.Seed, threads: 1,
            print: s => s.ToString(), writeLine: Console.WriteLine);
    }
}
