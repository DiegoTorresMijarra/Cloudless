using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace DeviceCloud.Contract.Tests.Mcp;

using Api = DeviceCloud.Agent.E2E.Api;

/// <summary>Every tool answers the same to a Token and to an OAuth grant with the same scope (issue 0295).</summary>
[Collection(McpServer.Collection)]
public sealed partial class McpCredentialContractTests(McpServer server)
{
    private const string Ok = "ok";
    private const string Pending = "approval_required";

    /// <summary>The Nodes and Jobs one credential works on. Reads use the same one for both.</summary>
    private sealed record Bench(Guid Root, Guid Folder, Guid Sub, Guid File, Guid Version, Guid OldVersion, Guid Move,
        Guid Delete, Guid Trashed, Guid Purge, Guid Device, Guid Job, int Revision, Guid Run);

    private sealed record Case(string Tool, string Expected, object? Arguments = null);

    private static List<Case> Reads(Bench b, string approvalId) =>
    [
        new("list_roots", Ok),
        new("list_children", Ok, new { nodeId = b.Folder }),
        new("get_node", Ok, new { nodeId = b.File }),
        new("search_files", Ok, new { nodeId = b.Folder, query = "a.txt" }),
        new("list_versions", Ok, new { nodeId = b.File }),
        new("storage_usage", Ok),
        new("read_text", Ok, new { nodeId = b.File }),
        new("get_metadata", Ok, new { nodeId = b.File }),
        new("backup_status", Ok),
        new("list_backup_runs", Ok, new { jobId = b.Job }),
        new("get_backup_run", Ok, new { runId = b.Run }),
        new("get_approval", Ok, new { approvalId }),
    ];

    private static List<Case> Writes(Bench b, string approvalId) =>
    [
        new("create_folder", Ok, new { parentId = b.Folder, name = "nueva" }),
        new("write_file", Ok, new { parentId = b.Folder, name = "n.txt", content = "n", encoding = "utf8", onConflict = "fail" }),
        new("move_node", Ok, new { nodeId = b.Move, newParentId = b.Sub }),
        new("restore_version", Ok, new { nodeId = b.File, versionId = b.OldVersion }),
        new("restore_from_trash", Ok, new { nodeId = b.Trashed }),
        new("cancel_approval", Ok, new { approvalId }),
        new("delete_node", Pending, new { nodeId = b.Delete }),
        new("delete_version", Pending, new { nodeId = b.File, versionId = b.Version }),
        new("purge_trash", Pending, new { nodeId = b.Purge }),
        new("set_acl", Pending, new { nodeId = b.Sub, principal = new { type = "user", name = "nadie" }, allow = new[] { "read" }, deny = Array.Empty<string>() }),
        new("issue_token", Pending, new { name = "otro", scopeNodeIds = new[] { b.Folder }, scopeActions = new[] { "read" }, expiresAt = DateTimeOffset.UtcNow.AddDays(1) }),
        new("manage_user", "user_management_not_allowed", new { operation = "create", userName = "nuevo-usuario" }),
        new("create_backup_job", Pending, new { deviceId = b.Device, name = "otro", targetFolderId = b.Folder, sources = new[] { new { name = "docs", clientPath = "/home/ana/docs" } }, schedule = McpWorld.Schedule }),
        new("update_backup_job", Pending, new { jobId = b.Job, revision = b.Revision, name = "renombrado" }),
        new("delete_backup_job", Pending, new { jobId = b.Job }),
        new("cancel_backup_run", Pending, new { runId = b.Run }),
        // Last: asking for a run changes the revision of the Job.
        new("run_backup_job", Ok, new { jobId = b.Job }),
    ];

    [Fact]
    public async Task Every_tool_answers_the_same_to_a_Token_and_to_OAuth()
    {
        var ana = await server.CreateUserAsync("ana");
        var root = await McpServer.PersonalRootAsync(ana);
        await using var token = await server.WithTokenAsync(ana, root);
        await using var oauth = await server.WithOAuthAsync(ana, root);
        var credentials = new[] { token, oauth };
        var benches = new[]
        {
            await BenchAsync(ana, token, await McpServer.FolderAsync(ana, root, "uno"), "pc-uno"),
            await BenchAsync(ana, token, await McpServer.FolderAsync(ana, root, "dos"), "pc-dos"),
        };
        // Each credential only sees its own requests.
        var pending = new string[2];
        for (var i = 0; i < 2; i++)
            pending[i] = (await credentials[i].OkAsync("delete_node", new { nodeId = benches[i].Sub })).GetProperty("approvalId").GetString()!;

        var declared = Reads(benches[0], "").Concat(Writes(benches[0], "")).Select(c => c.Tool).Order(StringComparer.Ordinal);
        Assert.Equal((await token.Client.ListToolsAsync()).Select(t => t.Name).Order(StringComparer.Ordinal), declared);

        var reads = await CompareAsync(credentials, i => Reads(benches[0], pending[i]));
        var writes = await CompareAsync(credentials, i => Writes(benches[i], pending[i]));
        string[] failures = [.. reads, .. writes];
        Assert.True(failures.Length == 0, string.Join("\n", failures));
    }

    [Theory]
    [InlineData("get_node", """{"nodeId":"x"}""")]
    [InlineData("manage_user", """{"operation":"change_role","userName":"ana"}""")]
    public async Task Invalid_arguments_are_a_tool_error_and_not_a_protocol_error(string tool, string arguments)
    {
        var ana = await server.CreateUserAsync("ana");
        await using var ai = await server.WithTokenAsync(ana, await McpServer.PersonalRootAsync(ana));

        var result = await ai.CallAsync(tool, JsonSerializer.Deserialize<JsonElement>(arguments));

        Assert.True(result.IsError);
        Assert.Equal("invalid_arguments", result.StructuredContent!.Value.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_Node_out_of_sight_answers_node_not_found_like_one_that_does_not_exist()
    {
        var ana = await server.CreateUserAsync("ana");
        var root = await McpServer.PersonalRootAsync(ana);
        var inside = await McpServer.FolderAsync(ana, root, "dentro");
        var outside = await McpServer.FolderAsync(ana, root, "fuera");
        await using var token = await server.WithTokenAsync(ana, inside);
        await using var oauth = await server.WithOAuthAsync(ana, inside);

        foreach (var ai in new[] { token, oauth })
        {
            var hidden = await ai.CallAsync("get_node", new { nodeId = outside });
            var missing = await ai.CallAsync("get_node", new { nodeId = Guid.NewGuid() });
            Assert.Equal("node_not_found", hidden.StructuredContent!.Value.GetProperty("code").GetString());
            Assert.Equal(Canonical(missing), Canonical(hidden));
        }
    }

    /// <summary>Q159: a DeviceRoot is read-only for an AI.</summary>
    [Fact]
    public async Task An_AI_cannot_write_inside_a_DeviceRoot()
    {
        var ana = await server.CreateUserAsync("ana");
        var root = await McpServer.PersonalRootAsync(ana);
        var target = await McpServer.FolderAsync(ana, root, "destino");
        await McpWorld.JobAsync(ana, (await McpWorld.DeviceAsync(ana, server.Url, "portatil")).Id, target, "copia");
        await using var token = await server.WithTokenAsync(ana, root);
        await using var oauth = await server.WithOAuthAsync(ana, root);
        var deviceRoot = (await ana.ChildrenAsync(root)).Single(c => c.GetProperty("name").GetString() == "portatil").GetProperty("id").GetGuid();
        var outside = (await McpWorld.WriteAsync(token, root, "fuera.txt", "x")).Node;

        foreach (var ai in new[] { token, oauth })
        {
            foreach (var (tool, arguments) in new (string, object)[]
            {
                ("create_folder", new { parentId = deviceRoot, name = "n" }),
                ("write_file", new { parentId = deviceRoot, name = "n.txt", content = "n", encoding = "utf8", onConflict = "fail" }),
                ("move_node", new { nodeId = outside, newParentId = deviceRoot }),
            })
            {
                var refused = await ai.CallAsync(tool, arguments);
                Assert.Equal("device_root_read_only_for_ai", refused.StructuredContent!.Value.GetProperty("code").GetString());
            }
        }

        Assert.Empty(await McpServer.NamesAsync(ana, deviceRoot));
    }

    private async Task<Bench> BenchAsync(Api ana, McpSession ai, Guid parent, string deviceName)
    {
        var folder = await McpServer.FolderAsync(ana, parent, "w");
        var sub = await McpServer.FolderAsync(ana, folder, "sub");
        var (file, first) = await McpWorld.WriteAsync(ai, folder, "a.txt", "uno");
        var (_, second) = await McpWorld.WriteAsync(ai, folder, "a.txt", "dos", "new_version");
        await McpWorld.WriteAsync(ai, folder, "a.txt", "tres", "new_version");
        var move = (await McpWorld.WriteAsync(ai, folder, "m.txt", "m")).Node;
        var delete = (await McpWorld.WriteAsync(ai, folder, "d.txt", "d")).Node;
        var trashed = (await McpWorld.WriteAsync(ai, folder, "t.txt", "t")).Node;
        var purge = (await McpWorld.WriteAsync(ai, folder, "p.txt", "p")).Node;
        await McpWorld.TrashAsync(ana, trashed);
        await McpWorld.TrashAsync(ana, purge);
        var (device, deviceToken) = await McpWorld.DeviceAsync(ana, server.Url, deviceName);
        var target = await McpServer.FolderAsync(ana, parent, "copias");
        var (job, revision) = await McpWorld.JobAsync(ana, device, target, "copia");
        var run = await McpWorld.OpenRunAsync(server.Url, deviceToken, job);
        revision = (await ana.GetAsync($"/api/backup/jobs/{job}")).GetProperty("revision").GetInt32();
        return new Bench(parent, folder, sub, file, second, first, move, delete, trashed, purge, device, job, revision, run);
    }

    private static async Task<List<string>> CompareAsync(McpSession[] credentials, Func<int, List<Case>> cases)
    {
        var failures = new List<string>();
        for (var c = 0; c < cases(0).Count; c++)
        {
            var answers = new string[2];
            for (var i = 0; i < 2; i++)
            {
                var test = cases(i)[c];
                var result = await credentials[i].CallAsync(test.Tool, test.Arguments);
                var content = result.StructuredContent;
                var outcome = result.IsError == true ? content?.GetProperty("code").GetString()
                    : content is { } json && json.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String
                        && status.GetString() == Pending ? Pending : Ok;
                if (outcome != test.Expected)
                    failures.Add($"{test.Tool} [{(i == 0 ? "token" : "oauth")}]: expected {test.Expected}, got {outcome} {content}");
                answers[i] = Canonical(result);
            }

            if (answers[0] != answers[1])
                failures.Add($"{cases(0)[c].Tool}:\n token {answers[0]}\n oauth {answers[1]}");
        }

        return failures;
    }

    /// <summary>The whole result, without what differs on every call: identifiers, instants and the nonce of read_text.</summary>
    private static string Canonical(CallToolResult result)
    {
        var json = JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions);
        json = Identifier().Replace(json, "<id>");
        json = Instant().Replace(json, "<time>");
        return Nonce().Replace(json, "DC-DATA-<nonce>");
    }

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?(Z|(\+|\\+u002B)\d\d:\d\d)?")]
    private static partial Regex Instant();

    [GeneratedRegex("DC-DATA-[A-Za-z0-9_=+/-]+")]
    private static partial Regex Nonce();
}
