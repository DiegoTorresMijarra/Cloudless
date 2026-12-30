using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace DeviceCloud.Mcp.Tools;

/// <summary>
/// The results of mcp.md 7: what every tool answers with. <see cref="Ok{T}"/> for data, <see cref="Error"/> for a code and
/// <see cref="ErrorAsync(string, IAuthorizationService, CurrentPrincipal, CancellationToken, Guid[])"/> for the code a use case
/// returned about Nodes.
/// </summary>
public static class ToolResults
{
    internal const string UntrustedMetaKey = "devicecloud/untrusted";
    private const string DeniedCode = "node_action_denied";

    private static readonly JsonSerializerOptions Json = McpJsonUtilities.DefaultOptions;
    private static readonly JsonSerializerOptions ErrorJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static CallToolResult Ok<T>(T value)
    {
        var content = JsonSerializer.SerializeToElement(value, Json);
        var untrusted = new JsonArray();
        AddUntrustedPaths(typeof(T), "$", false, [], untrusted);
        return new()
        {
            StructuredContent = content,
            Content = [new TextContentBlock { Text = content.GetRawText() }],
            Meta = untrusted.Count == 0 ? null : new JsonObject { [UntrustedMetaKey] = untrusted },
        };
    }

    /// <param name="details">By field; never the values received.</param>
    public static CallToolResult Error(string code, int? retryAfterSeconds = null, IReadOnlyDictionary<string, string>? details = null)
    {
        var message = MessageOf(code);
        return new()
        {
            IsError = true,
            StructuredContent = JsonSerializer.SerializeToElement(new { code, message, retryAfterSeconds, details }, ErrorJson),
            Content = [new TextContentBlock { Text = message }],
        };
    }

    /// <summary>mcp.md 7.1: a denial about a Node the principal cannot read is the same answer as a Node that does not exist.</summary>
    public static Task<CallToolResult> ErrorAsync(string code, IAuthorizationService authorization, CurrentPrincipal principal,
        CancellationToken ct, params Guid[] nodeIds) =>
        ErrorAsync(code, "node_not_found", authorization, principal, ct, nodeIds);

    /// <param name="notFoundCode">For the ids that are not of a Node (<c>version_not_found</c>…).</param>
    public static async Task<CallToolResult> ErrorAsync(string code, string notFoundCode, IAuthorizationService authorization,
        CurrentPrincipal principal, CancellationToken ct, params Guid[] nodeIds)
    {
        if (code == DeniedCode)
        {
            foreach (var nodeId in nodeIds)
            {
                if (await authorization.AuthorizeAsync(principal, NodeActions.Read, nodeId, ct) is AuthorizationDecision.Denied)
                    return Error(notFoundCode);
            }
        }

        return Error(code);
    }

    /// <summary>A refusal of a use case with its data, which keeps its JSON types and is not said about a Node that cannot be read.</summary>
    public static async Task<CallToolResult> RefusalAsync(string code, object? details, string notFoundCode, IAuthorizationService authorization,
        CurrentPrincipal principal, CancellationToken ct, params Guid[] nodeIds)
    {
        var error = await ErrorAsync(code, notFoundCode, authorization, principal, ct, nodeIds);
        if (details is null || error.StructuredContent!.Value.GetProperty("code").GetString() != code)
            return error;

        var content = JsonObject.Create(error.StructuredContent!.Value)!;
        content["details"] = JsonSerializer.SerializeToNode(details, JsonSerializerOptions.Web);
        error.StructuredContent = JsonSerializer.SerializeToElement(content);
        return error;
    }

    private static string MessageOf(string code) => code switch
    {
        McpErrorCodes.InvalidArguments => "Hay argumentos que faltan o no son válidos.",
        McpErrorCodes.InternalError => "Se ha producido un error interno.",
        McpErrorCodes.RateLimited => "Se ha superado un límite de uso. Vuelve a intentarlo más tarde.",
        McpErrorCodes.Busy => "El servicio está ocupado. Vuelve a intentarlo en unos segundos.",
        McpErrorCodes.Timeout => "La operación ha tardado demasiado. Vuelve a intentarlo.",
        McpErrorCodes.ConfirmationInvalid => "La confirmación no es válida. Vuelve a pedir la acción.",
        "search_query_too_short" => "La búsqueda necesita más caracteres.",
        "too_many_pending_approvals" => "Hay demasiadas peticiones de aprobación pendientes. Espera a que se resuelvan.",
        "execution_failed" => "La acción se aprobó, pero no se ha podido completar.",
        "approval_interrupted" => "La ejecución se interrumpió. Comprueba el resultado antes de volver a pedirla.",
        "approval_rejected" => "Su dueño ha rechazado la petición.",
        "approval_expired" => "La petición ha caducado sin respuesta.",
        DeniedCode => "No tienes permiso para esta acción sobre este elemento.",
        _ when code.EndsWith("_not_found", StringComparison.Ordinal) => "No existe el elemento indicado.",
        _ when code.EndsWith("_busy", StringComparison.Ordinal) => "El servicio está ocupado. Vuelve a intentarlo en unos segundos.",
        _ => "No se ha podido completar la operación.",
    };

    // By the declared types, with the names they are serialized with.
    private static void AddUntrustedPaths(Type type, string path, bool marked, HashSet<Type> ancestors, JsonArray paths)
    {
        if (type == typeof(string))
        {
            if (marked)
                paths.Add((JsonNode)path);
            return;
        }

        var info = Json.GetTypeInfo(Nullable.GetUnderlyingType(type) ?? type);
        if (info.Kind == JsonTypeInfoKind.None || !ancestors.Add(info.Type))
            return;

        if (info.Kind == JsonTypeInfoKind.Object)
        {
            foreach (var property in info.Properties)
            {
                var untrusted = property.AttributeProvider?.IsDefined(typeof(UntrustedTextAttribute), inherit: true) == true;
                AddUntrustedPaths(property.PropertyType, $"{path}.{property.Name}", untrusted, ancestors, paths);
            }
        }
        else
        {
            var element = info.Kind == JsonTypeInfoKind.Dictionary ? $"{path}.*" : $"{path}[*]";
            AddUntrustedPaths(info.ElementType!, element, marked, ancestors, paths);
        }

        ancestors.Remove(info.Type);
    }
}
