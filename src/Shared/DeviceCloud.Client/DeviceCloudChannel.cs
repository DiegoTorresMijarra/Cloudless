using DeviceCloud.Client.Http;

namespace DeviceCloud.Client;

/// <summary>
/// The HTTP channel towards the server (cliente-dotnet.md 3). Request paths are relative to the server URL, without a leading slash
/// (<c>api/backup/protocol</c>).
/// </summary>
public sealed class DeviceCloudChannel : IDisposable
{
    private readonly ChannelState _state;

    public DeviceCloudChannel(DeviceCloudClientOptions options, IDeviceSession session, TimeProvider? time = null, Action<string>? log = null)
        : this(options, session, time, log, primary: null, random: null)
    {
    }

    /// <summary>Tests replace the transport and the jitter. No public way to replace it: that would be a way around TLS validation.</summary>
    internal DeviceCloudChannel(DeviceCloudClientOptions options, IDeviceSession session, TimeProvider? time, Action<string>? log,
        HttpMessageHandler? primary, Func<double>? random)
    {
        var servers = options.ValidatedServerUrls();
        var clock = time ?? TimeProvider.System;
        Servers = servers;
        Time = clock;
        _state = new ChannelState(servers);
        Session = session;
        DelegatingHandler[] handlers =
        [
            new ProblemDetailsHandler(_state, clock),
            new RetryHandler(_state, clock, random ?? Random.Shared.NextDouble),
            new AuthenticationHandler(_state, session),
            new ProtocolHeadersHandler(_state, options),
            new RateBudgetHandler(_state, clock, options.RateBudgetFraction),
            new ServerSelectionHandler(_state, clock),
            new RedactionHandler(log ?? (static _ => { })),
        ];
        HttpMessageHandler next = primary ?? Transport.Create(servers, options.ExtraTrustedRoot);
        for (var i = handlers.Length - 1; i >= 0; i--)
        {
            handlers[i].InnerHandler = next;
            next = handlers[i];
        }
        Http = new HttpClient(next) { BaseAddress = servers[0], Timeout = Timeout.InfiniteTimeSpan };
        (session as DeviceSession)?.Attach(Http, _state, options.EffectiveTokenRequestTimeout, clock, log, random);
    }

    /// <summary>A channel with its own <see cref="IDeviceSession"/> over the credential that <paramref name="credentials"/> keeps.</summary>
    public DeviceCloudChannel(DeviceCloudClientOptions options, ICredentialSink credentials, TimeProvider? time = null, Action<string>? log = null)
        : this(options, credentials, time, log, primary: null, random: null)
    {
    }

    internal DeviceCloudChannel(DeviceCloudClientOptions options, ICredentialSink credentials, TimeProvider? time, Action<string>? log,
        HttpMessageHandler? primary, Func<double>? random)
        : this(options, new DeviceSession(credentials), time, log, primary, random)
    {
    }

    /// <summary>The version of the backup protocol this client speaks (ADR-0031).</summary>
    public const int ProtocolVersion = 1;

    public HttpClient Http { get; }

    internal IReadOnlyList<Uri> Servers { get; }

    internal TimeProvider Time { get; }

    public IDeviceSession Session { get; }

    /// <summary>True once the server answered <c>426 protocol_unsupported</c>.</summary>
    public bool ProtocolUnsupported => _state.ProtocolUnsupported;

    public void Dispose()
    {
        (Session as DeviceSession)?.Dispose();
        Http.Dispose();
    }
}
