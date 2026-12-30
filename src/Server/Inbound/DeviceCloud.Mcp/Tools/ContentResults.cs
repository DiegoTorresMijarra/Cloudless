using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeviceCloud.Mcp.Tools;

/// <summary>The text itself is not here: it goes in its own delimited block (mcp.md §7.2).</summary>
public sealed record ReadTextResult(
    Guid NodeId, Guid VersionId, string Encoding, long Size, long Offset, long EndOffset, bool HasMore,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? NextOffset);

/// <summary>What the content tools do between the protocol and the use cases.</summary>
internal static class ContentCalls
{
    private const int MinReadLength = 4 * 1024;

    public static async Task<CallToolResult> ReadTextAsync(RequestContext<CallToolRequestParams> context, Guid nodeId, Guid? versionId,
        long offset, int? requestedLength, Guid? expectedVersionId, CancellationToken ct)
    {
        var services = context.Services!;
        var max = services.GetRequiredService<IOptions<McpOptions>>().Value.ReadText.MaxBytes;
        var length = requestedLength ?? max;
        if (offset < 0)
            return Invalid("offset", "No puede ser negativo.");
        if (length < MinReadLength || length > max)
            return Invalid("length", $"Debe estar entre {MinReadLength} y {max}.");

        context.Items[McpAuditFilter.OffsetItem] = offset;
        var caller = McpCaller.From(context.User)!;
        var limits = services.GetRequiredService<McpLimits>();
        var reservation = limits.ReserveReadBytes(caller, length, out var retryAfter);
        if (reservation is null)
        {
            context.Items[McpAuditFilter.RejectedByLimitItem] = true;
            await limits.RecordAsync(services, caller.Principal, McpLimitNames.ReadBytesPerHour, address: null);
            return ToolResults.Error(McpErrorCodes.RateLimited, McpLimits.Seconds(retryAfter));
        }

        long read = 0;
        try
        {
            return await RunAsync(context, nodeId, async principal =>
            {
                var view = await services.GetRequiredService<ReadTextContent>()
                    .ReadAsync(principal, nodeId, versionId, offset, length, expectedVersionId, Address(services), ct);
                read = view.EndOffset - view.Offset;
                context.Items[McpAuditFilter.OffsetItem] = view.Offset;
                context.Items[McpAuditFilter.BytesReadItem] = read;

                var result = ToolResults.Ok(new ReadTextResult(view.NodeId, view.VersionId, view.Encoding, view.Size, view.Offset,
                    view.EndOffset, view.HasMore, view.NextOffset));
                result.Content = [.. result.Content, new TextContentBlock { Text = UntrustedData.Wrap(view.Text) }];
                return result;
            }, ct);
        }
        finally
        {
            reservation.Settle(read);
        }
    }

    private static CallToolResult Invalid(string field, string reason) =>
        ToolResults.Error(McpErrorCodes.InvalidArguments, details: new Dictionary<string, string> { [field] = reason });

    private static string? Address(IServiceProvider services) =>
        services.GetService<IHttpContextAccessor>()?.HttpContext?.Connection.RemoteIpAddress?.ToString();

    /// <summary>A Node that cannot be read answers as one that does not exist; the extra fields of a refusal go in <c>details</c>.</summary>
    private static async Task<CallToolResult> RunAsync(RequestContext<CallToolRequestParams> context, Guid nodeId,
        Func<CurrentPrincipal, Task<CallToolResult>> query, CancellationToken ct)
    {
        var services = context.Services!;
        var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Current!;
        try
        {
            return await query(principal);
        }
        catch (NodeException refused)
        {
            var error = await ToolResults.ErrorAsync(refused.Code, services.GetRequiredService<IAuthorizationService>(), principal, ct, nodeId);
            if (refused.Extensions is { } extensions)
            {
                var content = JsonObject.Create(error.StructuredContent!.Value)!;
                content["details"] = JsonSerializer.SerializeToNode(extensions, JsonSerializerOptions.Web);
                error.StructuredContent = JsonSerializer.SerializeToElement(content);
            }

            return error;
        }
    }
}
