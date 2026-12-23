using System.Net;
using System.Text.Json;

namespace DeviceCloud.Client.Http;

/// <summary>What the handlers of one channel share: the configured servers and whether the protocol was rejected.</summary>
internal sealed class ChannelState(IReadOnlyList<Uri> servers)
{
    private static readonly HttpRequestOptionsKey<string> RouteKey = new("DeviceCloud.Route");

    private JsonElement? _unsupportedProblem;
    private volatile bool _unsupported;
    private volatile TaskCompletionSource? _hold;

    public IReadOnlyList<Uri> Servers { get; } = servers;

    public bool ProtocolUnsupported => _unsupported;

    /// <summary>Completes when requests may leave; incomplete while the rotated credential is not on disk.</summary>
    public Task Released => _hold?.Task ?? Task.CompletedTask;

    public void Hold() => _hold ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => Interlocked.Exchange(ref _hold, null)?.TrySetResult();

    public void MarkUnsupported(JsonElement? problem)
    {
        _unsupportedProblem = problem;
        _unsupported = true;
    }

    public void ThrowIfUnsupported(string? route)
    {
        if (_unsupported && route is not null && Routes.IsProtocol(route))
            throw new ProtocolException((HttpStatusCode)426, "protocol_unsupported", false, null, _unsupportedProblem);
    }

    /// <summary>Stores and returns the path relative to the configured server the request goes to; null for any other host.</summary>
    public string? Route(HttpRequestMessage request)
    {
        if (request.Options.TryGetValue(RouteKey, out var stored))
            return stored;
        var uri = request.RequestUri;
        if (uri is not { IsAbsoluteUri: true })
            return null;
        foreach (var server in Servers)
        {
            if (uri.Scheme != server.Scheme || uri.Port != server.Port
                || !string.Equals(uri.IdnHost, server.IdnHost, StringComparison.OrdinalIgnoreCase)
                || !uri.AbsolutePath.StartsWith(server.AbsolutePath, StringComparison.Ordinal))
                continue;
            var route = uri.AbsolutePath[server.AbsolutePath.Length..];
            request.Options.Set(RouteKey, route);
            return route;
        }
        return null;
    }
}
