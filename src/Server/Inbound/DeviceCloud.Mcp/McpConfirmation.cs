using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Mcp.Tools;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeviceCloud.Mcp;

/// <summary>
/// Layer 1 of mcp.md 5.2: the confirmation a destructive tool asks for through MRTR. A tool validates and authorizes its
/// arguments, reads what it is going to show and then:
/// <code>
/// var stop = await McpConfirmation.AskAsync(context, shown, message, outOfBand, ct);
/// if (stop is not null)
///     return stop;
/// // Confirmed by the person: authorize again and execute.
/// </code>
/// </summary>
public static class McpConfirmation
{
    private const string Field = "confirm";
    private const string Action = McpAuditActions.ConfirmationRejected;

    /// <param name="shown">
    /// What the text tells the person (name, path, counts). It goes in the hash: if it is no longer the same on the retry,
    /// the confirmation is <c>params_changed</c>.
    /// </param>
    /// <param name="message">The question, written by the server; names of Nodes through <see cref="DisplayText.Quote"/>.</param>
    /// <param name="outOfBand">Layer 2, for the calls where nobody can be asked.</param>
    /// <returns><c>null</c> if the person confirmed; otherwise the result the tool must return as it is.</returns>
    /// <exception cref="InputRequiredException">The person has to be asked.</exception>
    public static async Task<CallToolResult?> AskAsync(RequestContext<CallToolRequestParams> context, object shown, string message,
        Func<Task<CallToolResult>> outOfBand, CancellationToken ct)
    {
        var services = context.Services!;
        var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Current
            ?? throw new InvalidOperationException("A tool call without a principal.");

        // Whatever the request brings: a Token that needs out of band approval never confirms here.
        if (principal.RequireOutOfBandApproval || !CanAsk(context))
            return await outOfBand();

        var request = context.Params!;
        var tool = request.Name;
        var approvals = services.GetRequiredService<IApprovalsFacade>();
        var hash = Hash(request.Arguments, shown);
        InputResponse? answer = null;
        request.InputResponses?.TryGetValue(Field, out answer);

        if (!IsRetry(context))
            throw Question(message, await approvals.IssueConfirmationAsync(principal, tool, hash, ct));

        // Half of a confirmation is none: refused, never asked again (that could loop).
        if (request.RequestState is not { } token || answer is null)
            return await RejectAsync(context, tool, ConfirmationRejectionReasons.BadSignature);

        // Redeemed before the answer is read: a "no" also spends it, so it cannot come back with a "yes".
        if (await approvals.RedeemConfirmationAsync(principal, tool, hash, token, ct) is ConfirmationRedemption.Invalid invalid)
            return await RejectAsync(context, tool, invalid.Reason);

        return IsYes(answer) ? null : ToolResults.Ok(new { status = "cancelled_by_user" });
    }

    /// <summary>Whether the call brings the answer, or half of it, to a question of an earlier one.</summary>
    public static bool IsRetry(RequestContext<CallToolRequestParams> context) =>
        context.Params!.RequestState is not null || context.Params.InputResponses is { Count: > 0 };

    // MRTR and, in this very request, elicitation by form (an elicitation without modes means form).
    private static bool CanAsk(RequestContext<CallToolRequestParams> context)
    {
        var elicitation = (context.JsonRpcRequest.Context?.ClientCapabilities ?? context.Server.ClientCapabilities)?.Elicitation;
        return context.Server.IsMrtrSupported && elicitation is not null && (elicitation.Form is not null || elicitation.Url is null);
    }

    private static InputRequiredException Question(string message, string token) => new(
        new Dictionary<string, InputRequest>
        {
            [Field] = InputRequest.ForElicitation(new ElicitRequestParams
            {
                Mode = "form",
                Message = message,
                RequestedSchema = new ElicitRequestParams.RequestSchema
                {
                    Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                    {
                        [Field] = new ElicitRequestParams.BooleanSchema(),
                    },
                    Required = [Field],
                },
            }),
        },
        token);

    // The answer comes from the client: anything that is not an accepted boolean true is a no.
    private static bool IsYes(InputResponse answer)
    {
        try
        {
            return answer.Deserialize(InputResponse.ElicitResultJsonTypeInfo) is { IsAccepted: true, Content: { } content }
                && content.TryGetValue(Field, out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Only the tool and the reason: neither the arguments nor the token, and nothing about whose the token was.
    private static async Task<CallToolResult> RejectAsync(RequestContext<CallToolRequestParams> context, string tool, string reason)
    {
        var services = context.Services!;
        if (McpCaller.From(context.User) is { } caller && services.GetService<IAuditLog>() is { } audit)
        {
            var address = services.GetService<IHttpContextAccessor>()?.HttpContext?.Connection.RemoteIpAddress?.ToString();
            await audit.RecordAsync(new AuditRecord(services.GetRequiredService<TimeProvider>().GetUtcNow(), caller.Principal, Action,
                AuditOutcome.Denied, null, null, new Dictionary<string, string> { ["tool"] = tool, ["reason"] = reason }, address),
                CancellationToken.None);
        }

        return ToolResults.Error(McpErrorCodes.ConfirmationInvalid);
    }

    // SHA-256 of the arguments and of what was shown, with the properties of every object in order.
    private static string Hash(IDictionary<string, JsonElement>? arguments, object shown)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, JsonSerializer.SerializeToElement(new
            {
                arguments = arguments ?? new Dictionary<string, JsonElement>(),
                shown = JsonSerializer.SerializeToElement(shown, shown.GetType()),
            }));
        }

        return Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
    }

    private static void Write(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                    Write(writer, item);
                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }
}
