using System.Net;
using System.Net.Http.Headers;

namespace DeviceCloud.Client.Http;

/// <summary>Adds the access token to the requests of the configured servers; a <c>401</c> gets one new token and one resend.</summary>
internal sealed class AuthenticationHandler(ChannelState state, IDeviceSession session) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var route = state.Route(request);
        if (route is null || Routes.IsAnonymous(route) || request.Method == HttpMethod.Options)
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        var token = await Authorize(request, cancellationToken).ConfigureAwait(false);
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        // A streamed body cannot be sent twice: its owner gets the 401.
        if (response.StatusCode != HttpStatusCode.Unauthorized || session is not IAccessTokenInvalidation invalidation
            || request.Content is not (null or ByteArrayContent or System.Net.Http.Json.JsonContent))
            return response;

        response.Dispose();
        invalidation.Invalidate(token);
        await Authorize(request, cancellationToken).ConfigureAwait(false);
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> Authorize(HttpRequestMessage request, CancellationToken ct)
    {
        var token = await session.GetAccessTokenAsync(ct).ConfigureAwait(false);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return token;
    }
}
