using System.Text.Json;

namespace DeviceCloud.Client.Http;

/// <summary>Turns error responses into <see cref="ProtocolException"/>; <c>426</c> closes the protocol routes of the channel.</summary>
internal sealed class ProblemDetailsHandler(ChannelState state, TimeProvider time) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        state.ThrowIfUnsupported(state.Route(request));

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var status = (int)response.StatusCode;
        if (status < 400)
            return response;

        using (response)
        {
            var problem = Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            var code = Text(problem, "code") ?? Text(problem, "error");
            var retryable = problem is { } body && body.TryGetProperty("retryable", out var flag)
                && flag.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? flag.GetBoolean()
                : status is 429 or 503;
            if (status == 426)
                state.MarkUnsupported(problem);
            throw new ProtocolException(response.StatusCode, code, retryable, RetryAfter.From(response, time), problem)
            {
                Location = response.Headers.Location,
            };
        }
    }

    private static JsonElement? Parse(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement? problem, string name) =>
        problem is { } body && body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

internal static class RetryAfter
{
    // "Retry-After: 0" or a date in the past would turn the loops that wait for a busy server into busy loops.
    private static readonly TimeSpan Least = TimeSpan.FromSeconds(1);

    public static TimeSpan? From(HttpResponseMessage response, TimeProvider time)
    {
        var header = response.Headers.RetryAfter;
        var wait = header?.Delta ?? (header?.Date is { } date ? date - time.GetUtcNow() : null);
        return wait < Least ? Least : wait;
    }
}
