using System.Net;
using System.Text.Json;

namespace DeviceCloud.Client;

/// <summary>
/// An error response of the server (protocolo-backup.md 2). <see cref="Code"/> is the <c>code</c> of the Problem Details (or the OAuth
/// <c>error</c> of the token endpoint) and may be unknown to this client or absent: then <see cref="Status"/> decides what it means.
/// </summary>
public sealed class ProtocolException(HttpStatusCode status, string? code, bool retryable, TimeSpan? retryAfter, JsonElement? problem)
    : Exception($"The server answered {(int)status} ({code ?? "no code"}).")
{
    public HttpStatusCode Status { get; } = status;

    public string? Code { get; } = code;

    public bool Retryable { get; } = retryable;

    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// <summary>The body of the problem, for its extension members.</summary>
    public JsonElement? Problem { get; } = problem;

    /// <summary>The <c>Location</c> of the response, as <c>409 upload_in_progress</c> sends it.</summary>
    public Uri? Location { get; internal init; }
}
