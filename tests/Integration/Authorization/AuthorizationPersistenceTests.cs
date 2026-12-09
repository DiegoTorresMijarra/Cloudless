using DeviceCloud.Authorization.Application.Ports;
using AuthorizationBusyException = DeviceCloud.Authorization.Contracts.AuthorizationBusyException;
using DeviceCloud.Authorization.Domain;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>Issue 0076: groups, ACL and admin assignments in the <c>authorization</c> schema.</summary>
public sealed class AuthorizationPersistenceTests(AuthorizationDatabaseFixture fixture) : IClassFixture<AuthorizationDatabaseFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Space = Guid.NewGuid();
    private const string S = "\"authorization\"";

    private static async Task<T> InUowAsync<T>(AuthorizationTestDatabase db, Func<IServiceProvider, CancellationToken, Task<T>> work)
    {
        await using var scope = db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IAuthorizationUnitOfWork>()
            .ExecuteAsync(ct => work(scope.ServiceProvider, ct), CancellationToken.None);
    }

    private static Task<int> SaveAclAsync(AuthorizationTestDatabase db, Guid node, Action<NodeAcl> edit) =>
        InUowAsync(db, async (sp, ct) =>
        {
            var repo = sp.GetRequiredService<INodeAclRepository>();
            var acl = await repo.LockForUpdateAsync(node, Space, ct);
            edit(acl);
            acl.Stamp(Actor, Now);
            await repo.SaveAsync(acl, ct);
            return 0;
        });

    private static Ace UserAce(Guid user, NodeActions allow, NodeActions deny = NodeActions.None) => Ace.Create(AcePrincipal.User(user), allow, deny);
    private static Ace GroupAce(Guid group, NodeActions allow, NodeActions deny = NodeActions.None) => Ace.Create(AcePrincipal.Group(group), allow, deny);

    private static async Task<UserGroup> AddGroupAsync(AuthorizationTestDatabase db, string name, Guid? managedBy = null)
    {
        var group = UserGroup.Create(Guid.NewGuid(), name, managedBy, Actor, Now);
        await InUowAsync(db, async (sp, ct) => { await sp.GetRequiredService<IGroupRepository>().AddAsync(group, ct); return 0; });
        return group;
    }

    // Escenario: guardar y leer la ACL de una ruta
    [Fact]
    public async Task A_saved_acl_comes_back_in_the_slice_of_its_path_in_path_order()
    {
        await using var db = await fixture.CreateAsync();
        var (root, folder, file, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var user = Guid.NewGuid();
        var group = (await AddGroupAsync(db, "Family")).Id;
        await SaveAclAsync(db, folder, a => { a.PutAce(UserAce(user, NodeActions.Read | NodeActions.Write), 256); a.PutAce(GroupAce(group, NodeActions.Read, NodeActions.Delete), 256); });
        await SaveAclAsync(db, file, a => a.SetInheritanceCut(AclNodeKind.Folder, false));
        await SaveAclAsync(db, other, a => a.PutAce(UserAce(Guid.NewGuid(), NodeActions.Read), 256));

        await using var scope = db.Scope();
        var slice = await scope.ServiceProvider.GetRequiredService<INodeAclRepository>()
            .GetSliceAsync([root, folder, file], user, [group], CancellationToken.None);

        Assert.Equal([folder, file], slice.Nodes.Select(n => n.NodeId));
        Assert.Equal(2, slice.Nodes[0].Aces.Count);
        Assert.Contains(slice.Nodes[0].Aces, a => a.Principal == AcePrincipal.Group(group) && a.Allow == NodeActions.Read && a.Deny == NodeActions.Delete);
        Assert.True(slice.Nodes[1].InheritanceCut);
        Assert.Empty(slice.Nodes[1].Aces);
    }

    // Escenario: una ACL vacía y sin marca no deja fila
    [Fact]
    public async Task An_acl_left_empty_and_unmarked_has_no_row()
    {
        await using var db = await fixture.CreateAsync();
        var node = Guid.NewGuid();
        var user = Guid.NewGuid();
        await SaveAclAsync(db, node, a => a.PutAce(UserAce(user, NodeActions.Read), 256));
        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.node_acls"));

        await SaveAclAsync(db, node, a => a.RemoveAce(AcePrincipal.User(user)));

        Assert.Equal(0, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.node_acls"));
        Assert.Equal(0, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.aces"));
    }

    [Fact]
    public async Task The_version_of_a_saved_acl_grows_on_every_save()
    {
        await using var db = await fixture.CreateAsync();
        var node = Guid.NewGuid();
        await SaveAclAsync(db, node, a => a.PutAce(UserAce(Guid.NewGuid(), NodeActions.Read), 256));
        var first = await db.ScalarAsync<long>($"SELECT \"Version\" FROM {S}.node_acls");
        await SaveAclAsync(db, node, a => a.PutAce(UserAce(Guid.NewGuid(), NodeActions.Read), 256));
        var second = await db.ScalarAsync<long>($"SELECT \"Version\" FROM {S}.node_acls");

        Assert.True(second > first, $"{second} should be above {first}");
    }

    // Escenario: ruta de profundidad máxima en una consulta
    [Fact]
    public async Task A_path_of_128_nodes_is_read_in_one_slice()
    {
        await using var db = await fixture.CreateAsync();
        var path = Enumerable.Range(0, 128).Select(_ => Guid.NewGuid()).ToList();
        var user = Guid.NewGuid();
        await SaveAclAsync(db, path[0], a => a.PutAce(UserAce(user, NodeActions.Read), 256));
        await SaveAclAsync(db, path[127], a => a.PutAce(UserAce(user, NodeActions.Write), 256));

        await using var scope = db.Scope();
        var slice = await scope.ServiceProvider.GetRequiredService<INodeAclRepository>().GetSliceAsync(path, user, [], CancellationToken.None);

        Assert.Equal([path[0], path[127]], slice.Nodes.Select(n => n.NodeId));
    }

    // Escenario: borrar un grupo borra sus ACE y sus miembros
    [Fact]
    public async Task Deleting_a_group_removes_its_members_and_returns_the_aces_it_took_with_it()
    {
        await using var db = await fixture.CreateAsync();
        var group = await AddGroupAsync(db, "Friends");
        var other = await AddGroupAsync(db, "Others");
        await InUowAsync(db, async (sp, ct) =>
        {
            var groups = sp.GetRequiredService<IGroupRepository>();
            await groups.AddMemberAsync(group.Id, Guid.NewGuid(), Actor, Now, ct);
            await groups.AddMemberAsync(group.Id, Guid.NewGuid(), Actor, Now, ct);
            return 0;
        });
        foreach (var node in new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() })
            await SaveAclAsync(db, node, a => { a.PutAce(GroupAce(group.Id, NodeActions.Read), 256); a.PutAce(GroupAce(other.Id, NodeActions.Read), 256); });

        var deleted = await InUowAsync(db, (sp, ct) => sp.GetRequiredService<IGroupRepository>().DeleteAsync(group.Id, ct));

        Assert.Equal(3, deleted);
        Assert.Equal(0, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.group_members"));
        Assert.Equal(0, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.aces WHERE \"GroupId\" = '{group.Id}'"));
        Assert.Equal(3, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.aces WHERE \"GroupId\" = '{other.Id}'"));
    }

    [Fact]
    public async Task Deleting_a_node_acl_removes_its_aces()
    {
        await using var db = await fixture.CreateAsync();
        var node = Guid.NewGuid();
        await SaveAclAsync(db, node, a => a.PutAce(UserAce(Guid.NewGuid(), NodeActions.Read), 256));

        var removed = await InUowAsync(db, (sp, ct) => sp.GetRequiredService<INodeAclRepository>().DeleteByNodesAsync([node], ct));

        Assert.Equal(1, removed);
        Assert.Equal(0, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.aces"));
    }

    [Fact]
    public async Task Deleting_a_space_removes_the_acls_of_its_nodes_only()
    {
        await using var db = await fixture.CreateAsync();
        await SaveAclAsync(db, Guid.NewGuid(), a => a.PutAce(UserAce(Guid.NewGuid(), NodeActions.Read), 256));
        await SaveAclAsync(db, Guid.NewGuid(), a => a.PutAce(UserAce(Guid.NewGuid(), NodeActions.Read), 256));
        await db.ExecAsync($"UPDATE {S}.node_acls SET \"SpaceId\" = '{Guid.NewGuid()}' WHERE \"NodeId\" = (SELECT \"NodeId\" FROM {S}.node_acls ORDER BY \"NodeId\" LIMIT 1)");

        var removed = await InUowAsync(db, (sp, ct) => sp.GetRequiredService<INodeAclRepository>().DeleteBySpaceAsync(Space, ct));

        Assert.Equal(1, removed);
        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.node_acls"));
    }

    // Escenario: una ACE por principal y Nodo
    [Fact]
    public async Task A_second_ace_for_the_same_user_on_a_node_violates_the_unique_index()
    {
        await using var db = await fixture.CreateAsync();
        var (node, user) = (Guid.NewGuid(), Guid.NewGuid());
        await SaveAclAsync(db, node, a => a.PutAce(UserAce(user, NodeActions.Read), 256));

        var error = await Assert.ThrowsAsync<PostgresException>(() => db.ExecAsync(AceInsert(node, "'User'", $"'{user}'", "NULL", 1, 0)));

        Assert.Equal("ux_aces_node_user", error.ConstraintName);
    }

    [Fact]
    public async Task A_second_ace_for_the_same_group_on_a_node_violates_the_unique_index()
    {
        await using var db = await fixture.CreateAsync();
        var (node, group) = (Guid.NewGuid(), (await AddGroupAsync(db, "G")).Id);
        await SaveAclAsync(db, node, a => a.PutAce(GroupAce(group, NodeActions.Read), 256));

        var error = await Assert.ThrowsAsync<PostgresException>(() => db.ExecAsync(AceInsert(node, "'Group'", "NULL", $"'{group}'", 1, 0)));

        Assert.Equal("ux_aces_node_group", error.ConstraintName);
    }

    private static string AceInsert(Guid node, string type, string user, string group, int allow, int deny) =>
        $"INSERT INTO {S}.aces (\"Id\", \"NodeId\", \"PrincipalType\", \"UserId\", \"GroupId\", \"Allow\", \"Deny\", \"CreatedAt\", \"CreatedByUserId\", \"UpdatedAt\", \"UpdatedByUserId\") " +
        $"VALUES ('{Guid.NewGuid()}', '{node}', {type}, {user}, {group}, {allow}, {deny}, now(), '{Actor}', now(), '{Actor}')";

    // Escenario: las ACE inválidas no entran ni por SQL
    [Theory]
    [InlineData("'User'", "NULL", "NULL", 1, 0)]
    [InlineData("'User'", "'{u}'", "'{u}'", 1, 0)]
    [InlineData("'Group'", "'{u}'", "NULL", 1, 0)]
    public async Task The_principal_check_rejects_an_ace_without_exactly_one_matching_principal(string type, string user, string group, int allow, int deny)
    {
        await using var db = await fixture.CreateAsync();
        var node = Guid.NewGuid();
        await SaveAclAsync(db, node, a => a.SetInheritanceCut(AclNodeKind.Folder, false));
        var u = Guid.NewGuid().ToString();

        var error = await Assert.ThrowsAsync<PostgresException>(() => db.ExecAsync(AceInsert(node, type, user.Replace("{u}", u), group.Replace("{u}", u), allow, deny)));

        Assert.Equal("ck_aces_principal", error.ConstraintName);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(1024, 0)]
    [InlineData(-1, 0)]
    public async Task The_masks_check_rejects_empty_overlapping_or_out_of_catalog_masks(int allow, int deny)
    {
        await using var db = await fixture.CreateAsync();
        var node = Guid.NewGuid();
        await SaveAclAsync(db, node, a => a.SetInheritanceCut(AclNodeKind.Folder, false));

        var error = await Assert.ThrowsAsync<PostgresException>(() => db.ExecAsync(AceInsert(node, "'User'", $"'{Guid.NewGuid()}'", "NULL", allow, deny)));

        Assert.Equal("ck_aces_masks", error.ConstraintName);
    }

    // Escenario: la unidad de trabajo repite ante 40001
    [Fact]
    public async Task A_serialization_failure_repeats_the_whole_unit_of_work()
    {
        await using var db = await fixture.CreateAsync();
        var attempts = 0;

        var result = await InUowAsync(db, (_, _) =>
        {
            if (++attempts == 1)
                throw new PostgresException("forced", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);
            return Task.FromResult(42);
        });

        Assert.Equal(2, attempts);
        Assert.Equal(42, result);
    }

    [Fact]
    public async Task When_the_attempts_run_out_the_unit_of_work_raises_authorization_busy()
    {
        await using var db = await fixture.CreateAsync();
        var attempts = 0;

        await Assert.ThrowsAsync<AuthorizationBusyException>(() => InUowAsync<int>(db, (_, _) =>
        {
            attempts++;
            throw new PostgresException("forced", "ERROR", "ERROR", PostgresErrorCodes.DeadlockDetected);
        }));

        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task Other_errors_are_not_retried()
    {
        await using var db = await fixture.CreateAsync();
        var attempts = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => InUowAsync<int>(db, (_, _) =>
        {
            attempts++;
            throw new InvalidOperationException("boom");
        }));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task A_nested_unit_of_work_runs_inside_the_outer_transaction_without_retrying_on_its_own()
    {
        await using var db = await fixture.CreateAsync();
        var inner = 0;

        await InUowAsync(db, async (sp, ct) =>
        {
            var uow = sp.GetRequiredService<IAuthorizationUnitOfWork>();
            return await uow.ExecuteAsync(_ => Task.FromResult(++inner), ct);
        });

        Assert.Equal(1, inner);
    }

    // Escenario: lectura consistente
    [Fact]
    public async Task A_read_snapshot_does_not_see_what_commits_after_it_started_and_is_read_only()
    {
        await using var db = await fixture.CreateAsync();
        var (node, user) = (Guid.NewGuid(), Guid.NewGuid());
        await SaveAclAsync(db, node, a => a.PutAce(UserAce(user, NodeActions.Read), 256));

        await using var scope = db.Scope();
        var repo = scope.ServiceProvider.GetRequiredService<INodeAclRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IAuthorizationUnitOfWork>();
        var (before, after) = await uow.ReadSnapshotAsync(async ct =>
        {
            var first = await repo.GetSliceAsync([node], user, [], ct);
            await SaveAclAsync(db, node, a => a.RemoveAce(AcePrincipal.User(user)));
            var second = await repo.GetSliceAsync([node], user, [], ct);
            return (first.Nodes.Count, second.Nodes.Count);
        }, CancellationToken.None);

        Assert.Equal((1, 1), (before, after));
        Assert.Empty((await repo.GetSliceAsync([node], user, [], CancellationToken.None)).Nodes);

        await Assert.ThrowsAnyAsync<Exception>(() => uow.ReadSnapshotAsync(async ct =>
        {
            await repo.LockForUpdateAsync(node, Space, ct);
            return 0;
        }, CancellationToken.None));
    }

    // Escenario: «compartido conmigo» paginado
    [Fact]
    public async Task Shared_with_me_lists_nodes_where_read_is_allowed_to_the_user_or_their_groups_in_pages()
    {
        await using var db = await fixture.CreateAsync();
        var user = Guid.NewGuid();
        var group = (await AddGroupAsync(db, "Readers")).Id;
        var shared = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList();
        await SaveAclAsync(db, shared[0], a => a.PutAce(UserAce(user, NodeActions.Read), 256));
        await SaveAclAsync(db, shared[1], a => { a.PutAce(UserAce(user, NodeActions.Read), 256); a.PutAce(GroupAce(group, NodeActions.Read), 256); }); // no duplicates
        foreach (var n in shared.Skip(2)) await SaveAclAsync(db, n, a => a.PutAce(GroupAce(group, NodeActions.Read | NodeActions.Write), 256));
        await SaveAclAsync(db, Guid.NewGuid(), a => a.PutAce(UserAce(user, NodeActions.Write), 256));                    // no read
        await SaveAclAsync(db, Guid.NewGuid(), a => a.PutAce(UserAce(user, NodeActions.Delete, NodeActions.Read), 256)); // read denied
        await SaveAclAsync(db, Guid.NewGuid(), a => a.PutAce(UserAce(Guid.NewGuid(), NodeActions.Read), 256));          // someone else

        await using var scope = db.Scope();
        var repo = scope.ServiceProvider.GetRequiredService<INodeAclRepository>();
        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await repo.ListSharedWithAsync(user, [group], new PageRequest(cursor, 2), CancellationToken.None);
            seen.AddRange(page.Items.Select(i => i.NodeId));
            cursor = page.NextCursor;
            pages++;
        } while (cursor is not null && pages < 10);

        Assert.Equal(3, pages);
        Assert.Equal(shared.Order().ToList(), seen);
    }

    [Fact]
    public async Task List_node_ids_streams_every_node_with_an_acl()
    {
        await using var db = await fixture.CreateAsync();
        var nodes = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var n in nodes) await SaveAclAsync(db, n, a => a.PutAce(UserAce(Guid.NewGuid(), NodeActions.Read), 256));

        await using var scope = db.Scope();
        var seen = new List<Guid>();
        await foreach (var id in scope.ServiceProvider.GetRequiredService<INodeAclRepository>().ListNodeIdsAsync(CancellationToken.None)) seen.Add(id);

        Assert.Equal(nodes.Order().ToList(), seen.Order().ToList());
    }

    // Orden de bloqueo 7.10
    [Fact]
    public async Task Locking_an_acl_makes_the_next_writer_wait_until_the_first_commits()
    {
        await using var db = await fixture.CreateAsync();
        var node = Guid.NewGuid();
        var release = new TaskCompletionSource();
        var locked = new TaskCompletionSource();

        var first = InUowAsync(db, async (sp, ct) =>
        {
            await sp.GetRequiredService<INodeAclRepository>().LockForUpdateAsync(node, Space, ct);
            locked.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            return 0;
        });
        await locked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = InUowAsync(db, async (sp, ct) =>
        {
            await sp.GetRequiredService<INodeAclRepository>().LockForUpdateAsync(node, Space, ct);
            return 0;
        });
        var blocked = false;
        for (var i = 0; i < 200 && !blocked; i++)
        {
            blocked = await db.ScalarAsync<int>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND pid <> pg_backend_pid()") > 0;
            if (!blocked)
                await Task.Delay(50);
        }
        if (!blocked)
            Assert.Fail("The second ACL lock never waited for the first one.");

        Assert.False(second.IsCompleted);
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30));
    }

    // Grupos
    [Fact]
    public async Task A_group_name_taken_ignoring_case_raises_group_name_taken()
    {
        await using var db = await fixture.CreateAsync();
        await AddGroupAsync(db, "Family");

        var error = await Assert.ThrowsAsync<AuthorizationDomainException>(() => AddGroupAsync(db, "FAMILY"));

        Assert.Equal(AuthorizationErrorCodes.GroupNameTaken, error.Code);
        await using var scope = db.Scope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<IGroupRepository>().NameExistsAsync("FAMILY", CancellationToken.None));
    }

    [Fact]
    public async Task Renaming_a_group_to_a_taken_name_raises_group_name_taken()
    {
        await using var db = await fixture.CreateAsync();
        await AddGroupAsync(db, "One");
        var two = await AddGroupAsync(db, "Two");

        var error = await Assert.ThrowsAsync<AuthorizationDomainException>(() => InUowAsync(db, async (sp, ct) =>
        {
            var repo = sp.GetRequiredService<IGroupRepository>();
            var loaded = (await repo.GetAsync(two.Id, ct))!;
            await repo.UpdateAsync(UserGroup.Rehydrate(loaded.Id, "one", loaded.ManagedByAdminUserId, Now, Actor, loaded.RowVersion), ct);
            return 0;
        }));

        Assert.Equal(AuthorizationErrorCodes.GroupNameTaken, error.Code);
    }

    [Fact]
    public async Task Updating_a_group_that_changed_since_it_was_read_raises_a_concurrency_error()
    {
        await using var db = await fixture.CreateAsync();
        var group = await AddGroupAsync(db, "Before");
        UserGroup stale;
        await using (var scope = db.Scope())
            stale = (await scope.ServiceProvider.GetRequiredService<IGroupRepository>().GetAsync(group.Id, CancellationToken.None))!;
        await InUowAsync(db, async (sp, ct) =>
        {
            await sp.GetRequiredService<IGroupRepository>().UpdateAsync(UserGroup.Rehydrate(stale.Id, "Middle", null, Now, Actor, stale.RowVersion), ct);
            return 0;
        });

        await Assert.ThrowsAsync<AuthorizationConcurrencyException>(() => InUowAsync(db, async (sp, ct) =>
        {
            await sp.GetRequiredService<IGroupRepository>().UpdateAsync(UserGroup.Rehydrate(stale.Id, "After", null, Now, Actor, stale.RowVersion), ct);
            return 0;
        }));

        Assert.Equal("Middle", await db.ScalarAsync<string>($"SELECT \"Name\" FROM {S}.user_groups"));
    }

    [Fact]
    public async Task Members_are_added_and_removed_idempotently_and_listed_by_group_and_by_user()
    {
        await using var db = await fixture.CreateAsync();
        var group = await AddGroupAsync(db, "Team");
        var (u1, u2) = (Guid.NewGuid(), Guid.NewGuid());

        var results = await InUowAsync(db, async (sp, ct) =>
        {
            var repo = sp.GetRequiredService<IGroupRepository>();
            return new[]
            {
                await repo.AddMemberAsync(group.Id, u1, Actor, Now, ct), await repo.AddMemberAsync(group.Id, u1, Actor, Now, ct),
                await repo.AddMemberAsync(group.Id, u2, Actor, Now, ct), await repo.RemoveMemberAsync(group.Id, u2, ct),
                await repo.RemoveMemberAsync(group.Id, u2, ct),
            };
        });

        Assert.Equal([true, false, true, true, false], results);
        await using var scope = db.Scope();
        var groups = scope.ServiceProvider.GetRequiredService<IGroupRepository>();
        Assert.Equal([u1], await groups.ListMembersAsync(group.Id, CancellationToken.None));
        Assert.Equal([group.Id], await groups.ListGroupIdsOfUserAsync(u1, CancellationToken.None));
    }

    [Fact]
    public async Task The_group_list_filters_by_managing_admin_counts_members_and_pages_by_id()
    {
        await using var db = await fixture.CreateAsync();
        var admin = Guid.NewGuid();
        var mine1 = await AddGroupAsync(db, "A", admin);
        var mine2 = await AddGroupAsync(db, "B", admin);
        await AddGroupAsync(db, "C");
        await InUowAsync(db, async (sp, ct) => await sp.GetRequiredService<IGroupRepository>().AddMemberAsync(mine1.Id, Guid.NewGuid(), Actor, Now, ct));

        await using var scope = db.Scope();
        var repo = scope.ServiceProvider.GetRequiredService<IGroupRepository>();
        var all = await repo.ListAsync(new GroupQuery(null, new PageRequest(null, 10)), CancellationToken.None);
        var firstPage = await repo.ListAsync(new GroupQuery(admin, new PageRequest(null, 1)), CancellationToken.None);
        var secondPage = await repo.ListAsync(new GroupQuery(admin, new PageRequest(firstPage.NextCursor, 1)), CancellationToken.None);

        Assert.Equal(3, all.Items.Count);
        Assert.Null(all.NextCursor);
        Assert.NotNull(firstPage.NextCursor);
        Assert.Null(secondPage.NextCursor);
        Assert.Equal(new[] { mine1.Id, mine2.Id }.Order(), firstPage.Items.Concat(secondPage.Items).Select(g => g.Id));
        Assert.Equal(1, all.Items.Single(g => g.Id == mine1.Id).MemberCount);
    }

    // Asignaciones de admin
    [Fact]
    public async Task Admin_assignments_are_idempotent_and_give_the_scope_of_the_admin()
    {
        await using var db = await fixture.CreateAsync();
        var (admin, space, managed) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        AdminAssignment Make(AdminTargetType type, Guid id, AccessRole? role) =>
            AdminAssignment.Create(admin, AccessRole.Admin, type, id, role, AdminAssignmentOrigin.Manual, Now, Actor);

        var added = await InUowAsync(db, async (sp, ct) =>
        {
            var repo = sp.GetRequiredService<IAdminAssignmentRepository>();
            return new[]
            {
                await repo.AddAsync(Make(AdminTargetType.Space, space, null), ct), await repo.AddAsync(Make(AdminTargetType.Space, space, null), ct),
                await repo.AddAsync(Make(AdminTargetType.User, managed, AccessRole.User), ct),
            };
        });

        Assert.Equal([true, false, true], added);
        await using var scope = db.Scope();
        var assignments = scope.ServiceProvider.GetRequiredService<IAdminAssignmentRepository>();
        var scopeOfAdmin = await assignments.GetScopeAsync(admin, CancellationToken.None);
        Assert.Equal([space], scopeOfAdmin.SpaceIds);
        Assert.Equal([managed], scopeOfAdmin.UserIds);
        Assert.True(await assignments.ExistsAsync(admin, AssignmentTarget.Space(space), CancellationToken.None));
        Assert.False(await assignments.ExistsAsync(admin, AssignmentTarget.User(space), CancellationToken.None));
        Assert.Equal([admin], await assignments.ListAdminsOfAsync(AssignmentTarget.User(managed), CancellationToken.None));
        Assert.Equal(AdminScope.Empty.SpaceIds, (await assignments.GetScopeAsync(Guid.NewGuid(), CancellationToken.None)).SpaceIds);
    }

    [Fact]
    public async Task Admin_assignments_are_removed_one_by_admin_or_by_target()
    {
        await using var db = await fixture.CreateAsync();
        var (a1, a2, space, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        AdminAssignment Make(Guid admin, Guid space) =>
            AdminAssignment.Create(admin, AccessRole.Admin, AdminTargetType.Space, space, null, AdminAssignmentOrigin.CreatedByAdmin);

        var counts = await InUowAsync(db, async (sp, ct) =>
        {
            var repo = sp.GetRequiredService<IAdminAssignmentRepository>();
            await repo.AddAsync(Make(a1, space), ct);
            await repo.AddAsync(Make(a2, space), ct);
            await repo.AddAsync(Make(a1, other), ct);
            var one = await repo.RemoveAsync(a1, AssignmentTarget.Space(other), ct);
            var again = await repo.RemoveAsync(a1, AssignmentTarget.Space(other), ct);
            var byTarget = await repo.RemoveAllForTargetAsync(AssignmentTarget.Space(space), ct);
            await repo.AddAsync(Make(a1, space), ct);
            await repo.AddAsync(Make(a1, other), ct);
            var byAdmin = await repo.RemoveAllOfAdminAsync(a1, ct);
            return (one, again, byTarget, byAdmin);
        });

        Assert.Equal((true, false, 2, 2), counts);
        Assert.Equal(0, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.admin_assignments"));
        Assert.NotEqual(default, await db.ScalarAsync<DateTime>("SELECT now()")); // sanity: connection works after the unit of work
    }

    [Fact]
    public async Task An_assignment_without_a_date_is_stamped_by_the_repository()
    {
        await using var db = await fixture.CreateAsync();
        await InUowAsync(db, async (sp, ct) =>
            await sp.GetRequiredService<IAdminAssignmentRepository>().AddAsync(
                AdminAssignment.Create(Guid.NewGuid(), AccessRole.Admin, AdminTargetType.Space, Guid.NewGuid(), null, AdminAssignmentOrigin.CreatedByAdmin), ct));

        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.admin_assignments WHERE \"AssignedAt\" > now() - interval '1 minute' AND \"AssignedByUserId\" IS NULL"));
    }

    // Esquema
    [Fact]
    public async Task The_schema_has_its_own_migration_history_and_no_foreign_key_leaves_it()
    {
        await using var db = await fixture.CreateAsync();

        Assert.Equal(1, await db.ScalarAsync<int>("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'authorization' AND table_name = '__ef_migrations_history'"));
        Assert.Equal(5, await db.ScalarAsync<int>("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'authorization' AND table_name <> '__ef_migrations_history'"));
        Assert.Equal(0, await db.ScalarAsync<int>(
            "SELECT count(*) FROM pg_constraint c JOIN pg_class t ON t.oid = c.conrelid JOIN pg_namespace n ON n.oid = t.relnamespace " +
            "JOIN pg_class r ON r.oid = c.confrelid JOIN pg_namespace rn ON rn.oid = r.relnamespace " +
            "WHERE c.contype = 'f' AND n.nspname = 'authorization' AND rn.nspname <> 'authorization'"));
        Assert.Equal(0, await db.ScalarAsync<int>("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name <> '__EFMigrationsHistory'"));
    }

    [Fact]
    public async Task The_foreign_keys_cascade_from_node_acl_and_from_group()
    {
        await using var db = await fixture.CreateAsync();
        var group = await AddGroupAsync(db, "Cascade");
        var node = Guid.NewGuid();
        await SaveAclAsync(db, node, a => { a.PutAce(UserAce(Guid.NewGuid(), NodeActions.Read), 256); a.PutAce(GroupAce(group.Id, NodeActions.Read), 256); });
        await db.ExecAsync($"INSERT INTO {S}.group_members (\"GroupId\", \"UserId\", \"AddedAt\", \"AddedByUserId\") VALUES ('{group.Id}', '{Guid.NewGuid()}', now(), '{Actor}')");

        await db.ExecAsync($"DELETE FROM {S}.user_groups WHERE \"Id\" = '{group.Id}'");
        Assert.Equal(0, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.group_members"));
        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.aces"));

        await db.ExecAsync($"DELETE FROM {S}.node_acls WHERE \"NodeId\" = '{node}'");
        Assert.Equal(0, await db.ScalarAsync<int>($"SELECT count(*) FROM {S}.aces"));
    }
}
