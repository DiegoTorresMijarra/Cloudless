using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0049: <see cref="IStorageQueries"/> over PostgreSQL and <c>NodeClosure</c> (ADR-0017, integration layer).</summary>
public sealed class StorageQueriesTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private static async Task<T> WithQueries<T>(StorageTestDatabase db, Func<IStorageQueries, Task<T>> body)
    {
        await using var scope = db.Scope();
        return await body(scope.ServiceProvider.GetRequiredService<IStorageQueries>());
    }

    [Fact]
    public async Task The_location_of_a_Node_names_its_Space_owner_kind_and_state()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync("Lucía");
        var photos = await tree.AddAsync(tree.Root, "Fotos");
        var phone = await tree.AddAsync(tree.Root, "Móvil", NodeKind.DeviceRoot);
        var file = await tree.AddAsync(photos, "a.jpg", NodeKind.File);

        var photosLocation = await WithQueries(db, q => q.GetNodeLocationAsync(photos.Id.Value, default));
        var phoneLocation = await WithQueries(db, q => q.GetNodeLocationAsync(phone.Id.Value, default));
        var fileLocation = await WithQueries(db, q => q.GetNodeLocationAsync(file.Id.Value, default));

        Assert.Equal(new NodeLocation(tree.Space.Id.Value, tree.Owner.Value, StorageNodeKind.Folder, null, StorageNodeState.Active), photosLocation);
        Assert.Equal(new NodeLocation(tree.Space.Id.Value, tree.Owner.Value, StorageNodeKind.DeviceRoot, phone.DeviceId!.Value.Value, StorageNodeState.Active), phoneLocation);
        Assert.Equal(StorageNodeKind.File, fileLocation!.Kind);
    }

    [Fact]
    public async Task A_trashed_Node_reports_its_state_and_an_unknown_Node_has_no_location()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var folder = await tree.AddAsync(tree.Root, "Viejo");
        await tree.TrashAsync(folder);

        var location = await WithQueries(db, q => q.GetNodeLocationAsync(folder.Id.Value, default));
        var unknown = await WithQueries(db, q => q.GetNodeLocationAsync(Guid.NewGuid(), default));

        Assert.Equal(StorageNodeState.Trashed, location!.State);
        Assert.Null(unknown);
    }

    [Fact]
    public async Task The_location_follows_the_current_owner_of_the_Space()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var folder = await tree.AddAsync(tree.Root, "Docs");
        var newOwner = Guid.NewGuid();
        // Changing the owner is the issue 0053; here only the row matters.
        Assert.Equal(1, await db.ScalarAsync<long>(
            $"WITH u AS (UPDATE storage.spaces SET \"OwnerUserId\" = '{newOwner}' WHERE \"Id\" = '{tree.Space.Id.Value}' RETURNING 1) SELECT count(*) FROM u"));

        var location = await WithQueries(db, q => q.GetNodeLocationAsync(folder.Id.Value, default));

        Assert.Equal(newOwner, location!.OwnerUserId);
    }

    [Fact]
    public async Task The_ancestors_run_from_the_Node_to_the_root()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "Fotos");
        var b = await tree.AddAsync(a, "2026");
        var c = await tree.AddAsync(b, "a.jpg", NodeKind.File);

        var ids = await WithQueries(db, q => q.GetAncestorIdsAsync(c.Id.Value, default));
        var none = await WithQueries(db, q => q.GetAncestorIdsAsync(Guid.NewGuid(), default));

        Assert.Equal([c.Id.Value, b.Id.Value, a.Id.Value, tree.Root.Id.Value], ids);
        Assert.Empty(none);
    }

    [Fact]
    public async Task The_ancestors_of_many_Nodes_equal_the_individual_ones_and_unknown_Nodes_are_absent()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "Fotos");
        var b = await tree.AddAsync(a, "2026");
        var c = await tree.AddAsync(b, "a.jpg", NodeKind.File);
        var other = await tree.AddAsync(tree.Root, "Docs");
        var unknown = Guid.NewGuid();
        var ids = new[] { c.Id.Value, other.Id.Value, tree.Root.Id.Value, unknown, c.Id.Value };

        var many = await WithQueries(db, q => q.GetAncestorIdsManyAsync(ids, default));
        var empty = await WithQueries(db, q => q.GetAncestorIdsManyAsync([], default));

        Assert.Equal(3, many.Count);
        foreach (var id in ids.Where(i => i != unknown))
            Assert.Equal(await WithQueries(db, q => q.GetAncestorIdsAsync(id, default)), many[id]);
        Assert.False(many.ContainsKey(unknown));
        Assert.Empty(empty);
    }

    // Review E3: SET LOCAL outside a transaction block warns on every call; the batch must neither warn nor leave jit off on the pooled connection
    [Fact]
    public async Task The_batched_ancestor_query_neither_warns_nor_leaves_jit_off_on_the_connection()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "Fotos");
        await using var scope = db.Scope();
        var context = scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Infrastructure.Persistence.StorageDbContext>();
        var connection = (Npgsql.NpgsqlConnection)context.Database.GetDbConnection();
        await connection.OpenAsync();
        var notices = new List<string>();
        connection.Notice += (_, e) => notices.Add(e.Notice.MessageText);
        var before = await ScalarAsync(connection, "SHOW jit");

        var many = await scope.ServiceProvider.GetRequiredService<IStorageQueries>().GetAncestorIdsManyAsync([a.Id.Value], default);

        Assert.Equal([a.Id.Value, tree.Root.Id.Value], many[a.Id.Value]);
        Assert.Empty(notices);
        Assert.Equal(before, await ScalarAsync(connection, "SHOW jit"));
    }

    private static async Task<string?> ScalarAsync(Npgsql.NpgsqlConnection connection, string sql)
    {
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        return (string?)await command.ExecuteScalarAsync();
    }

    [Fact]
    public async Task The_locations_of_many_Nodes_equal_the_individual_ones_and_unknown_Nodes_are_absent()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "Fotos");
        var phone = await tree.AddAsync(tree.Root, "Móvil", NodeKind.DeviceRoot);
        await tree.TrashAsync(a);
        var unknown = Guid.NewGuid();
        var ids = new[] { a.Id.Value, phone.Id.Value, unknown };

        var many = await WithQueries(db, q => q.GetNodeLocationsManyAsync(ids, default));

        Assert.Equal(2, many.Count);
        Assert.Equal(await WithQueries(db, q => q.GetNodeLocationAsync(a.Id.Value, default)), many[a.Id.Value]);
        Assert.Equal(await WithQueries(db, q => q.GetNodeLocationAsync(phone.Id.Value, default)), many[phone.Id.Value]);
        Assert.False(many.ContainsKey(unknown));
    }

    [Fact]
    public async Task The_subtree_check_includes_the_root_itself_and_excludes_siblings_and_unknown_roots()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var photos = await tree.AddAsync(tree.Root, "Fotos");
        var year = await tree.AddAsync(photos, "2026");
        var docs = await tree.AddAsync(tree.Root, "Docs");

        Assert.True(await WithQueries(db, q => q.IsInSubtreeAsync(year.Id.Value, [photos.Id.Value], default)));
        Assert.True(await WithQueries(db, q => q.IsInSubtreeAsync(photos.Id.Value, [photos.Id.Value], default)));
        Assert.True(await WithQueries(db, q => q.IsInSubtreeAsync(year.Id.Value, [Guid.NewGuid(), photos.Id.Value], default)));
        Assert.False(await WithQueries(db, q => q.IsInSubtreeAsync(docs.Id.Value, [photos.Id.Value], default)));
        Assert.False(await WithQueries(db, q => q.IsInSubtreeAsync(photos.Id.Value, [year.Id.Value], default)));
        Assert.False(await WithQueries(db, q => q.IsInSubtreeAsync(year.Id.Value, [Guid.NewGuid()], default)));
        Assert.False(await WithQueries(db, q => q.IsInSubtreeAsync(year.Id.Value, [], default)));
    }

    [Fact]
    public async Task The_DeviceRoots_of_a_Device_are_listed_across_Spaces()
    {
        await using var db = await fixture.CreateAsync();
        var first = await new TreeDriver(db).CreateSpaceAsync("Uno");
        var second = await new TreeDriver(db).CreateSpaceAsync("Dos");
        var phoneOne = await first.AddAsync(first.Root, "Móvil", NodeKind.DeviceRoot);
        var other = await first.AddAsync(first.Root, "Tablet", NodeKind.DeviceRoot);

        var device = phoneOne.DeviceId!.Value.Value;
        var ids = await WithQueries(db, q => q.ListDeviceRootIdsAsync(device, default));
        var none = await WithQueries(db, q => q.ListDeviceRootIdsAsync(Guid.NewGuid(), default));

        Assert.Equal([phoneOne.Id.Value], ids);
        Assert.NotEqual(device, other.DeviceId!.Value.Value);
        Assert.Empty(none);
        Assert.NotEqual(first.Space.Id, second.Space.Id);
    }

    // Issue 0079: read-only query Authorization uses for the dynamic scope (Q53).
    [Fact]
    public async Task The_Spaces_owned_by_some_users_are_listed_and_a_Deleting_Space_is_left_out()
    {
        await using var db = await fixture.CreateAsync();
        var first = await new TreeDriver(db).CreateSpaceAsync("Uno");
        var second = await new TreeDriver(db).CreateSpaceAsync("Dos");
        var gone = await new TreeDriver(db).CreateSpaceAsync("Borrado");
        Assert.Equal(1, await db.ScalarAsync<long>(
            $"WITH u AS (UPDATE storage.spaces SET \"State\" = 'Deleting' WHERE \"Id\" = '{gone.Space.Id.Value}' RETURNING 1) SELECT count(*) FROM u"));

        var owned = await WithQueries(db, q => q.ListSpaceIdsOwnedByAsync([first.Owner.Value, gone.Owner.Value], default));
        var none = await WithQueries(db, q => q.ListSpaceIdsOwnedByAsync([], default));
        var stranger = await WithQueries(db, q => q.ListSpaceIdsOwnedByAsync([Guid.NewGuid()], default));

        Assert.Equal([first.Space.Id.Value], owned);
        Assert.Empty(none);
        Assert.Empty(stranger);
        Assert.NotEqual(first.Space.Id, second.Space.Id);
    }

    [Fact]
    public async Task The_Space_summary_names_owner_root_and_state_and_follows_the_owner()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync("Viajes");
        var newOwner = Guid.NewGuid();
        Assert.Equal(1, await db.ScalarAsync<long>(
            $"WITH u AS (UPDATE storage.spaces SET \"OwnerUserId\" = '{newOwner}' WHERE \"Id\" = '{tree.Space.Id.Value}' RETURNING 1) SELECT count(*) FROM u"));

        var summary = await WithQueries(db, q => q.GetSpaceSummaryAsync(tree.Space.Id.Value, default));
        var unknown = await WithQueries(db, q => q.GetSpaceSummaryAsync(Guid.NewGuid(), default));
        var byNewOwner = await WithQueries(db, q => q.ListSpaceIdsOwnedByAsync([newOwner], default));

        Assert.Equal(new StorageSpaceSummary(tree.Space.Id.Value, newOwner, "Viajes", tree.Root.Id.Value, StorageSpaceState.Active), summary);
        Assert.Null(unknown);
        Assert.Equal([tree.Space.Id.Value], byNewOwner);
    }
}
