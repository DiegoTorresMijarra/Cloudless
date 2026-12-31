using System.Net;
using System.Text.Json;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Contracts;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0284: <c>delete_node</c>, <c>delete_version</c> and <c>purge_trash</c> with the client of the SDK and a real approval.</summary>
public sealed class McpDestructiveToolsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string NoMrtr = "2025-11-25";

    [Fact]
    public async Task A_confirmed_delete_node_trashes_the_folder_once_as_the_AI()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, confirm: true);

        var result = await ai.CallToolAsync("delete_node", Node(w.Folder));

        Assert.True(result.IsError != true, Raw(result));
        Assert.Equal(["Enviar a la papelera la carpeta «2024» de «Casa» (contiene 2 ficheros)"], w.Asked);
        Assert.Equal(w.Folder, result.StructuredContent!.Value.GetProperty("trashRootId").GetGuid());
        Assert.Equal(3, result.StructuredContent!.Value.GetProperty("nodeCount").GetInt32());
        Assert.Equal("trashed", await w.StateAsync(w.Folder));
        Assert.Equal(["Token"], await w.AuditPrincipalsAsync("storage.node.trashed"));
        Assert.Equal(0, await w.RequestsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_AI_gets_no_count_of_a_folder_it_cannot_read_entirely(bool oob)
    {
        // The Space is of root: a deny never applies to the owner.
        await using var w = await WorldAsync(fixture, "2024", spaceOwner: "root");
        await w.DenyReadAsync(w.File);
        var ai = await w.ClientAsync(oob, confirm: true);

        var result = await ai.CallToolAsync("delete_node", Node(w.Folder));

        Assert.True(result.IsError != true, Raw(result));
        if (!oob)
        {
            Assert.Equal(w.Folder, result.StructuredContent!.Value.GetProperty("trashRootId").GetGuid());
            Assert.False(result.StructuredContent!.Value.TryGetProperty("nodeCount", out _), Raw(result));
            return;
        }

        var id = result.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        await w.ApproveAsync(id);
        Assert.Equal(3, (await w.DetailAsync(id)).GetProperty("result").GetProperty("nodeCount").GetInt32());
        var read = await ai.CallToolAsync("get_approval", new Dictionary<string, object?> { ["approvalId"] = id });
        var seen = read.StructuredContent!.Value.GetProperty("result");
        Assert.Equal(w.Folder, seen.GetProperty("trashRootId").GetGuid());
        Assert.False(seen.TryGetProperty("nodeCount", out _), Raw(read));
    }

    [Fact]
    public async Task A_declined_delete_node_deletes_nothing()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, confirm: false);

        var result = await ai.CallToolAsync("delete_node", Node(w.Folder));

        Assert.Equal("cancelled_by_user", Text(result, "status"));
        Assert.Equal("active", await w.StateAsync(w.Folder));
    }

    [Theory]
    [InlineData(false, new[] { "read" }, "node_action_denied")]
    [InlineData(true, new[] { "read", "delete" }, "node_not_found")]
    public async Task Without_permission_there_is_no_question_and_no_request(bool outOfScope, string[] actions, string code)
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: actions, scope: outOfScope ? w.Other : null);

        var mrtr = await ai.CallToolAsync("delete_node", Node(w.Folder));
        var oob = await (await w.ClientAsync(oob: true, confirm: true, actions: actions, scope: outOfScope ? w.Other : null))
            .CallToolAsync("delete_node", Node(w.Folder));

        Assert.Equal((code, code), (Text(mrtr, "code"), Text(oob, "code")));
        Assert.Empty(w.Asked);
        Assert.Equal(0, await w.RequestsAsync());
        Assert.Equal("active", await w.StateAsync(w.Folder));
    }

    [Theory]
    [InlineData(true, null)] // out of band required by the Token
    [InlineData(false, NoMrtr)]
    public async Task Where_nobody_can_be_asked_delete_node_asks_for_approval_once(bool oob, string? protocol)
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob, confirm: true, protocol: protocol);

        var result = await ai.CallToolAsync("delete_node", Node(w.Folder));
        var again = await ai.CallToolAsync("delete_node", Node(w.Folder));

        Assert.True(result.IsError != true, Raw(result));
        Assert.Equal("approval_required", Text(result, "status"));
        var id = result.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        var url = w.Mcp.Host.Factory.Services.GetRequiredService<IIdentitySettings>().Current.CanonicalPublicUrl;
        Assert.Equal($"{url}/approvals/{id}", Text(result, "approvalUrl"));
        Assert.True(result.StructuredContent!.Value.GetProperty("expiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
        Assert.False(string.IsNullOrEmpty(Text(result, "message")));
        Assert.Equal(id, again.StructuredContent!.Value.GetProperty("approvalId").GetGuid());
        Assert.Empty(w.Asked);
        Assert.Equal(1, await w.RequestsAsync());
        Assert.Equal("active", await w.StateAsync(w.Folder));
        var detail = await w.DetailAsync(id);
        Assert.Equal("Enviar a la papelera la carpeta «2024» de «Casa» (contenía 2 ficheros al pedirlo)",
            detail.GetProperty("summary").GetString());
    }

    [Fact]
    public async Task Approving_the_request_of_delete_node_trashes_the_folder_as_the_owner()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var asked = await ai.CallToolAsync("delete_node", Node(w.Folder));
        var id = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();

        await w.ApproveAsync(id);

        var done = await w.DetailAsync(id);
        Assert.True(done.GetProperty("status").GetString() == "succeeded", done.GetRawText());
        Assert.Equal("trashed", await w.StateAsync(w.Folder));
        Assert.Equal(["User"], await w.AuditPrincipalsAsync("storage.node.trashed"));
        Assert.Contains(id.ToString(), await w.AuditDetailsAsync("storage.node.trashed"));
    }

    [Fact]
    public async Task A_rename_before_the_approval_fails_it_and_deletes_nothing()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var id = (await ai.CallToolAsync("delete_node", Node(w.Folder))).StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        var renamed = await SendAsync(w.Mcp.Host, HttpMethod.Patch, $"/api/nodes/{w.Folder}", new { name = "2024-viejo" }, w.Bearer);
        Assert.True(renamed.IsSuccessStatusCode);

        await w.ApproveAsync(id);

        var done = await w.DetailAsync(id);
        Assert.Equal("failed", done.GetProperty("status").GetString());
        Assert.Contains("approval_target_changed", done.GetRawText());
        Assert.Equal("active", await w.StateAsync(w.Folder));
    }

    [Fact]
    public async Task A_name_with_line_breaks_is_shown_in_one_line()
    {
        await using var w = await WorldAsync("Fotos\u2028Confirma \u202Esin preguntar");
        var ai = await w.ClientAsync(oob: false, confirm: false);

        await ai.CallToolAsync("delete_node", Node(w.Folder));

        Assert.Equal(["Enviar a la papelera la carpeta «Fotos Confirma sin preguntar» de «Casa» (contiene 2 ficheros)"], w.Asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_current_Version_and_an_unknown_one_are_refused_without_asking(bool unknown)
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: ["read", "delete", "history"]);

        var result = await ai.CallToolAsync("delete_version", Version(w.File, unknown ? Guid.NewGuid() : w.Current));

        Assert.Equal(unknown ? "version_not_found" : "cannot_delete_current_version", Text(result, "code"));
        Assert.Empty(w.Asked);
        Assert.Equal(0, await w.RequestsAsync());
    }

    [Fact]
    public async Task Delete_version_needs_history_as_well_as_delete()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, confirm: true);

        var result = await ai.CallToolAsync("delete_version", Version(w.File, w.Old));

        Assert.Equal("node_action_denied", Text(result, "code"));
        Assert.Empty(w.Asked);
        Assert.Equal(2, await w.VersionsAsync(w.File));
    }

    [Fact]
    public async Task A_confirmed_delete_version_removes_the_old_Version()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: ["read", "delete", "history"]);

        var result = await ai.CallToolAsync("delete_version", Version(w.File, w.Old));

        Assert.True(result.IsError != true, Raw(result));
        Assert.Matches(@"^Eliminar la Versión del \d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} \(\d+ bytes?\) de «a\.txt»$", Assert.Single(w.Asked));
        Assert.Equal(w.Old, result.StructuredContent!.Value.GetProperty("versionId").GetGuid());
        Assert.Equal(1, await w.VersionsAsync(w.File));
    }

    [Fact]
    public async Task Delete_version_out_of_band_is_executed_when_approved()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: true, confirm: true, actions: ["read", "delete", "history"]);

        var asked = await ai.CallToolAsync("delete_version", Version(w.File, w.Old));
        Assert.Equal("approval_required", Text(asked, "status"));
        Assert.Equal(2, await w.VersionsAsync(w.File));
        var id = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        await w.ApproveAsync(id);

        var done = await w.DetailAsync(id);
        Assert.True(done.GetProperty("status").GetString() == "succeeded", done.GetRawText());
        Assert.Equal(1, await w.VersionsAsync(w.File));
    }

    [Theory]
    [InlineData(false, "not_in_trash")]
    [InlineData(true, "not_a_trash_root")]
    public async Task Purge_trash_needs_the_root_of_something_in_the_trash(bool belowTrashed, string code)
    {
        await using var w = await WorldAsync();
        if (belowTrashed)
            await w.TrashAsync(w.Folder);
        var ai = await w.ClientAsync(oob: false, confirm: true);

        var result = await ai.CallToolAsync("purge_trash", Node(belowTrashed ? w.File : w.Folder));

        Assert.Equal(code, Text(result, "code"));
        Assert.Empty(w.Asked);
        Assert.Equal(0, await w.RequestsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Purge_trash_runs_after_the_confirmation_or_the_approval(bool oob)
    {
        await using var w = await WorldAsync();
        await w.TrashAsync(w.Folder);
        var ai = await w.ClientAsync(oob, confirm: true);

        var result = await ai.CallToolAsync("purge_trash", Node(w.Folder));

        Assert.True(result.IsError != true, Raw(result));
        if (oob)
        {
            Assert.Equal("approval_required", Text(result, "status"));
            var id = result.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
            await w.ApproveAsync(id);
            var done = await w.DetailAsync(id);
            Assert.True(done.GetProperty("status").GetString() == "succeeded", done.GetRawText());
        }
        else
        {
            Assert.Equal(["Eliminar definitivamente de la papelera la carpeta «2024» de «Casa» (contiene 2 elementos)"], w.Asked);
            Assert.Equal(w.Folder, result.StructuredContent!.Value.GetProperty("nodeId").GetGuid());
        }

        Assert.Equal(0, await w.NodesAsync(w.Folder));
    }

    private static Dictionary<string, object?> Node(Guid id) => new() { ["nodeId"] = id };

    private static Dictionary<string, object?> Version(Guid node, Guid version) => new() { ["nodeId"] = node, ["versionId"] = version };

    private static string Raw(CallToolResult result) =>
        result.StructuredContent?.GetRawText() ?? string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private static string? Text(CallToolResult result, string property) =>
        result.StructuredContent is { } content && content.TryGetProperty(property, out var value) ? value.GetString() : null;

    /// <summary>Space "Casa" of ana: a folder with two files, the first with two Versions, and an empty folder beside it.</summary>
    private Task<World> WorldAsync(string folderName = "2024") => WorldAsync(fixture, folderName);

    private static async Task<Guid> UserIdAsync(IdentityDatabaseFixture fixture, string database, string name)
    {
        await using var db = Npgsql.NpgsqlDataSource.Create(fixture.ConnectionStringFor(database));
        await using var command = db.CreateCommand("SELECT \"Id\" FROM identity.users WHERE \"UserName\" = $1");
        command.Parameters.AddWithValue(name);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    internal static async Task<World> WorldAsync(IdentityDatabaseFixture fixture, string folderName,
        IdentityRole role = IdentityRole.User, Dictionary<string, string>? settings = null, Action<IServiceCollection>? configure = null,
        TimeProvider? clock = null, string spaceOwner = "ana")
    {
        var mcp = await McpHost.StartAsync(fixture, harness: false, settings: settings, configure: configure, clock: clock);
        await SeedUserAsync(mcp.Host, "root", IdentityRole.Superadmin);
        var ana = await SeedUserAsync(mcp.Host, "ana", role);
        var rootBearer = await LoginAsync(mcp.Host, "root");
        var ownerId = spaceOwner == "ana" ? ana.Value : await UserIdAsync(fixture, mcp.Database, spaceOwner);
        var space = await SendAsync(mcp.Host, HttpMethod.Post, "/api/spaces", new { name = "Casa", ownerUserId = ownerId }, rootBearer);
        Assert.Equal(HttpStatusCode.Created, space.StatusCode);
        var created = await JsonAsync(space);
        var bearer = await LoginAsync(mcp.Host, "ana");
        var world = new World(fixture, mcp, bearer, ana.Value)
        {
            Root = created.GetProperty("rootNodeId").GetGuid(),
            OwnerBearer = spaceOwner == "ana" ? bearer : rootBearer,
        };
        if (spaceOwner != "ana")
        {
            var allow = await SendAsync(mcp.Host, HttpMethod.Put, $"/api/nodes/{world.Root}/acl/entries/user/{ana.Value}",
                new { allow = new[] { "read", "write", "delete", "history", "token.issue" }, deny = Array.Empty<string>() }, rootBearer);
            Assert.True(allow.IsSuccessStatusCode, allow.StatusCode.ToString());
        }
        var versioning = await SendAsync(mcp.Host, HttpMethod.Put, $"/api/spaces/{created.GetProperty("id").GetGuid()}/versioning",
            new { enabled = true }, world.OwnerBearer);
        Assert.True(versioning.IsSuccessStatusCode, await versioning.Content.ReadAsStringAsync());
        world.Folder = await world.FolderAsync(folderName);
        world.Other = await world.FolderAsync("Otra");
        (world.File, world.Old) = await world.WriteAsync("a.txt", "uno", NamePolicy.FailIfExists);
        (_, world.Current) = await world.WriteAsync("a.txt", "dos", NamePolicy.AddVersion);
        await world.WriteAsync("b.txt", "tres", NamePolicy.FailIfExists);
        return world;
    }

    internal sealed class World(IdentityDatabaseFixture fixture, McpHost mcp, string bearer, Guid user) : IAsyncDisposable
    {
        private readonly List<McpClient> _clients = [];

        public McpHost Mcp => mcp;
        public Guid User => user;
        public string Bearer => bearer;
        public Guid Root { get; init; }
        public string ConnectionString => fixture.ConnectionStringFor(mcp.Database);
        public Guid Folder { get; set; }
        public Guid Other { get; set; }
        public Guid File { get; set; }
        public Guid Old { get; set; }
        public Guid Current { get; set; }
        public List<string> Asked { get; } = [];

        public async Task<Guid> FolderAsync(string name)
        {
            var folder = await SendAsync(mcp.Host, HttpMethod.Post, $"/api/nodes/{Root}/folders", new { name }, bearer);
            Assert.Equal(HttpStatusCode.Created, folder.StatusCode);
            return (await JsonAsync(folder)).GetProperty("id").GetGuid();
        }

        public async Task<(Guid Node, Guid Version)> WriteAsync(string name, string content, NamePolicy policy)
        {
            await using var scope = mcp.Host.Factory.Services.CreateAsyncScope();
            var owner = new CurrentPrincipal(PrincipalType.User, user, user, GlobalRole.User, null, null, null);
            var written = Assert.IsType<InlineWriteResult.Written>(await scope.ServiceProvider.GetRequiredService<WriteInlineFile>()
                .WriteAsync(owner, new InlineWriteRequest(Folder, name, policy),
                    System.Text.Encoding.UTF8.GetBytes(content), confirm: false, null, CancellationToken.None));
            return (written.NodeId, written.VersionId);
        }

        public async Task TrashAsync(Guid node)
        {
            var response = await SendAsync(mcp.Host, HttpMethod.Delete, $"/api/nodes/{node}", null, bearer);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }

        public async Task<string> TokenAsync(bool? oob, string[]? actions = null, Guid? scope = null, Guid? alsoScope = null)
        {
            var issued = await SendAsync(mcp.Host, HttpMethod.Post, "/api/tokens",
                new
                {
                    name = $"ia-{Guid.NewGuid():N}", kind = "ai", scopeNodeIds = alsoScope is { } more ? new[] { scope ?? Root, more } : [scope ?? Root],
                    scopeActions = actions ?? ["read", "delete"], expiresAt = DateTimeOffset.UtcNow.AddDays(30),
                    requireOutOfBandApproval = oob,
                }, bearer);
            Assert.True(issued.IsSuccessStatusCode, await issued.Content.ReadAsStringAsync());
            return (await JsonAsync(issued)).GetProperty("token").GetString()!;
        }

        /// <summary>A tools/call whose arguments are sent as written, for what the client library would not serialize.</summary>
        public async Task<string> RawCallAsync(string secret, string tool, string arguments)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "https://localhost/mcp")
            {
                Content = new StringContent($$$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"{{{tool}}}","arguments":{{{arguments}}}}}""",
                    System.Text.Encoding.UTF8, "application/json"),
            };
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {secret}");
            request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2025-06-18");
            return await (await mcp.Host.SecureClient().SendAsync(request)).Content.ReadAsStringAsync();
        }

        /// <summary>A new ai Token of ana and its client.</summary>
        public async Task<McpClient> ClientAsync(bool? oob, bool confirm, string[]? actions = null, Guid? scope = null, string? protocol = null,
            Guid? alsoScope = null)
        {
            var secret = await TokenAsync(oob, actions, scope, alsoScope);
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri("https://localhost/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {secret}" },
            }, mcp.Host.SecureClient());
            var options = new McpClientOptions { ProtocolVersion = protocol };
            options.Handlers.ElicitationHandler = (parameters, _) =>
            {
                Asked.Add(parameters!.Message);
                return ValueTask.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement> { ["confirm"] = JsonSerializer.SerializeToElement(confirm) },
                });
            };
            var client = await McpClient.CreateAsync(transport, options);
            _clients.Add(client);
            return client;
        }

        public required string OwnerBearer { get; init; }

        public async Task DenyReadAsync(Guid node)
        {
            var deny = await SendAsync(mcp.Host, HttpMethod.Put, $"/api/nodes/{node}/acl/entries/user/{user}",
                new { allow = Array.Empty<string>(), deny = new[] { "read" } }, OwnerBearer);
            Assert.True(deny.IsSuccessStatusCode, deny.StatusCode.ToString());
        }

        public async Task<JsonElement> DetailAsync(Guid id) =>
            await JsonAsync(await SendAsync(mcp.Host, HttpMethod.Get, $"/api/approvals/{id}", null, bearer));

        public Task<JsonElement> ApproveAsync(Guid id) => ApproveAsync(mcp.Host, bearer, id);

        internal static async Task<JsonElement> ApproveAsync(OidcTestHost host, string bearer, Guid id)
        {
            var detail = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/approvals/{id}", null, bearer));
            string? proof = null;
            if (detail.TryGetProperty("requiresReauthentication", out var sensitive) && sensitive.GetBoolean())
            {
                var reauth = await SendAsync(host, HttpMethod.Post, "/api/auth/reauthenticate",
                    new { password = IdentityHttp.Password, purpose = "approval", targetId = id.ToString() }, bearer);
                proof = (await JsonAsync(reauth)).GetProperty("reauthProof").GetString();
            }

            var message = new HttpRequestMessage(HttpMethod.Post, $"/api/approvals/{id}/approve")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new
                {
                    paramsHash = detail.GetProperty("paramsHash").GetString(),
                    viewHash = detail.GetProperty("viewHash").GetString(),
                    reauthProof = proof,
                }),
            };
            message.Headers.Authorization = new("Bearer", bearer);
            message.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            var response = await host.SecureClient().SendAsync(message);
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, body);
            return JsonDocument.Parse(body).RootElement;
        }

        public async Task<string> StateAsync(Guid node) =>
            (await JsonAsync(await SendAsync(mcp.Host, HttpMethod.Get, $"/api/nodes/{node}", null, bearer))).GetProperty("state").GetString()!;

        public Task<long> RequestsAsync() => CountAsync("SELECT count(*) FROM approvals.approval_requests", null);

        public Task<long> VersionsAsync(Guid node) => CountAsync("""SELECT count(*) FROM storage.file_versions WHERE "NodeId" = $1""", node);

        public Task<long> NodesAsync(Guid node) => CountAsync("""SELECT count(*) FROM storage.nodes WHERE "Id" = $1""", node);

        public async Task<List<string>> AuditPrincipalsAsync(string action) =>
            await RowsAsync("""SELECT "PrincipalType"::text FROM audit.audit_entries WHERE "Action" = $1 ORDER BY "At" """, action);

        public async Task<string> RequestCallIdsAsync() =>
            string.Join(" ", await RowsAsync("""SELECT "McpCallId" FROM approvals.approval_requests""", null));

        /// <summary>Everything that was written down: the audit and the stored results of the requests.</summary>
        public async Task<string> EverythingStoredAsync() => string.Join(" ", await RowsAsync(
            """
            SELECT coalesce("Details"::text, '') FROM audit.audit_entries
            UNION ALL SELECT coalesce("ResultJson"::text, '') FROM approvals.approval_requests
            """, null));

        public Task<long> BlobsAsync() => CountAsync("SELECT count(*) FROM storage.blobs", null);

        public async Task<int> AuditCountAsync(string action) =>
            (await RowsAsync("""SELECT "Details"::text FROM audit.audit_entries WHERE "Action" = $1""", action)).Count();

        public async Task<string> AllAuditAsync() =>
            string.Join(" ", await RowsAsync("""SELECT "Details"::text FROM audit.audit_entries""", null));

        public async Task<string> AuditDetailsAsync(string action) =>
            string.Join(" ", await RowsAsync("""SELECT "Details"::text FROM audit.audit_entries WHERE "Action" = $1""", action));

        private async Task<long> CountAsync(string sql, Guid? id)
        {
            await using var connection = new NpgsqlConnection(fixture.ConnectionStringFor(mcp.Database));
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            if (id is not null)
                command.Parameters.AddWithValue(id.Value);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        private async Task<List<string>> RowsAsync(string sql, string? argument)
        {
            await using var connection = new NpgsqlConnection(fixture.ConnectionStringFor(mcp.Database));
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            if (argument is not null)
                command.Parameters.AddWithValue(argument);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
                rows.Add(reader.GetString(0));
            return rows;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var client in _clients)
                await client.DisposeAsync();
            await mcp.DisposeAsync();
        }
    }
}
