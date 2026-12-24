using System.Net.Http.Json;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Client.Http;

/// <summary>JSON requests and answers of the protocol over the channel.</summary>
internal static class ProtocolHttp
{
    /// <summary>A buffered body, so that it can be sent again after a <c>401</c> or a retry.</summary>
    public static JsonContent Body(object body) => JsonContent.Create(body, body.GetType(), options: ProtocolJson.Options);

    public static async Task<T> GetAsync<T>(this HttpClient http, string path, CancellationToken ct)
    {
        using var response = await http.GetAsync(path, ct).ConfigureAwait(false);
        return await response.ReadAsync<T>(ct).ConfigureAwait(false);
    }

    public static async Task<T> PostAsync<T>(this HttpClient http, string path, object body, CancellationToken ct)
    {
        using var content = Body(body);
        using var response = await http.PostAsync(path, content, ct).ConfigureAwait(false);
        return await response.ReadAsync<T>(ct).ConfigureAwait(false);
    }

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadFromJsonAsync<T>(ProtocolJson.Options, ct).ConfigureAwait(false)
        ?? throw new InvalidDataException("The server answered an empty body.");

    public static string? ETag(this HttpResponseMessage response) =>
        response.Headers.TryGetValues("ETag", out var values) ? values.First() : null;
}
