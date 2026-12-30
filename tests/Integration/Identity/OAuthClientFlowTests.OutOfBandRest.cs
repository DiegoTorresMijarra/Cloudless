using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using UserId = DeviceCloud.Identity.Domain.UserId;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0260 (Q160, identity.md 15.4): an OAuth client that requires out-of-band approval cannot destroy over REST.</summary>
public sealed partial class OAuthClientFlowTests
{
    private const string OutOfBandCode = "out_of_band_approval_required";

    private static readonly string[] AllGrantActions = ["read", "write", "move", "delete", "history", "restore"];

    private static async Task SetOutOfBandAsync(OidcTestHost host, string diego, Granted granted, bool required, int version)
    {
        var response = await PutConnectionAsync(host, diego, granted.Grant.Id.Value,
            new { scopeNodeIds = new[] { ConsentFolders[granted.Diego.Value] }, scopeActions = AllGrantActions, requireOutOfBandApproval = required }, version);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<Guid> FolderAsync(OidcTestHost host, string bearer, Guid parent, string name)
    {
        var response = await SendAsync(host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    /// <summary>A File with two Versions under <paramref name="parent"/>: the id of the File and of its old Version.</summary>
    private static async Task<(Guid File, Guid OldVersion)> FileWithHistoryAsync(OidcTestHost host, UserId owner, Guid parent, string name)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var nodes = services.GetRequiredService<INodeRepository>();
        var unitOfWork = services.GetRequiredService<IStorageUnitOfWork>();
        var at = DateTimeOffset.UtcNow;
        var by = new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, owner.Value, new DeviceCloud.Storage.Domain.UserId(owner.Value));
        var file = await unitOfWork.ExecuteAsync(async ct =>
        {
            var locked = await nodes.LockParentForInsertAsync(new NodeId(parent), ct) ?? throw new InvalidOperationException("no parent");
            var ancestors = (await nodes.GetAncestorsAsync(locked.Id, ct)).Skip(1).Select(a => a.Node).ToList();
            var child = Node.CreateChild(NodeId.New(), NodeKind.File, NodeName.Create(name), locked, ancestors, 64, null, at);
            await nodes.AddAsync(child, ct);
            return child;
        }, CancellationToken.None);

        var old = FileVersionId.New();
        foreach (var (id, current) in new[] { (old, false), (FileVersionId.New(), true) })
        {
            var content = Encoding.UTF8.GetBytes($"{name} {current}");
            var hash = Convert.ToHexStringLower(SHA256.HashData(content));
            await services.GetRequiredService<IStorageIngestion>().StoreBlobAsync(hash, new MemoryStream(content), content.Length, CancellationToken.None);
            await unitOfWork.ExecuteAsync(async ct =>
            {
                await services.GetRequiredService<IFileVersionRepository>().AddAsync(
                    new FileVersion(id, file.Id, new BlobHash(hash), content.Length, at, at, by, null, current, current ? null : at), ct);
                await services.GetRequiredService<IBlobIndex>().AddReferenceAsync(new BlobHash(hash), ct);
                return 0;
            }, CancellationToken.None);
        }

        return (file.Id.Value, old.Value);
    }

    private static Task<int> VersionCountAsync(OidcTestHost host, Guid file) =>
        WithAsync<IFileVersionRepository, int>(host, async v => (await v.ListAsync(new NodeId(file), CancellationToken.None)).Count);

    private static async Task<Guid> SpaceOfAsync(OidcTestHost host, Guid node) =>
        (await WithAsync<INodeRepository, Node?>(host, n => n.GetAsync(new NodeId(node), CancellationToken.None)))!.SpaceId.Value;

    private static Task<HttpResponseMessage> DeleteAsync(OidcTestHost host, string path, string bearer) => SendAsync(host, HttpMethod.Delete, path, null, bearer);

    // Escenario: con la opcion activa las rutas destructivas responden 403 sin ejecutar nada
    [Fact]
    public async Task An_OAuth_client_requiring_approval_destroys_nothing_over_REST_until_the_option_is_off()
    {
        await using var host = await StartAsync();
        var granted = await GrantedAsync(host);
        var diego = await LoginAsync(host, "diego");
        var root = ConsentFolders[granted.Diego.Value];
        var folder = await FolderAsync(host, diego, root, "carpeta");
        var trashed = await FolderAsync(host, diego, root, "papelera");
        var mine = await FolderAsync(host, diego, root, "de la PWA");
        var (file, oldVersion) = await FileWithHistoryAsync(host, granted.Diego, root, "a.txt");
        Assert.Equal(HttpStatusCode.OK, (await DeleteAsync(host, $"/api/nodes/{trashed}", diego)).StatusCode);
        var foreign = Guid.NewGuid();
        await SeedOwnedNodeAsync(host, granted.Diego, "fuera", foreign);
        var space = await SpaceOfAsync(host, root);
        var foreignSpace = await SpaceOfAsync(host, foreign);
        await SetOutOfBandAsync(host, diego, granted, required: true, version: 1);

        await AssertProblemAsync(await DeleteAsync(host, $"/api/nodes/{folder}", granted.Access), HttpStatusCode.Forbidden, OutOfBandCode);
        await AssertProblemAsync(await DeleteAsync(host, $"/api/trash/{trashed}?confirm=true", granted.Access), HttpStatusCode.Forbidden, OutOfBandCode);
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Post, $"/api/spaces/{space}/trash/empty?confirm=true", null, granted.Access),
            HttpStatusCode.Forbidden, OutOfBandCode);
        await AssertProblemAsync(await DeleteAsync(host, $"/api/nodes/{file}/versions/{oldVersion}?confirm=true", granted.Access), HttpStatusCode.Forbidden, OutOfBandCode);

        // What the client cannot read stays hidden, and the PWA is not affected.
        await AssertProblemAsync(await DeleteAsync(host, $"/api/nodes/{foreign}", granted.Access), HttpStatusCode.NotFound, "node_not_found");
        await AssertProblemAsync(await DeleteAsync(host, $"/api/nodes/{Guid.NewGuid()}", granted.Access), HttpStatusCode.NotFound, "node_not_found");
        await AssertProblemAsync(await DeleteAsync(host, $"/api/trash/{Guid.NewGuid()}?confirm=true", granted.Access), HttpStatusCode.NotFound, "node_not_found");
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Post, $"/api/spaces/{foreignSpace}/trash/empty?confirm=true", null, granted.Access),
            HttpStatusCode.NotFound, "space_not_found");
        Assert.Equal(HttpStatusCode.OK, (await DeleteAsync(host, $"/api/nodes/{mine}", diego)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, $"/api/nodes/{folder}", null, diego)).StatusCode);
        Assert.Equal(2, await VersionCountAsync(host, file));
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Post, $"/api/trash/{trashed}/restore", null, diego)).StatusCode);

        // The change of the option takes effect on the next request of the same access token.
        await SetOutOfBandAsync(host, diego, granted, required: false, version: 2);
        Assert.Equal(HttpStatusCode.OK, (await DeleteAsync(host, $"/api/nodes/{folder}", granted.Access)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(host, $"/api/nodes/{file}/versions/{oldVersion}?confirm=true", granted.Access)).StatusCode);
    }

    // Escenario: restaurar una Version o mover que perderian Versiones tambien exigen aprobacion
    [Fact]
    public async Task An_OAuth_client_requiring_approval_loses_no_Version_by_restoring_or_moving()
    {
        await using var host = await StartAsync();
        var granted = await GrantedAsync(host);
        var diego = await LoginAsync(host, "diego");
        var root = ConsentFolders[granted.Diego.Value];
        var flat = await FolderAsync(host, diego, root, "sin versionado");
        var versioned = await FolderAsync(host, diego, root, "con versionado");
        var off = await SendAsync(host, HttpMethod.Put, $"/api/nodes/{flat}/versioning", new { enabled = false, confirm = true }, diego);
        Assert.True(off.IsSuccessStatusCode, await off.Content.ReadAsStringAsync());
        var (lost, lostOld) = await FileWithHistoryAsync(host, granted.Diego, flat, "plano.txt");
        var (kept, keptOld) = await FileWithHistoryAsync(host, granted.Diego, versioned, "historico.txt");
        await SetOutOfBandAsync(host, diego, granted, required: true, version: 1);
        Task<HttpResponseMessage> Patch(Guid node, object body) => SendAsync(host, HttpMethod.Patch, $"/api/nodes/{node}", body, granted.Access);

        await AssertProblemAsync(await SendAsync(host, HttpMethod.Post, $"/api/nodes/{lost}/versions/{lostOld}/restore", null, granted.Access),
            HttpStatusCode.Forbidden, OutOfBandCode);
        await AssertProblemAsync(await Patch(kept, new { parentId = flat }), HttpStatusCode.Forbidden, OutOfBandCode);
        await AssertProblemAsync(await Patch(kept, new { parentId = flat, confirm = true }), HttpStatusCode.Forbidden, OutOfBandCode);
        Assert.Equal(2, await VersionCountAsync(host, lost));

        // Without loss, nothing changes for the client.
        Assert.Equal(HttpStatusCode.NoContent, (await Patch(kept, new { name = "renombrado.txt" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await SendAsync(host, HttpMethod.Post, $"/api/nodes/{kept}/versions/{keptOld}/restore", null, granted.Access)).StatusCode);

        await SetOutOfBandAsync(host, diego, granted, required: false, version: 2);
        Assert.Equal(HttpStatusCode.NoContent, (await Patch(kept, new { parentId = flat, confirm = true })).StatusCode);
    }

    /// <summary>The DELETE routes without the rule, each with the answer that already closes it to an OAuth client that requires approval.</summary>
    private static readonly Dictionary<string, string> DeleteRoutesWithoutTheRule = new()
    {
        ["/api/spaces/{id}"] = "interactive_session_required",
        // The versioning of a Node needs admin, which no grant can hold (identity.md 15.1).
        ["/api/nodes/{id}/versioning"] = "node_action_denied",
    };

    // Escenario: una ruta DELETE nueva no queda abierta a un cliente OAuth sin decirlo
    [Fact]
    public async Task Every_DELETE_route_has_the_rule_or_is_declared_closed_to_an_OAuth_client()
    {
        await using var host = await StartAsync();
        var granted = await GrantedAsync(host);
        var diego = await LoginAsync(host, "diego");
        await SetOutOfBandAsync(host, diego, granted, required: true, version: 1);
        var node = await FolderAsync(host, diego, ConsentFolders[granted.Diego.Value], "objetivo");
        var space = await SpaceOfAsync(host, node);

        var routes = host.Factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("DELETE") == true)
            .Select(e => (Pattern: Normalize(e.RoutePattern.RawText!), Guarded: e.Metadata.GetMetadata<OutOfBandApprovalMetadata>() is not null))
            .Where(r => r.Pattern.StartsWith("/api", StringComparison.Ordinal))
            .Distinct().OrderBy(r => r.Pattern).ToList();
        Assert.True(routes.Count > 10, $"only {routes.Count} DELETE routes found: the sweep is not seeing the Host");

        Assert.Equal(["/api/nodes/{id}", "/api/nodes/{id}/versions/{versionId}", "/api/trash/{nodeId}"], routes.Where(r => r.Guarded).Select(r => r.Pattern));

        var open = new List<string>();
        foreach (var (pattern, _) in routes.Where(r => !r.Guarded))
        {
            var path = Regex.Replace(pattern, @"\{(\w+)\}", m =>
                m.Groups[1].Value == "principalType" ? "user" :
                pattern.StartsWith("/api/spaces/{id}", StringComparison.Ordinal) ? space.ToString() :
                pattern.StartsWith("/api/nodes/{id}", StringComparison.Ordinal) && m.Groups[1].Value == "id" ? node.ToString() : Guid.NewGuid().ToString());
            using var response = await DeleteAsync(host, path, granted.Access);
            var text = await response.Content.ReadAsStringAsync();
            var code = Regex.Match(text, "\"code\":\"(\\w+)\"").Groups[1].Value;
            var closed = DeleteRoutesWithoutTheRule.TryGetValue(pattern, out var expected)
                ? code == expected
                : response.StatusCode == HttpStatusCode.Forbidden && code is "interactive_session_required" or "session_kind_not_allowed";
            if (!closed)
                open.Add($"DELETE {pattern} -> {(int)response.StatusCode} {code}");
        }

        Assert.True(open.Count == 0, "DELETE routes open to an OAuth client without the rule:\n" + string.Join("\n", open));
    }
}
