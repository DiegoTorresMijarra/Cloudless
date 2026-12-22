using System.Net;
using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>Issue 0144: moves between Spaces keep the NodeAcl rows coherent (authorization.md 7.9), with the real Host and PostgreSQL.</summary>
public sealed partial class CleanupIntegrationTests
{
    /// <summary>The event bus runs but nobody in Authorization hears <see cref="NodeMoved"/>: the event is lost.</summary>
    private static void LoseNodeMoved(IServiceCollection services)
    {
        var handler = Assert.Single(services, d => d.ServiceType == typeof(IStorageEventHandler<NodeMoved>) && d.ImplementationType == typeof(NodeMovedHandler));
        services.Remove(handler);
    }

    private static async Task MoveAsync(World w, Guid node, Guid parent)
    {
        var moved = await SendAsync(w.Host, HttpMethod.Patch, $"/api/nodes/{node}", new { parentId = parent, confirm = true }, w.Lucia);
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
    }

    private static Task<Guid> SpaceOfRowAsync(World w, Guid node) =>
        w.ScalarAsync<Guid>($"SELECT \"SpaceId\" FROM \"authorization\".node_acls WHERE \"NodeId\" = '{node}'");

    private static async Task<HttpResponseMessage> OpenAsPabloAsync(World w, Guid node) =>
        await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{node}", null, await LoginAsync(w.Host, "pablo"));

    // Escenario: el SpaceId de la ACL sigue al subárbol
    [Fact]
    public async Task Moving_a_folder_to_another_Space_takes_the_SpaceId_of_the_subtree_ACLs_with_it()
    {
        await using var w = await StartAsync();
        var (from, fromRoot) = await CreateSpaceAsync(w, "Lucía");
        var (to, toRoot) = await CreateSpaceAsync(w, "Fotos familia");
        var viajes = await FolderAsync(w, fromRoot, "Viajes");
        var year = await FolderAsync(w, viajes, "2024");
        await GrantReadAsync(w, year);
        Assert.Equal(from, await SpaceOfRowAsync(w, year));

        await MoveAsync(w, viajes, toRoot);

        Assert.Equal(to, await SpaceOfRowAsync(w, year));
        Assert.Equal(HttpStatusCode.OK, (await OpenAsPabloAsync(w, year)).StatusCode);
    }

    // Escenario: evento perdido reparado por la reconciliación
    [Fact]
    public async Task A_lost_NodeMoved_is_repaired_by_the_reconciliation_and_recorded()
    {
        await using var w = await StartAsync(LoseNodeMoved);
        var (from, fromRoot) = await CreateSpaceAsync(w, "Lucía");
        var (to, toRoot) = await CreateSpaceAsync(w, "Fotos familia");
        var viajes = await FolderAsync(w, fromRoot, "Viajes");
        var year = await FolderAsync(w, viajes, "2024");
        await GrantReadAsync(w, year);
        await MoveAsync(w, viajes, toRoot);
        Assert.Equal(from, await SpaceOfRowAsync(w, year));

        var result = await w.InScopeAsync(sp => sp.GetRequiredService<ReconcileAcl>().RunAsync(default));

        Assert.Equal(to, await SpaceOfRowAsync(w, year));
        Assert.Equal((0, 1), (result.AclsDeleted, result.AclsMoved));
        var audit = Assert.Single(await w.AuditAsync("authorization.acl.reconciled"));
        Assert.Equal("1", Data(audit).GetProperty("spaceCorrected").GetString());
    }

    // Escenario: error, eliminar el Espacio de origen antes de que llegue el evento
    [Fact]
    public async Task Deleting_the_source_Space_before_the_event_arrives_keeps_the_deny_of_the_moved_folder()
    {
        await using var w = await StartAsync(LoseNodeMoved);
        var (from, fromRoot) = await CreateSpaceAsync(w, "Lucía");
        var (to, toRoot) = await CreateSpaceAsync(w, "Fotos familia");
        await GrantReadAsync(w, toRoot);
        var viajes = await FolderAsync(w, fromRoot, "Viajes");
        var deny = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{viajes}/acl/entries/user/{w.PabloId}", new { deny = new[] { "read" } }, w.Lucia);
        Assert.True(deny.IsSuccessStatusCode, await deny.Content.ReadAsStringAsync());
        await MoveAsync(w, viajes, toRoot);
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsPabloAsync(w, viajes)).StatusCode);

        var deleted = await SendAsync(w.Host, HttpMethod.Delete, $"/api/spaces/{from}", new { confirmName = "Lucía" }, w.Root);
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        var purge = await w.InScopeAsync(sp => sp.GetRequiredService<SpaceDeletion>().ProcessAsync(default));
        Assert.Equal(1, purge.SpacesCompleted);

        Assert.Equal(1, await w.AceRowsAsync(viajes));
        Assert.Equal(to, await SpaceOfRowAsync(w, viajes));
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsPabloAsync(w, viajes)).StatusCode);
    }

    // Escenario: permiso denegado tras el movimiento por la ACL heredada
    [Fact]
    public async Task Read_inherited_from_the_source_Space_is_lost_after_the_move()
    {
        await using var w = await StartAsync();
        var (_, fromRoot) = await CreateSpaceAsync(w, "Lucía");
        var (_, toRoot) = await CreateSpaceAsync(w, "Fotos familia");
        await GrantReadAsync(w, fromRoot);
        var viajes = await FolderAsync(w, fromRoot, "Viajes");
        Assert.Equal(HttpStatusCode.OK, (await OpenAsPabloAsync(w, viajes)).StatusCode);

        await MoveAsync(w, viajes, toRoot);

        var hidden = await OpenAsPabloAsync(w, viajes);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal("node_not_found", (await JsonAsync(hidden)).GetProperty("code").GetString());
    }

    // Issue 0144: the paged query behind the handler, over PostgreSQL
    [Fact]
    public async Task The_subtree_is_listed_by_pages_in_Id_order_with_the_root_and_the_trashed_Nodes()
    {
        await using var w = await StartAsync();
        var (_, root) = await CreateSpaceAsync(w, "Lucía");
        var viajes = await FolderAsync(w, root, "Viajes");
        var year = await FolderAsync(w, viajes, "2024");
        var trashed = await FolderAsync(w, viajes, "Viejo");
        await FolderAsync(w, root, "Fuera");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w.Host, HttpMethod.Delete, $"/api/nodes/{trashed}", null, w.Lucia)).StatusCode);

        var (first, second) = await w.InScopeAsync(async sp =>
        {
            var queries = sp.GetRequiredService<IStorageQueries>();
            var page = await queries.ListSubtreeNodeIdsAsync(viajes, null, 2, default);
            return (page, await queries.ListSubtreeNodeIdsAsync(viajes, page[^1], 2, default));
        });

        Assert.Equal((2, 1), (first.Count, second.Count));
        Guid[] expected = [viajes, year, trashed];
        // PostgreSQL orders a uuid by its bytes, which is the order of its text.
        Assert.Equal(expected.OrderBy(id => id.ToString(), StringComparer.Ordinal), first.Concat(second));
    }
}
