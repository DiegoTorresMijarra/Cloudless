using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CsCheck;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityGlobalRole = DeviceCloud.Identity.Contracts.GlobalRole;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0129 (storage.md 2.7, 6.15; ADR-0004, ADR-0017): model-based property test of the quota reservations against PostgreSQL and the file-system
/// engine. Each case is a script of four concurrent lanes (reserve, commit with and without reservation, Unchanged and Superseded, extend, release,
/// expiry with the clock moving, recount, quota changes up and down, mark and GC). Issue 0174 adds the interactive upload: the commit of a user with a <c>Pwa</c>
/// Session, without Device nor reservation, under each name policy. After every operation a snapshot of the counters and reservations is
/// checked; at rest the sums, the drift and the data of the GC are checked. The number of cases is <c>DC_PROPERTY_CASES</c> (default
/// <see cref="DefaultCases"/>); a failing case prints the CsCheck seed and the script, and <c>DC_PROPERTY_SEED</c> replays it. The script and its lane split
/// are in the seed, the thread scheduling is not: a violation of these properties is a bug whatever the interleaving.
/// </summary>
[Trait("Category", "Property")]
public sealed class QuotaReservationPropertyTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private const int DefaultCases = 50;
    private const int Slots = 3;
    private const int Blobs = 5;
    private const long InitialSpaceQuota = 100;
    private const long InitialUserQuota = 150;
    private static readonly int[] Sizes = [10, 14, 20, 30, 40];
    private static readonly int[] ReserveBytes = [10, 25, 40, 70];
    private static readonly TimeSpan[] ExpiryOffsets = [TimeSpan.FromSeconds(30), TimeSpan.FromHours(2), TimeSpan.FromDays(2), TimeSpan.FromDays(10)];
    private static readonly TimeSpan[] Jumps = [TimeSpan.FromMinutes(1), TimeSpan.FromHours(3), TimeSpan.FromDays(3), TimeSpan.FromDays(8)];
    private static readonly long?[] SpaceQuotas = [40, 100, 220, null];
    private static readonly long?[] UserQuotas = [60, 150, 300, null];

    public sealed record Op(string Kind, int Slot, int Blob, int Arg)
    {
        public override string ToString() => $"{Kind}(s{Slot},b{Blob},{Arg})";
    }

    public sealed record Script(IReadOnlyList<IReadOnlyList<Op>> Lanes, int[] Exact)
    {
        public override string ToString() =>
            string.Join(" ", Lanes.Select((l, i) => $"L{i}=[{string.Join("; ", l)}]")) + (Exact.Length > 0 ? $" exact=[{string.Join(",", Exact)}]" : "");
    }

    private static readonly string[] Kinds =
    [
        "Reserve", "Reserve", "Reserve", "Commit", "Commit", "Commit", "Commit", "CommitFixed", "CommitFixed", "Extend", "Release", "Release", "Expire",
        "Recompute", "SpaceQuota", "UserQuota", "Mark", "Gc", "Store", "Clock", "Clock", "Interactive", "Interactive", "Interactive",
    ];

    // Property 8 runs with the quota and the clock constant and the holder of the exact commits only touched by them.
    private static readonly string[] NoiseKinds =
    [
        "Reserve", "Reserve", "Commit", "Commit", "Commit", "CommitFixed", "Extend", "Release", "Expire", "Recompute", "Mark", "Gc", "Store", "Interactive",
    ];

    private static Gen<Op> OpGen(string[] kinds) =>
        Gen.Select(Gen.Int[0, kinds.Length - 1], Gen.Int[0, Slots - 1], Gen.Int[0, Blobs - 1], Gen.Int[0, 3]).Select((k, s, b, a) => new Op(kinds[k], s, b, a));

    private static Gen<IReadOnlyList<Op>> LaneGen(string[] kinds) => OpGen(kinds).List[0, 8].Select(l => (IReadOnlyList<Op>)l);

    private static readonly Gen<Script> ScriptGen = LaneGen(Kinds).List[4, 4].Select(l => new Script(l.ToArray(), []));

    private static readonly Gen<Script> ExactScriptGen =
        Gen.Select(LaneGen(NoiseKinds).List[3, 3], Gen.Int[8, 40].Array[3, 3]).Select((l, exact) => new Script(l.ToArray(), exact));

    // ---- rig ----

    private sealed class ActiveUsers : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) =>
            Task.FromResult<IdentityUserSummary?>(new IdentityUserSummary(userId, "user", "User", IdentityGlobalRole.User, IdentityUserStatus.Active, null));

        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => Task.FromResult<IReadOnlyList<IdentityUserSummary>>([]);
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Rig : IAsyncDisposable
    {
        public required StorageTestDatabase Db { get; init; }
        public required CollectGarbageConcurrencyPropertyTests.ShiftingClock Clock { get; init; }
        public required CollectGarbageConcurrencyPropertyTests.ProbeStore Store { get; init; }
        public required string Root { get; init; }
        public ConcurrentQueue<string> Violations { get; } = new();
        public int Cases;
        public int Stamp;
        public int InteractiveCommits;

        /// <summary>Deliberate mutation of the harness (scenario "una propiedad falla"): the release forgets to discount ReservedBytes.</summary>
        public bool OmitReleaseDecrement { get; set; }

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
        var root = Path.Combine(Path.GetTempPath(), "quota-prop-" + Guid.NewGuid().ToString("N"));
        var clock = new CollectGarbageConcurrencyPropertyTests.ShiftingClock(TreeDriver.Now);
        var store = new CollectGarbageConcurrencyPropertyTests.ProbeStore(new FileSystemBlobStore(root));
        var sink = new CollectGarbageIntegrationTests.Sink();
        var db = await fixture.CreateAsync(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new CollectGarbageIntegrationTests.AllowAll());
            services.AddSingleton<IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IAuditLog>(sink);
            services.AddSingleton<IStorageEventPublisher>(sink);
            services.AddSingleton<IBlobStore>(store);
            services.AddSingleton<IIdentityQueries>(new ActiveUsers());
        }, new TransactionRetrySettings(8, TimeSpan.FromMilliseconds(10)));
        var rig = new Rig { Db = db, Clock = clock, Store = store, Root = root };
        store.GuardDelete = async hash =>
        {
            var refs = await db.ScalarAsync<long>($"SELECT count(*) FROM storage.file_versions WHERE \"BlobHash\" = '{hash.Value}'::char(64)");
            if (refs > 0)
                rig.Violations.Enqueue($"the engine deleted {hash.Value}, referenced by {refs} Version(s)");
        };
        return rig;
    }

    private static Task<int> ExecAsync(Rig rig, string sql) => rig.Db.ScalarAsync<int>($"WITH u AS ({sql} RETURNING 1) SELECT count(*)::int FROM u");

    private static string Lit(long? v) => v is { } n ? n.ToString(CultureInfo.InvariantCulture) : "NULL";

    private static Task SetSpaceQuotaAsync(Rig rig, Guid space, long? quota) => ExecAsync(rig, $"UPDATE storage.spaces SET \"QuotaBytes\" = {Lit(quota)} WHERE \"Id\" = '{space}'");

    private static Task SetUserQuotaAsync(Rig rig, Guid user, long? quota) => ExecAsync(rig,
        $"INSERT INTO storage.user_quotas (\"UserId\", \"QuotaBytes\") VALUES ('{user}', {Lit(quota)}) ON CONFLICT (\"UserId\") DO UPDATE SET \"QuotaBytes\" = EXCLUDED.\"QuotaBytes\"");

    // ---- one case ----

    private sealed class Case
    {
        public Case(Rig rig, TreeDriver tree, int id)
        {
            Rig = rig;
            Tree = tree;
            Id = id;
        }

        public Rig Rig { get; }
        public TreeDriver Tree { get; }
        public int Id { get; }
        public Guid Space => Tree.Space.Id.Value;
        public Guid User => Tree.Owner.Value;
        public Guid Device { get; } = Guid.NewGuid();
        public Guid[] Holders { get; } = Enumerable.Range(0, Slots + 1).Select(_ => Guid.NewGuid()).ToArray();
        public ConcurrentDictionary<int, Guid> ReservationIds { get; } = new();
        public int Busy;

        // Quota bookkeeping for the snapshot check: the ceiling only grows and is raised before the quota is written; "lowered" is set before a lowering.
        public long SpaceCeiling = InitialSpaceQuota;
        public long UserCeiling = InitialUserQuota;
        public volatile bool SpaceLowered;
        public volatile bool UserLowered;

        public readonly SemaphoreSlim Sampling = new(1, 1);
        public readonly Dictionary<Guid, (string State, long Remaining, string? Reason, string? At)> Seen = [];

        public byte[] ContentOf(int blob, int size, string tag = "b") => Encoding.UTF8.GetBytes($"{Id}|{tag}{blob}|".PadRight(size, 'x'));

        public CurrentPrincipal PwaPrincipal => new(DeviceCloud.Identity.Contracts.PrincipalType.User, User, User, IdentityGlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

        public CurrentPrincipal DevicePrincipal => new(DeviceCloud.Identity.Contracts.PrincipalType.Device, Device, User, IdentityGlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
    }

    private static void Raise(ref long ceiling, long? quota)
    {
        var target = quota ?? long.MaxValue;
        long seen;
        while ((seen = Interlocked.Read(ref ceiling)) < target && Interlocked.CompareExchange(ref ceiling, target, seen) != seen)
        {
        }
    }

    private static async Task GuardedAsync(Rig rig, Op op, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception e)
        {
            // Property 7: every outcome is a result; an exception (40P01, 40001, anything) is an unmapped failure.
            rig.Violations.Enqueue($"unmapped failure in {op}: {e}");
        }
    }

    private static async Task<CommitVersionResult> CommitAsync(Case c, IServiceProvider sp, Op op, string name, byte[] bytes, DateTimeOffset mtime, Guid? reservation, long share,
        NamePolicy namePolicy = NamePolicy.AddVersion)
    {
        var interactive = op.Kind == "Interactive";
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var ingestion = sp.GetRequiredService<IStorageIngestion>();
        var stored = await ingestion.StoreBlobAsync(hash, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
        if (stored is BlobStoreResult.HashMismatch)
            c.Rig.Violations.Enqueue($"{op}: {stored}");
        var result = await ingestion.CommitVersionAsync(interactive ? c.PwaPrincipal : c.DevicePrincipal,
            new CommitVersionRequest(c.Tree.Root.Id.Value, name, hash, bytes.Length, mtime, interactive ? null : c.Device, reservation, share) { NamePolicy = namePolicy },
            CancellationToken.None);
        switch (result)
        {
            case CommitVersionResult.Invalid or CommitVersionResult.Denied or CommitVersionResult.NodeInTrash:
                c.Rig.Violations.Enqueue($"{op}: unexpected {result}");
                break;
            case CommitVersionResult.NameConflict when namePolicy != NamePolicy.FailIfExists:
                c.Rig.Violations.Enqueue($"{op}: unexpected {result} under {namePolicy}");
                break;
            case CommitVersionResult.Created when interactive:
                Interlocked.Increment(ref c.Rig.InteractiveCommits);
                break;
            case CommitVersionResult.Busy:
                Interlocked.Increment(ref c.Busy);
                break;
        }
        return result;
    }

    private static async Task ExecuteAsync(Case c, Op op)
    {
        var rig = c.Rig;
        await GuardedAsync(rig, op, async () =>
        {
            await using var scope = rig.Db.Scope();
            var sp = scope.ServiceProvider;
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            switch (op.Kind)
            {
                case "Reserve":
                {
                    var request = new QuotaReservationRequest("BackupRun", c.Holders[op.Slot], c.Space, c.User, ReserveBytes[op.Arg], rig.Clock.Now + ExpiryOffsets[op.Blob % 4]);
                    switch (await ingestion.ReserveQuotaAsync(request, CancellationToken.None))
                    {
                        case QuotaReservationResult.Reserved r:
                            c.ReservationIds[op.Slot] = r.ReservationId;
                            break;
                        case QuotaReservationResult.SpaceDeleting:
                            rig.Violations.Enqueue($"{op}: SpaceDeleting on an Active Space");
                            break;
                        case QuotaReservationResult.Busy:
                            Interlocked.Increment(ref c.Busy);
                            break;
                    }
                    break;
                }
                case "Commit":
                case "CommitFixed":
                {
                    var size = Sizes[op.Blob];
                    // Arg: 0 no reservation; 1 the share is exactly the Version; 2 a smaller share; 3 a larger one.
                    var reservation = op.Arg == 0 ? (Guid?)null : c.ReservationIds.TryGetValue(op.Slot, out var id) ? id : Guid.NewGuid();
                    var share = op.Arg switch { 1 => size, 2 => size / 2, 3 => size * 2, _ => 0 };
                    var mtime = op.Kind == "Commit" ? TreeDriver.Now.AddMinutes(Interlocked.Increment(ref rig.Stamp)) : TreeDriver.Now.AddMinutes(-1 - op.Blob);
                    await CommitAsync(c, sp, op, $"f{op.Slot}.txt", c.ContentOf(op.Blob, size), mtime, reservation, share);
                    break;
                }
                case "Interactive":
                {
                    var policy = op.Arg switch { 2 => NamePolicy.FailIfExists, 3 => NamePolicy.CreateWithSuffix, _ => NamePolicy.AddVersion };
                    var mtime = TreeDriver.Now.AddMinutes(Interlocked.Increment(ref rig.Stamp));
                    await CommitAsync(c, sp, op, $"f{op.Slot}.txt", c.ContentOf(op.Blob, Sizes[op.Blob]), mtime, null, 0, policy);
                    break;
                }
                case "Store":
                {
                    var bytes = c.ContentOf(op.Blob, Sizes[op.Blob], "s");
                    await ingestion.StoreBlobAsync(Convert.ToHexStringLower(SHA256.HashData(bytes)), new MemoryStream(bytes), bytes.Length, CancellationToken.None);
                    break;
                }
                case "Extend":
                {
                    var id = c.ReservationIds.TryGetValue(op.Slot, out var known) ? known : Guid.NewGuid();
                    await ingestion.ExtendQuotaReservationAsync(id, rig.Clock.Now + ExpiryOffsets[op.Blob % 4], CancellationToken.None);
                    break;
                }
                case "Release":
                {
                    var freed = await ingestion.ReleaseQuotaReservationAsync("BackupRun", c.Holders[op.Slot], "Completed", CancellationToken.None);
                    if (rig.OmitReleaseDecrement && freed > 0)
                        await ExecAsync(rig, $"UPDATE storage.usage_counters SET \"ReservedBytes\" = \"ReservedBytes\" + {freed} WHERE \"ScopeId\" IN ('{c.Space}', '{c.User}')");
                    break;
                }
                case "Expire":
                    await sp.GetRequiredService<ExpireQuotaReservations>().ExecuteAsync(CancellationToken.None);
                    break;
                case "Recompute":
                    await sp.GetRequiredService<StorageQuotas>().RecomputeUsageAsync(CancellationToken.None);
                    break;
                case "SpaceQuota":
                {
                    var quota = SpaceQuotas[op.Arg];
                    // A lowering is announced before it is written: any value under the highest one seen (an unlimited quota counts as the highest).
                    if (quota is { } low && low < Interlocked.Read(ref c.SpaceCeiling))
                        c.SpaceLowered = true;
                    Raise(ref c.SpaceCeiling, quota);
                    await SetSpaceQuotaAsync(rig, c.Space, quota);
                    break;
                }
                case "UserQuota":
                {
                    var quota = UserQuotas[op.Arg];
                    if (quota is { } low && low < Interlocked.Read(ref c.UserCeiling))
                        c.UserLowered = true;
                    Raise(ref c.UserCeiling, quota);
                    await SetUserQuotaAsync(rig, c.User, quota);
                    break;
                }
                case "Mark":
                {
                    var index = sp.GetRequiredService<IBlobIndex>();
                    var uow = sp.GetRequiredService<IStorageUnitOfWork>();
                    BlobHash? after = null;
                    while (true)
                    {
                        var last = after;
                        var batch = await uow.ExecuteAsync(ct => index.MarkAsync(last, 500, rig.Clock.Now, ct), CancellationToken.None);
                        if (batch.Last is null)
                            break;
                        after = batch.Last;
                    }
                    break;
                }
                case "Gc":
                    await sp.GetRequiredService<CollectGarbage>().ExecuteAsync(CancellationToken.None);
                    break;
                case "Clock":
                    rig.Clock.Advance(Jumps[op.Arg]);
                    break;
            }
        });
        await GuardedAsync(rig, op, () => SnapshotAsync(c, op));
    }

    // ---- the checks ----

    private sealed record Snapshot(Dictionary<string, (long Used, long Reserved)> Counters, long? SpaceQuota, long? UserQuota,
        List<(Guid Id, string State, long Remaining, long Reserved, string? Reason, string? At)> Reservations);

    private static async Task<Snapshot> TakeSnapshotAsync(Case c)
    {
        await using var connection = new NpgsqlConnection(c.Rig.Db.ConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        var counters = new Dictionary<string, (long, long)>();
        await using (var cmd = new NpgsqlCommand("SELECT \"ScopeType\", \"UsedBytes\", \"ReservedBytes\" FROM storage.usage_counters WHERE \"ScopeId\" = ANY(@ids)", connection, tx))
        {
            cmd.Parameters.AddWithValue("ids", new[] { c.Space, c.User });
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                counters[reader.GetString(0)] = (reader.GetInt64(1), reader.GetInt64(2));
        }
        long? Quota(string sql, Guid id)
        {
            using var cmd = new NpgsqlCommand(sql, connection, tx);
            cmd.Parameters.AddWithValue("id", id);
            var v = cmd.ExecuteScalar();
            return v is null or DBNull ? null : (long)v;
        }
        var spaceQuota = Quota("SELECT \"QuotaBytes\" FROM storage.spaces WHERE \"Id\" = @id", c.Space);
        var userQuota = Quota("SELECT \"QuotaBytes\" FROM storage.user_quotas WHERE \"UserId\" = @id", c.User);
        var reservations = new List<(Guid, string, long, long, string?, string?)>();
        await using (var cmd = new NpgsqlCommand(
            "SELECT \"Id\", \"State\", \"RemainingBytes\", \"ReservedBytes\", \"ReleaseReason\", \"ReleasedAt\"::text FROM storage.quota_reservations WHERE \"SpaceId\" = @id", connection, tx))
        {
            cmd.Parameters.AddWithValue("id", c.Space);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                reservations.Add((reader.GetGuid(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
        }
        return new Snapshot(counters, spaceQuota, userQuota, reservations);
    }

    /// <summary>Properties 1, 2 and 4 on a consistent snapshot, after every operation of every lane.</summary>
    private static async Task SnapshotAsync(Case c, Op after)
    {
        await c.Sampling.WaitAsync();
        try
        {
            var s = await TakeSnapshotAsync(c);
            var rig = c.Rig;
            void Scope(string type, long? quota, long ceiling, bool lowered)
            {
                if (!s.Counters.TryGetValue(type, out var counter))
                    return;
                if (counter.Used < 0 || counter.Reserved < 0)
                    rig.Violations.Enqueue($"after {after}: {type} counter negative ({counter})");
                if (quota is not { } q)
                    return;
                var total = counter.Used + counter.Reserved;
                // Constant quota: never above it (1, 2). After a lowering only what was admitted before may stay above (Q80): never above the highest quota seen.
                if (!lowered && total > q)
                    rig.Violations.Enqueue($"after {after}: {type} Used+Reserved {total} above the constant quota {q}");
                else if (total > ceiling)
                    rig.Violations.Enqueue($"after {after}: {type} Used+Reserved {total} above the highest quota {ceiling}");
            }
            // The flags and the ceilings are read after the snapshot: any change in effect at the snapshot was announced before it.
            Scope("Space", s.SpaceQuota, Interlocked.Read(ref c.SpaceCeiling), c.SpaceLowered);
            Scope("User", s.UserQuota, Interlocked.Read(ref c.UserCeiling), c.UserLowered);

            foreach (var (id, state, remaining, reserved, reason, at) in s.Reservations)
            {
                if (remaining < 0 || remaining > reserved)
                    rig.Violations.Enqueue($"after {after}: reservation {id} consumed beyond its ReservedBytes (remaining {remaining} of {reserved})");
                if (c.Seen.TryGetValue(id, out var before))
                {
                    if (before.State == "Released" && (state != "Released" || remaining != before.Remaining || reason != before.Reason || at != before.At))
                        rig.Violations.Enqueue($"after {after}: Released reservation {id} changed ({before} -> {state}, {remaining}, {reason}, {at})");
                    else if (before.State == "Active" && remaining > before.Remaining)
                        rig.Violations.Enqueue($"after {after}: reservation {id} gained bytes ({before.Remaining} -> {remaining})");
                }
                c.Seen[id] = (state, remaining, reason, at);
            }
        }
        finally
        {
            c.Sampling.Release();
        }
    }

    private static async Task<List<string>> CheckAtRestAsync(Case c)
    {
        var problems = new List<string>();
        var db = c.Rig.Db;
        var s = await TakeSnapshotAsync(c);

        // 3: ReservedBytes is the sum of RemainingBytes of the Active reservations, per counter; nothing negative.
        var active = s.Reservations.Where(r => r.State == "Active").Sum(r => r.Remaining);
        foreach (var type in new[] { "Space", "User" })
            if (s.Counters.TryGetValue(type, out var counter))
            {
                if (counter.Reserved != active)
                    problems.Add($"{type} ReservedBytes {counter.Reserved} but the Active reservations hold {active}");
                if (counter.Used < 0 || counter.Reserved < 0)
                    problems.Add($"{type} counter negative: {counter}");
            }
            else if (active != 0)
                problems.Add($"no {type} counter but {active} reserved bytes");

        // 6: the data of the GC (0064): every Version points at a Present Blob that reads back whole.
        var orphans = await db.ScalarAsync<long>(
            $"SELECT count(*) FROM storage.file_versions v JOIN storage.nodes n ON n.\"Id\" = v.\"NodeId\" LEFT JOIN storage.blobs b ON b.\"Hash\" = v.\"BlobHash\" WHERE n.\"SpaceId\" = '{c.Space}' AND b.\"State\" IS DISTINCT FROM 'Present'");
        if (orphans > 0)
            problems.Add($"{orphans} Version(s) without a Present Blob");
        var hashes = new List<string>();
        await using (var connection = new NpgsqlConnection(db.ConnectionString))
        {
            await connection.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                $"SELECT DISTINCT v.\"BlobHash\" FROM storage.file_versions v JOIN storage.nodes n ON n.\"Id\" = v.\"NodeId\" WHERE n.\"SpaceId\" = '{c.Space}'", connection);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                hashes.Add(reader.GetString(0).Trim());
        }
        foreach (var hash in hashes)
            try
            {
                await using var stream = await c.Rig.Store.OpenReadAsync(new BlobHash(hash), null, CancellationToken.None);
                if (Convert.ToHexStringLower(await SHA256.HashDataAsync(stream)) != hash)
                    problems.Add($"Version of {hash} reads back different");
            }
            catch (Exception e)
            {
                problems.Add($"Version of {hash} is not readable: {e.GetType().Name}");
            }

        // 5: the recount finds no drift in Used or Reserved.
        await using (var scope = db.Scope())
        {
            var usage = await scope.ServiceProvider.GetRequiredService<StorageQuotas>().RecomputeUsageAsync(CancellationToken.None);
            if (usage.Corrected != 0 || usage.Failed != 0)
                problems.Add($"RecomputeUsage at rest corrected {usage.Corrected} and failed {usage.Failed}");
        }

        // Nothing is discounted twice: after the expiry of everything the counters hold no reservation.
        c.Rig.Clock.Advance(TimeSpan.FromDays(30));
        await using (var scope = db.Scope())
        {
            var expiry = await scope.ServiceProvider.GetRequiredService<ExpireQuotaReservations>().ExecuteAsync(CancellationToken.None);
            if (expiry.Failed != 0)
                problems.Add($"the final expiry pass failed {expiry.Failed} reservation(s)");
        }
        var left = await TakeSnapshotAsync(c);
        foreach (var (type, counter) in left.Counters)
            if (counter.Reserved != 0)
                problems.Add($"{type} still reserves {counter.Reserved} bytes after every reservation expired");
        if (left.Reservations.Any(r => r.State == "Active"))
            problems.Add("an Active reservation survived the final expiry");
        return problems;
    }

    private static async Task<Case> NewCaseAsync(Rig rig)
    {
        var id = Interlocked.Increment(ref rig.Cases);
        while (rig.Violations.TryDequeue(out _))
        {
        }
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync($"S{id}");
        var c = new Case(rig, tree, id);
        await SetSpaceQuotaAsync(rig, c.Space, InitialSpaceQuota);
        await SetUserQuotaAsync(rig, c.User, InitialUserQuota);
        return c;
    }

    private static async Task RunLanesAsync(Case c, IEnumerable<Func<Task>> lanes)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = lanes.Select(l => Task.Run(async () =>
        {
            await gate.Task;
            await l();
        })).ToArray();
        gate.SetResult();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromMinutes(2));
    }

    private static Func<Task> Lane(Case c, IReadOnlyList<Op> ops) => async () =>
    {
        foreach (var op in ops)
            await ExecuteAsync(c, op);
    };

    private static async Task FinishAsync(Case c)
    {
        var problems = new List<string>(c.Rig.Violations);
        problems.AddRange(await CheckAtRestAsync(c));
        Assert.True(problems.Count == 0, $"Violations:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
    }

    private async Task RunCaseAsync(Rig rig, Script script)
    {
        var c = await NewCaseAsync(rig);
        await RunLanesAsync(c, script.Lanes.Select(l => Lane(c, l)));
        await FinishAsync(c);
    }

    /// <summary>Property 8: commits that carry the reservation of exactly their bytes never get QuotaExceeded while the quota is constant.</summary>
    private async Task RunExactCaseAsync(Rig rig, Script script)
    {
        var c = await NewCaseAsync(rig);
        var exactHolder = c.Holders[Slots];
        var total = script.Exact.Sum();
        var lanes = script.Lanes.Select(l => Lane(c, l)).ToList();
        lanes.Add(async () =>
        {
            await using var scope = rig.Db.Scope();
            var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
            var reserved = await ingestion.ReserveQuotaAsync(
                new QuotaReservationRequest("BackupRun", exactHolder, c.Space, c.User, total, rig.Clock.Now + TimeSpan.FromDays(30)), CancellationToken.None);
            if (reserved is not QuotaReservationResult.Reserved r)
                return; // it did not fit when it was asked: nothing is promised
            for (var i = 0; i < script.Exact.Length; i++)
            {
                await using var inner = rig.Db.Scope();
                var op = new Op("Exact", i, 0, 0);
                var bytes = c.ContentOf(i, script.Exact[i], "e");
                var result = await CommitAsync(c, inner.ServiceProvider, op, $"exact{i}.bin", bytes, TreeDriver.Now.AddMinutes(Interlocked.Increment(ref rig.Stamp)), r.ReservationId, script.Exact[i]);
                if (result is CommitVersionResult.QuotaExceeded or CommitVersionResult.Unchanged or CommitVersionResult.Superseded)
                    rig.Violations.Enqueue($"{op}: a commit covered by its reservation returned {result}");
            }
        });
        await RunLanesAsync(c, lanes);
        await FinishAsync(c);
    }

    // ---- the properties ----

    [Fact]
    public async Task Random_concurrent_operations_keep_the_quota_reservation_invariants()
    {
        await using var rig = await CreateRigAsync();
        await ScriptGen.SampleAsync(script => RunCaseAsync(rig, script), iter: PropertySettings.Cases(DefaultCases), seed: PropertySettings.Seed, threads: 1,
            print: s => s.ToString(), writeLine: Console.WriteLine);
        // Not vacuous: the interactive uploads do commit Versions (a replay of a few cases may have none).
        if (PropertySettings.Cases(DefaultCases) >= DefaultCases)
            Assert.True(rig.InteractiveCommits > 0, "no interactive upload was committed");
    }

    [Fact]
    public async Task Commits_covered_exactly_by_their_reservation_are_never_QuotaExceeded_while_the_quota_is_constant()
    {
        await using var rig = await CreateRigAsync();
        await ExactScriptGen.SampleAsync(script => RunExactCaseAsync(rig, script), iter: PropertySettings.Cases(DefaultCases), seed: PropertySettings.Seed, threads: 1,
            print: s => s.ToString(), writeLine: Console.WriteLine);
    }

    // Escenario: una propiedad falla (mutacion deliberada del harness)
    [Fact]
    public async Task A_harness_that_forgets_to_discount_ReservedBytes_on_release_fails_the_model_and_prints_the_seed_and_the_script()
    {
        await using var rig = await CreateRigAsync();
        rig.OmitReleaseDecrement = true;
        var script = new Script([[new Op("Reserve", 0, 1, 1), new Op("Release", 0, 0, 0)], [], [], []], []);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() =>
            Gen.Const(script).SampleAsync(s => RunCaseAsync(rig, s), iter: 1, threads: 1, print: s => s.ToString()));

        Assert.Contains("Seed", failure.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Reserve(s0,b1,1)", failure.ToString());
        Assert.Contains("ReservedBytes", failure.ToString());
    }

    // ---- explicit interleavings ----

    private static async Task WaitForLockWaiterAsync(Rig rig)
    {
        for (var i = 0; i < 300; i++)
        {
            if (await rig.Db.ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") > 0)
                return;
            await Task.Delay(50);
        }
        throw new TimeoutException("Nobody is waiting for a lock.");
    }

    /// <summary>Starts <paramref name="first"/>, pauses it right after its first counter lock, starts <paramref name="second"/> until it waits for a lock, then lets both finish.</summary>
    private static async Task<(T1, T2)> RaceAsync<T1, T2>(Rig rig, Func<Task<T1>> first, Func<Task<T2>> second)
    {
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = 0;
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point == StorageLockPoints.Counter && Interlocked.Increment(ref seen) == 1)
            {
                paused.SetResult();
                await resume.Task;
            }
        };
        var a = Task.Run(first);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var b = Task.Run(second);
        await WaitForLockWaiterAsync(rig);
        resume.SetResult();
        return (await a.WaitAsync(TimeSpan.FromSeconds(30)), await b.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    // Escenario: intercalado explicito commit frente a caducidad
    [Fact]
    public async Task A_reservation_that_expires_while_a_commit_with_it_waits_for_the_counters_is_discounted_once()
    {
        await using var rig = await CreateRigAsync();
        var c = await NewCaseAsync(rig);
        await using (var scope = rig.Db.Scope())
        {
            var reserved = await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().ReserveQuotaAsync(
                new QuotaReservationRequest("BackupRun", c.Holders[0], c.Space, c.User, 14, rig.Clock.Now + TimeSpan.FromHours(1)), CancellationToken.None);
            c.ReservationIds[0] = Assert.IsType<QuotaReservationResult.Reserved>(reserved).ReservationId;
        }
        rig.Clock.Advance(TimeSpan.FromHours(2));

        var (commit, expiry) = await RaceAsync(rig,
            async () =>
            {
                await using var scope = rig.Db.Scope();
                return await CommitAsync(c, scope.ServiceProvider, new Op("Commit", 0, 1, 1), "a.bin", c.ContentOf(1, 14), TreeDriver.Now, c.ReservationIds[0], 14);
            },
            async () =>
            {
                await using var scope = rig.Db.Scope();
                return await scope.ServiceProvider.GetRequiredService<ExpireQuotaReservations>().ExecuteAsync(CancellationToken.None);
            });

        Assert.IsType<CommitVersionResult.Created>(commit);
        Assert.Equal(0, expiry.Failed);
        var s = await TakeSnapshotAsync(c);
        Assert.Equal((14L, 0L), s.Counters["Space"]);
        Assert.Equal((14L, 0L), s.Counters["User"]);
        Assert.Equal(0, s.Reservations.Where(r => r.State == "Active").Sum(r => r.Remaining));
        Assert.Empty(rig.Violations);
    }

    // Escenario: intercalado explicito reserva frente a commit sin reserva por el ultimo hueco
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_reservation_and_a_commit_without_one_compete_for_the_last_gap_and_only_one_gets_it(bool reservationFirst)
    {
        await using var rig = await CreateRigAsync();
        var c = await NewCaseAsync(rig);
        await SetSpaceQuotaAsync(rig, c.Space, 50);
        await using (var scope = rig.Db.Scope())
            Assert.IsType<CommitVersionResult.Created>(await CommitAsync(c, scope.ServiceProvider, new Op("Commit", 0, 4, 0), "base.bin", c.ContentOf(4, 40), TreeDriver.Now, null, 0));

        Task<QuotaReservationResult> Reserve() => Task.Run(async () =>
        {
            await using var scope = rig.Db.Scope();
            return await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().ReserveQuotaAsync(
                new QuotaReservationRequest("BackupRun", c.Holders[0], c.Space, c.User, 10, rig.Clock.Now + TimeSpan.FromDays(1)), CancellationToken.None);
        });
        Task<CommitVersionResult> Commit() => Task.Run(async () =>
        {
            await using var scope = rig.Db.Scope();
            return await CommitAsync(c, scope.ServiceProvider, new Op("Commit", 1, 0, 0), "gap.bin", c.ContentOf(0, 10), TreeDriver.Now.AddMinutes(1), null, 0);
        });

        QuotaReservationResult reservation;
        CommitVersionResult commit;
        if (reservationFirst)
            (reservation, commit) = await RaceAsync(rig, Reserve, Commit);
        else
        {
            (commit, reservation) = await RaceAsync(rig, Commit, Reserve);
        }

        var reserved = reservation is QuotaReservationResult.Reserved;
        var created = commit is CommitVersionResult.Created;
        Assert.True(reserved ^ created, $"exactly one gets the last gap: {reservation} / {commit}");
        Assert.Equal(reservationFirst, reserved);
        Assert.IsType(reserved ? typeof(CommitVersionResult.QuotaExceeded) : typeof(QuotaReservationResult.Insufficient), reserved ? commit : reservation);
        var s = await TakeSnapshotAsync(c);
        Assert.Equal(50L, s.Counters["Space"].Used + s.Counters["Space"].Reserved);
        Assert.Empty(rig.Violations);
    }

    // Escenario: permiso denegado, una reserva ajena nunca se consume
    [Fact]
    public async Task A_commit_naming_the_reservation_of_another_user_follows_the_normal_rule_and_leaves_that_reservation_untouched()
    {
        await using var rig = await CreateRigAsync();
        var c = await NewCaseAsync(rig);
        var pablo = Guid.NewGuid();
        var pabloHolder = Guid.NewGuid();
        await using (var scope = rig.Db.Scope())
        {
            var reserved = await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().ReserveQuotaAsync(
                new QuotaReservationRequest("BackupRun", pabloHolder, c.Space, pablo, 30, rig.Clock.Now + TimeSpan.FromDays(1)), CancellationToken.None);
            var id = Assert.IsType<QuotaReservationResult.Reserved>(reserved).ReservationId;
            var before = await TakeSnapshotAsync(c);

            // lucia's Device (the owner of the case) names pablo's reservation.
            var result = await CommitAsync(c, scope.ServiceProvider, new Op("Commit", 0, 1, 1), "a.bin", c.ContentOf(1, 14), TreeDriver.Now, id, 14);

            Assert.IsType<CommitVersionResult.Created>(result);
            var after = await TakeSnapshotAsync(c);
            var mine = Assert.Single(after.Reservations, r => r.Id == id);
            Assert.Equal(("Active", 30L), (mine.State, mine.Remaining));
            Assert.Equal(before.Counters["Space"].Reserved, after.Counters["Space"].Reserved);
            Assert.Equal(before.Counters["Space"].Used + 14, after.Counters["Space"].Used);
            Assert.Equal(14L, after.Counters["User"].Used);
            Assert.Empty(rig.Violations);
        }
    }
}
