using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Authorization.Domain;
using Xunit;
using Actions = DeviceCloud.Authorization.Domain.NodeActions;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>Issue 0139, the <c>404</c> rule (Q90) on every route that takes the id of a Node.</summary>
public sealed partial class PermissionFilteringHttpTests
{
    /// <summary>Status and Problem Details, without the trace id that differs in every request.</summary>
    private static async Task<(HttpStatusCode Status, string Body)> ShapeAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (text.Length == 0)
            return (response.StatusCode, text);
        var body = JsonNode.Parse(text)!.AsObject();
        body.Remove("traceId");
        return (response.StatusCode, body.ToJsonString());
    }

    private sealed record Call(HttpMethod Method, string Path, object? Body = null)
    {
        public Task<HttpResponseMessage> SendAsync(HttpClient client) =>
            client.SendAsync(new HttpRequestMessage(Method, Path) { Content = Body is null ? null : JsonContent.Create(Body) });

        public override string ToString() => $"{Method} {Path}";
    }

    private static Call Get(string path) => new(HttpMethod.Get, path);

    /// <summary>The routes of Storage and Authorization that take the id of a Node. <paramref name="other"/> goes where a second id is needed.</summary>
    private static Call[] NodeCalls(Guid node, Guid other) =>
    [
        Get($"/api/nodes/{node}"),
        Get($"/api/nodes/{node}/children"),
        new(HttpMethod.Post, $"/api/nodes/{node}/folders", new { name = "Nueva" }),
        new(HttpMethod.Patch, $"/api/nodes/{node}", new { name = "Otra" }),
        new(HttpMethod.Delete, $"/api/nodes/{node}"),
        Get($"/api/nodes/{node}/content"),
        Get($"/api/nodes/{node}/content?versionId={other}"),
        Get($"/api/nodes/{node}/thumbnail"),
        Get($"/api/nodes/{node}/versions"),
        new(HttpMethod.Post, $"/api/nodes/{node}/versions/{other}/restore"),
        new(HttpMethod.Delete, $"/api/nodes/{node}/versions/{other}?confirm=true"),
        Get($"/api/nodes/{node}/versioning"),
        new(HttpMethod.Put, $"/api/nodes/{node}/versioning", new { enabled = true, maxVersions = 3 }),
        new(HttpMethod.Delete, $"/api/nodes/{node}/versioning?confirm=true"),
        Get($"/api/nodes/{node}/acl"),
        new(HttpMethod.Put, $"/api/nodes/{node}/acl/entries/user/{other}", new { allow = new[] { "read" }, deny = Array.Empty<string>() }),
        new(HttpMethod.Delete, $"/api/nodes/{node}/acl/entries/user/{other}"),
        new(HttpMethod.Put, $"/api/nodes/{node}/acl/inheritance", new { inherit = false }),
        Get($"/api/nodes/{node}/permissions?principalType=user&principalId={other}"),
        Get($"/api/nodes/{node}/permissions/mine"),
    ];

    private static async Task AssertSameAsUnknownAsync(HttpClient client, Call hidden, Call unknown, string code)
    {
        var expected = await ShapeAsync(await unknown.SendAsync(client));
        var actual = await ShapeAsync(await hidden.SendAsync(client));
        Assert.True(HttpStatusCode.NotFound == actual.Status && actual.Body.Contains($"\"code\":\"{code}\"", StringComparison.Ordinal),
            $"{hidden}: {actual.Status} {actual.Body}");
        Assert.True(expected == actual, $"{hidden}: {actual.Body} differs from the answer for an unknown id: {expected.Status} {expected.Body}");
    }

    // Escenario: permiso denegado sin read responde 404
    [Fact]
    public async Task Without_read_every_node_route_answers_as_for_an_unknown_id()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var folder = await rig.FolderAsync(tree.Root, "Privado");
        var file = await rig.FileAsync(folder, "foto.jpg");
        var client = rig.Client(pabloBearer);

        foreach (var node in new[] { folder, file })
        {
            var hidden = NodeCalls(node, pablo);
            var unknown = NodeCalls(Guid.NewGuid(), pablo);
            for (var i = 0; i < hidden.Length; i++)
                await AssertSameAsUnknownAsync(client, hidden[i], unknown[i], "node_not_found");
        }
    }

    // Escenario: la denegación se sigue auditando con su motivo, una vez por petición
    [Fact]
    public async Task The_denial_behind_a_404_is_audited_once_with_the_action_that_was_refused()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var folder = await rig.FolderAsync(tree.Root, "Privado");

        await AssertCodeAsync(await rig.Client(pabloBearer).DeleteAsync($"/api/nodes/{folder}"), HttpStatusCode.NotFound, "node_not_found");

        var entry = Assert.Single(await rig.AuditAsync("storage.access.denied"));
        Assert.Equal((pablo, (Guid?)folder, "Denied"), (entry.PrincipalId, entry.NodeId, entry.Outcome));
        Assert.Equal("delete", Details(entry).GetProperty("data").GetProperty("action").GetString());
    }

    // Escenario: permiso denegado con read responde 403
    [Fact]
    public async Task With_read_but_without_the_action_the_answer_is_403()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var recetas = await rig.FolderAsync(tree.Root, "Recetas");
        await rig.GrantAsync(tree, recetas, new AcePrincipal(AcePrincipalType.User, pablo), Actions.Read);
        var client = rig.Client(pabloBearer);

        Call[] calls =
        [
            new(HttpMethod.Delete, $"/api/nodes/{recetas}"),
            Get($"/api/nodes/{recetas}/acl"),
            new(HttpMethod.Put, $"/api/nodes/{recetas}/acl/entries/user/{pablo}", new { allow = new[] { "read" }, deny = Array.Empty<string>() }),
            new(HttpMethod.Delete, $"/api/nodes/{recetas}/acl/entries/user/{pablo}"),
            new(HttpMethod.Put, $"/api/nodes/{recetas}/acl/inheritance", new { inherit = false }),
            Get($"/api/nodes/{recetas}/permissions?principalType=user&principalId={pablo}"),
        ];
        foreach (var call in calls)
        {
            var response = await call.SendAsync(client);
            var shape = await ShapeAsync(response);
            Assert.True(shape.Status == HttpStatusCode.Forbidden && shape.Body.Contains("\"code\":\"node_action_denied\"", StringComparison.Ordinal),
                $"{call}: {shape.Status} {shape.Body}");
        }
        Assert.Equal(["read"], (await BodyAsync(await client.GetAsync($"/api/nodes/{recetas}/permissions/mine"))).GetProperty("actions").EnumerateArray().Select(a => a.GetString()));
    }

    // Escenario: el destino de un movimiento sin read responde como un id inexistente
    [Fact]
    public async Task A_move_into_a_hidden_folder_answers_as_into_an_unknown_one_and_into_a_readable_one_is_403()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var own = await rig.FolderAsync(tree.Root, "Mía");
        var moved = await rig.FolderAsync(own, "Cosas");
        var hidden = await rig.FolderAsync(tree.Root, "Privado");
        var readable = await rig.FolderAsync(tree.Root, "Recetas");
        var principal = new AcePrincipal(AcePrincipalType.User, pablo);
        await rig.GrantAsync(tree, own, principal, Actions.Read | Actions.Write | Actions.Move | Actions.Delete);
        await rig.GrantAsync(tree, readable, principal, Actions.Read);
        var client = rig.Client(pabloBearer);
        Call Move(Guid node, Guid parent) => new(HttpMethod.Patch, $"/api/nodes/{node}", new { parentId = parent });

        await AssertSameAsUnknownAsync(client, Move(moved, hidden), Move(moved, Guid.NewGuid()), "node_not_found");
        await AssertCodeAsync(await Move(moved, readable).SendAsync(client), HttpStatusCode.Forbidden, "node_action_denied");
    }

    // Escenario: el origen de un movimiento sin read responde como un id inexistente
    [Fact]
    public async Task A_move_of_a_hidden_node_into_a_readable_folder_answers_as_for_an_unknown_node()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var own = await rig.FolderAsync(tree.Root, "Mía");
        var hidden = await rig.FolderAsync(tree.Root, "Privado");
        await rig.GrantAsync(tree, own, new AcePrincipal(AcePrincipalType.User, pablo), Actions.Read | Actions.Write);
        Call Move(Guid node) => new(HttpMethod.Patch, $"/api/nodes/{node}", new { parentId = own });

        await AssertSameAsUnknownAsync(rig.Client(pabloBearer), Move(hidden), Move(Guid.NewGuid()), "node_not_found");
    }

    // Escenario: la papelera sigue la misma regla
    [Fact]
    public async Task Restoring_or_purging_a_trashed_node_without_read_answers_as_for_an_unknown_one()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (_, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var folder = await rig.FolderAsync(tree.Root, "Privado");
        Assert.Equal(HttpStatusCode.OK, (await rig.Client(luciaBearer).DeleteAsync($"/api/nodes/{folder}")).StatusCode);
        var client = rig.Client(pabloBearer);

        foreach (var call in new Func<Guid, Call>[]
                 {
                     id => new(HttpMethod.Post, $"/api/trash/{id}/restore", new { }),
                     id => new(HttpMethod.Delete, $"/api/trash/{id}?confirm=true"),
                 })
            await AssertSameAsUnknownAsync(client, call(folder), call(Guid.NewGuid()), "node_not_found");
    }

    // Escenario: GET /api/spaces/{id} y trash/empty sin read sobre la raíz responden space_not_found
    [Fact]
    public async Task A_space_whose_root_cannot_be_read_answers_as_an_unknown_space()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var client = rig.Client(pabloBearer);
        Call Space(Guid id) => Get($"/api/spaces/{id}");
        Call Empty(Guid id) => new(HttpMethod.Post, $"/api/spaces/{id}/trash/empty?confirm=true");

        await AssertSameAsUnknownAsync(client, Space(tree.Space), Space(Guid.NewGuid()), "space_not_found");
        await AssertSameAsUnknownAsync(client, Empty(tree.Space), Empty(Guid.NewGuid()), "space_not_found");

        await rig.GrantAsync(tree, tree.Root, new AcePrincipal(AcePrincipalType.User, pablo), Actions.Read);
        await AssertCodeAsync(await Empty(tree.Space).SendAsync(client), HttpStatusCode.Forbidden, "node_action_denied");
    }

    // Escenario: un Token fuera de su subárbol
    [Fact]
    public async Task A_token_outside_its_subtree_gets_404_even_where_its_owner_can_read()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var tree = await rig.SeedSpaceAsync(lucia);
        var viajes = await rig.FolderAsync(tree.Root, "Viajes");
        var client = rig.Client((await rig.TokenAsync(lucia, viajes)).Bearer);

        await AssertSameAsUnknownAsync(client, Get($"/api/nodes/{tree.Root}/children"), Get($"/api/nodes/{Guid.NewGuid()}/children"), "node_not_found");
        await AssertSameAsUnknownAsync(client, Get($"/api/nodes/{tree.Root}/permissions/mine"), Get($"/api/nodes/{Guid.NewGuid()}/permissions/mine"), "node_not_found");
        await AssertCodeAsync(await client.DeleteAsync($"/api/nodes/{viajes}"), HttpStatusCode.Forbidden, "node_action_denied");
    }
}
