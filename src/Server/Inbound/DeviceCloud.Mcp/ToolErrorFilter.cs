using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Mcp.Tools;
using DeviceCloud.Storage.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeviceCloud.Mcp;

/// <summary>
/// mcp.md 7.1: arguments outside the schema, busy services and failures answer as tool errors. Neither the result nor the log
/// carries the arguments or the message of an exception.
/// </summary>
internal static partial class ToolErrorFilter
{
    // Retry-After of the REST API for Storage and Backup.
    private const int BusyRetryAfterSeconds = 5;

    private const string Required = "Es obligatorio.";
    private const string Invalid = "No tiene un valor válido.";

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Apply(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
        {
            try
            {
                // The SDK binds the arguments after the filters, and its failure says neither the field nor the code.
                var errors = InvalidArguments(context);
                return errors.Count > 0
                    ? ToolResults.Error(McpErrorCodes.InvalidArguments, details: errors)
                    : await next(context, ct);
            }
            catch (Exception e) when (e is InputRequiredException or McpProtocolException
                || (e is OperationCanceledException && ct.IsCancellationRequested))
            {
                throw;
            }
            catch (AuthorizationBusyException e)
            {
                return ToolResults.Error(AuthorizationBusyException.Code, (int)Math.Ceiling(e.RetryAfter.TotalSeconds));
            }
            catch (StorageBusyException)
            {
                return ToolResults.Error(StorageBusyException.Code, BusyRetryAfterSeconds);
            }
            catch (BackupBusyException)
            {
                return ToolResults.Error(BackupBusyException.Code, BusyRetryAfterSeconds);
            }
#pragma warning disable CA1031 // The last barrier of a tool call.
            catch (Exception e)
#pragma warning restore CA1031
            {
                var logger = context.Services!.GetRequiredService<ILoggerFactory>().CreateLogger(McpAdapter.MeterName);
                var traceId = (Activity.Current?.TraceId ?? ActivityTraceId.CreateRandom()).ToHexString();
                Failed(logger, context.Params?.Name, traceId, e.GetType().FullName, e.StackTrace);
                return ToolResults.Error(McpErrorCodes.InternalError);
            }
        };

    private static Dictionary<string, string> InvalidArguments(RequestContext<CallToolRequestParams> context)
    {
        var errors = new Dictionary<string, string>();
        if (context.MatchedPrimitive is not McpServerTool tool
            || tool.Metadata.OfType<MethodInfo>().FirstOrDefault() is not { } method)
            return errors;

        var schema = tool.ProtocolTool.InputSchema;
        if (!schema.TryGetProperty("properties", out var properties))
            return errors;

        var required = schema.TryGetProperty("required", out var names)
            ? names.EnumerateArray().Select(n => n.GetString()).ToHashSet()
            : [];
        var parameters = method.GetParameters().ToDictionary(p => p.Name!);

        foreach (var property in properties.EnumerateObject())
        {
            if (!parameters.TryGetValue(property.Name, out var parameter))
                continue;

            if (context.Params?.Arguments?.TryGetValue(property.Name, out var value) != true)
            {
                if (required.Contains(property.Name))
                    errors[property.Name] = Required;
            }
            else if (!Binds(value, parameter))
            {
                errors[property.Name] = Invalid;
            }
        }

        return errors;
    }

    private static bool Binds(JsonElement value, ParameterInfo parameter)
    {
        if (value.ValueKind == JsonValueKind.Null)
            return new NullabilityInfoContext().Create(parameter).WriteState == NullabilityState.Nullable;

        try
        {
            var bound = value.Deserialize(parameter.ParameterType, McpJsonUtilities.DefaultOptions);
            var type = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
            return !type.IsEnum || type.IsDefined(typeof(FlagsAttribute)) || Enum.IsDefined(type, bound!);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    [LoggerMessage(LogLevel.Error, "MCP tool {Tool} failed. TraceId {TraceId}. {ExceptionType}\n{StackTrace}")]
    private static partial void Failed(ILogger logger, string? tool, string traceId, string? exceptionType, string? stackTrace);
}
