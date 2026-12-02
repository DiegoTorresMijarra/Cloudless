using DeviceCloud.Audit.Contracts;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0060 on PostgreSQL (ADR-0017, integration layer): <c>RunRetention</c> with a fixed clock (scenarios 1 to 4), concurrent passes,
/// the lock of the kinds between two instances and the store of <c>MaintenanceRun</c>.
/// </summary>
public sealed class RetentionMaintenanceTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private static readonly DateTimeOffset Now = TreeDriver.Now;
    private int _seed;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Capture : IAuditLog, IStorageEventPublisher
    {
        public List<AuditRecord> Audit { get; } = [];
        public List<IStorageEvent> Events { get; } = [];

        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            lock (Audit)
                Audit.Add(record);
            return Task.CompletedTask;
        }

        public Task PublishAsync(IStorageEvent @event, CancellationToken ct)
        {
            lock (Events)
                Events.Add(@event);
            return Task.CompletedTask;
        }
    }

    private async Task<(StorageTestDatabase Db, Capture Capture)> NewAsync()
    {
        var capture = new Capture();
        var db = await fixture.CreateAsync(services =>
        {
            services.AddSingleton<TimeProvider>(new FixedClock(Now));
            services.AddSingleton<IAuditLog>(capture);
            services.AddSingleton<IStorageEventPublisher>(capture);
        });
        return (db, capture);
    }

    /// <summary>Versions of 10 bytes, oldest first: one non-current per entry (superseded that many days ago) and the current one last. The Space counter is charged.</summary>
    private async Task AddVersionsAsync(StorageTestDatabase db, TreeDriver tree, Node file, params int[] supersededDaysAgo)
    {
        await using var scope = db.Scope();
        var sp = scope.ServiceProvider;
        var seed = Interlocked.Increment(ref _seed);
        await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            for (var i = 0; i <= supersededDaysAgo.Length; i++)
            {
                var hash = new BlobHash((seed * 1000 + i).ToString("x").PadLeft(64, '0'));
                await sp.GetRequiredService<IBlobIndex>().ReserveAsync(hash, 10, Now, ct);
                await sp.GetRequiredService<IBlobIndex>().ConfirmAsync(hash, Now, ct);
                var by = new PrincipalRef(PrincipalType.User, tree.Owner.Value, tree.Owner);
                var current = i == supersededDaysAgo.Length;
                // The current Version is the newest and was uploaded 400 days ago: age alone never purges it.
                var uploaded = Now.AddDays(-400 - (supersededDaysAgo.Length - i));
                await sp.GetRequiredService<IFileVersionRepository>().AddAsync(
                    new FileVersion(FileVersionId.New(), file.Id, hash, 10, uploaded, uploaded, by, null, current, current ? null : Now.AddDays(-supersededDaysAgo[i])), ct);
            }
            var total = 10L * (supersededDaysAgo.Length + 1);
            await sp.GetRequiredService<IUsageCounterStore>().TryAddAsync(UsageScope.ForSpace(tree.Space.Id), total, null, ct);
            await sp.GetRequiredService<IUsageCounterStore>().TryAddAsync(UsageScope.ForUser(tree.Owner), total, null, ct);
            return 0;
        }, CancellationToken.None);
    }

    private static async Task<RetentionResult> RunAsync(StorageTestDatabase db)
    {
        await using var scope = db.Scope();
        return await scope.ServiceProvider.GetRequiredService<RunRetention>().ExecuteAsync(CancellationToken.None);
    }

    private static async Task<int> VersionCountAsync(StorageTestDatabase db, Node file)
    {
        await using var scope = db.Scope();
        return (await scope.ServiceProvider.GetRequiredService<IFileVersionRepository>().ListAsync(file.Id, CancellationToken.None)).Count;
    }

    private static async Task<long> UsedAsync(StorageTestDatabase db, TreeDriver tree)
    {
        await using var scope = db.Scope();
        return (await scope.ServiceProvider.GetRequiredService<IUsageCounterStore>().GetAsync(UsageScope.ForSpace(tree.Space.Id), CancellationToken.None)).UsedBytes;
    }

    private static async Task<long> UserUsedAsync(StorageTestDatabase db, TreeDriver tree)
    {
        await using var scope = db.Scope();
        return (await scope.ServiceProvider.GetRequiredService<IUsageCounterStore>().GetAsync(UsageScope.ForUser(tree.Owner), CancellationToken.None)).UsedBytes;
    }

    // Escenario: retencion por numero de Versiones
    [Fact]
    public async Task By_count_13_non_current_Versions_keep_the_current_and_10_and_the_usage_drops_by_3_Versions()
    {
        var (db, capture) = await NewAsync();
        await using var _ = db;
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var file = await tree.AddAsync(tree.Root, "doc.txt", NodeKind.File);
        await AddVersionsAsync(db, tree, file, Enumerable.Range(1, 13).Select(i => 14 - i).ToArray()); // 13..1 days ago

        var result = await RunAsync(db);

        Assert.Equal(3, result.VersionsPurged);
        Assert.Equal(11, await VersionCountAsync(db, file));
        Assert.Equal(110L, await UsedAsync(db, tree));
        Assert.Equal(110L, await UserUsedAsync(db, tree));
        var purged = capture.Events.OfType<FileVersionPurged>().ToList();
        Assert.Equal(3, purged.Count);
        Assert.All(purged, p => Assert.False(p.WasCurrent));
        Assert.All(purged, p => Assert.Equal(FilePurgeReason.Retention, p.Reason));
        Assert.All(purged, p => Assert.Contains(tree.Root.Id.Value, p.AncestorIds));
        var entry = Assert.Single(capture.Audit, a => a.Action == "storage.retention.applied");
        Assert.Equal(AuditOutcome.Succeeded, entry.Outcome);
    }

    // Escenario: retencion por dias
    [Fact]
    public async Task By_days_a_Version_superseded_91_days_ago_is_purged_and_an_old_current_one_is_kept()
    {
        var (db, _) = await NewAsync();
        await using var _ = db;
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var file = await tree.AddAsync(tree.Root, "doc.txt", NodeKind.File);
        await AddVersionsAsync(db, tree, file, 91, 5);

        var result = await RunAsync(db);

        Assert.Equal(1, result.VersionsPurged);
        Assert.Equal(2, await VersionCountAsync(db, file));
        Assert.Equal(20L, await UsedAsync(db, tree));
    }

    // Escenario: una carpeta con la politica desactivada
    [Fact]
    public async Task A_folder_with_versioning_disabled_keeps_only_the_current_Version_of_its_Files()
    {
        var (db, _) = await NewAsync();
        await using var _ = db;
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var file = await tree.AddAsync(fotos, "a.jpg", NodeKind.File);
        await AddVersionsAsync(db, tree, file, 3, 2, 1);
        await using (var scope = db.Scope())
        {
            await scope.ServiceProvider.GetRequiredService<INodeVersioningOverrideRepository>().SetAsync(
                new NodeVersioningOverride(fotos.Id, VersioningPolicy.Create(false, null, null), Now, PrincipalRef.ForUser(tree.Owner)), CancellationToken.None);
        }

        var result = await RunAsync(db);

        Assert.Equal(3, result.VersionsPurged);
        Assert.Equal(1, await VersionCountAsync(db, file));
        Assert.Equal(10L, await UsedAsync(db, tree));
    }

    // Escenario: un File en la papelera
    [Fact]
    public async Task A_File_in_the_trash_loses_nothing_and_the_usage_does_not_change()
    {
        var (db, capture) = await NewAsync();
        await using var _ = db;
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var file = await tree.AddAsync(tree.Root, "doc.txt", NodeKind.File);
        await AddVersionsAsync(db, tree, file, Enumerable.Range(1, 15).Select(i => 16 - i).ToArray());
        await tree.TrashAsync(file);

        var result = await RunAsync(db);

        Assert.Equal(0, result.VersionsPurged);
        Assert.Equal(16, await VersionCountAsync(db, file));
        Assert.Equal(160L, await UsedAsync(db, tree));
        Assert.DoesNotContain(capture.Audit, a => a.Action == "storage.retention.applied");
    }

    [Fact]
    public async Task Two_passes_at_the_same_time_purge_each_Version_once_and_the_counter_matches_what_is_left()
    {
        var (db, _) = await NewAsync();
        await using var _ = db;
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var files = new List<Node>();
        for (var f = 0; f < 6; f++)
        {
            var file = await tree.AddAsync(tree.Root, $"f{f}.txt", NodeKind.File);
            files.Add(file);
            await AddVersionsAsync(db, tree, file, Enumerable.Range(1, 13).Select(i => 14 - i).ToArray());
        }

        var results = await Task.WhenAll(RunAsync(db), RunAsync(db), RunAsync(db));

        Assert.Equal(6 * 3, results.Sum(r => r.VersionsPurged));
        Assert.All(results, r => Assert.Equal(0, r.FailedBatches));
        foreach (var file in files)
            Assert.Equal(11, await VersionCountAsync(db, file));
        Assert.Equal(6 * 110L, await UsedAsync(db, tree));
        Assert.Equal(0, (await RunAsync(db)).VersionsPurged);
    }

    [Fact]
    public async Task The_lock_of_a_kind_excludes_a_second_holder_until_it_is_released_and_other_kinds_are_free()
    {
        var (db, _) = await NewAsync();
        await using var _ = db;
        await using var scopeA = db.Scope();
        await using var scopeB = db.Scope();
        var a = scopeA.ServiceProvider.GetRequiredService<IMaintenanceLock>();
        var b = scopeB.ServiceProvider.GetRequiredService<IMaintenanceLock>();

        var first = await a.TryAcquireAsync(MaintenanceKind.Retention, default);
        Assert.NotNull(first);
        Assert.Null(await b.TryAcquireAsync(MaintenanceKind.Retention, default));
        await using (var other = await b.TryAcquireAsync(MaintenanceKind.UsageRecompute, default))
            Assert.NotNull(other);
        await first.DisposeAsync();

        await using var again = await b.TryAcquireAsync(MaintenanceKind.Retention, default);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task A_run_is_stored_with_its_stats_and_a_dead_Running_row_is_failed_as_interrupted()
    {
        var (db, _) = await NewAsync();
        await using var _ = db;
        await using var scope = db.Scope();
        var runs = scope.ServiceProvider.GetRequiredService<IMaintenanceRunRepository>();

        var done = await runs.StartAsync(MaintenanceKind.Retention, Now.AddHours(-2), default);
        await runs.CompleteAsync(done.Id, MaintenanceStatus.Succeeded, new Dictionary<string, long> { ["versionsPurged"] = 3, ["bytesFreed"] = 30 }, null, Now.AddHours(-1), default);
        var dead = await runs.StartAsync(MaintenanceKind.Retention, Now.AddMinutes(-5), default);
        var other = await runs.StartAsync(MaintenanceKind.Reconcile, Now.AddMinutes(-5), default);

        Assert.Equal(1, await runs.FailInterruptedAsync(MaintenanceKind.Retention, Now, default));

        var stored = (await runs.GetAsync(done.Id, default))!;
        Assert.Equal((MaintenanceStatus.Succeeded, 3L, 30L), (stored.Status, stored.Stats["versionsPurged"], stored.Stats["bytesFreed"]));
        var failed = (await runs.GetAsync(dead.Id, default))!;
        Assert.Equal((MaintenanceStatus.Failed, "interrupted"), (failed.Status, failed.ErrorCode));
        Assert.Equal(MaintenanceStatus.Running, (await runs.GetAsync(other.Id, default))!.Status);
        var listed = await runs.ListAsync(MaintenanceKind.Retention, 10, default);
        Assert.Equal([dead.Id, done.Id], listed.Select(r => r.Id));
    }

    public static TheoryData<bool, int?, int?> PolicyCombinations()
    {
        var data = new TheoryData<bool, int?, int?>();
        foreach (var e in new[] { true, false })
            foreach (var v in new int?[] { null, 3, 10 })
                foreach (var d in new int?[] { null, 30, 90 })
                    data.Add(e, v, d);
        return data;
    }

    /// <summary>
    /// The SQL hint and <see cref="RetentionEvaluator"/> agree for every combination of the policy of a folder, with a nearer override inside it
    /// (enabled, under the one that may be disabled), a File of each and a File in the trash.
    /// </summary>
    [Theory]
    [MemberData(nameof(PolicyCombinations))]
    public async Task The_SQL_candidates_are_exactly_what_the_evaluator_purges_for_each_policy_with_nested_overrides_and_the_trash(bool enabled, int? maxVersions, int? maxAgeDays)
    {
        var (db, _) = await NewAsync();
        await using var _ = db;
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var outer = await tree.AddAsync(tree.Root, "Outer");
        var inner = await tree.AddAsync(outer, "Inner");
        var inOuter = await tree.AddAsync(outer, "a.txt", NodeKind.File);
        var inInner = await tree.AddAsync(inner, "b.txt", NodeKind.File);
        var trashed = await tree.AddAsync(outer, "c.txt", NodeKind.File);
        var outerPolicy = VersioningPolicy.Create(enabled, maxVersions, maxAgeDays);
        var innerPolicy = VersioningPolicy.Create(true, 4, 45);
        foreach (var file in new[] { inOuter, inInner, trashed })
            await AddVersionsAsync(db, tree, file, 100, 95, 60, 40, 20, 10, 5, 3, 2, 1);
        await using (var scope = db.Scope())
        {
            var overrides = scope.ServiceProvider.GetRequiredService<INodeVersioningOverrideRepository>();
            await overrides.SetAsync(new NodeVersioningOverride(outer.Id, outerPolicy, Now, PrincipalRef.ForUser(tree.Owner)), CancellationToken.None);
            await overrides.SetAsync(new NodeVersioningOverride(inner.Id, innerPolicy, Now, PrincipalRef.ForUser(tree.Owner)), CancellationToken.None);
        }
        await tree.TrashAsync(trashed);

        await using var read = db.Scope();
        var versions = read.ServiceProvider.GetRequiredService<IFileVersionRepository>();
        var hint = (await versions.ListRetentionCandidatesAsync(Now, 10_000, null, CancellationToken.None)).Select(c => c.VersionId.Value).Order().ToList();
        var expected = RetentionEvaluator.Purgeable((await versions.ListAsync(inOuter.Id, CancellationToken.None)).ToList(), outerPolicy, Now)
            .Concat(RetentionEvaluator.Purgeable((await versions.ListAsync(inInner.Id, CancellationToken.None)).ToList(), innerPolicy, Now))
            .Select(v => v.Id.Value).Order().ToList();

        Assert.Equal(expected, hint);
        if (enabled is false)
            Assert.NotEmpty(hint);
    }

    private static async Task<RetentionResult> RunInBatchesOfAsync(StorageTestDatabase db, int batchSize)
    {
        await using var scope = db.Scope();
        var sp = scope.ServiceProvider;
        var run = new RunRetention(sp.GetRequiredService<INodeRepository>(), sp.GetRequiredService<ISpaceRepository>(), sp.GetRequiredService<IFileVersionRepository>(),
            sp.GetRequiredService<INodeVersioningOverrideRepository>(), sp.GetRequiredService<IBlobIndex>(), sp.GetRequiredService<IUsageCounterStore>(),
            sp.GetRequiredService<IUserQuotaRepository>(), sp.GetRequiredService<IStorageUnitOfWork>(), sp.GetRequiredService<IAuditLog>(),
            sp.GetRequiredService<IStorageEventPublisher>(), sp.GetRequiredService<TimeProvider>()) { BatchSize = batchSize };
        return await run.ExecuteAsync(CancellationToken.None);
    }

    [Fact]
    public async Task With_batches_of_two_Versions_every_File_is_still_purged_completely()
    {
        var (db, capture) = await NewAsync();
        await using var _ = db;
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var files = new List<Node>();
        for (var f = 0; f < 5; f++)
        {
            var file = await tree.AddAsync(tree.Root, $"f{f}.txt", NodeKind.File);
            files.Add(file);
            await AddVersionsAsync(db, tree, file, Enumerable.Range(1, 13).Select(i => 14 - i).ToArray());
        }

        var result = await RunInBatchesOfAsync(db, batchSize: 2);

        Assert.Equal((15, 0), (result.VersionsPurged, result.FailedBatches));
        Assert.True(result.Batches >= 2);
        foreach (var file in files)
            Assert.Equal(11, await VersionCountAsync(db, file));
        Assert.Equal(5 * 110L, await UsedAsync(db, tree));
        Assert.Equal(15, capture.Events.OfType<FileVersionPurged>().Count());
        Assert.Equal(0, (await RunInBatchesOfAsync(db, batchSize: 2)).VersionsPurged);
    }
}
