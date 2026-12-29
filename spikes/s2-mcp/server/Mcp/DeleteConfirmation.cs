using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace S2.McpServer.Mcp;

/// <summary>
/// The two layers of mcp.md 5.2 for delete_node: elicitation through MRTR when the client of this very
/// request can answer it, a persistent approval request otherwise. Nothing is deleted without one of them.
/// </summary>
public sealed class DeleteConfirmation(
    FakeNodes nodes,
    ApprovalStore approvals,
    ConfirmationTokens tokens,
    IRedemptionGate gate,
    SpikeSettings settings,
    IHttpContextAccessor http,
    ILogger<DeleteConfirmation> logger)
{
    private const string Tool = "delete_node";
    private const string Question = "confirm";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public async Task<CallToolResult> ExecuteAsync(
        RequestContext<CallToolRequestParams> context, string nodeId, string? confirmationToken,
        CancellationToken cancellationToken)
    {
        var owner = ApprovalStore.OwnerOf(context.User);
        var hash = ConfirmationTokens.HashParameters(new { nodeId });

        if (context.Params?.RequestState is { } requestState)
        {
            return await AnswerAsync(context, requestState, owner, hash, nodeId, cancellationToken);
        }

        if (confirmationToken is not null)
        {
            return await RedeemApprovalAsync(confirmationToken, owner, hash, nodeId, cancellationToken);
        }

        var node = nodes.Find(nodeId);
        if (node is null)
        {
            return Error(new { code = "not_found" });
        }

        var text = Describe(node);
        if (!settings.RequireOutOfBandApproval && CanElicit(context))
        {
            throw new InputRequiredException(
                new Dictionary<string, InputRequest> { [Question] = Elicitation(text) },
                tokens.Issue(owner, Tool, hash, ConfirmationTokens.MrtrLifetime));
        }

        var approval = approvals.FindOpen(owner, hash) ?? approvals.Create(owner, hash, text,
            id => tokens.Issue(owner, Tool, hash, Approval.Lifetime, id));
        return Required(approval);
    }

    /// <summary>Both conditions, read from this request: nothing is remembered from earlier ones.</summary>
    private static bool CanElicit(RequestContext<CallToolRequestParams> context)
    {
        var elicitation = (context.JsonRpcRequest.Context?.ClientCapabilities ?? context.Server.ClientCapabilities)?
            .Elicitation;
        return context.Server.IsMrtrSupported
            && elicitation is not null && (elicitation.Form is not null || elicitation.Url is null);
    }

    private async Task<CallToolResult> AnswerAsync(
        RequestContext<CallToolRequestParams> context, string requestState, string owner, string hash, string nodeId,
        CancellationToken cancellationToken)
    {
        var (confirmation, reason) = tokens.Check(requestState, owner, Tool, hash, approval: false);
        if (confirmation is null || settings.RequireOutOfBandApproval)
        {
            return Rejected(reason ?? "wrong_layer");
        }

        await gate.WaitAsync(cancellationToken);
        if (!tokens.TryConsume(confirmation))
        {
            return Rejected("replayed");
        }

        var answer = context.Params?.InputResponses is { } responses && responses.TryGetValue(Question, out var response)
            ? response.Deserialize(InputResponse.ElicitResultJsonTypeInfo)
            : null;
        var confirmed = answer is { IsAccepted: true, Content: { } content }
            && content.TryGetValue(Question, out var value) && value.ValueKind == JsonValueKind.True;
        return confirmed ? Delete(nodeId) : Cancelled();
    }

    private async Task<CallToolResult> RedeemApprovalAsync(
        string token, string owner, string hash, string nodeId, CancellationToken cancellationToken)
    {
        var (confirmation, reason) = tokens.Check(token, owner, Tool, hash, approval: true);
        if (confirmation is null)
        {
            return Rejected(reason!);
        }

        var approval = approvals.Find(confirmation.ApprovalId!, owner);
        switch (approval?.State)
        {
            case ApprovalState.Pending:
                return Required(approval);
            case ApprovalState.Rejected or ApprovalState.Cancelled:
                return Cancelled();
            case ApprovalState.Approved:
                await gate.WaitAsync(cancellationToken);
                return tokens.TryConsume(confirmation) && approvals.TryExecute(approval)
                    ? Delete(nodeId)
                    : Rejected("replayed");
            default:
                return Rejected(approval is null ? "expired" : "replayed");
        }
    }

    private CallToolResult Delete(string nodeId) =>
        nodes.Delete(nodeId) ? Ok(new { status = "deleted", nodeId }) : Error(new { code = "not_found" });

    private CallToolResult Required(Approval approval)
    {
        var baseUrl = settings.PublicUrlOf(http.HttpContext!.Request).TrimEnd('/');
        return Ok(new
        {
            status = "approval_required",
            approvalId = approval.Id,
            expiresAt = approval.CreatedAt + Approval.Lifetime,
            approvalUrl = $"{baseUrl}/approvals/{approval.Id}",
            confirmationToken = approval.Token,
            message = "Esta acción necesita la aprobación de su dueño en Device Cloud. Pídele que la revise en la bandeja de aprobaciones.",
        });
    }

    private CallToolResult Rejected(string reason)
    {
        logger.LogWarning("mcp.confirmation.rejected tool={Tool} reason={Reason}", Tool, reason);
        return Error(new { code = "confirmation_invalid", reason });
    }

    private static CallToolResult Cancelled() => Ok(new { status = "cancelled_by_user" });

    private static CallToolResult Ok<T>(T body) =>
        new() { Content = [new TextContentBlock { Text = JsonSerializer.Serialize(body, Json) }] };

    private static CallToolResult Error<T>(T body)
    {
        var result = Ok(body);
        result.IsError = true;
        return result;
    }

    private static InputRequest Elicitation(string text) => InputRequest.ForElicitation(new ElicitRequestParams
    {
        Mode = "form",
        Message = text,
        RequestedSchema = new ElicitRequestParams.RequestSchema
        {
            Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
            {
                [Question] = new ElicitRequestParams.BooleanSchema(),
            },
            Required = [Question],
        },
    });

    /// <summary>Server template in Spanish; the only variable text is the sanitized node name.</summary>
    private static string Describe(FakeNode node)
    {
        var what = node.IsFolder ? "la carpeta" : "el fichero";
        var text = $"Enviar a la papelera {what} {DisplayText.Quote(DisplayText.Sanitize(node.Name))} "
            + $"de {DisplayText.Quote(FakeNodes.SpaceName)}";
        var files = node.Files.ToString(CultureInfo.InvariantCulture);
        return node.IsFolder
            ? $"{text} (contiene {files} {(node.Files == 1 ? "fichero" : "ficheros")})."
            : text + ".";
    }
}
