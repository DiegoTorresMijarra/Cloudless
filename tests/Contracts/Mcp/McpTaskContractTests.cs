using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;

namespace DeviceCloud.Contract.Tests.Mcp;

using Api = DeviceCloud.Agent.E2E.Api;

/// <summary>Approvals delivered as MCP Tasks (issue 0307). Expiry needs an hour of real time and stays in the integration suite.</summary>
[Collection(McpServer.Collection)]
public sealed class McpTaskContractTests(McpServer server)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_task_completes_with_the_decision_of_the_person(bool approve)
    {
        var (ana, root, docs) = await WorldAsync();
        await using var ai = await server.WithTokenAsync(ana, root);

        var created = await TaskAsync(ai, "delete_node", new { nodeId = docs });
        Assert.True(created.IsTask);
        var id = created.TaskCreated!.TaskId;
        Assert.IsType<WorkingTaskResult>(await ai.Client.GetTaskAsync(id));
        if (approve) await McpWorld.ApproveAsync(ana, id);
        else await McpWorld.RejectAsync(ana, id);

        var done = Assert.IsType<CompletedTaskResult>(await ai.Client.GetTaskAsync(id));
        var result = done.Result;
        Assert.Equal(!approve, result.TryGetProperty("isError", out var error) && error.GetBoolean());
        if (!approve) Assert.Equal("approval_rejected", result.GetProperty("structuredContent").GetProperty("code").GetString());
        Assert.Equal(!approve, (await McpServer.NamesAsync(ana, root)).Contains("docs"));
        Assert.Equal("approval_not_pending", (await RefusalAsync(async () => await ai.Client.CancelTaskAsync(id))).Code);
    }

    [Fact]
    public async Task Cancelling_the_task_cancels_the_request_and_only_its_credential_sees_it()
    {
        var (ana, root, docs) = await WorldAsync();
        var (luis, luisRoot, _) = await WorldAsync();
        await using var first = await server.WithOAuthAsync(ana, root);
        await using var otherGrant = await server.WithOAuthAsync(ana, root, clientId: await server.RegisterClientAsync());
        await using var otherToken = await server.WithTokenAsync(ana, root);
        await using var stranger = await server.WithTokenAsync(luis, luisRoot);
        var id = (await TaskAsync(first, "delete_node", new { nodeId = docs })).TaskCreated!.TaskId;

        foreach (var foreign in new[] { otherGrant, otherToken, stranger })
        {
            var unknown = Guid.NewGuid().ToString();
            var missing = await RefusalAsync(async () => await foreign.Client.GetTaskAsync(unknown));
            Assert.Equal(missing, await RefusalAsync(async () => await foreign.Client.GetTaskAsync(id)));
            Assert.Equal(missing, await RefusalAsync(async () => await foreign.Client.CancelTaskAsync(id)));
        }

        Assert.IsType<WorkingTaskResult>(await first.Client.GetTaskAsync(id));
        await first.Client.CancelTaskAsync(id);

        Assert.IsType<CancelledTaskResult>(await first.Client.GetTaskAsync(id));
        Assert.Equal("cancelled", (await first.OkAsync("get_approval", new { approvalId = id })).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Only_a_request_that_declares_Tasks_and_needs_approval_gets_a_task()
    {
        var (ana, root, docs) = await WorldAsync();
        var outside = await McpServer.FolderAsync(ana, root, "fuera");
        await using var ai = await server.WithTokenAsync(ana, docs);
        await using var asking = await server.WithTokenAsync(ana, docs, oob: false, mrtr: true, confirm: false);
        var folder = await McpServer.FolderAsync(ana, docs, "sub");

        Assert.False((await TaskAsync(ai, "list_children", new { nodeId = docs })).IsTask);
        var hidden = await TaskAsync(ai, "delete_node", new { nodeId = outside });
        Assert.False(hidden.IsTask);
        Assert.Equal("node_not_found", hidden.Result!.StructuredContent!.Value.GetProperty("code").GetString());
        var confirmed = await TaskAsync(asking, "delete_node", new { nodeId = folder });
        Assert.False(confirmed.IsTask);
        Assert.Single(asking.Asked);
        Assert.Empty((await ana.GetAsync("/api/approvals")).GetProperty("items").EnumerateArray());

        // The same client, in a request whose _meta does not declare the extension.
        await TaskAsync(ai, "list_children", new { nodeId = docs });
        var plain = await ai.OkAsync("delete_node", new { nodeId = folder });
        Assert.Equal("approval_required", plain.GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_result_of_a_task_carries_no_secret()
    {
        var (ana, root, docs) = await WorldAsync();
        await using var ai = await server.WithTokenAsync(ana, root, actions: ["read"]);
        var created = await TaskAsync(ai, "issue_token",
            new { name = "hijo", scopeNodeIds = new[] { docs }, scopeActions = new[] { "read" }, expiresAt = DateTimeOffset.UtcNow.AddDays(1) });
        var id = created.TaskCreated!.TaskId;

        var shown = (await McpWorld.ApproveAsync(ana, id)).GetProperty("shownOnce").ToString();

        var done = Assert.IsType<CompletedTaskResult>(await ai.Client.GetTaskAsync(id));
        var result = done.Result.ToString();
        Assert.Contains("prefix", result, StringComparison.OrdinalIgnoreCase);
        using var secrets = JsonDocument.Parse(shown);
        foreach (var secret in secrets.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString()!.Length > 30))
            Assert.DoesNotContain(secret.Value.GetString()!, result);
    }

    private sealed record Refusal(McpErrorCode Code_, string Message, string? Code);

    private static async Task<Refusal> RefusalAsync(Func<Task> call)
    {
        var error = await Assert.ThrowsAsync<McpProtocolException>(call);
        return new(error.ErrorCode, error.Message, error.Data["code"]?.ToString());
    }

    private static ValueTask<ResultOrCreatedTask<CallToolResult>> TaskAsync(McpSession ai, string tool, object arguments) =>
        ai.Client.CallToolAsTaskAsync(new CallToolRequestParams { Name = tool, Arguments = McpSession.Arguments(arguments) });

    private async Task<(Api Ana, Guid Root, Guid Docs)> WorldAsync()
    {
        var ana = await server.CreateUserAsync("ana");
        var root = await McpServer.PersonalRootAsync(ana);
        return (ana, root, await McpServer.FolderAsync(ana, root, "docs"));
    }
}
