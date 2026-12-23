namespace DeviceCloud.Client.Http;

/// <summary>
/// Sends to the last URL that answered and moves to the next one on network errors only. A request that may have reached a server is
/// never sent to another one.
/// </summary>
internal sealed class ServerSelectionHandler(ChannelState state, TimeProvider time) : DelegatingHandler
{
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(100);

    private volatile int _current;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var route = state.Route(request);
        if (route is not (null or "connect/token"))
            await state.Released.WaitAsync(cancellationToken).ConfigureAwait(false);
        // It may have been rejected while this request waited for its budget.
        state.ThrowIfUnsupported(route);
        if (route is null)
            return await Attempt(request, route, cancellationToken).ConfigureAwait(false);

        var query = request.RequestUri!.Query;
        var count = state.Servers.Count;
        var start = _current;
        for (var tried = 1; ; tried++)
        {
            var index = (start + tried - 1) % count;
            request.RequestUri = new Uri(state.Servers[index].AbsoluteUri + route + query);
            try
            {
                var response = await Attempt(request, route, cancellationToken).ConfigureAwait(false);
                _current = index;
                return response;
            }
            catch (HttpRequestException e)
            {
                _current = (index + 1) % count;
                if (tried >= count || !NeverSent(e.HttpRequestError))
                    throw;
            }
        }
    }

    private static bool NeverSent(HttpRequestError error) =>
        error is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError;

    private async Task<HttpResponseMessage> Attempt(HttpRequestMessage request, string? route, CancellationToken ct)
    {
        // The token request has its own timeout (cliente-dotnet.md 4) and a tus body takes as long as it takes.
        var bounded = route != "connect/token" && !(route is not null && Routes.IsTus(route));
        using var limit = bounded ? new CancellationTokenSource(AttemptTimeout, time) : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        try
        {
            return await base.SendAsync(request, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            // The connect timeout of the transport arrives as a cancellation whose cause is a TimeoutException: nothing was sent.
            throw new HttpRequestException(
                e.InnerException is TimeoutException && !limit.IsCancellationRequested ? HttpRequestError.ConnectionError : HttpRequestError.Unknown,
                "The server did not answer in time.", e);
        }
    }
}
