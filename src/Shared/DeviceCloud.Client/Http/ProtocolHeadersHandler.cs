using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Client.Http;

internal sealed class ProtocolHeadersHandler(ChannelState state, DeviceCloudClientOptions options) : DelegatingHandler
{
    private static readonly string Version = DeviceCloudChannel.ProtocolVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private readonly string _agent = $"{options.AgentProduct}/{options.AgentVersion} ({options.Platform}; {options.Architecture})";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Set(request, ProtocolHeaders.Agent, _agent);
        Set(request, "Accept", "application/json");
        if (state.Route(request) is { } route && Routes.IsProtocol(route) && request.Method != HttpMethod.Options)
            Set(request, ProtocolHeaders.Protocol, Version);
        return base.SendAsync(request, cancellationToken);
    }

    private static void Set(HttpRequestMessage request, string name, string value)
    {
        request.Headers.Remove(name);
        request.Headers.TryAddWithoutValidation(name, value);
    }
}
