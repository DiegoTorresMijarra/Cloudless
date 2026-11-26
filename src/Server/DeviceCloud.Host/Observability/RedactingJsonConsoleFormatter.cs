using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace DeviceCloud.Host.Observability;

/// <summary>One JSON object per line with trace correlation; message, fields, scopes and exception go through <see cref="Redactor"/>.</summary>
public sealed class RedactingJsonConsoleFormatter() : ConsoleFormatter(FormatterName)
{
    public const string FormatterName = "devicecloud-json";

    public override void Write<TState>(in LogEntry<TState> logEntry, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        var message = logEntry.Formatter?.Invoke(logEntry.State, logEntry.Exception);
        if (message is null && logEntry.Exception is null)
            return;

        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("timestamp", DateTimeOffset.UtcNow);
            w.WriteString("level", logEntry.LogLevel.ToString());
            w.WriteString("category", logEntry.Category);
            w.WriteNumber("eventId", logEntry.EventId.Id);
            w.WriteString("message", Redactor.RedactText(message));

            if (Activity.Current is { } activity)
            {
                w.WriteString("traceId", activity.TraceId.ToString());
                w.WriteString("spanId", activity.SpanId.ToString());
            }

            if (logEntry.State is IEnumerable<KeyValuePair<string, object?>> fields)
            {
                w.WriteStartObject("fields");
                foreach (var (key, value) in fields)
                    if (key != "{OriginalFormat}")
                        w.WriteString(key, Redactor.RedactText(value?.ToString()));
                w.WriteEndObject();
            }

            if (scopeProvider is not null)
            {
                w.WriteStartArray("scopes");
                scopeProvider.ForEachScope((scope, state) =>
                {
                    if (scope is IEnumerable<KeyValuePair<string, object?>> kvs)
                    {
                        state.WriteStartObject();
                        foreach (var (k, v) in kvs)
                            if (k != "{OriginalFormat}")
                                state.WriteString(k, Redactor.RedactText(v?.ToString()));
                        state.WriteEndObject();
                    }
                    else
                    {
                        state.WriteStringValue(Redactor.RedactText(scope?.ToString()));
                    }
                }, w);
                w.WriteEndArray();
            }

            if (logEntry.Exception is not null)
                w.WriteString("exception", Redactor.RedactText(logEntry.Exception.ToString()));

            w.WriteEndObject();
        }

        textWriter.WriteLine(System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
    }
}
