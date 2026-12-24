namespace DeviceCloud.Client.Http;

/// <summary>
/// The only place of the client that writes about requests. It writes the method, the address without secret values, the status and the
/// kind of failure: never headers or bodies, where the tokens, the link code and the tus metadata travel.
/// </summary>
internal sealed class RedactionHandler(Action<string> log) : DelegatingHandler
{
    private static readonly string[] SecretParameters = ["access_token", "refresh_token", "link_code", "code", "token"];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var target = $"{request.Method} {Redact(request.RequestUri!)}";
        try
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            log($"{target} -> {(int)response.StatusCode}");
            return response;
        }
        catch (Exception e)
        {
            log($"{target} failed: {(e as HttpRequestException)?.HttpRequestError.ToString() ?? e.GetType().Name}");
            throw;
        }
    }

    private static string Redact(Uri uri)
    {
        var address = uri.GetLeftPart(UriPartial.Path);
        if (uri.Query.Length <= 1)
            return address;
        var parameters = uri.Query[1..].Split('&').Select(parameter =>
        {
            var name = parameter.Split('=')[0];
            return SecretParameters.Contains(Uri.UnescapeDataString(name), StringComparer.OrdinalIgnoreCase) ? name + "=***" : parameter;
        });
        return address + "?" + string.Join('&', parameters);
    }
}
