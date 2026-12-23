using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Client.Http;

namespace DeviceCloud.Client;

/// <summary>
/// The credential of the Device (cliente-dotnet.md 4, agente-pc.md 7). The refresh token rotates: it is persisted before the new access
/// token is used, it is never refreshed twice at once, and it is only repeated inside the short grace of a lost response.
/// </summary>
internal sealed class DeviceSession(ICredentialSink credentials) : IDeviceSession, IAccessTokenInvalidation, IDisposable
{
    private const string TokenPath = "connect/token";
    private const string ProbePath = ".well-known/openid-configuration";
    private const string UnlinkPath = "api/devices/me/unlink";
    private const string ClientId = "devicecloud-agent";
    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";
    private const string Scope = "offline_access dc.api";
    private const int MaxRetriesInGrace = 2;
    private const double Jitter = 0.2;
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(9);
    private static readonly TimeSpan LinkTimeout = TimeSpan.FromSeconds(100);
    private static readonly TimeSpan FirstNetworkDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FirstPersistDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(5);

    private readonly object _gate = new();
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly CancellationTokenSource _disposed = new();

    private HttpClient _http = null!;
    private ChannelState _channel = null!;
    private TimeSpan _tokenTimeout;
    private TimeProvider _time = TimeProvider.System;
    private Action<string> _log = static _ => { };
    private Func<double> _random = Random.Shared.NextDouble;

    // Cancelled by a new link so that a refresh waiting for the network or the disk does not block it.
    private CancellationTokenSource _waits = new();
    private Task<string>? _refresh;
    private DeviceCredential? _credential;
    private DeviceCredential? _unpersisted;
    private string? _access;
    private long _accessRequestedAt;
    private TimeSpan _accessLifetime;
    private volatile DeviceSessionState _state = DeviceSessionState.None;

    public DeviceSessionState State => _channel.ProtocolUnsupported ? DeviceSessionState.ProtocolUnsupported : _state;

    internal void Attach(HttpClient http, ChannelState channel, TimeSpan tokenTimeout, TimeProvider time, Action<string>? log,
        Func<double>? random)
    {
        (_http, _channel, _tokenTimeout, _time) = (http, channel, tokenTimeout, time);
        _log = log ?? _log;
        _random = random ?? _random;
        _waits = CancellationTokenSource.CreateLinkedTokenSource(_disposed.Token);
    }

    public async Task<LinkResult> LinkAsync(Uri server, string linkCode, string deviceName, string platform, CancellationToken ct)
    {
        var endpoint = new Uri(DeviceCloudClientOptions.ValidateServerUrl(server), TokenPath);
        var turn = _turn.WaitAsync(ct);
        CancellationTokenSource superseded;
        lock (_gate)
        {
            superseded = _waits;
            _waits = CancellationTokenSource.CreateLinkedTokenSource(_disposed.Token);
            _refresh = null;
        }
        await superseded.CancelAsync().ConfigureAwait(false);
        await turn.ConfigureAwait(false);
        try
        {
            var requestedAt = _time.GetTimestamp();
            var tokens = await RequestTokens(endpoint, new()
            {
                ["grant_type"] = LinkGrant,
                ["client_id"] = ClientId,
                ["link_code"] = linkCode,
                ["device_name"] = deviceName,
                ["platform"] = platform,
                ["scope"] = Scope,
            }, LinkTimeout, ct).ConfigureAwait(false);
            var device = tokens.DeviceId ?? throw new InvalidDataException("The server did not say which Device was linked.");

            using var waits = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposed.Token);
            _credential = _unpersisted = new DeviceCredential(tokens.RefreshToken!, device, _time.GetUtcNow());
            await Persist(waits.Token).ConfigureAwait(false);
            Accept(tokens, requestedAt);
            return new LinkResult(device);
        }
        finally
        {
            _turn.Release();
            // A link that failed leaves a rotated token off the disk and may leave requests waiting for it: nobody else would ask.
            if (_unpersisted is not null && !_disposed.IsCancellationRequested)
                _ = GetAccessTokenAsync(CancellationToken.None).ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
        }
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            TaskCompletionSource<string>? start = null;
            Task<string> refresh;
            CancellationToken waits;
            lock (_gate)
            {
                if (_state == DeviceSessionState.RelinkRequired)
                    throw RelinkNeeded();
                if (CurrentAccess() is { } current)
                    return current;
                waits = _waits.Token;
                if (_refresh is null)
                {
                    start = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _refresh = start.Task;
                }
                refresh = _refresh;
            }

            // Outside the lock, and not tied to the caller: what was sent has to be received and persisted.
            if (start is not null)
                _ = Run(start, waits);

            try
            {
                return await refresh.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && waits.IsCancellationRequested
                && !_disposed.IsCancellationRequested)
            {
                // A new link replaced the credential: ask again.
            }
        }
    }

    public async Task UnlinkAsync(bool revoke, CancellationToken ct)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(UnlinkPath, new { revoke }, ct).ConfigureAwait(false);
        }
        catch (ProtocolException e) when (e.Status == HttpStatusCode.Unauthorized || e.Code is "invalid_grant"
            || e is { Status: HttpStatusCode.Conflict, Code: "device_not_active" })
        {
            // Already applied: the credential of this Device no longer works.
        }

        await _turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await credentials.ClearAsync(ct).ConfigureAwait(false);
            lock (_gate)
            {
                (_credential, _unpersisted, _access) = (null, null, null);
                _state = DeviceSessionState.None;
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    public void Invalidate(string rejected)
    {
        lock (_gate)
        {
            if (_access == rejected)
                _access = null;
        }
    }

    public void Dispose() => _disposed.Cancel();

    private string? CurrentAccess() =>
        _access is not null && _time.GetElapsedTime(_accessRequestedAt) < _accessLifetime * (2.0 / 3) ? _access : null;

    private static ProtocolException RelinkNeeded() => new(HttpStatusCode.BadRequest, "invalid_grant", false, null, null);

    private async Task Run(TaskCompletionSource<string> completion, CancellationToken waits)
    {
        try
        {
            var token = await Refresh(waits).ConfigureAwait(false);
            Forget(completion.Task);
            completion.SetResult(token);
        }
        catch (Exception e)
        {
            Forget(completion.Task);
            completion.SetException(e);
            _ = completion.Task.Exception; // observed even if every caller gave up
        }
    }

    private void Forget(Task<string> refresh)
    {
        lock (_gate)
        {
            if (_refresh == refresh)
                _refresh = null;
        }
    }

    private async Task<string> Refresh(CancellationToken waits)
    {
        await _turn.WaitAsync(waits).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_state == DeviceSessionState.RelinkRequired)
                    throw RelinkNeeded();
                if (CurrentAccess() is { } current)
                    return current;
            }

            _credential ??= await credentials.LoadAsync(waits).ConfigureAwait(false)
                ?? throw new InvalidOperationException("This Device is not linked.");
            // A rotated token that could not be written yet goes to disk before anything else.
            await Persist(waits).ConfigureAwait(false);
            _state = DeviceSessionState.Active;
            return await Rotate(waits).ConfigureAwait(false);
        }
        finally
        {
            _turn.Release();
        }
    }

    private async Task<string> Rotate(CancellationToken waits)
    {
        var credential = _credential!;
        long? graceStart = null;
        var retries = 0;
        var failures = 0;
        var probe = true;
        while (true)
        {
            if (probe && !await ServerAnswers(waits).ConfigureAwait(false))
            {
                await Task.Delay(NetworkDelay(++failures), _time, waits).ConfigureAwait(false);
                continue;
            }
            probe = true;
            waits.ThrowIfCancellationRequested();

            var requestedAt = _time.GetTimestamp();
            TokenResponse tokens;
            try
            {
                tokens = await RequestTokens(new Uri(TokenPath, UriKind.Relative), new()
                {
                    ["grant_type"] = "refresh_token",
                    ["client_id"] = ClientId,
                    ["refresh_token"] = credential.RefreshToken,
                }, _tokenTimeout, _disposed.Token).ConfigureAwait(false);
            }
            catch (ProtocolException e) when (e.Code == "invalid_grant" || e.Status == HttpStatusCode.Unauthorized)
            {
                lock (_gate)
                {
                    _access = null;
                    _state = DeviceSessionState.RelinkRequired;
                }
                _log("The server rejected the credential of this Device: it has to be linked again.");
                throw;
            }
            catch (ProtocolException e) when (e.Status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                await Task.Delay(e.RetryAfter ?? NetworkDelay(++failures), _time, waits).ConfigureAwait(false);
                continue;
            }
            catch (HttpRequestException e) when (e.HttpRequestError is HttpRequestError.NameResolutionError
                or HttpRequestError.ConnectionError)
            {
                // It never left: it does not count towards the grace.
                await Task.Delay(NetworkDelay(++failures), _time, waits).ConfigureAwait(false);
                continue;
            }
            catch (Exception e) when (ResponseMayBeLost(e))
            {
                graceStart ??= requestedAt;
                if (retries < MaxRetriesInGrace && _time.GetElapsedTime(graceStart.Value) < Grace)
                {
                    retries++;
                    probe = false;
                    continue;
                }
                (graceStart, retries) = (null, 0);
                await Task.Delay(NetworkDelay(++failures), _time, waits).ConfigureAwait(false);
                continue;
            }

            _credential = _unpersisted = credential with { RefreshToken = tokens.RefreshToken!, IssuedAt = _time.GetUtcNow() };
            await Persist(waits).ConfigureAwait(false);
            return Accept(tokens, requestedAt);
        }
    }

    // A certificate the client does not accept goes to the caller: it is not going to be accepted on the next attempt.
    private bool ResponseMayBeLost(Exception e) => !_disposed.IsCancellationRequested && e switch
    {
        ProtocolException p => (int)p.Status >= 500,
        HttpRequestException h => h.HttpRequestError != HttpRequestError.SecureConnectionError,
        _ => e is TimeoutException or IOException or JsonException or InvalidDataException,
    };

    // The refresh token is only presented to a server that has just answered something.
    private async Task<bool> ServerAnswers(CancellationToken waits)
    {
        using var limit = new CancellationTokenSource(_tokenTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(waits, limit.Token);
        try
        {
            using var response = await _http.GetAsync(ProbePath, linked.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (!waits.IsCancellationRequested
            && e is ProtocolException or IOException or OperationCanceledException
                or HttpRequestException { HttpRequestError: not HttpRequestError.SecureConnectionError })
        {
            return false;
        }
    }

    /// <summary>A response that arrives after <paramref name="timeout"/> is discarded unread.</summary>
    private async Task<TokenResponse> RequestTokens(Uri endpoint, Dictionary<string, string> form, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = new CancellationTokenSource(timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        var sending = _http.PostAsync(endpoint, new FormUrlEncodedContent(form), linked.Token);
        try
        {
            using var response = await sending.WaitAsync(linked.Token).ConfigureAwait(false);
            var tokens = await response.Content.ReadFromJsonAsync<TokenResponse>(linked.Token).ConfigureAwait(false);
            return tokens is { AccessToken: not null, RefreshToken: not null }
                ? tokens
                : throw new InvalidDataException("The token response is incomplete.");
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            _ = sending.ContinueWith(
                static late =>
                {
                    if (late.IsCompletedSuccessfully)
                        late.Result.Dispose();
                    else
                        _ = late.Exception;
                },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw new TimeoutException("The server did not answer the token request in time.", e);
        }
    }

    /// <summary>Until the credential is on disk no other request leaves the channel (agente-pc.md 7.2).</summary>
    private async Task Persist(CancellationToken ct)
    {
        for (var attempt = 1; _unpersisted is { } pending; attempt++)
        {
            try
            {
                await credentials.PersistRotatedAsync(pending, ct).ConfigureAwait(false);
                _unpersisted = null;
                _state = DeviceSessionState.Active;
                _channel.Release();
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                _channel.Hold();
                _state = DeviceSessionState.CredentialNotPersisted;
                // The type only: the message of the sink may carry what it was writing.
                _log($"The credential could not be persisted ({e.GetType().Name}); retrying.");
                await Task.Delay(Exponential(FirstPersistDelay, attempt), _time, ct).ConfigureAwait(false);
            }
        }
    }

    private string Accept(TokenResponse tokens, long requestedAt)
    {
        lock (_gate)
        {
            _accessRequestedAt = requestedAt;
            _accessLifetime = TimeSpan.FromSeconds(tokens.ExpiresIn);
            return _access = tokens.AccessToken!;
        }
    }

    private TimeSpan NetworkDelay(int failures) =>
        Exponential(FirstNetworkDelay, failures) * (1 + Jitter * (2 * _random() - 1));

    private static TimeSpan Exponential(TimeSpan first, int attempt)
    {
        var delay = first * Math.Pow(2, Math.Min(attempt - 1, 20));
        return delay < MaxDelay ? delay : MaxDelay;
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expires_in")] double ExpiresIn,
        [property: JsonPropertyName("device_id")] Guid? DeviceId)
    {
        public override string ToString() => "TokenResponse { *** }";
    }
}
