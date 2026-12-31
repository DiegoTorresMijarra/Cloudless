using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using static DeviceCloud.Integration.Tests.Mcp.McpDestructiveToolsTests;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

#pragma warning disable MCPEXP001, MCPEXP002 // Tasks are experimental in the SDK.

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0307: an approval request seen as an MCP task by the client that declares the extension.</summary>
public sealed class McpTasksTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task An_approval_is_returned_as_a_task_and_completes_when_the_owner_approves()
    {
        await using var w = await WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);

        var created = await CallAsync(ai, "delete_node", Node(w.Folder));

        Assert.True(created.IsTask, Raw(created.Result));
        var task = created.TaskCreated!;
        Assert.Equal(McpTaskStatus.Working, task.Status);
        Assert.Equal(10_000, task.PollIntervalMs);
        Assert.True(await DeliveredAsTaskAsync(w, task.TaskId));
        var called = JsonDocument.Parse(await w.AuditDetailsAsync("mcp.tool.called")).RootElement.GetProperty("data");
        Assert.Equal("true", called.GetProperty("asTask").GetString());
        Assert.Equal("approval_requested", called.GetProperty("outcome").GetString());
        Assert.Equal(task.TaskId, called.GetProperty("approvalId").GetString());

        var working = Assert.IsType<WorkingTaskResult>(await ai.GetTaskAsync(task.TaskId));
        Assert.EndsWith($"/approvals/{task.TaskId}", working.Meta!["approvalUrl"]!.GetValue<string>());
        Assert.Contains("aprobación", working.StatusMessage);

        await w.ApproveAsync(Guid.Parse(task.TaskId));
        var done = Assert.IsType<CompletedTaskResult>(await ai.GetTaskAsync(task.TaskId));
        var read = await ai.CallToolAsync("get_approval", new Dictionary<string, object?> { ["approvalId"] = task.TaskId });

        Assert.False(done.Result.TryGetProperty("isError", out var error) && error.GetBoolean(), done.Result.GetRawText());
        Assert.Equal(read.StructuredContent!.Value.GetRawText(), done.Result.GetProperty("structuredContent").GetRawText());
        Assert.Equal("trashed", await w.StateAsync(w.Folder));
        // Reading a task is not audited.
        Assert.Equal(2, (await w.AuditPrincipalsAsync("mcp.tool.called")).Count);
    }

    [Theory]
    [InlineData("rejected", "approval_rejected")]
    [InlineData("expired", "approval_expired")]
    [InlineData("interrupted", "approval_interrupted")]
    public async Task A_task_that_will_not_run_is_completed_with_an_error(string end, string code)
    {
        await using var w = await WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var id = await TaskAsync(ai, w.Folder);

        await EndAsync(w, id, end);
        var done = Assert.IsType<CompletedTaskResult>(await ai.GetTaskAsync(id));

        Assert.True(done.Result.GetProperty("isError").GetBoolean(), done.Result.GetRawText());
        Assert.Equal(code, done.Result.GetProperty("structuredContent").GetProperty("code").GetString());
        Assert.DoesNotContain("decidedBy", done.Result.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_client_cancels_its_pending_task()
    {
        await using var w = await WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var id = await TaskAsync(ai, w.Folder);

        await ai.CancelTaskAsync(id);

        Assert.IsType<CancelledTaskResult>(await ai.GetTaskAsync(id));
        Assert.Equal("cancelled", (await w.DetailAsync(Guid.Parse(id))).GetProperty("status").GetString());
        Assert.Equal(["Token"], await w.AuditPrincipalsAsync("approvals.request.cancelled"));
    }

    [Theory]
    [InlineData("executing")]
    [InlineData("succeeded")]
    [InlineData("rejected")]
    [InlineData("expired")]
    public async Task A_task_that_is_not_pending_cannot_be_cancelled(string end)
    {
        await using var w = await WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var id = await TaskAsync(ai, w.Folder);
        await EndAsync(w, id, end);
        var before = await ColumnsAsync(w, id);

        var refused = await Assert.ThrowsAsync<McpProtocolException>(async () => await ai.CancelTaskAsync(id));

        Assert.Equal(McpErrorCode.InvalidParams, refused.ErrorCode);
        Assert.Contains("The task cannot be cancelled.", refused.Message);
        Assert.Equal("approval_not_pending", refused.Data["code"]?.ToString());
        Assert.Equal(before, await ColumnsAsync(w, id));
        Assert.Empty(await w.AuditPrincipalsAsync("approvals.request.cancelled"));
    }

    [Fact]
    public async Task For_another_Token_the_task_does_not_exist()
    {
        await using var w = await WorldAsync(fixture, "2024");
        var id = await TaskAsync(await w.ClientAsync(oob: true, confirm: true), w.Folder);
        var other = await w.ClientAsync(oob: true, confirm: true);

        var unknown = Guid.NewGuid().ToString();
        var read = await ErrorAsync(async () => await other.GetTaskAsync(id));
        var cancel = await ErrorAsync(async () => await other.CancelTaskAsync(id));

        Assert.Equal(McpErrorCode.InvalidParams, read.Code);
        Assert.Equal(await ErrorAsync(async () => await other.GetTaskAsync(unknown)), read);
        Assert.Equal(await ErrorAsync(async () => await other.CancelTaskAsync(unknown)), cancel);
        Assert.Equal(read, cancel);
        Assert.Equal(read, await ErrorAsync(async () => await other.GetTaskAsync("not-an-id")));
        Assert.Equal("pending", (await w.DetailAsync(Guid.Parse(id))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_validation_error_is_a_normal_result_without_a_task()
    {
        await using var w = await WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true, scope: w.Other);

        var answer = await CallAsync(ai, "delete_node", Node(w.Folder));

        Assert.False(answer.IsTask);
        Assert.Equal("node_not_found", Text(answer.Result, "code"));
        Assert.Equal(0, await w.RequestsAsync());
        Assert.DoesNotContain("asTask", await w.AuditDetailsAsync("mcp.tool.called"));
    }

    [Fact]
    public async Task Without_the_extension_in_that_request_there_is_no_task()
    {
        await using var w = await WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var id = await TaskAsync(ai, w.Folder);

        var plain = await ai.CallToolAsync("delete_node", Node(w.Other));

        Assert.Equal("approval_required", Text(plain, "status"));
        var other = plain.StructuredContent!.Value.GetProperty("approvalId").GetGuid().ToString();
        Assert.False(await DeliveredAsTaskAsync(w, other));
        // A request that was never a task is not one, not even when the same call declares the extension.
        var again = await CallAsync(ai, "delete_node", Node(w.Other));
        Assert.False(again.IsTask);
        Assert.Equal(other, again.Result!.StructuredContent!.Value.GetProperty("approvalId").GetGuid().ToString());
        await Assert.ThrowsAsync<McpProtocolException>(async () => await ai.GetTaskAsync(other));
        await Assert.ThrowsAsync<McpProtocolException>(async () => await ai.CancelTaskAsync(other));
        Assert.Equal("pending", (await w.DetailAsync(Guid.Parse(other))).GetProperty("status").GetString());
        // And the one that was is the same task when asked for again.
        var repeated = await CallAsync(ai, "delete_node", Node(w.Folder));
        Assert.True(repeated.IsTask);
        Assert.Equal(id, repeated.TaskCreated!.TaskId);
    }

    [Fact]
    public async Task A_tool_that_ends_without_a_request_stays_synchronous()
    {
        await using var w = await WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: false, confirm: true);

        var list = await CallAsync(ai, "list_children", new() { ["folderId"] = w.Root });
        var confirmed = await CallAsync(ai, "delete_node", Node(w.Folder));

        Assert.False(list.IsTask);
        Assert.False(confirmed.IsTask, confirmed.TaskCreated?.TaskId);
        Assert.Equal("trashed", await w.StateAsync(w.Folder));
        Assert.Equal(0, await w.RequestsAsync());
    }

    [Fact]
    public async Task The_result_of_a_task_carries_no_secret()
    {
        await using var w = await WorldAsync(fixture, "2024", IdentityRole.Admin);
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var token = await CallAsync(ai, "issue_token", new()
        {
            ["name"] = "galeria", ["scopeNodeIds"] = new[] { w.Folder }, ["scopeActions"] = new[] { "read" },
            ["expiresAt"] = DateTimeOffset.UtcNow.AddDays(10),
        });
        var user = await CallAsync(ai, "manage_user",
            new() { ["operation"] = "create", ["userName"] = "nuevo", ["displayName"] = "Nuevo" });
        Assert.True(token.IsTask && user.IsTask);

        var secret = (await w.ApproveAsync(Guid.Parse(token.TaskCreated!.TaskId))).GetProperty("shownOnce").GetProperty("secret").GetString()!;
        var link = (await w.ApproveAsync(Guid.Parse(user.TaskCreated!.TaskId))).GetProperty("shownOnce").GetProperty("url").GetString()!;
        var issued = Assert.IsType<CompletedTaskResult>(await ai.GetTaskAsync(token.TaskCreated.TaskId));
        var invited = Assert.IsType<CompletedTaskResult>(await ai.GetTaskAsync(user.TaskCreated.TaskId));

        Assert.DoesNotContain(secret, issued.Result.GetRawText());
        Assert.DoesNotContain(link[(link.LastIndexOfAny(['=', '/', '#']) + 1)..], invited.Result.GetRawText());
    }

    [Fact]
    public async Task A_pending_task_is_still_answered_after_a_restart()
    {
        await using var w = await WorldAsync(fixture, "2024");
        var issued = await SendAsync(w.Mcp.Host, HttpMethod.Post, "/api/tokens", new
        {
            name = "ia", kind = "ai", scopeNodeIds = new[] { w.Root }, scopeActions = new[] { "read", "delete" },
            expiresAt = DateTimeOffset.UtcNow.AddDays(30), requireOutOfBandApproval = true,
        }, w.Bearer);
        var secret = (await JsonAsync(issued)).GetProperty("token").GetString()!;
        string id;
        await using (var first = await ConnectAsync(w.Mcp, secret))
            id = await TaskAsync(first, w.Folder);

        await using var restarted = await McpHost.StartAsync(fixture, harness: false, database: w.Mcp.Database);
        await using var second = await ConnectAsync(restarted, secret);

        Assert.IsType<WorkingTaskResult>(await second.GetTaskAsync(id));
    }

    [Fact]
    public async Task The_switch_cuts_tasks_too()
    {
        await using var w = await WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var id = await TaskAsync(ai, w.Folder);
        var edit = new HttpRequestMessage(HttpMethod.Put, "/api/admin/settings/Mcp:Enabled")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { value = false }),
        };
        edit.Headers.Authorization = new("Bearer", await LoginAsync(w.Mcp.Host, "root"));
        edit.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        var edited = await w.Mcp.Host.SecureClient().SendAsync(edit);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        var read = await Assert.ThrowsAnyAsync<Exception>(async () => await ai.GetTaskAsync(id));
        var cancel = await Assert.ThrowsAnyAsync<Exception>(async () => await ai.CancelTaskAsync(id));

        Assert.Contains("404", read.ToString() + cancel);
        Assert.Equal("pending", (await w.DetailAsync(Guid.Parse(id))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Reading_a_task_takes_a_slot_of_the_concurrent_calls_of_the_credential()
    {
        var gate = new Gate();
        await using var w = await WorldAsync(fixture, "2024",
            settings: new() { ["Mcp:MaxConcurrentCallsPerCredential"] = "1" },
            configure: services =>
            {
                var real = services.Single(s => s.ServiceType == typeof(IApprovalsFacade));
                services.Remove(real);
                services.Add(new ServiceDescriptor(typeof(IApprovalsFacade), provider => new GatedFacade(
                    (IApprovalsFacade)ActivatorUtilities.CreateInstance(provider, real.ImplementationType!), gate), real.Lifetime));
            });
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var id = await TaskAsync(ai, w.Folder);
        gate.Closed = true;
        var held = ai.GetTaskAsync(id).AsTask();
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var refused = await ErrorAsync(async () => await ai.GetTaskAsync(id));
        gate.Release.SetResult();
        await held;

        Assert.Equal("rate_limited", refused.Data);
        Assert.Contains("concurrent_calls_per_credential", await w.AuditDetailsAsync("mcp.rate_limited"));
        Assert.IsType<WorkingTaskResult>(await ai.GetTaskAsync(id));
    }

    [Fact]
    public async Task Tasks_update_is_not_a_method()
    {
        await using var w = await WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var id = await TaskAsync(ai, w.Folder);

        // The SDK answers an unknown method with HTTP 404 and the JSON-RPC error in the body, which the client surfaces as is.
        var refused = await Assert.ThrowsAsync<HttpRequestException>(async () => await ai.SendRequestAsync(new JsonRpcRequest
        {
            Method = "tasks/update",
            Params = new JsonObject { ["taskId"] = id, ["inputResponses"] = new JsonObject() },
        }));

        Assert.Contains("\"code\":-32601", refused.Message);
    }

    private sealed class Gate
    {
        public volatile bool Closed;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class GatedFacade(IApprovalsFacade real, Gate gate) : IApprovalsFacade
    {
        public Task<RequestApprovalResult> RequestAsync(CurrentPrincipal requester, string operation, JsonElement parameters,
            string? mcpCallId, CancellationToken ct, bool deliverAsTask = false, Func<CancellationToken, Task>? beforePrepare = null) =>
            real.RequestAsync(requester, operation, parameters, mcpCallId, ct, deliverAsTask, beforePrepare);

        public async Task<RequesterApproval?> GetForRequesterAsync(CurrentPrincipal requester, Guid approvalId, CancellationToken ct)
        {
            if (gate.Closed)
            {
                gate.Entered.TrySetResult();
                await gate.Release.Task;
            }

            return await real.GetForRequesterAsync(requester, approvalId, ct);
        }

        public Task<CancelResult> CancelByRequesterAsync(CurrentPrincipal requester, Guid approvalId, CancellationToken ct) =>
            real.CancelByRequesterAsync(requester, approvalId, ct);

        public Task<string> IssueConfirmationAsync(CurrentPrincipal requester, string tool, string paramsHash, CancellationToken ct) =>
            real.IssueConfirmationAsync(requester, tool, paramsHash, ct);

        public Task<ConfirmationRedemption> RedeemConfirmationAsync(CurrentPrincipal requester, string tool, string paramsHash,
            string token, CancellationToken ct) => real.RedeemConfirmationAsync(requester, tool, paramsHash, token, ct);
    }

    private static async Task<McpClient> ConnectAsync(McpHost mcp, string secret) =>
        await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("https://localhost/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {secret}" },
        }, mcp.Host.SecureClient()));

    private static ValueTask<ResultOrCreatedTask<CallToolResult>> CallAsync(McpClient ai, string tool,
        Dictionary<string, object?> arguments) =>
        ai.CallToolAsTaskAsync(new CallToolRequestParams
        {
            Name = tool,
            Arguments = arguments.ToDictionary(a => a.Key, a => JsonSerializer.SerializeToElement(a.Value)),
        });

    private static async Task<string> TaskAsync(McpClient ai, Guid node)
    {
        var created = await CallAsync(ai, "delete_node", Node(node));
        Assert.True(created.IsTask, Raw(created.Result));
        return created.TaskCreated!.TaskId;
    }

    private static Dictionary<string, object?> Node(Guid id) => new() { ["nodeId"] = id };

    /// <summary>All that tells two refusals apart for the client.</summary>
    private sealed record Refusal(McpErrorCode Code, string Message, string? Data);

    private static async Task<Refusal> ErrorAsync(Func<Task> call)
    {
        var error = await Assert.ThrowsAsync<McpProtocolException>(call);
        return new(error.ErrorCode, error.Message, error.Data["code"]?.ToString());
    }

    private static async Task EndAsync(World w, string task, string end)
    {
        var id = Guid.Parse(task);
        if (end == "succeeded")
        {
            await w.ApproveAsync(id);
        }
        else if (end == "rejected")
        {
            var message = new HttpRequestMessage(HttpMethod.Post, $"/api/approvals/{id}/reject");
            message.Headers.Authorization = new("Bearer", w.Bearer);
            message.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            var response = await w.Mcp.Host.SecureClient().SendAsync(message);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }
        else if (end == "expired")
        {
            await ExecuteAsync(w, """
                UPDATE approvals.approval_requests
                SET "CreatedAt" = now() - interval '2 days', "ExpiresAt" = now() - interval '1 day' WHERE "Id" = $1
                """, id);
        }
        else
        {
            // Executing and interrupted are states nobody can stop at from outside.
            await ExecuteAsync(w, $"""
                UPDATE approvals.approval_requests
                SET "Status" = '{char.ToUpperInvariant(end[0])}{end[1..]}', "DecidedAt" = now() WHERE "Id" = $1
                """, id);
        }
    }

    private static async Task<string> ColumnsAsync(World w, string task) => (string)(await ExecuteAsync(w,
        """SELECT row_to_json(r)::text FROM approvals.approval_requests r WHERE "Id" = $1""", Guid.Parse(task)))!;

    private static async Task<bool> DeliveredAsTaskAsync(World w, string task) => (bool)(await ExecuteAsync(w,
        """SELECT "DeliveredAsTask" FROM approvals.approval_requests WHERE "Id" = $1""", Guid.Parse(task)))!;

    private static async Task<object?> ExecuteAsync(World w, string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(w.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue(id);
        return await command.ExecuteScalarAsync();
    }

    private static string Raw(CallToolResult? result) => result is null ? ""
        : result.StructuredContent?.GetRawText() ?? string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private static string? Text(CallToolResult? result, string property) =>
        result?.StructuredContent is { } content && content.TryGetProperty(property, out var value) ? value.GetString() : null;
}
