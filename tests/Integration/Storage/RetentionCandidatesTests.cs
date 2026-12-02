using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0053 (review): <c>IFileVersionRepository.CountRetentionCandidatesAsync</c> on PostgreSQL. It counts in SQL what
/// <see cref="RetentionEvaluator"/> would purge, among the active Files of a subtree that do not sit under an override inside it.
/// </summary>
public sealed class RetentionCandidatesTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private static readonly DateTimeOffset Now = TreeDriver.Now;
    private int _seed;

    private Task<StorageTestDatabase> NewDatabaseAsync() => fixture.CreateAsync();

    /// <summary>Adds Versions to a File, oldest first: <paramref name="supersededDaysAgo"/> has one entry per non-current Version; one more, the current one, is added last.</summary>
    private async Task AddVersionsAsync(StorageTestDatabase db, TreeDriver tree, Node file, params int[] supersededDaysAgo)
    {
        await using var scope = db.Scope();
        var sp = scope.ServiceProvider;
        var seed = Interlocked.Increment(ref _seed);
        await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            for (var i = 0; i <= supersededDaysAgo.Length; i++)
            {
                var hash = new BlobHash((seed * 100 + i).ToString("x").PadLeft(64, '0'));
                await sp.GetRequiredService<IBlobIndex>().ReserveAsync(hash, 10, Now, ct);
                await sp.GetRequiredService<IBlobIndex>().ConfirmAsync(hash, Now, ct);
                var by = new PrincipalRef(PrincipalType.User, tree.Owner.Value, tree.Owner);
                var current = i == supersededDaysAgo.Length;
                var mtime = Now.AddDays(-(supersededDaysAgo.Length - i) - 20);
                await sp.GetRequiredService<IFileVersionRepository>().AddAsync(
                    new FileVersion(FileVersionId.New(), file.Id, hash, 10, mtime, Now, by, null, current, current ? null : Now.AddDays(-supersededDaysAgo[i])), ct);
            }
            return 0;
        }, CancellationToken.None);
    }

    private static async Task SetOverrideAsync(StorageTestDatabase db, TreeDriver tree, Node node, VersioningPolicy policy)
    {
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<INodeVersioningOverrideRepository>().SetAsync(
            new NodeVersioningOverride(node.Id, policy, Now, new PrincipalRef(PrincipalType.User, tree.Owner.Value, tree.Owner)), CancellationToken.None);
    }

    private static async Task<int> CountAsync(StorageTestDatabase db, Node root, VersioningPolicy policy)
    {
        await using var scope = db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IFileVersionRepository>().CountRetentionCandidatesAsync(root.Id, policy, Now, CancellationToken.None);
    }

    /// <summary>The reference: the domain evaluator over the Versions of the given Files.</summary>
    private static async Task<int> ReferenceAsync(StorageTestDatabase db, IEnumerable<Node> files, VersioningPolicy policy)
    {
        await using var scope = db.Scope();
        var versions = scope.ServiceProvider.GetRequiredService<IFileVersionRepository>();
        var total = 0;
        foreach (var file in files)
            total += RetentionEvaluator.Purgeable((await versions.ListAsync(file.Id, CancellationToken.None)).ToList(), policy, Now).Count;
        return total;
    }

    [Fact]
    public async Task The_override_of_the_root_itself_does_not_exclude_its_Files()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var doc = await tree.AddAsync(fotos, "doc.txt", NodeKind.File);
        await AddVersionsAsync(db, tree, doc, 9, 8, 7, 6, 5, 4);
        await SetOverrideAsync(db, tree, fotos, VersioningPolicy.Create(true, 50, null));

        Assert.Equal(3, await CountAsync(db, fotos, VersioningPolicy.Create(true, 3, null)));
    }

    [Fact]
    public async Task An_override_on_a_descendant_excludes_the_Files_below_it()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var propia = await tree.AddAsync(fotos, "Propia");
        var hondo = await tree.AddAsync(propia, "Hondo");
        var shielded = await tree.AddAsync(hondo, "a.txt", NodeKind.File);
        var open = await tree.AddAsync(fotos, "b.txt", NodeKind.File);
        await AddVersionsAsync(db, tree, shielded, 9, 8, 7, 6, 5);
        await AddVersionsAsync(db, tree, open, 9, 8, 7, 6, 5);
        await SetOverrideAsync(db, tree, propia, VersioningPolicy.Create(true, 50, null));

        Assert.Equal(2, await CountAsync(db, fotos, VersioningPolicy.Create(true, 3, null))); // only b.txt: 5 non-current, 3 kept
    }

    [Fact]
    public async Task A_File_in_the_trash_is_not_counted()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var vieja = await tree.AddAsync(fotos, "vieja.txt", NodeKind.File);
        var viva = await tree.AddAsync(fotos, "viva.txt", NodeKind.File);
        await AddVersionsAsync(db, tree, vieja, 9, 8, 7, 6);
        await AddVersionsAsync(db, tree, viva, 9, 8, 7, 6);
        await tree.TrashAsync(vieja);

        Assert.Equal(1, await CountAsync(db, fotos, VersioningPolicy.Create(true, 3, null)));
    }

    [Fact]
    public async Task A_disabled_policy_counts_every_non_current_Version_and_never_the_current_one()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var a = await tree.AddAsync(fotos, "a.txt", NodeKind.File);
        var b = await tree.AddAsync(fotos, "b.txt", NodeKind.File);
        await AddVersionsAsync(db, tree, a, 3, 2);
        await AddVersionsAsync(db, tree, b, 1);

        Assert.Equal(3, await CountAsync(db, fotos, VersioningPolicy.Create(false, null, null)));
    }

    [Fact]
    public async Task MaxAgeDays_counts_the_Versions_superseded_that_many_days_ago_or_earlier()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var a = await tree.AddAsync(fotos, "a.txt", NodeKind.File);
        await AddVersionsAsync(db, tree, a, 40, 30, 29, 2);

        Assert.Equal(2, await CountAsync(db, fotos, VersioningPolicy.Create(true, null, 30))); // the boundary (30 days) is purged
    }

    [Theory]
    [InlineData(true, 2, null)]
    [InlineData(true, null, 10)]
    [InlineData(true, 3, 5)]
    [InlineData(false, null, null)]
    [InlineData(true, null, null)]
    public async Task The_SQL_count_equals_the_domain_evaluator(bool enabled, int? maxVersions, int? maxAgeDays)
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var files = new List<Node>();
        foreach (var (name, ages) in new[] { ("a", new[] { 30, 20, 10, 4, 1 }), ("b", new[] { 12, 3 }), ("c", Array.Empty<int>()), ("d", new[] { 9, 9, 9, 9 }) })
        {
            var file = await tree.AddAsync(fotos, name, NodeKind.File);
            await AddVersionsAsync(db, tree, file, ages);
            files.Add(file);
        }
        var policy = VersioningPolicy.Create(enabled, maxVersions, maxAgeDays);

        Assert.Equal(await ReferenceAsync(db, files, policy), await CountAsync(db, fotos, policy));
    }
}
