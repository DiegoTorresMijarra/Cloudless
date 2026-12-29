using System.ComponentModel;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace S2.McpServer.Mcp;

[McpServerToolType]
public sealed class SpikeTools
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [McpServerTool(Name = "list_children", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the children of a node (fake data).")]
    public static string ListChildren([Description("Node identifier, or 'root'.")] string nodeId) =>
        JsonSerializer.Serialize(
            new
            {
                nodeId,
                items = new[]
                {
                    new { id = "node-1", name = "Documentos", type = "folder" },
                    new { id = "node-2", name = "Fotos", type = "folder" },
                    new { id = "node-3", name = "notas.txt", type = "file" },
                },
            },
            Json);

    /// <summary>Stands for "a tool that ends in an approval request" until issue 0004 adds delete_node.</summary>
    [McpServerTool(Name = "start_approval_probe", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Creates a fake approval request. Changes nothing.")]
    public static string StartApprovalProbe(RequestContext<CallToolRequestParams> context, ApprovalStore approvals)
    {
        var approval = approvals.Create(ApprovalStore.OwnerOf(context.User));
        context.Items[McpSetup.ApprovalItem] = approval;
        return JsonSerializer.Serialize(
            new
            {
                status = "approval_required",
                approvalId = approval.Id,
                expiresAt = approval.CreatedAt + Approval.Lifetime,
                message = "Pending approval (spike: there is nothing to approve yet).",
            },
            Json);
    }

    [McpServerTool(Name = "delete_node", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Authorize(Policy = ResourceServerSetup.DeletePolicy)]
    [Description("Moves a node to the trash (fake data). Needs the confirmation of the user.")]
    public static CallToolResult DeleteNode(
        [Description("Node identifier.")] string nodeId,
        [Description("Token returned by a previous approval_required answer, once approved.")] string? confirmationToken = null) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = """{"code":"not_implemented"}""" }] };
}
