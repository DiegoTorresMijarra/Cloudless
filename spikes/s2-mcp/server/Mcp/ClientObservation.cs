using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace S2.McpServer.Mcp;

/// <summary>
/// What has to be learnt from a real client (issues 0003 and 0004), one line per request. Only names, URLs
/// and capability flags: never codes, verifiers, secrets or tokens. Everything the client writes is sanitized.
/// </summary>
public static class ClientObservation
{
    private const string Category = "S2.Client";
    private const string NotSent = "(not sent)";
    private const string TasksExtension = "io.modelcontextprotocol/tasks";

    /// <summary>The framework logs every request at Information; our lines would be lost among them.</summary>
    public static void Quieten(ILoggingBuilder logging) => logging
        .AddFilter("Microsoft.AspNetCore", LogLevel.Warning)
        .AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning)
        .AddFilter("OpenIddict", LogLevel.Warning);

    public static void UseClientObservation(this WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(Category);
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var oauth = request.Path == "/connect/token" || request.Path == "/connect/authorize"
                ? await DescribeAsync(request)
                : null;
            await next(context);

            if (oauth is null)
            {
                // Path only: a query string may carry anything.
                logger.LogInformation("http {Method} {Path} status={Status}",
                    Safe(request.Method), Safe(request.Path), context.Response.StatusCode);
            }
            else
            {
                logger.LogInformation("{Description} status={Status}", oauth, context.Response.StatusCode);
            }
        });
    }

    public static McpMessageHandler Messages(McpMessageHandler next) => async (context, cancellationToken) =>
    {
        if (context.JsonRpcMessage is JsonRpcRequest request)
        {
            Log(context, request);
        }

        await next(context, cancellationToken);
    };

    private static void Log(MessageContext context, JsonRpcRequest request)
    {
        var logger = context.Services!.GetRequiredService<ILoggerFactory>().CreateLogger(Category);
        var capabilities = request.Context?.ClientCapabilities;
        var protocol = request.Context?.ProtocolVersion;
        var client = request.Context?.ClientInfo;
        var clientName = client is null ? null : $"{client.Name} {client.Version}";
        var elicitation = Modes(capabilities?.Elicitation);
        var tasks = capabilities?.Extensions?.ContainsKey(TasksExtension) == true;

        // Clients up to 2025-11-25 only say what they support once, in initialize.
        if (request.Method == "initialize" && request.Params is JsonObject parameters)
        {
            protocol = Text(parameters["protocolVersion"]);
            clientName = $"{Text(parameters["clientInfo"]?["name"])} {Text(parameters["clientInfo"]?["version"])}";
            var declared = parameters["capabilities"] as JsonObject;
            elicitation = declared?["elicitation"] is JsonObject modes
                ? string.Join(',', modes.Select(mode => mode.Key)) is { Length: > 0 } names ? names : "form"
                : "none";
            tasks = declared?["extensions"]?[TasksExtension] is not null || declared?["tasks"] is not null;
        }

        var tool = request.Method == "tools/call" ? Text(request.Params?["name"]) : null;
        logger.LogInformation(
            "mcp request method={Method} tool={ToolName} protocol={Protocol} client={ClientName} "
            + "elicitation={Elicitation} mrtr={Mrtr} tasks={Tasks}",
            Safe(request.Method), Safe(tool), Safe(protocol), Safe(clientName), Safe(elicitation),
            context.Server.IsMrtrSupported, tasks);
    }

    private static string Modes(ElicitationCapability? elicitation)
    {
        if (elicitation is null)
        {
            return "none";
        }

        return (elicitation.Form is not null || elicitation.Url is null, elicitation.Url is not null) switch
        {
            (true, true) => "form,url",
            (true, false) => "form",
            _ => "url",
        };
    }

    private static async Task<string> DescribeAsync(HttpRequest request)
    {
        var form = request.HasFormContentType
            ? await request.ReadFormAsync(request.HttpContext.RequestAborted)
            : null;
        string? Value(string name) =>
            (form is not null && form.TryGetValue(name, out var sent) ? sent : request.Query[name]).ToString() is
                { Length: > 0 } value ? value : null;

        var redirect = Value("redirect_uri")?.Split('?', '#')[0];
        if (request.Path == "/connect/authorize")
        {
            return $"oauth authorize client={Safe(Value("client_id"))} redirect_uri={Safe(redirect)} "
                + $"resource={Safe(Value("resource"))} scope={Safe(Value("scope"))} "
                + $"pkce={Safe(Value("code_challenge_method"))}";
        }

        var (client, method) = (Value("client_id"), Value("client_assertion") is not null ? "private_key_jwt"
            : Value("client_secret") is not null ? "client_secret_post" : "none");
        if (AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header)
            && header.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase))
        {
            method = "client_secret_basic";
            client ??= BasicUser(header.Parameter);
        }

        return $"oauth token grant={Safe(Value("grant_type"))} client={Safe(client)} auth={method} "
            + $"resource={Safe(Value("resource"))} redirect_uri={Safe(redirect)}";
    }

    /// <summary>The user half of the credentials; the password half is dropped here.</summary>
    private static string? BasicUser(string? credentials)
    {
        var buffer = new byte[credentials?.Length ?? 0];
        return Convert.TryFromBase64String(credentials ?? "", buffer, out var written)
            ? Uri.UnescapeDataString(Encoding.UTF8.GetString(buffer, 0, written).Split(':')[0])
            : null;
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string Safe(string? value) =>
        string.IsNullOrEmpty(value) ? NotSent : DisplayText.Sanitize(value, 200);
}
