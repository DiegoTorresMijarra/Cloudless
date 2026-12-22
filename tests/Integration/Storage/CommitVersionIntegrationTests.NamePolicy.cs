using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0145: <c>NamePolicy</c>, <c>MakeCurrent</c> and the <c>write</c> check over the existing File (storage.md 12.6).</summary>
public sealed partial class CommitVersionIntegrationTests
{
    private sealed class ShiftedClock : TimeProvider
    {
        public TimeSpan Offset { get; set; }

        public override DateTimeOffset GetUtcNow() => TimeProvider.System.GetUtcNow() + Offset;
    }

    private static async Task<CommitVersionResult> CommitWithAsync(Rig rig, Node parent, string name, string content, DateTimeOffset mtime,
        NamePolicy policy = NamePolicy.AddVersion, bool makeCurrent = false)
    {
        var bytes = Bytes(content);
        await StoreAsync(rig, bytes);
        await using var scope = rig.Db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().CommitVersionAsync(Device(Pc),
            new CommitVersionRequest(parent.Id.Value, name, Sha(bytes), bytes.Length, mtime, Pc, NamePolicy: policy, MakeCurrent: makeCurrent),
            CancellationToken.None);
    }

    private static async Task<CommitVersionResult.Created> CreatedAsync(Rig rig, Node parent, string name, string content, DateTimeOffset mtime,
        NamePolicy policy = NamePolicy.AddVersion, bool makeCurrent = false) =>
        Assert.IsType<CommitVersionResult.Created>(await CommitWithAsync(rig, parent, name, content, mtime, policy, makeCurrent));

    private static async Task<IReadOnlyList<FileVersion>> HistoryAsync(Rig rig, Guid node)
    {
        await using var scope = rig.Db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IFileVersionRepository>().ListAsync(new NodeId(node), CancellationToken.None);
    }

    private static string HashOf(string content) => Sha(Bytes(content));

    private static Task<long> TotalVersionsAsync(Rig rig) => rig.Db.ScalarAsync<long>("SELECT count(*) FROM storage.file_versions");

    // Escenario: nombre con sufijo
    [Theory]
    [InlineData("informe.pdf", "informe (1).pdf", "informe (2).pdf")]
    [InlineData(".bashrc", null, ".bashrc (1)")]
    [InlineData("archivo.tar.gz", null, "archivo.tar (1).gz")]
    public async Task CreateWithSuffix_creates_a_new_File_with_the_first_free_number(string name, string? taken, string expected)
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var original = await CreatedAsync(rig, tree.Root, name, "original", T10);
        if (taken is not null) await CreatedAsync(rig, tree.Root, taken.ToUpperInvariant(), "taken", T10);
        var usage = await SpaceUsageAsync(rig);

        var created = await CreatedAsync(rig, tree.Root, name, "incoming", T10, NamePolicy.CreateWithSuffix);

        Assert.Equal(expected, created.FinalName);
        Assert.NotEqual(original.NodeId, created.NodeId);
        Assert.Equal(1, await FilesNamedAsync(rig, expected));
        Assert.Single(await HistoryAsync(rig, original.NodeId));
        Assert.Equal(usage + "incoming".Length, await SpaceUsageAsync(rig));
    }

    [Fact]
    public async Task CreateWithSuffix_skips_a_folder_and_every_policy_reports_the_final_name()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await tree.AddAsync(tree.Root, "fotos");

        var suffixed = await CreatedAsync(rig, tree.Root, "fotos", "a", T10, NamePolicy.CreateWithSuffix);
        var free = await CreatedAsync(rig, tree.Root, "libre.txt", "b", T10, NamePolicy.CreateWithSuffix);
        var plain = await CreatedAsync(rig, tree.Root, "LIBRE.txt", "c", T10.AddHours(1));

        Assert.Equal(("fotos (1)", "libre.txt", "libre.txt"), (suffixed.FinalName, free.FinalName, plain.FinalName));
        Assert.Equal(free.NodeId, plain.NodeId);
    }

    // Escenario: CreateWithSuffix concurrente
    [Fact]
    public async Task Concurrent_CreateWithSuffix_commits_get_different_names()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await CreatedAsync(rig, tree.Root, "foto.jpg", "original", T10);
        BothLockTheParentFirst(rig, tree.Root);

        var results = await Within(Task.WhenAll(
            Task.Run(() => CommitWithAsync(rig, tree.Root, "foto.jpg", "one", T10, NamePolicy.CreateWithSuffix)),
            Task.Run(() => CommitWithAsync(rig, tree.Root, "foto.jpg", "two", T10, NamePolicy.CreateWithSuffix))));

        var names = results.Select(r => Assert.IsType<CommitVersionResult.Created>(r).FinalName!).Order().ToArray();
        Assert.Equal(["foto (1).jpg", "foto (2).jpg"], names);
    }

    /// <summary>Holds the first two commits after their first lock on the parent, so both decide with the same state.</summary>
    private static void BothLockTheParentFirst(Rig rig, Node parent)
    {
        var arrived = 0;
        var both = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point != StorageLockPoints.OrderedNode || !Is(key, parent)) return;
            var order = Interlocked.Increment(ref arrived);
            if (order > 2) return;
            if (order == 2) both.TrySetResult();
            await Within(both.Task);
        };
    }

    // Escenario: FailIfExists
    [Fact]
    public async Task FailIfExists_answers_NameConflict_with_the_kind_and_writes_nothing()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await CreatedAsync(rig, tree.Root, "a.txt", "one", T10);
        await tree.AddAsync(tree.Root, "fotos");
        var (versions, usage) = (await TotalVersionsAsync(rig), await SpaceUsageAsync(rig));

        var file = await CommitWithAsync(rig, tree.Root, "A.TXT", "two", T10.AddHours(1), NamePolicy.FailIfExists);
        var folder = await CommitWithAsync(rig, tree.Root, "fotos", "two", T10.AddHours(1), NamePolicy.FailIfExists);

        Assert.Equal("File", Assert.IsType<CommitVersionResult.NameConflict>(file).ExistingKind);
        Assert.Equal("Folder", Assert.IsType<CommitVersionResult.NameConflict>(folder).ExistingKind);
        Assert.Equal((versions, usage), (await TotalVersionsAsync(rig), await SpaceUsageAsync(rig)));
    }

    [Fact]
    public async Task Concurrent_FailIfExists_commits_of_a_new_name_leave_one_File_and_one_NameConflict()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        BothLockTheParentFirst(rig, tree.Root);

        var results = await Within(Task.WhenAll(
            Task.Run(() => CommitWithAsync(rig, tree.Root, "foto.jpg", "one", T10, NamePolicy.FailIfExists)),
            Task.Run(() => CommitWithAsync(rig, tree.Root, "foto.jpg", "two", T10, NamePolicy.FailIfExists))));

        Assert.Single(results.OfType<CommitVersionResult.Created>());
        Assert.Equal("File", Assert.Single(results.OfType<CommitVersionResult.NameConflict>()).ExistingKind);
        Assert.Equal(1, await TotalVersionsAsync(rig));
    }

    // Escenario: subir una versión exige escribir sobre el fichero (D5)
    [Theory]
    [InlineData(NamePolicy.AddVersion, "new content", false)]
    [InlineData(NamePolicy.AddVersion, "original", false)]
    [InlineData(NamePolicy.AddVersion, "new content", true)]
    public async Task A_Version_over_a_File_without_write_is_Denied_audited_and_writes_nothing(NamePolicy policy, string content, bool makeCurrent)
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var file = await CreatedAsync(rig, tree.Root, "a.txt", "original", T10);
        rig.Denied.Add(file.NodeId);
        var usage = await SpaceUsageAsync(rig);

        var result = await CommitWithAsync(rig, tree.Root, "a.txt", content, T10.AddHours(1), policy, makeCurrent);

        Assert.IsType<CommitVersionResult.Denied>(result);
        Assert.Single(await HistoryAsync(rig, file.NodeId));
        Assert.Equal(usage, await SpaceUsageAsync(rig));
        Assert.Contains(rig.Audit, r => r.Action == "storage.access.denied" && r.TargetId == file.NodeId);
    }

    [Fact]
    public async Task FailIfExists_and_CreateWithSuffix_do_not_ask_for_write_on_the_existing_File()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var file = await CreatedAsync(rig, tree.Root, "a.txt", "original", T10);
        rig.Denied.Add(file.NodeId);

        var fail = await CommitWithAsync(rig, tree.Root, "a.txt", "new", T10, NamePolicy.FailIfExists);
        var suffix = await CommitWithAsync(rig, tree.Root, "a.txt", "new", T10, NamePolicy.CreateWithSuffix);

        Assert.IsType<CommitVersionResult.NameConflict>(fail);
        Assert.Equal("a (1).txt", Assert.IsType<CommitVersionResult.Created>(suffix).FinalName);
    }

    // Escenario: MakeCurrent deja como actual un contenido más antiguo
    [Fact]
    public async Task MakeCurrent_makes_an_older_file_current_and_retention_purges_the_replaced_one_by_SupersededAt()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var first = await CreatedAsync(rig, tree.Root, "a.txt", "may", new DateTimeOffset(2024, 5, 1, 0, 0, 0, TimeSpan.Zero));
        await SetMaxAgeAsync(rig, first.NodeId, 30);
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        var created = await CreatedAsync(rig, tree.Root, "a.txt", "from 2023", new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero), makeCurrent: true);

        Assert.True(created.IsCurrent);
        var history = await HistoryAsync(rig, first.NodeId);
        var current = history.Single(v => v.IsCurrent);
        Assert.Equal(HashOf("from 2023"), current.BlobHash.Value);
        Assert.InRange(current.SourceMTime, before, DateTimeOffset.UtcNow.AddSeconds(1));
        var old = history.Single(v => !v.IsCurrent);
        Assert.InRange(old.SupersededAt!.Value, before, DateTimeOffset.UtcNow.AddSeconds(1));

        await RetainAsync(rig);
        Assert.Equal(2, (await HistoryAsync(rig, first.NodeId)).Count);
        rig.Clock.Offset = TimeSpan.FromDays(31);
        await RetainAsync(rig);
        Assert.Equal(HashOf("from 2023"), Assert.Single(await HistoryAsync(rig, first.NodeId)).BlobHash.Value);
    }

    private static Task<int> SetMaxAgeAsync(Rig rig, Guid node, int days) => rig.Db.ScalarAsync<int>(
        $"WITH i AS (INSERT INTO storage.node_versioning_overrides (\"NodeId\", \"VersioningEnabled\", \"MaxVersions\", \"MaxAgeDays\", \"SetAt\", \"SetByType\", \"SetById\", \"SetByUserId\") " +
        $"VALUES ('{node}', true, NULL, {days}, now(), 'User', '{LuciaUser}', '{LuciaUser}') RETURNING 1) SELECT count(*)::int FROM i");

    private static async Task RetainAsync(Rig rig)
    {
        await using var scope = rig.Db.Scope();
        var sp = scope.ServiceProvider;
        await ActivatorUtilities.CreateInstance<RunRetention>(sp).ExecuteAsync(CancellationToken.None);
    }

    // Escenario: MakeCurrent con una actual con fecha futura
    [Fact]
    public async Task MakeCurrent_over_a_future_current_Version_uses_its_SourceMTime_plus_one_microsecond()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var future = new DateTimeOffset(DateTimeOffset.UtcNow.Year + 1, 3, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(10);
        var first = await CreatedAsync(rig, tree.Root, "a.txt", "future", future);

        var created = await CreatedAsync(rig, tree.Root, "a.txt", "new", T10, makeCurrent: true);

        Assert.True(created.IsCurrent);
        Assert.Equal(future.AddMicroseconds(1), (await HistoryAsync(rig, first.NodeId)).Single(v => v.IsCurrent).SourceMTime);
    }

    // Escenarios: MakeCurrent con el contenido de una versión no actual, y con el de la actual
    [Fact]
    public async Task MakeCurrent_with_an_old_content_creates_a_Version_and_with_the_current_content_is_Unchanged()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var first = await CreatedAsync(rig, tree.Root, "a.txt", "h1", T09);
        await CreatedAsync(rig, tree.Root, "a.txt", "h2", T10);

        var again = await CreatedAsync(rig, tree.Root, "a.txt", "h1", T09, makeCurrent: true);

        Assert.True(again.IsCurrent);
        var history = await HistoryAsync(rig, first.NodeId);
        Assert.Equal((3, HashOf("h1")), (history.Count, history.Single(v => v.IsCurrent).BlobHash.Value));
        var usage = await SpaceUsageAsync(rig);
        Assert.IsType<CommitVersionResult.Unchanged>(await CommitWithAsync(rig, tree.Root, "a.txt", "h1", T10.AddDays(1), makeCurrent: true));
        Assert.Equal(usage, await SpaceUsageAsync(rig));
    }

    // Escenario: MakeCurrent con el versionado desactivado
    [Fact]
    public async Task MakeCurrent_with_versioning_off_replaces_the_current_Version_and_releases_its_size()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var folder = await tree.AddAsync(tree.Root, "Docs");
        await DisableVersioningAsync(rig, folder);
        var first = await CreatedAsync(rig, folder, "a.txt", "the current one", T10);

        var created = await CreatedAsync(rig, folder, "a.txt", "older", T09, makeCurrent: true);

        Assert.True(created.IsCurrent);
        Assert.Equal(HashOf("older"), Assert.Single(await HistoryAsync(rig, first.NodeId)).BlobHash.Value);
        Assert.Equal("older".Length, await SpaceUsageAsync(rig));
        Assert.Contains(rig.Events, e => e is FileVersionPurged p && p.VersionId == first.VersionId && p.Reason.ToString() == "Replaced");
    }

    // Escenario: la subida sin MakeCurrent no cambia
    [Fact]
    public async Task Without_MakeCurrent_an_older_content_does_not_become_current()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await CreatedAsync(rig, tree.Root, "a.txt", "newer", T10);

        Assert.False((await CreatedAsync(rig, tree.Root, "a.txt", "older", T09)).IsCurrent);
    }

    // Dos MakeCurrent concurrentes: la que bloquea el File en último lugar queda como actual
    [Fact]
    public async Task Of_two_concurrent_MakeCurrent_commits_the_last_to_lock_the_File_is_current()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var first = await CreatedAsync(rig, tree.Root, "a.txt", "original", DateTimeOffset.UtcNow.AddDays(100));
        var firstLocked = Signal();
        var release = Signal();
        var locks = 0;
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point != StorageLockPoints.OrderedNode || !key.Equals(first.NodeId.ToString("D"), StringComparison.OrdinalIgnoreCase)) return;
            if (Interlocked.Increment(ref locks) != 1) return;
            firstLocked.TrySetResult();
            await Within(release.Task);
        };

        var holder = Task.Run(() => CommitWithAsync(rig, tree.Root, "a.txt", "one", T10, makeCurrent: true));
        await Within(firstLocked.Task);
        var waiter = Task.Run(() => CommitWithAsync(rig, tree.Root, "a.txt", "two", T09, makeCurrent: true));
        await WaitUntilLockedAsync(rig);
        release.TrySetResult();
        await Within(Task.WhenAll(holder, waiter));

        var history = await HistoryAsync(rig, first.NodeId);
        Assert.Equal((3, HashOf("two")), (history.Count, history.Single(v => v.IsCurrent).BlobHash.Value));
    }

    private static async Task WaitUntilLockedAsync(Rig rig)
    {
        for (var i = 0; i < 600; i++)
        {
            if (await rig.Db.ScalarAsync<int>("SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") > 0)
                return;
            await Task.Delay(50);
        }
        Assert.Fail("The second commit never waited for the File lock.");
    }
}
