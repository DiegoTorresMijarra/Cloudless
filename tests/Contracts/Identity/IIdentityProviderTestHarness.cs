using System.Collections.Concurrent;
using System.Net;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Contract.Tests.Identity;

/// <summary>
/// What every adapter of <see cref="IIdentityProvider"/> gives to <see cref="IdentityProviderContractTests"/> (ADR-0017, issue 0034):
/// its authorization server running with the settings of the suite, the <see cref="FakeIdentityGrantService"/> in place of the
/// application, a clock the suite moves and a protected resource that validates its access tokens.
/// </summary>
public interface IIdentityProviderTestHarness : IAsyncDisposable
{
    IdentitySettingsSnapshot Settings { get; }

    /// <summary>The application side of the flows: the adapter asks it every decision; the suite configures and observes it.</summary>
    FakeIdentityGrantService Grants { get; }

    /// <summary>The clock of the authorization server (token lifetimes, redemption dates and the grace).</summary>
    ManualClock Clock { get; }

    string AuthorizationPath { get; }
    string TokenPath { get; }

    /// <summary>Public client of the PWA: Authorization Code with PKCE and refresh tokens.</summary>
    string PwaClientId { get; }

    /// <summary>The one registered <c>redirect_uri</c> of <see cref="PwaClientId"/>.</summary>
    string PwaRedirectUri { get; }

    /// <summary>Public client of the agents: the Device link grant and refresh tokens.</summary>
    string DeviceClientId { get; }

    string DeviceLinkGrantType { get; }

    /// <summary>An HTTPS client of the authorization server: no cookies and no automatic redirects.</summary>
    HttpClient Client();

    /// <summary>A browser (cookies, no automatic redirects) already signed in at the authorization server as <paramref name="subject"/>.</summary>
    Task<HttpClient> SignedInBrowserAsync(SessionSubject subject);

    /// <summary>Calls a protected resource with the access token: 200 when the token is accepted, 401 when not.</summary>
    Task<HttpStatusCode> CallApiAsync(string accessToken);

    /// <summary>Runs <paramref name="action"/> with the adapter's <see cref="IIdentityProvider"/> (a new scope every time).</summary>
    Task<T> UseProviderAsync<T>(Func<IIdentityProvider, Task<T>> action);
}

/// <summary>A clock that only moves when the suite moves it.</summary>
public sealed class ManualClock : TimeProvider
{
    private long _ticks = DateTimeOffset.UtcNow.UtcTicks;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}

/// <summary>
/// <see cref="IIdentityGrantService"/> of the contract suite. It grants by default and records what the adapter tells it; the
/// suite chooses the subject of a password login and of each link code, can deny <c>ValidateSessionAsync</c> and can hold a
/// validation in a barrier (<see cref="OnValidate"/>). It never touches a Session itself: revoking is the adapter's job.
/// </summary>
public sealed class FakeIdentityGrantService : IIdentityGrantService
{
    private readonly ConcurrentDictionary<string, SessionSubject> _logins = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SessionSubject> _linkCodes = new(StringComparer.Ordinal);

    public ConcurrentQueue<(SessionId Session, SessionSubject Subject)> ReuseDetected { get; } = new();
    public ConcurrentQueue<(SessionId Session, GrantDenialReason Reason)> Invalidated { get; } = new();
    public ConcurrentQueue<(SessionId Session, UserId User)> TokenRevocations { get; } = new();
    public ConcurrentQueue<DeviceLinkRedemption> LinkRedemptions { get; } = new();
    public ConcurrentQueue<(DeviceId Device, SessionId Session, bool Relinked)> DeviceSessionsIssued { get; } = new();
    public ConcurrentQueue<SessionSubject> Validations { get; } = new();

    /// <summary>When set, every <c>ValidateSessionAsync</c> is denied with this reason.</summary>
    public GrantDenialReason? DenyValidation { get; set; }

    /// <summary>Runs inside <c>ValidateSessionAsync</c> before deciding: the barrier of the concurrency cases.</summary>
    public Func<SessionSubject, Task>? OnValidate { get; set; }

    /// <summary>The password login of <paramref name="userName"/> is granted as <paramref name="subject"/>.</summary>
    public void AcceptLogin(string userName, SessionSubject subject) => _logins[userName] = subject;

    /// <summary>The link <paramref name="code"/> is granted as <paramref name="subject"/> (a Device Session); any other code is refused.</summary>
    public void AcceptLinkCode(string code, SessionSubject subject) => _linkCodes[code] = subject;

    public Task<LiveGrant?> FindLiveGrantAsync(UserId user, ClientId client, CancellationToken ct) => Task.FromResult<LiveGrant?>(null);

    public Task<GrantDecision> AuthenticatePasswordAsync(PasswordLogin login, CancellationToken ct) =>
        Task.FromResult<GrantDecision>(_logins.TryGetValue(login.UserName, out var subject)
            ? new GrantDecision.Granted(subject with { ClientId = login.ClientId })
            : new GrantDecision.Denied(GrantDenialReason.InvalidCredentials));

    public Task<GrantDecision> RedeemDeviceLinkCodeAsync(DeviceLinkRedemption redemption, CancellationToken ct)
    {
        LinkRedemptions.Enqueue(redemption);
        return Task.FromResult<GrantDecision>(redemption.Code is { } code && _linkCodes.TryRemove(code, out var subject)
            ? new GrantDecision.Granted(subject with { ClientId = redemption.ClientId })
            : new GrantDecision.Denied(GrantDenialReason.InvalidGrant));
    }

    public Task<bool> OnDeviceSessionIssuedAsync(DeviceId device, SessionId session, bool relinked, string? sourceAddress, CancellationToken ct)
    {
        DeviceSessionsIssued.Enqueue((device, session, relinked));
        return Task.FromResult(true);
    }

    public Task OnSessionRefreshedAsync(SessionSubject subject, CancellationToken ct) => Task.CompletedTask;

    public async Task<GrantDecision> ValidateSessionAsync(SessionSubject subject, CancellationToken ct)
    {
        Validations.Enqueue(subject);
        if (OnValidate is { } hook)
            await hook(subject);
        return DenyValidation is { } reason ? new GrantDecision.Denied(reason) : new GrantDecision.Granted(subject);
    }

    public Task OnRefreshTokenReuseDetectedAsync(SessionId session, SessionSubject subject, CancellationToken ct)
    {
        ReuseDetected.Enqueue((session, subject));
        return Task.CompletedTask;
    }

    public Task OnSessionInvalidatedAsync(SessionId session, SessionSubject subject, GrantDenialReason reason, CancellationToken ct)
    {
        Invalidated.Enqueue((session, reason));
        return Task.CompletedTask;
    }

    public Task OnTokenRevokedAsync(SessionId session, UserId user, CancellationToken ct)
    {
        TokenRevocations.Enqueue((session, user));
        return Task.CompletedTask;
    }
}
