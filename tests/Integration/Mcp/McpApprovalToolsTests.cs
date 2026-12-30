using System.Text.Json;
using DeviceCloud.Integration.Tests.Identity;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0286: <c>get_approval</c> and <c>cancel_approval</c>, and the request of 0284 read by the AI.</summary>
public sealed class McpApprovalToolsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task The_AI_reads_the_request_approved_by_the_owner()
    {
        await using var w = await McpDestructiveToolsTests.WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var id = await AskDeleteAsync(ai, w.Folder);

        var pending = await ai.CallToolAsync("get_approval", Approval(id));
        await w.ApproveAsync(id);
        var done = await ai.CallToolAsync("get_approval", Approval(id));

        Assert.True(pending.IsError != true && done.IsError != true, Raw(pending) + Raw(done));
        Assert.Equal("pending", Text(pending, "status"));
        Assert.Equal("succeeded", Text(done, "status"));
        Assert.Equal(id, done.StructuredContent!.Value.GetProperty("approvalId").GetGuid());
        var properties = done.StructuredContent!.Value.EnumerateObject().Select(x => x.Name).ToList();
        Assert.Subset(new HashSet<string>(["approvalId", "operation", "status", "createdAt", "expiresAt", "decidedAt", "result"]),
            properties.ToHashSet());
        Assert.Contains("decidedAt", properties);
        Assert.Equal("trashed", await w.StateAsync(w.Folder));
    }

    [Fact]
    public async Task The_call_and_the_request_share_the_mcp_call_id()
    {
        await using var w = await McpDestructiveToolsTests.WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);

        await AskDeleteAsync(ai, w.Folder);

        var call = JsonDocument.Parse(await w.AuditDetailsAsync("mcp.tool.called")).RootElement.GetProperty("data").GetProperty("mcpCallId").GetString();
        var created = JsonDocument.Parse(await w.AuditDetailsAsync("approvals.request.created")).RootElement.GetProperty("data");
        Assert.True(created.TryGetProperty("mcpCallId", out var linked), created.GetRawText());
        Assert.Equal(call, linked.GetString());
        Assert.Equal(call, await w.RequestCallIdsAsync());
    }

    [Fact]
    public async Task Another_Token_can_neither_read_nor_cancel_it()
    {
        await using var w = await McpDestructiveToolsTests.WorldAsync(fixture, "2024");
        var id = await AskDeleteAsync(await w.ClientAsync(oob: true, confirm: true), w.Folder);
        var other = await w.ClientAsync(oob: true, confirm: true);

        var read = await other.CallToolAsync("get_approval", Approval(id));
        var cancel = await other.CallToolAsync("cancel_approval", Approval(id));
        var unknown = await other.CallToolAsync("get_approval", Approval(Guid.NewGuid()));

        Assert.Equal("approval_not_found", Text(read, "code"));
        Assert.Equal("approval_not_found", Text(cancel, "code"));
        Assert.Equal(Raw(unknown), Raw(read));
        Assert.Equal("pending", (await w.DetailAsync(id)).GetProperty("status").GetString());
        Assert.Contains("approval_not_found", await w.AuditDetailsAsync("approvals.access.denied"));
    }

    [Fact]
    public async Task The_AI_cancels_its_pending_request()
    {
        await using var w = await McpDestructiveToolsTests.WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var id = await AskDeleteAsync(ai, w.Folder);

        var cancelled = await ai.CallToolAsync("cancel_approval", Approval(id));
        var again = await ai.CallToolAsync("cancel_approval", Approval(id));

        Assert.True(cancelled.IsError != true, Raw(cancelled));
        Assert.Equal("cancelled", Text(cancelled, "status"));
        Assert.Equal("approval_not_pending", Text(again, "code"));
        Assert.Equal("cancelled", (await w.DetailAsync(id)).GetProperty("status").GetString());
        Assert.Equal(["Token"], await w.AuditPrincipalsAsync("approvals.request.cancelled"));
        var list = await JsonAsync(await SendAsync(w.Mcp.Host, HttpMethod.Get, "/api/approvals?status=pending", null, w.Bearer));
        Assert.Empty(list.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_rejected_request_tells_neither_who_nor_why_and_cannot_be_cancelled()
    {
        await using var w = await McpDestructiveToolsTests.WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var id = await AskDeleteAsync(ai, w.Folder);
        var message = new HttpRequestMessage(HttpMethod.Post, $"/api/approvals/{id}/reject");
        message.Headers.Authorization = new("Bearer", w.Bearer);
        message.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        var response = await w.Mcp.Host.SecureClient().SendAsync(message);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());

        var read = await ai.CallToolAsync("get_approval", Approval(id));
        var cancel = await ai.CallToolAsync("cancel_approval", Approval(id));

        Assert.Equal("rejected", Text(read, "status"));
        Assert.DoesNotContain("decidedBy", Raw(read), StringComparison.OrdinalIgnoreCase);
        Assert.Null(Text(read, "failureCode"));
        Assert.Equal("approval_not_pending", Text(cancel, "code"));
    }

    [Fact]
    public async Task The_AI_learns_why_its_request_failed_and_the_owners_view_does_not_change()
    {
        await using var w = await McpDestructiveToolsTests.WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);
        var id = await AskDeleteAsync(ai, w.Folder);
        var renamed = await SendAsync(w.Mcp.Host, HttpMethod.Patch, $"/api/nodes/{w.Folder}", new { name = "2024-viejo" }, w.Bearer);
        Assert.True(renamed.IsSuccessStatusCode);

        await w.ApproveAsync(id);
        var read = await ai.CallToolAsync("get_approval", Approval(id));

        Assert.Equal("failed", Text(read, "status"));
        Assert.Equal("approval_target_changed", Text(read, "failureCode"));
        Assert.False(read.StructuredContent!.Value.TryGetProperty("result", out _), Raw(read));
        var detail = await w.DetailAsync(id);
        Assert.Equal("approval_target_changed", detail.GetProperty("failureCode").GetString());
        Assert.False(detail.TryGetProperty("result", out _), detail.GetRawText());
    }

    private static async Task<Guid> AskDeleteAsync(McpClient ai, Guid node)
    {
        var asked = await ai.CallToolAsync("delete_node", new Dictionary<string, object?> { ["nodeId"] = node });
        Assert.True(asked.IsError != true, Raw(asked));
        return asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
    }

    private static Dictionary<string, object?> Approval(Guid id) => new() { ["approvalId"] = id };

    private static string Raw(CallToolResult result) =>
        result.StructuredContent?.GetRawText() ?? string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private static string? Text(CallToolResult result, string property) =>
        result.StructuredContent is { } content && content.TryGetProperty(property, out var value) ? value.GetString() : null;
}
