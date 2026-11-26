using System.Diagnostics;
using OpenTelemetry;

namespace DeviceCloud.Host.Observability;

/// <summary>
/// Redacts every finished span before any exporter sees it: prefixed secrets in tag values, ticket values in
/// <c>/api/content/{ticket}</c>, and, for outbound calls, everything in the URL except scheme, host and port.
/// Must be registered before the exporters.
/// </summary>
public sealed class RedactingActivityProcessor : BaseProcessor<Activity>
{
    private static readonly string[] OutboundUrlTags = ["url.path", "url.query", "url.scheme", "http.url", "http.target", "http.route"];

    public override void OnEnd(Activity data)
    {
        var outbound = data.Kind == ActivityKind.Client && (data.GetTagItem("url.full") is not null || data.GetTagItem("http.url") is not null);

        if (outbound)
        {
            var full = (data.GetTagItem("url.full") ?? data.GetTagItem("http.url"))?.ToString();
            data.SetTag("url.full", Redactor.ReduceUrl(full));
            foreach (var key in OutboundUrlTags)
                data.SetTag(key, null);
            var method = data.GetTagItem("http.request.method")?.ToString() ?? data.GetTagItem("http.method")?.ToString();
            data.DisplayName = method ?? data.DisplayName.Split(' ', 2)[0];
        }

        foreach (var tag in data.TagObjects.ToArray())
        {
            if (tag.Value is string s)
            {
                var redacted = Redactor.RedactText(s);
                if (!ReferenceEquals(redacted, s) && redacted != s)
                    data.SetTag(tag.Key, redacted);
            }
        }

        data.DisplayName = Redactor.RedactText(data.DisplayName)!;

        // Status description may carry an exception message. Span events (exception.message) cannot be rewritten:
        // System.Diagnostics.Activity exposes no way to remove or replace an ActivityEvent, so RecordException is kept off.
        if (data.StatusDescription is { } description && Redactor.RedactText(description) is { } redactedDescription && redactedDescription != description)
            data.SetStatus(data.Status, redactedDescription);
    }
}
