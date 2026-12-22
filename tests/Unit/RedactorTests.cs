using System.Diagnostics;
using DeviceCloud.Host.Observability;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DeviceCloud.Unit.Tests;

public class RedactorTests
{
    [Theory]
    [InlineData("dc_ak_AbC123", "dc_ak_[REDACTED]")]
    [InlineData("dc_ai_AbC123", "dc_ai_[REDACTED]")]
    [InlineData("dc_rp_XyZ789", "dc_rp_[REDACTED]")]
    [InlineData("dc_cs_q-w_E9", "dc_cs_[REDACTED]")]
    [InlineData("token=dc_ai_AbC123&x=1 and dc_rp_XyZ789.", "token=dc_ai_[REDACTED]&x=1 and dc_rp_[REDACTED].")]
    [InlineData("Bearer dc_ak_aaa, dc_ak_bbb", "Bearer dc_ak_[REDACTED], dc_ak_[REDACTED]")]
    [InlineData("nothing secret dc_xx_abc", "nothing secret dc_xx_abc")]
    [InlineData("dc_ai_[REDACTED]", "dc_ai_[REDACTED]")]
    public void Secrets_with_known_prefix_are_redacted(string input, string expected) =>
        Assert.Equal(expected, Redactor.RedactText(input));

    [Theory]
    [InlineData("link_code=ABCD-2345&device_name=x", "link_code=[REDACTED]&device_name=x")]
    [InlineData("{\n  \"link_code\": \"G5C23H8G\",\n  \"platform\": \"linux\"\n}", "{\n  \"link_code\": \"[REDACTED]\",\n  \"platform\": \"linux\"\n}")]
    [InlineData("no link here", "no link here")]
    public void The_link_code_value_is_redacted_by_its_name(string input, string expected) =>
        Assert.Equal(expected, Redactor.RedactText(input));

    [Fact]
    public void Prefix_list_is_a_public_constant_list() =>
        Assert.Equal(["dc_ak_", "dc_ai_", "dc_rp_", "dc_cs_"], Redactor.SecretPrefixes);

    [Theory]
    [InlineData("GET /api/content/tk_9f8e7d?x=1 HTTP/1.1", "GET /api/content/{ticket}?x=1 HTTP/1.1")]
    [InlineData("/api/content/{ticket}", "/api/content/{ticket}")]
    [InlineData("/api/nodes/abc", "/api/nodes/abc")]
    [InlineData("GET /API/Content/s3cr3t-ticket", "GET /API/Content/{ticket}")]
    public void Content_ticket_route_values_are_replaced_by_the_template(string input, string expected) =>
        Assert.Equal(expected, Redactor.RedactText(input));

    [Theory]
    [InlineData("https://ntfy.example.org/mi-tema-secreto?auth=abc", "https://ntfy.example.org:443")]
    [InlineData("https://user:pw@ntfy.example.org/a/b?c=d#frag", "https://ntfy.example.org:443")]
    [InlineData("http://127.0.0.1:5123/hook/secret", "http://127.0.0.1:5123")]
    [InlineData("not a url mi-tema-secreto", "[REDACTED]")]
    public void Outbound_url_is_reduced_to_scheme_host_port(string url, string expected) =>
        Assert.Equal(expected, Redactor.ReduceUrl(url));

    private static ActivityListener Listen(ActivitySource source)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = s => s == source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    [Fact]
    public void Activity_processor_reduces_client_spans_and_redacts_tags()
    {
        using var source = new ActivitySource("test-redact");
        using var listener = Listen(source);
        using var activity = source.StartActivity("GET /mi-tema-secreto", ActivityKind.Client)!;
        activity.SetTag("http.request.method", "GET");
        activity.SetTag("url.full", "https://ntfy.example.org/mi-tema-secreto?auth=abc");
        activity.SetTag("url.path", "/mi-tema-secreto");
        activity.SetTag("url.query", "auth=abc");
        activity.SetTag("note", "key dc_ai_AbC123");

        new RedactingActivityProcessor().OnEnd(activity);

        Assert.Equal("https://ntfy.example.org:443", activity.GetTagItem("url.full"));
        Assert.Null(activity.GetTagItem("url.path"));
        Assert.Null(activity.GetTagItem("url.query"));
        Assert.Equal("key dc_ai_[REDACTED]", activity.GetTagItem("note"));
        Assert.Equal("GET", activity.DisplayName);
    }

    [Fact]
    public void Activity_processor_redacts_the_status_description()
    {
        using var source = new ActivitySource("test-status");
        using var listener = Listen(source);
        using var activity = source.StartActivity("op")!;
        activity.SetStatus(ActivityStatusCode.Error, "failed with dc_rp_XyZ789");

        new RedactingActivityProcessor().OnEnd(activity);

        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal("failed with dc_rp_[REDACTED]", activity.StatusDescription);
    }

    [Fact]
    public void Json_log_formatter_redacts_message_fields_and_exception_and_adds_trace_id()
    {
        var formatter = new RedactingJsonConsoleFormatter();
        using var source = new ActivitySource("test-fmt");
        using var listener = Listen(source);
        using var activity = source.StartActivity("op")!;

        var writer = new StringWriter();
        IReadOnlyList<KeyValuePair<string, object?>> state =
            [new("Key", "dc_rp_XyZ789"), new("{OriginalFormat}", "k {Key}")];
        var entry = new LogEntry<IReadOnlyList<KeyValuePair<string, object?>>>(
            LogLevel.Information, "Cat", new EventId(1), state, new InvalidOperationException("bad dc_ai_AbC123"),
            (_, _) => "k dc_rp_XyZ789 /api/content/tkt1");
        formatter.Write(entry, null, writer);

        var json = writer.ToString();
        Assert.DoesNotContain("XyZ789", json);
        Assert.DoesNotContain("AbC123", json);
        Assert.DoesNotContain("tkt1", json);
        Assert.Contains("dc_rp_[REDACTED]", json);
        Assert.Contains(activity.TraceId.ToString(), json);
        System.Text.Json.JsonDocument.Parse(json.Trim());
    }
}
