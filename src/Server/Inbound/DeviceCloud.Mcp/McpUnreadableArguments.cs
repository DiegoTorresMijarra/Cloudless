using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeviceCloud.Mcp;

/// <summary>
/// An argument with a lone UTF-16 surrogate is valid JSON and no text: reading it throws, even before any call
/// filter runs. It is replaced by an empty object, which no tool binds, so the call is refused as
/// <c>invalid_arguments</c> and audited like any other.
/// </summary>
internal static class McpUnreadableArguments
{
    public static McpMessageHandler Apply(McpMessageHandler next) => (context, ct) =>
    {
        if (context.JsonRpcMessage is JsonRpcRequest { Method: RequestMethods.ToolsCall, Params: JsonObject parameters }
            && parameters["arguments"] is JsonObject arguments)
        {
            foreach (var name in arguments.Select(a => a.Key).ToArray())
            {
                if (!Readable(arguments[name]))
                    arguments[name] = new JsonObject();
            }
        }

        return next(context, ct);
    };

    private static bool Readable(JsonNode? node)
    {
        try
        {
            if (node is JsonValue value && value.TryGetValue(out JsonElement element) && element.ValueKind == JsonValueKind.String)
                _ = element.GetString();
            else
                _ = node?.ToJsonString();

            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or JsonException)
        {
            return false;
        }
    }
}
