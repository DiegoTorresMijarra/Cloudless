using System.Diagnostics;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Xunit;
using Xunit.Abstractions;
using DomainActions = DeviceCloud.Authorization.Domain.NodeActions;
using StorageUserId = DeviceCloud.Storage.Domain.UserId;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary><c>[Fact]</c> that only runs with <c>DC_RUN_PERFORMANCE=1</c> (xunit 2 has no dynamic skip: the attribute decides in its constructor).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PerformanceFactAttribute : FactAttribute
{
    public PerformanceFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("DC_RUN_PERFORMANCE") != "1")
            Skip = "Performance bench: set DC_RUN_PERFORMANCE=1 to run it (issue 0094).";
    }
}

/// <summary>
/// Issue 0094 / Q56: cost of the resolution on a large tree (100 000 Nodes, depth 128, 10 000 ACEs, 50 groups), with real PostgreSQL and the real Host.
/// Every evaluation runs in a fresh scope (no request cache). SQL commands are counted with an <see cref="ActivityListener"/> on the "Npgsql" source
/// (one activity per command), reset before each sequential evaluation.
/// </summary>
[Trait("Category", "Performance")]
public sealed class AuthorizationPerformanceTests(IdentityDatabaseFixture fixture, ITestOutputHelper output) : IClassFixture<IdentityDatabaseFixture>
{
    private const int TotalNodes = 100_000;
    private const int SpineDepth = 128;
    private const int ChildrenAtDepth120 = 500;
    private const int AceCount = 10_000;
    private const int GroupCount = 50;

    [PerformanceFact]
    public async Task Resolution_meets_the_Q56_targets_on_a_large_tree()
    {
        var database = $"authperf_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = fixture.ConnectionStringFor(database);
        await using var host = await OidcTestHost.StartAsync(connectionString, harness: true, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        try
        {
            var random = new Random(94);
            var userId = Guid.NewGuid();
            var principal = new CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.User, userId, userId, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

            var setup = Stopwatch.StartNew();
            var (spine, children, all) = await LoadAsync(host, connectionString, random, userId);
            setup.Stop();
            output.WriteLine($"SETUP seconds={setup.Elapsed.TotalSeconds:F1} nodes={all.Count} spine={spine.Count} cores={Environment.ProcessorCount}");

            // Only the commands of the evaluation's own async flow count: the Host's background services also query the database.
            long queries = 0;
            List<string>? capture = null;
            using var listener = new ActivityListener
            {
                ShouldListenTo = s => s.Name == "Npgsql",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStopped = a => { if (!Measuring.Value) return; Interlocked.Increment(ref queries); if (capture is { } list) lock (list) list.Add(a.GetTagItem("db.query.text")?.ToString() ?? a.GetTagItem("db.statement")?.ToString() ?? a.DisplayName); },
            };
            ActivitySource.AddActivityListener(listener);

            var read = NodeActionCatalog.NameOf(DomainActions.Read);
            var write = NodeActionCatalog.NameOf(DomainActions.Write);

            // Warm-up (JIT, plans, pool): not measured.
            for (var i = 0; i < 300; i++)
                await AuthorizeOneAsync(host, principal, read, all[random.Next(all.Count)]);

            Measuring.Value = true;
            for (var i = 0; i < 3; i++) // diagnostics: which commands one uncached evaluation sends
            {
                capture = [];
                await AuthorizeOneAsync(host, principal, write, all[random.Next(all.Count)]);
                var seenSql = capture;
                capture = null;
                Console.WriteLine($"DIAG evaluation {i}: " + string.Join(" || ", seenSql.Select(s => s.Length > 90 ? s[..90].ReplaceLineEndings(" ") : s)));
            }

            var singleMs = new List<double>();
            var singleQueries = new List<long>();
            for (var i = 0; i < 10_000; i++)
            {
                var node = i % 2 == 0 ? spine[random.Next(spine.Count - 30, spine.Count)] : all[random.Next(all.Count)];
                var action = i % 3 == 0 ? write : read;
                Interlocked.Exchange(ref queries, 0);
                var seen = capture = [];
                var sw = Stopwatch.StartNew();
                await AuthorizeOneAsync(host, principal, action, node);
                sw.Stop();
                capture = null;
                if (Interlocked.Read(ref queries) > 6) Console.WriteLine("DIAG over-budget: " + string.Join(" || ", seen.Select(x => x.Length > 110 ? x[..110].ReplaceLineEndings(" ") : x)));
                singleMs.Add(sw.Elapsed.TotalMilliseconds);
                singleQueries.Add(Interlocked.Read(ref queries));
            }

            var manyMs = new List<double>();
            var manyQueries = new List<long>();
            for (var i = 0; i < 30; i++)
            {
                var action = i % 2 == 0 ? read : write;
                Interlocked.Exchange(ref queries, 0);
                var sw = Stopwatch.StartNew();
                await using var scope = host.Factory.Services.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<IAuthorizationQueries>().AuthorizeManyAsync(principal, action, children, CancellationToken.None);
                sw.Stop();
                Assert.Equal(children.Count, result.Count);
                manyMs.Add(sw.Elapsed.TotalMilliseconds);
                manyQueries.Add(Interlocked.Read(ref queries));
            }

            // Issue 0262: the same batch for an AI client session, limited by a grant over the root of the tree.
            var client = principal with { SessionKind = SessionKind.OAuthClient, Scope = new TokenScope([spine[0]], [read, write]) };
            var clientMs = new List<double>();
            var clientQueries = new List<long>();
            for (var i = 0; i < 30; i++)
            {
                var action = i % 2 == 0 ? read : write;
                Interlocked.Exchange(ref queries, 0);
                var sw = Stopwatch.StartNew();
                await using var scope = host.Factory.Services.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<IAuthorizationQueries>().AuthorizeManyAsync(client, action, children, CancellationToken.None);
                sw.Stop();
                Assert.Equal(children.Count, result.Count);
                Assert.Contains(result.Values, d => d is AuthorizationDecision.Allowed);
                clientMs.Add(sw.Elapsed.TotalMilliseconds);
                clientQueries.Add(Interlocked.Read(ref queries));
            }

            Measuring.Value = false;
            // The fast batch is only worth something if it decides like the single evaluation (and is not vacuously empty or all-denied).
            await using (var scope = host.Factory.Services.CreateAsyncScope())
            {
                var batch = await scope.ServiceProvider.GetRequiredService<IAuthorizationQueries>().AuthorizeManyAsync(principal, read, children, CancellationToken.None);
                foreach (var id in children.Take(25))
                {
                    await using var single = host.Factory.Services.CreateAsyncScope();
                    var expected = await single.ServiceProvider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(principal, read, id, CancellationToken.None);
                    Assert.Equal(expected, batch[id]);
                }
                Assert.Contains(batch.Values, d => d is AuthorizationDecision.Allowed);
            }

            // Diagnostics: the cost of the Storage reads alone for the same 500 Nodes.
            var storageMs = new List<double>();
            for (var i = 0; i < 20; i++)
            {
                await using var scope = host.Factory.Services.CreateAsyncScope();
                var storage = scope.ServiceProvider.GetRequiredService<IStorageQueries>();
                var sw = Stopwatch.StartNew();
                await storage.GetNodeLocationsManyAsync(children, CancellationToken.None);
                var locations = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                await storage.GetAncestorIdsManyAsync(children, CancellationToken.None);
                storageMs.Add(sw.Elapsed.TotalMilliseconds);
                if (i == 19) Console.WriteLine($"DIAG locations-many={locations:F1} ms; ancestors-many median={storageMs.OrderBy(x => x).ElementAt(10):F1} ms");
            }

            var (s50, s95, s99) = Percentiles(singleMs);
            var (m50, m95, m99) = Percentiles(manyMs);
            var line = $"PERF AuthorizeAsync ms p50={s50:F2} p95={s95:F2} p99={s99:F2} maxQueries={singleQueries.Max()} avg={singleQueries.Average():F2}; " +
                       $"Many(500) ms p50={m50:F2} p95={m95:F2} p99={m99:F2} maxQueries={manyQueries.Max()}; setup={setup.Elapsed.TotalSeconds:F1}s";
            var (c50, c95, c99) = Percentiles(clientMs);
            line += $"; Many(500, OAuth client) ms p50={c50:F2} p95={c95:F2} p99={c99:F2} maxQueries={clientQueries.Max()}";
            output.WriteLine(line);
            Console.WriteLine(line);

            Assert.True(singleQueries.Max() > 0, "The Npgsql listener counted nothing: the measurement is not reliable.");
            Assert.True(s95 <= 10, $"AuthorizeAsync p95 {s95:F2} ms > 10 ms. {line}");
            Assert.True(m95 <= 100, $"AuthorizeManyAsync(500) p95 {m95:F2} ms > 100 ms. {line}");
            Assert.True(singleQueries.Max() <= 6, $"AuthorizeAsync used {singleQueries.Max()} queries (> 6). {line}");
            Assert.True(manyQueries.Max() <= 6, $"AuthorizeManyAsync used {manyQueries.Max()} queries (> 6). {line}");
            Assert.True(c95 <= 100, $"AuthorizeManyAsync(500) of an OAuth client p95 {c95:F2} ms > 100 ms. {line}");
            Assert.True(clientQueries.Max() <= 6, $"AuthorizeManyAsync of an OAuth client used {clientQueries.Max()} queries (> 6). {line}");
        }
        finally
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
        }
    }

    private static async Task AuthorizeOneAsync(OidcTestHost host, CurrentPrincipal principal, string action, Guid node)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(principal, action, node, CancellationToken.None);
    }

    private static (double P50, double P95, double P99) Percentiles(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        double At(double p) => sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
        return (At(0.50), At(0.95), At(0.99));
    }

    private static readonly AsyncLocal<bool> Measuring = new();

    /// <summary>Creates the Space and bulk-loads the tree, the closure, the groups and the ACEs. Also used by the bench of issue 0176, which may ask for a smaller volume while it is developed. Returns the spine (depth 1..128), the 500 children at depth 120 and every Node.</summary>
    internal static async Task<(List<Guid> Spine, List<Guid> Children, List<Guid> All)> LoadAsync(OidcTestHost host, string connectionString, Random random, Guid userId,
        int totalNodes = TotalNodes, int aceCount = AceCount)
    {
        Guid spaceId, rootId;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Perf"), SpaceKind.Shared, new StorageUserId(Guid.NewGuid()), null, null, 30, DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().AddAsync(space, root, CancellationToken.None);
            spaceId = space.Id.Value;
            rootId = root.Id.Value;
        }

        // Tree in memory: anc[i] = ids from the node itself (depth 0) up to the root.
        var ids = new List<Guid> { rootId };
        var parents = new List<int> { -1 };
        var depths = new List<int> { 0 };
        var anc = new List<Guid[]> { new[] { rootId } };
        int Add(int parent)
        {
            var id = Guid.NewGuid();
            var chain = new Guid[anc[parent].Length + 1];
            chain[0] = id;
            Array.Copy(anc[parent], 0, chain, 1, anc[parent].Length);
            ids.Add(id); parents.Add(parent); depths.Add(depths[parent] + 1); anc.Add(chain);
            return ids.Count - 1;
        }

        var spineIdx = new List<int>();
        var p = 0;
        for (var d = 1; d <= SpineDepth; d++) { p = Add(p); spineIdx.Add(p); }
        var childIdx = new List<int>();
        for (var i = 0; i < ChildrenAtDepth120; i++) childIdx.Add(Add(spineIdx[118])); // spine[118] has depth 119
        while (ids.Count < totalNodes)
        {
            int parent;
            if (random.Next(10) == 0) parent = spineIdx[random.Next(100, SpineDepth - 1)]; // deep, up to depth 127
            else
            {
                parent = random.Next(ids.Count);
                if (depths[parent] >= SpineDepth) parent = 0;
            }

            Add(parent);
        }

        var now = DateTimeOffset.UtcNow;
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { CommandTimeout = 900 }.ConnectionString);
        await connection.OpenAsync();
        await using (var replica = new NpgsqlCommand("SET session_replication_role = replica", connection)) // the load is trusted: no FK trigger per row
            await replica.ExecuteNonQueryAsync();
        var phase = Stopwatch.StartNew();
        void Mark(string what) => Console.WriteLine($"SETUP done {what} at {phase.Elapsed.TotalSeconds:F1}s");

        await using (var import = await connection.BeginBinaryImportAsync(
            "COPY storage.nodes (\"Id\",\"SpaceId\",\"ParentId\",\"Kind\",\"Name\",\"NormalizedName\",\"State\",\"CreatedAt\",\"UpdatedAt\") FROM STDIN (FORMAT BINARY)"))
        {
            for (var i = 1; i < ids.Count; i++)
            {
                await import.StartRowAsync();
                await import.WriteAsync(ids[i], NpgsqlDbType.Uuid);
                await import.WriteAsync(spaceId, NpgsqlDbType.Uuid);
                await import.WriteAsync(ids[parents[i]], NpgsqlDbType.Uuid);
                await import.WriteAsync("Folder", NpgsqlDbType.Varchar);
                var name = ids[i].ToString("N");
                await import.WriteAsync(name, NpgsqlDbType.Varchar);
                await import.WriteAsync(name, NpgsqlDbType.Varchar);
                await import.WriteAsync("Active", NpgsqlDbType.Varchar);
                await import.WriteAsync(now, NpgsqlDbType.TimestampTz);
                await import.WriteAsync(now, NpgsqlDbType.TimestampTz);
            }

            await import.CompleteAsync();
        }

        Mark("nodes");
        await using (var import = await connection.BeginBinaryImportAsync("COPY storage.node_closure (\"AncestorId\",\"DescendantId\",\"Depth\") FROM STDIN (FORMAT BINARY)"))
        {
            for (var i = 1; i < ids.Count; i++)
                for (var d = 0; d < anc[i].Length; d++)
                {
                    await import.StartRowAsync();
                    await import.WriteAsync(anc[i][d], NpgsqlDbType.Uuid);
                    await import.WriteAsync(ids[i], NpgsqlDbType.Uuid);
                    await import.WriteAsync(d, NpgsqlDbType.Integer);
                }

            await import.CompleteAsync();
        }

        Mark("closure");
        // Groups (the user is in 25), ACLs and ACEs.
        var groups = Enumerable.Range(0, GroupCount).Select(_ => Guid.NewGuid()).ToArray();
        var admin = Guid.NewGuid();
        await using (var import = await connection.BeginBinaryImportAsync(
            "COPY \"authorization\".user_groups (\"Id\",\"Name\",\"NormalizedName\",\"ManagedByAdminUserId\",\"CreatedAt\",\"CreatedByUserId\") FROM STDIN (FORMAT BINARY)"))
        {
            for (var g = 0; g < groups.Length; g++)
            {
                await import.StartRowAsync();
                await import.WriteAsync(groups[g], NpgsqlDbType.Uuid);
                await import.WriteAsync($"G{g}", NpgsqlDbType.Varchar);
                await import.WriteAsync($"g{g}", NpgsqlDbType.Varchar);
                await import.WriteAsync(admin, NpgsqlDbType.Uuid);
                await import.WriteAsync(now, NpgsqlDbType.TimestampTz);
                await import.WriteAsync(admin, NpgsqlDbType.Uuid);
            }

            await import.CompleteAsync();
        }

        await using (var import = await connection.BeginBinaryImportAsync(
            "COPY \"authorization\".group_members (\"GroupId\",\"UserId\",\"AddedAt\",\"AddedByUserId\") FROM STDIN (FORMAT BINARY)"))
        {
            for (var g = 0; g < groups.Length; g++)
            {
                var members = new List<Guid> { Guid.NewGuid(), Guid.NewGuid() };
                if (g < 25) members.Add(userId);
                foreach (var m in members)
                {
                    await import.StartRowAsync();
                    await import.WriteAsync(groups[g], NpgsqlDbType.Uuid);
                    await import.WriteAsync(m, NpgsqlDbType.Uuid);
                    await import.WriteAsync(now, NpgsqlDbType.TimestampTz);
                    await import.WriteAsync(admin, NpgsqlDbType.Uuid);
                }
            }

            await import.CompleteAsync();
        }

        var aceRows = new List<(int Node, bool Group, Guid Principal, int Allow, int Deny)>();
        var seen = new HashSet<(int, Guid)>();
        var others = Enumerable.Range(0, 200).Select(_ => Guid.NewGuid()).ToArray();
        while (aceRows.Count < aceCount)
        {
            var node = random.Next(10) < 4 ? spineIdx[random.Next(SpineDepth)] : random.Next(1, ids.Count);
            var kind = random.Next(10);
            var isGroup = kind < 5;
            var principal = isGroup ? groups[random.Next(GroupCount)] : kind < 6 ? userId : others[random.Next(others.Length)];
            if (!seen.Add((node, principal))) continue;
            var allow = random.Next(1, 1024);
            var deny = random.Next(4) == 0 ? random.Next(1024) & ~allow : 0;
            aceRows.Add((node, isGroup, principal, allow, deny));
        }

        await using (var import = await connection.BeginBinaryImportAsync(
            "COPY \"authorization\".node_acls (\"NodeId\",\"SpaceId\",\"InheritanceCut\",\"Version\",\"UpdatedAt\",\"UpdatedByUserId\") FROM STDIN (FORMAT BINARY)"))
        {
            foreach (var node in aceRows.Select(a => a.Node).Distinct())
            {
                await import.StartRowAsync();
                await import.WriteAsync(ids[node], NpgsqlDbType.Uuid);
                await import.WriteAsync(spaceId, NpgsqlDbType.Uuid);
                await import.WriteAsync(false, NpgsqlDbType.Boolean);
                await import.WriteAsync(1L, NpgsqlDbType.Bigint);
                await import.WriteAsync(now, NpgsqlDbType.TimestampTz);
                await import.WriteAsync(admin, NpgsqlDbType.Uuid);
            }

            await import.CompleteAsync();
        }

        await using (var import = await connection.BeginBinaryImportAsync(
            "COPY \"authorization\".aces (\"Id\",\"NodeId\",\"PrincipalType\",\"UserId\",\"GroupId\",\"Allow\",\"Deny\",\"CreatedAt\",\"CreatedByUserId\",\"UpdatedAt\",\"UpdatedByUserId\") FROM STDIN (FORMAT BINARY)"))
        {
            foreach (var a in aceRows)
            {
                await import.StartRowAsync();
                await import.WriteAsync(Guid.NewGuid(), NpgsqlDbType.Uuid);
                await import.WriteAsync(ids[a.Node], NpgsqlDbType.Uuid);
                await import.WriteAsync(a.Group ? "Group" : "User", NpgsqlDbType.Varchar);
                if (a.Group) { await import.WriteNullAsync(); await import.WriteAsync(a.Principal, NpgsqlDbType.Uuid); }
                else { await import.WriteAsync(a.Principal, NpgsqlDbType.Uuid); await import.WriteNullAsync(); }
                await import.WriteAsync(a.Allow, NpgsqlDbType.Integer);
                await import.WriteAsync(a.Deny, NpgsqlDbType.Integer);
                await import.WriteAsync(now, NpgsqlDbType.TimestampTz);
                await import.WriteAsync(admin, NpgsqlDbType.Uuid);
                await import.WriteAsync(now, NpgsqlDbType.TimestampTz);
                await import.WriteAsync(admin, NpgsqlDbType.Uuid);
            }

            await import.CompleteAsync();
        }

        Mark("aces");
        await using (var analyze =new NpgsqlCommand("ANALYZE", connection))
            await analyze.ExecuteNonQueryAsync();

        return (spineIdx.Select(i => ids[i]).ToList(), childIdx.Select(i => ids[i]).ToList(), ids.ToList());
    }
}
