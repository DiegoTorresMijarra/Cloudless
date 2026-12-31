#pragma warning disable MCPEXP001 // The Tasks extension client API is experimental.
using System.Net;
using System.Text.Json.Nodes;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;

namespace S2.Spike.Tests;

/// <summary>Q114: a task only when the request declares the extension; own tasks/get and tasks/cancel.</summary>
public sealed class TasksTests : IDisposable
{
    private readonly SpikeServer server = new();

    public void Dispose() => server.Dispose();

    private static CallToolRequestParams Probe() => new() { Name = "start_approval_probe" };

    [Fact]
    public async Task WithoutTheExtensionTheToolAnswersSynchronously()
    {
        await using var client = await server.McpClientAsync(await server.AccessTokenAsync());

        var result = await client.CallToolAsync(Probe());

        var json = JsonNode.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text)!;
        Assert.Equal("approval_required", (string?)json["status"]);
        Assert.NotNull((string?)json["approvalId"]);
    }

    [Fact]
    public async Task WithTheExtensionTheToolReturnsATaskThatCanBeReadAndCancelled()
    {
        await using var client = await server.McpClientAsync(await server.AccessTokenAsync());

        var call = await client.CallToolAsTaskAsync(Probe());

        Assert.True(call.IsTask);
        var task = call.TaskCreated!;
        Assert.Equal(McpTaskStatus.Working, task.Status);
        Assert.Equal(10_000, task.PollIntervalMs);
        Assert.IsType<WorkingTaskResult>(await client.GetTaskAsync(task.TaskId));

        await client.CancelTaskAsync(task.TaskId);

        Assert.IsType<CancelledTaskResult>(await client.GetTaskAsync(task.TaskId));
    }

    [Fact]
    public async Task OtherToolsNeverBecomeATask()
    {
        await using var client = await server.McpClientAsync(await server.AccessTokenAsync());

        var call = await client.CallToolAsTaskAsync(new CallToolRequestParams
        {
            Name = "list_children",
            Arguments = new Dictionary<string, System.Text.Json.JsonElement>
            {
                ["nodeId"] = System.Text.Json.JsonSerializer.SerializeToElement("root"),
            },
        });

        Assert.False(call.IsTask);
    }

    [Fact]
    public async Task ErrorShapeOfANonCancellableTask()
    {
        var token = await server.AccessTokenAsync();
        var taskId = await CreateTaskAsync(token);
        await RpcTaskAsync(token, "tasks/cancel", taskId);

        var (response, message) = await RpcTaskAsync(token, "tasks/cancel", taskId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            """{"code":-32602,"message":"The task cannot be cancelled.","data":{"code":"approval_not_pending"}}""",
            message?["error"]?.ToJsonString());
    }

    [Fact]
    public async Task AnotherClientCannotTellATaskFromAMissingOne()
    {
        var owner = await server.AccessTokenAsync();
        var taskId = await CreateTaskAsync(owner);
        var other = await server.AccessTokenAsync();

        var (_, foreign) = await RpcTaskAsync(other, "tasks/get", taskId);
        var (_, missing) = await RpcTaskAsync(other, "tasks/get", "00000000000000000000000000000000");

        Assert.Equal(-32602, (int?)foreign?["error"]?["code"]);
        Assert.Equal(missing?["error"]?.ToJsonString(), foreign?["error"]?.ToJsonString());
    }

    [Fact]
    public async Task TaskUpdateIsNotOffered()
    {
        var token = await server.AccessTokenAsync();
        var taskId = await CreateTaskAsync(token);

        var (_, message) = await RpcTaskAsync(token, "tasks/update", taskId);

        Assert.Equal(-32601, (int?)message?["error"]?["code"]);
    }

    private async Task<string> CreateTaskAsync(string token)
    {
        var (_, message) = await server.RpcAsync(
            token, "tools/call", new JsonObject { ["name"] = "start_approval_probe" }, "start_approval_probe");
        Assert.Equal("task", (string?)message?["result"]?["resultType"]);
        return (string)message!["result"]!["taskId"]!;
    }

    private Task<(HttpResponseMessage, JsonNode?)> RpcTaskAsync(string token, string method, string taskId) =>
        server.RpcAsync(token, method, new JsonObject { ["taskId"] = taskId }, taskId);
}
