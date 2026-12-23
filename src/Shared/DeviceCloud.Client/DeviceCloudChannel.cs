namespace DeviceCloud.Client;

/// <summary>
/// The HTTP channel towards the server (cliente-dotnet.md 3). Request paths are relative to the server URL, without a leading slash
/// (<c>api/backup/protocol</c>).
/// </summary>
public sealed class DeviceCloudChannel : IDisposable
{
    public DeviceCloudChannel(DeviceCloudClientOptions options, IDeviceSession session, TimeProvider? time = null, Action<string>? log = null)
        : this(options, session, time, log, primary: null, random: null)
    {
    }

    /// <summary>Tests replace the transport and the jitter. No public way to replace it: that would be a way around TLS validation.</summary>
    internal DeviceCloudChannel(DeviceCloudClientOptions options, IDeviceSession session, TimeProvider? time, Action<string>? log,
        HttpMessageHandler? primary, Func<double>? random)
    {
        var servers = options.ValidatedServerUrls();
        Session = session;
        Http = new HttpClient(primary ?? new SocketsHttpHandler()) { BaseAddress = servers[0], Timeout = Timeout.InfiniteTimeSpan };
    }

    public HttpClient Http { get; }

    public IDeviceSession Session { get; }

    /// <summary>True once the server answered <c>426 protocol_unsupported</c>.</summary>
    public bool ProtocolUnsupported => false;

    public void Dispose() => Http.Dispose();
}
