using System.Net;

namespace DeviceCloud.Client.Http;

/// <summary>Retries network errors, <c>429</c> and <c>503</c> asking for no more than five minutes, only for the closed list of <see cref="Routes.IsRetryable"/>.</summary>
internal sealed class RetryHandler(ChannelState state, TimeProvider time, Func<double> random) : DelegatingHandler
{
    internal const int MaxAttempts = 10;
    private const double Jitter = 0.2;
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(5);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var route = state.Route(request);
        if (route is null || !Routes.IsRetryable(request.Method, route))
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (request.Content is not null)
            await request.Content.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);

        for (var attempt = 1; ; attempt++)
        {
            TimeSpan? retryAfter = null;
            try
            {
                var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (attempt == MaxAttempts
                    || response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable))
                    return response;
                retryAfter = RetryAfter.From(response, time);
                // A wait this long (run_limit_exceeded asks for an hour) is for the caller to schedule.
                if (retryAfter > MaxDelay)
                    return response;
                response.Dispose();
            }
            catch (Exception e) when (attempt < MaxAttempts && !cancellationToken.IsCancellationRequested && IsNetworkError(e))
            {
            }

            await Task.Delay(retryAfter ?? Backoff(attempt), time, cancellationToken).ConfigureAwait(false);
        }
    }

    // A certificate the client does not accept is not going to be accepted on the next attempt.
    private static bool IsNetworkError(Exception e) =>
        e is IOException || e is HttpRequestException { HttpRequestError: not HttpRequestError.SecureConnectionError };

    private TimeSpan Backoff(int attempt)
    {
        var delay = FirstDelay * Math.Pow(2, attempt - 1) * (1 + Jitter * (2 * random() - 1));
        return delay < MaxDelay ? delay : MaxDelay;
    }
}
