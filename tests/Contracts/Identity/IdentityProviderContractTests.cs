using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Contract.Tests.Identity;

/// <summary>
/// Contract suite of <see cref="IIdentityProvider"/> (ADR-0008, ADR-0017, issue 0034, identity.md 3.2 and 6.5). Both faces: the
/// output operations on Sessions (and, from issue 0032, on clients) and the observable behaviour of the flows: PKCE S256, exact
/// <c>redirect_uri</c>, single-use code, refresh rotation, reuse detection, the per-kind grace with a single surviving chain,
/// immediate revocation, the lifetimes of <see cref="IIdentitySettings"/>, the Device link grant and the decisions of
/// <see cref="IIdentityGrantService"/>. Every adapter (OpenIddict today, Keycloak or Authentik one day) inherits it and passes it.
/// </summary>
public abstract class IdentityProviderContractTests : IAsyncLifetime
{
    /// <summary>The settings every harness runs with: the grace of Q33 and lifetimes that differ from the defaults.</summary>
    public static IdentitySettingsSnapshot SuiteSettings { get; } = new()
    {
        AccessTokenLifetime = TimeSpan.FromMinutes(7),
        PwaRefreshLifetime = TimeSpan.FromDays(2),
        DeviceRefreshLifetime = TimeSpan.FromDays(8),
        RefreshReuseLeeway = TimeSpan.Zero,
        DeviceRefreshReuseLeeway = TimeSpan.FromSeconds(10),
    };

    /// <summary>The authorization server of the adapter, started with <see cref="SuiteSettings"/> and an empty store.</summary>
    protected abstract Task<IIdentityProviderTestHarness> CreateHarnessAsync(IdentitySettingsSnapshot settings);

    protected IIdentityProviderTestHarness Harness { get; private set; } = null!;

    public async Task InitializeAsync() => Harness = await CreateHarnessAsync(SuiteSettings);

    public async Task DisposeAsync()
    {
        if (Harness is not null)
            await Harness.DisposeAsync();
    }

    // ---------------------------------------------------------------- helpers

    public sealed record Tokens(string AccessToken, string RefreshToken, JsonElement Body);

    private static readonly CancellationToken Ct = CancellationToken.None;

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static (string Verifier, string Challenge) Pkce()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    private static SessionSubject PwaSubject(IIdentityProviderTestHarness h) =>
        new(new UserId(Guid.NewGuid()), GlobalRole.User, SessionKind.Pwa, null, new ClientId(h.PwaClientId), "stamp-" + Guid.NewGuid().ToString("N"));

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<string?> ErrorAsync(HttpResponseMessage response)
    {
        var body = await JsonAsync(response);
        return body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var error) ? error.GetString() : null;
    }

    private static string? QueryValue(Uri? location, string name) =>
        location is null ? null : System.Web.HttpUtility.ParseQueryString(location.IsAbsoluteUri ? location.Query : new Uri(new Uri("https://x"), location).Query)[name];

    private static async Task<HttpResponseMessage> AuthorizeAsync(IIdentityProviderTestHarness h, HttpClient browser, string? challenge,
        string? method = "S256", string? redirectUri = null)
    {
        var query = $"response_type=code&client_id={h.PwaClientId}&redirect_uri={Uri.EscapeDataString(redirectUri ?? h.PwaRedirectUri)}" +
            $"&scope={Uri.EscapeDataString("openid profile offline_access dc.api")}&state=st4te&nonce=n0nce";
        if (challenge is not null) query += $"&code_challenge={challenge}";
        if (method is not null && challenge is not null) query += $"&code_challenge_method={method}";
        return await browser.GetAsync($"{h.AuthorizationPath}?{query}");
    }

    private static Task<HttpResponseMessage> RedeemCodeAsync(IIdentityProviderTestHarness h, string code, string verifier, string? redirectUri = null) =>
        h.Client().PostAsync(h.TokenPath, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = h.PwaClientId, ["code"] = code,
            ["redirect_uri"] = redirectUri ?? h.PwaRedirectUri, ["code_verifier"] = verifier,
        }));

    private static async Task<(string Code, string Verifier)> CodeAsync(IIdentityProviderTestHarness h, SessionSubject subject)
    {
        using var browser = await h.SignedInBrowserAsync(subject);
        var (verifier, challenge) = Pkce();
        var authorize = await AuthorizeAsync(h, browser, challenge);
        var code = QueryValue(authorize.Headers.Location, "code");
        Assert.True(code is not null, $"The authorization endpoint issued no code ({(int)authorize.StatusCode} {authorize.Headers.Location}).");
        return (code!, verifier);
    }

    private static Tokens ReadTokens(JsonElement body) =>
        new(body.GetProperty("access_token").GetString()!, body.TryGetProperty("refresh_token", out var r) ? r.GetString()! : "", body);

    /// <summary>A Pwa Session through the whole Authorization Code + PKCE flow.</summary>
    private static async Task<Tokens> LoginAsync(IIdentityProviderTestHarness h, SessionSubject subject)
    {
        var (code, verifier) = await CodeAsync(h, subject);
        var response = await RedeemCodeAsync(h, code, verifier);
        var body = await JsonAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"The code was not redeemed: {body}");
        return ReadTokens(body);
    }

    private static Task<HttpResponseMessage> LinkAsync(IIdentityProviderTestHarness h, string code) =>
        h.Client().PostAsync(h.TokenPath, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = h.DeviceLinkGrantType, ["client_id"] = h.DeviceClientId, ["scope"] = "offline_access dc.api",
            ["link_code"] = code, ["device_name"] = "Portátil", ["platform"] = "linux",
        }));

    /// <summary>A Device Session through the link grant; the fake application accepts the code for a new Device of <paramref name="user"/>.</summary>
    private static async Task<(Tokens Tokens, DeviceId Device)> LinkDeviceAsync(IIdentityProviderTestHarness h, UserId user)
    {
        var device = new DeviceId(Guid.NewGuid());
        var code = "LINK-" + Guid.NewGuid().ToString("N")[..8];
        h.Grants.AcceptLinkCode(code, new SessionSubject(user, GlobalRole.User, SessionKind.Device, device, new ClientId(h.DeviceClientId), "stamp"));
        var response = await LinkAsync(h, code);
        var body = await JsonAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"The link code was not redeemed: {body}");
        return (ReadTokens(body), device);
    }

    private static Task<HttpResponseMessage> RefreshAsync(IIdentityProviderTestHarness h, string clientId, string refreshToken) =>
        h.Client().PostAsync(h.TokenPath, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = clientId, ["refresh_token"] = refreshToken,
        }));

    private static async Task<Tokens> RefreshOkAsync(IIdentityProviderTestHarness h, string clientId, string refreshToken)
    {
        var response = await RefreshAsync(h, clientId, refreshToken);
        var body = await JsonAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"The refresh was refused: {body}");
        return ReadTokens(body);
    }

    private static async Task AssertRefreshRefusedAsync(IIdentityProviderTestHarness h, string clientId, string refreshToken, string because)
    {
        var response = await RefreshAsync(h, clientId, refreshToken);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{because}: the refresh answered {(int)response.StatusCode}.");
        Assert.Equal("invalid_grant", await ErrorAsync(response));
    }

    private static Task<IReadOnlyList<SessionInfo>> SessionsAsync(IIdentityProviderTestHarness h, SessionQuery query) =>
        h.UseProviderAsync(p => p.ListSessionsAsync(query, Ct));

    private static async Task<SessionInfo> SingleSessionAsync(IIdentityProviderTestHarness h, UserId user, SessionKind kind) =>
        Assert.Single(await SessionsAsync(h, new SessionQuery { UserId = user, Kinds = [kind] }));

    private Task<Tokens> LoginAsync(SessionSubject subject) => LoginAsync(Harness, subject);
    private Task<Tokens> RefreshPwaAsync(string refresh) => RefreshOkAsync(Harness, Harness.PwaClientId, refresh);
    private Task<Tokens> RefreshDeviceAsync(string refresh) => RefreshOkAsync(Harness, Harness.DeviceClientId, refresh);

    // ---------------------------------------------------------------- output face: Sessions

    [Fact]
    public async Task Lists_the_Sessions_with_their_kind_user_Device_client_and_status_and_every_filter_narrows_them()
    {
        var diego = PwaSubject(Harness);
        var ana = PwaSubject(Harness);
        await LoginAsync(diego);
        var (_, device) = await LinkDeviceAsync(Harness, diego.UserId);
        await LoginAsync(ana);

        var all = await SessionsAsync(Harness, new SessionQuery { UserId = diego.UserId });

        Assert.Equal(2, all.Count);
        var pwa = Assert.Single(all, s => s.Kind == SessionKind.Pwa);
        var dev = Assert.Single(all, s => s.Kind == SessionKind.Device);
        Assert.All(all, s => Assert.Equal(diego.UserId, s.UserId));
        Assert.All(all, s => Assert.Equal(SessionStatus.Active, s.Status));
        Assert.Equal(Harness.PwaClientId, pwa.ClientId.Value);
        Assert.Null(pwa.DeviceId);
        Assert.Equal(Harness.DeviceClientId, dev.ClientId.Value);
        Assert.Equal(device, dev.DeviceId);
        Assert.Equal(dev.Id, Assert.Single(await SessionsAsync(Harness, new SessionQuery { DeviceId = device })).Id);
        Assert.Equal(pwa.Id, Assert.Single(await SessionsAsync(Harness, new SessionQuery { UserId = diego.UserId, Kinds = [SessionKind.Pwa] })).Id);
        Assert.Equal(dev.Id, Assert.Single(await SessionsAsync(Harness, new SessionQuery { UserId = diego.UserId, ClientId = new ClientId(Harness.DeviceClientId) })).Id);
        Assert.Equal(dev.Id, Assert.Single(await SessionsAsync(Harness, new SessionQuery { UserId = diego.UserId, ExceptSessionId = pwa.Id })).Id);
        Assert.Empty(await SessionsAsync(Harness, new SessionQuery { UserId = diego.UserId, Status = SessionStatus.Revoked }));
        Assert.Equal(dev.Id, Assert.Single(await SessionsAsync(Harness, new SessionQuery { SessionId = dev.Id, Status = SessionStatus.Active })).Id);
        Assert.Empty(await SessionsAsync(Harness, new SessionQuery { SessionId = new SessionId(Guid.NewGuid()) }));
        Assert.Single(await SessionsAsync(Harness, new SessionQuery { UserId = ana.UserId }));
    }

    // Revocar una Sesión: efecto inmediato en el access token y en el refresh token
    [Fact]
    public async Task Revoking_a_Session_takes_effect_at_once_on_its_access_and_refresh_tokens()
    {
        var diego = PwaSubject(Harness);
        var tokens = await LoginAsync(diego);
        Assert.Equal(HttpStatusCode.OK, await Harness.CallApiAsync(tokens.AccessToken));
        var session = await SingleSessionAsync(Harness, diego.UserId, SessionKind.Pwa);

        Assert.True(await Harness.UseProviderAsync(p => p.RevokeSessionAsync(session.Id, Ct)));

        Assert.Equal(HttpStatusCode.Unauthorized, await Harness.CallApiAsync(tokens.AccessToken));
        await AssertRefreshRefusedAsync(Harness, Harness.PwaClientId, tokens.RefreshToken, "A revoked Session must not refresh");
        Assert.Equal(SessionStatus.Revoked, (await SingleSessionAsync(Harness, diego.UserId, SessionKind.Pwa)).Status);
        Assert.False(await Harness.UseProviderAsync(p => p.RevokeSessionAsync(session.Id, Ct)));
        Assert.False(await Harness.UseProviderAsync(p => p.RevokeSessionAsync(new SessionId(Guid.NewGuid()), Ct)));
    }

    [Fact]
    public async Task Revoking_by_user_revokes_every_Session_of_that_user_and_no_other()
    {
        var diego = PwaSubject(Harness);
        var ana = PwaSubject(Harness);
        var web = await LoginAsync(diego);
        var (device, _) = await LinkDeviceAsync(Harness, diego.UserId);
        var other = await LoginAsync(ana);

        Assert.Equal(2, await Harness.UseProviderAsync(p => p.RevokeSessionsAsync(new SessionQuery { UserId = diego.UserId }, Ct)));

        Assert.Equal(HttpStatusCode.Unauthorized, await Harness.CallApiAsync(web.AccessToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await Harness.CallApiAsync(device.AccessToken));
        Assert.Equal(HttpStatusCode.OK, await Harness.CallApiAsync(other.AccessToken));
        Assert.Equal(0, await Harness.UseProviderAsync(p => p.RevokeSessionsAsync(new SessionQuery { UserId = diego.UserId }, Ct)));
    }

    [Fact]
    public async Task Revoking_by_kind_leaves_the_other_kinds_alive()
    {
        var diego = PwaSubject(Harness);
        var first = await LoginAsync(diego);
        var second = await LoginAsync(diego);
        var (device, _) = await LinkDeviceAsync(Harness, diego.UserId);

        Assert.Equal(2, await Harness.UseProviderAsync(p => p.RevokeSessionsAsync(new SessionQuery { UserId = diego.UserId, Kinds = [SessionKind.Pwa] }, Ct)));

        Assert.Equal(HttpStatusCode.Unauthorized, await Harness.CallApiAsync(first.AccessToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await Harness.CallApiAsync(second.AccessToken));
        Assert.Equal(HttpStatusCode.OK, await Harness.CallApiAsync(device.AccessToken));
        await RefreshDeviceAsync(device.RefreshToken);
    }

    [Fact]
    public async Task Revoking_by_Device_revokes_only_the_Sessions_of_that_Device()
    {
        var diego = PwaSubject(Harness);
        var (laptop, laptopId) = await LinkDeviceAsync(Harness, diego.UserId);
        var (phone, _) = await LinkDeviceAsync(Harness, diego.UserId);

        Assert.Equal(1, await Harness.UseProviderAsync(p => p.RevokeSessionsAsync(new SessionQuery { DeviceId = laptopId }, Ct)));

        Assert.Equal(HttpStatusCode.Unauthorized, await Harness.CallApiAsync(laptop.AccessToken));
        await AssertRefreshRefusedAsync(Harness, Harness.DeviceClientId, laptop.RefreshToken, "The revoked Device Session must not refresh");
        Assert.Equal(HttpStatusCode.OK, await Harness.CallApiAsync(phone.AccessToken));
    }

    [Fact]
    public async Task Revoking_with_an_excluded_Session_keeps_that_one()
    {
        var diego = PwaSubject(Harness);
        var current = await LoginAsync(diego);
        var other = await LoginAsync(diego);
        var sessions = await SessionsAsync(Harness, new SessionQuery { UserId = diego.UserId });
        // The current Session is the one whose access token is accepted after revoking every other one.
        var keep = sessions[0].Id;

        Assert.Equal(1, await Harness.UseProviderAsync(p => p.RevokeSessionsAsync(
            new SessionQuery { UserId = diego.UserId, Kinds = [SessionKind.Pwa], ExceptSessionId = keep }, Ct)));

        var statuses = await SessionsAsync(Harness, new SessionQuery { UserId = diego.UserId });
        Assert.Equal(SessionStatus.Active, Assert.Single(statuses, s => s.Id == keep).Status);
        Assert.Equal(SessionStatus.Revoked, Assert.Single(statuses, s => s.Id != keep).Status);
        var accepted = new[] { await Harness.CallApiAsync(current.AccessToken), await Harness.CallApiAsync(other.AccessToken) };
        Assert.Equal(1, accepted.Count(s => s == HttpStatusCode.OK));
    }

    // ---------------------------------------------------------------- output face: clients (issue 0032)

    [Fact]
    public async Task A_client_registered_with_a_secret_is_confidential_and_stays_so_after_an_edit()
    {
        var secret = "dc_cs_" + new string('a', 43);
        await Harness.UseProviderAsync(p => p.RegisterClientAsync(new OAuthClientRegistration("Confidencial", ["https://cliente.example.org/cb"], ["openid"], RequireConsent: true) { ClientSecret = secret }, Ct));
        var created = Assert.Single(await Harness.UseProviderAsync(p => p.ListClientsAsync(Ct)), c => c.DisplayName == "Confidencial");
        Assert.True(created.Confidential);
        Assert.Equal(created.CreatedAt, created.SecretRotatedAt);

        await Harness.UseProviderAsync(async p =>
        {
            await p.UpdateClientAsync(created.ClientId, new OAuthClientUpdate("Editado", ["https://cliente.example.org/otra"], ["openid"]), Ct);
            return true;
        });

        var edited = Assert.Single(await Harness.UseProviderAsync(p => p.ListClientsAsync(Ct)), c => c.ClientId == created.ClientId);
        Assert.True(edited.Confidential);
        Assert.Equal(created.SecretRotatedAt, edited.SecretRotatedAt);
    }

    [Fact]
    public async Task Rotating_the_secret_moves_its_date_and_a_disabled_client_is_not_rotated()
    {
        var registration = new OAuthClientRegistration("Rotado", ["https://cliente.example.org/cb"], ["openid"], RequireConsent: true)
        {
            ClientSecret = "dc_cs_" + new string('a', 43),
        };
        var created = await Harness.UseProviderAsync(p => p.RegisterClientAsync(registration, Ct));

        Harness.Clock.Advance(TimeSpan.FromSeconds(2));
        var rotation = await Harness.UseProviderAsync(p => p.RotateClientSecretAsync(created.ClientId, "dc_cs_" + new string('b', 43), Ct));

        var rotated = Assert.Single(await Harness.UseProviderAsync(p => p.ListClientsAsync(Ct)), c => c.ClientId == created.ClientId);
        Assert.True(rotated.Confidential);
        Assert.InRange(rotated.SecretRotatedAt!.Value - rotation.RotatedAt, TimeSpan.FromMilliseconds(-1), TimeSpan.FromMilliseconds(1));
        Assert.True(rotated.SecretRotatedAt > created.SecretRotatedAt);
        Assert.Empty(rotation.RevokedSessions);

        await Harness.UseProviderAsync(async p =>
        {
            await p.DisableClientAsync(created.ClientId, Ct);
            return true;
        });
        await Assert.ThrowsAsync<IdentityConcurrencyException>(() => Harness.UseProviderAsync(
            p => p.RotateClientSecretAsync(created.ClientId, "dc_cs_" + new string('c', 43), Ct)));
    }

    [Fact]
    public async Task Registers_a_third_party_client_that_can_start_the_Authorization_Code_flow()
    {
        var client = await Harness.UseProviderAsync(p => p.RegisterClientAsync(
            new OAuthClientRegistration("Cliente", ["https://cliente.example.org/cb"], ["openid", "dc.api"], RequireConsent: true), Ct));

        Assert.Equal(OAuthClientKind.ThirdParty, client.Kind);
        Assert.Contains(await Harness.UseProviderAsync(p => p.ListClientsAsync(Ct)), c => c.ClientId == client.ClientId);
    }

    [Fact]
    public async Task The_client_keeps_who_registered_it_also_after_an_update()
    {
        var createdBy = Guid.NewGuid();
        var own = await Harness.UseProviderAsync(p => p.RegisterClientAsync(
            new OAuthClientRegistration("Cliente", ["https://cliente.example.org/cb"], ["openid"], RequireConsent: true, createdBy), Ct));
        var anonymous = await Harness.UseProviderAsync(p => p.RegisterClientAsync(
            new OAuthClientRegistration("Sin autor", ["https://cliente.example.org/cb"], ["openid"], RequireConsent: true), Ct));
        await Harness.UseProviderAsync(async p =>
        {
            await p.UpdateClientAsync(own.ClientId, new OAuthClientUpdate("Otro", ["https://otro.example.org/cb"], ["openid"]), Ct);
            return true;
        });

        var clients = await Harness.UseProviderAsync(p => p.ListClientsAsync(Ct));

        Assert.Equal(createdBy, own.CreatedByUserId);
        Assert.Equal(createdBy, Assert.Single(clients, c => c.ClientId == own.ClientId).CreatedByUserId);
        Assert.Null(Assert.Single(clients, c => c.ClientId == anonymous.ClientId).CreatedByUserId);
        Assert.All(clients.Where(c => c.Kind != OAuthClientKind.ThirdParty), c => Assert.Null(c.CreatedByUserId));
    }

    [Theory]
    [InlineData("/mcp", null)]
    [InlineData(null, "invalid_target")]
    [InlineData("/other", "invalid_target")]
    public async Task An_authorization_for_dc_mcp_needs_the_MCP_resource_of_the_server(string? path, string? error)
    {
        const string callback = "https://cliente.example.org/cb";
        var client = await Harness.UseProviderAsync(p => p.RegisterClientAsync(
            new OAuthClientRegistration("Claude", [callback], ["dc.mcp"], RequireConsent: true), Ct));
        var resource = path is null ? "" : $"&resource={Uri.EscapeDataString(new Uri(Harness.PwaRedirectUri).GetLeftPart(UriPartial.Authority) + path)}";

        var response = await Harness.Client().GetAsync(
            $"{Harness.AuthorizationPath}?response_type=code&client_id={client.ClientId.Value}&redirect_uri={Uri.EscapeDataString(callback)}" +
            $"&scope=dc.mcp&state=st&code_challenge={new string('a', 43)}&code_challenge_method=S256{resource}", Ct);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        var location = response.Headers.Location!.OriginalString;
        if (error is null)
            Assert.DoesNotContain("error=", location);
        else
            Assert.Contains($"error={error}", location);
    }

    [Fact]
    public async Task Updates_the_name_redirect_uris_and_scopes_of_a_client()
    {
        var client = await Harness.UseProviderAsync(p => p.RegisterClientAsync(
            new OAuthClientRegistration("Cliente", ["https://cliente.example.org/cb"], ["openid"], RequireConsent: true), Ct));

        await Harness.UseProviderAsync(async p =>
        {
            await p.UpdateClientAsync(client.ClientId, new OAuthClientUpdate("Otro", ["https://otro.example.org/cb"], ["openid", "dc.api"]), Ct);
            return true;
        });

        var updated = Assert.Single(await Harness.UseProviderAsync(p => p.ListClientsAsync(Ct)), c => c.ClientId == client.ClientId);
        Assert.Equal("Otro", updated.DisplayName);
        Assert.Equal(["https://otro.example.org/cb"], updated.RedirectUris);
    }

    [Fact]
    public async Task Disabling_a_client_revokes_its_Sessions_and_lists_it_as_disabled()
    {
        var client = await Harness.UseProviderAsync(p => p.RegisterClientAsync(
            new OAuthClientRegistration("Cliente", ["https://cliente.example.org/cb"], ["openid"], RequireConsent: true), Ct));

        await Harness.UseProviderAsync(async p =>
        {
            await p.DisableClientAsync(client.ClientId, Ct);
            return true;
        });

        Assert.NotNull(Assert.Single(await Harness.UseProviderAsync(p => p.ListClientsAsync(Ct)), c => c.ClientId == client.ClientId).DisabledAt);
        Assert.Empty(await SessionsAsync(Harness, new SessionQuery { ClientId = client.ClientId, Status = SessionStatus.Active }));
    }

    [Fact]
    public async Task Lists_the_first_party_clients_too()
    {
        var clients = await Harness.UseProviderAsync(p => p.ListClientsAsync(Ct));

        Assert.Contains(clients, c => c.ClientId.Value == Harness.PwaClientId);
        Assert.Contains(clients, c => c.ClientId.Value == Harness.DeviceClientId);
    }

    [Fact]
    public async Task Revoking_by_client_revokes_only_the_Sessions_of_that_client()
    {
        var diego = PwaSubject(Harness);
        await LoginAsync(diego);
        var (device, _) = await LinkDeviceAsync(Harness, diego.UserId);

        Assert.Equal(1, await Harness.UseProviderAsync(p => p.RevokeSessionsAsync(new SessionQuery { ClientId = new ClientId(Harness.PwaClientId), UserId = diego.UserId }, Ct)));
        Assert.Equal(HttpStatusCode.OK, await Harness.CallApiAsync(device.AccessToken));
    }

    // ---------------------------------------------------------------- flow face: Authorization Code + PKCE

    [Fact]
    public async Task PKCE_S256_is_required_and_plain_is_refused()
    {
        var diego = PwaSubject(Harness);
        using var browser = await Harness.SignedInBrowserAsync(diego);
        var (verifier, challenge) = Pkce();

        var without = await AuthorizeAsync(Harness, browser, challenge: null);
        Assert.Null(QueryValue(without.Headers.Location, "code"));
        var plain = await AuthorizeAsync(Harness, browser, verifier, method: "plain");
        Assert.Null(QueryValue(plain.Headers.Location, "code"));

        var code = QueryValue((await AuthorizeAsync(Harness, browser, challenge)).Headers.Location, "code");
        Assert.NotNull(code);
        var wrong = await RedeemCodeAsync(Harness, code!, Pkce().Verifier);
        Assert.Equal("invalid_grant", await ErrorAsync(wrong));
    }

    [Fact]
    public async Task The_redirect_uri_must_be_exactly_the_registered_one()
    {
        var diego = PwaSubject(Harness);
        using var browser = await Harness.SignedInBrowserAsync(diego);
        var (verifier, challenge) = Pkce();

        foreach (var other in new[] { Harness.PwaRedirectUri + "/", Harness.PwaRedirectUri + "?x=1", Harness.PwaRedirectUri.ToUpperInvariant(), "https://evil.example.org/auth/callback" })
        {
            var response = await AuthorizeAsync(Harness, browser, challenge, redirectUri: other);
            Assert.True(response.Headers.Location is null || !response.Headers.Location.ToString().StartsWith(other, StringComparison.Ordinal),
                $"The authorization endpoint redirected to the unregistered {other}.");
            Assert.Null(QueryValue(response.Headers.Location, "code"));
        }

        // The token request must repeat the same redirect_uri.
        var code = QueryValue((await AuthorizeAsync(Harness, browser, challenge)).Headers.Location, "code")!;
        Assert.Equal("invalid_grant", await ErrorAsync(await RedeemCodeAsync(Harness, code, verifier, Harness.PwaRedirectUri + "/")));
    }

    [Fact]
    public async Task An_authorization_code_can_be_redeemed_only_once()
    {
        var (code, verifier) = await CodeAsync(Harness, PwaSubject(Harness));

        Assert.Equal(HttpStatusCode.OK, (await RedeemCodeAsync(Harness, code, verifier)).StatusCode);
        var again = await RedeemCodeAsync(Harness, code, verifier);

        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("invalid_grant", await ErrorAsync(again));
    }

    // ---------------------------------------------------------------- flow face: rotation and reuse

    [Fact]
    public Task Every_refresh_rotates_the_refresh_token() => RotationCaseAsync(Harness);

    /// <summary>The rotation case, reachable from the test that checks the suite detects an adapter that does not rotate.</summary>
    public static async Task RotationCaseAsync(IIdentityProviderTestHarness h)
    {
        var r1 = (await LoginAsync(h, PwaSubject(h))).RefreshToken;

        var response = await RefreshAsync(h, h.PwaClientId, r1);
        var body = await JsonAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"The refresh was refused: {body}");
        var r2 = body.TryGetProperty("refresh_token", out var issued) ? issued.GetString() : null;
        Assert.True(!string.IsNullOrEmpty(r2) && r2 != r1,
            "The adapter does not rotate refresh tokens: a refresh must return a new refresh token.");
        Assert.True((await RefreshAsync(h, h.PwaClientId, r1)).StatusCode == HttpStatusCode.BadRequest,
            "The adapter does not rotate refresh tokens: the redeemed refresh token still works.");
    }

    // Escenario: reutilización revoca la familia
    [Fact]
    public async Task Presenting_a_redeemed_refresh_token_revokes_the_family_and_reports_the_Session()
    {
        var diego = PwaSubject(Harness);
        var r1 = (await LoginAsync(diego)).RefreshToken;
        var current = await RefreshPwaAsync(r1);
        var session = await SingleSessionAsync(Harness, diego.UserId, SessionKind.Pwa);

        await AssertRefreshRefusedAsync(Harness, Harness.PwaClientId, r1, "A redeemed refresh token is reuse");

        await AssertRefreshRefusedAsync(Harness, Harness.PwaClientId, current.RefreshToken, "R2 must die with its family");
        Assert.Equal(HttpStatusCode.Unauthorized, await Harness.CallApiAsync(current.AccessToken));
        var reported = Assert.Single(Harness.Grants.ReuseDetected);
        Assert.Equal(session.Id, reported.Session);
        Assert.Equal(diego.UserId, reported.Subject.UserId);
        Assert.Equal(SessionStatus.Revoked, (await SingleSessionAsync(Harness, diego.UserId, SessionKind.Pwa)).Status);
    }

    // Escenario: gracia solo para Sesiones Device (Q33)
    [Fact]
    public async Task Only_a_Device_Session_has_a_grace_a_Pwa_one_is_revoked_as_reuse()
    {
        var diego = PwaSubject(Harness);
        var pwaR1 = (await LoginAsync(diego)).RefreshToken;
        var (device, _) = await LinkDeviceAsync(Harness, diego.UserId);
        await RefreshPwaAsync(pwaR1);
        await RefreshDeviceAsync(device.RefreshToken);
        Harness.Clock.Advance(TimeSpan.FromSeconds(3));

        var retry = await RefreshDeviceAsync(device.RefreshToken);
        await AssertRefreshRefusedAsync(Harness, Harness.PwaClientId, pwaR1, "A Pwa Session has no grace");

        var deviceSession = await SingleSessionAsync(Harness, diego.UserId, SessionKind.Device);
        var pwaSession = await SingleSessionAsync(Harness, diego.UserId, SessionKind.Pwa);
        Assert.Equal(SessionStatus.Active, deviceSession.Status);
        Assert.Equal(HttpStatusCode.OK, await Harness.CallApiAsync(retry.AccessToken));
        Assert.Equal(SessionStatus.Revoked, pwaSession.Status);
        Assert.Equal(pwaSession.Id, Assert.Single(Harness.Grants.ReuseDetected).Session);
    }

    // Escenario: presentar R2 tras un reintento en gracia es reutilización (Q33)
    [Fact]
    public async Task Presenting_R2_after_a_retry_inside_the_grace_is_reuse()
    {
        var diego = PwaSubject(Harness);
        var (device, _) = await LinkDeviceAsync(Harness, diego.UserId);
        var r2 = await RefreshDeviceAsync(device.RefreshToken);
        Harness.Clock.Advance(TimeSpan.FromSeconds(3));
        var r2Prime = await RefreshDeviceAsync(device.RefreshToken);
        var session = await SingleSessionAsync(Harness, diego.UserId, SessionKind.Device);

        await AssertRefreshRefusedAsync(Harness, Harness.DeviceClientId, r2.RefreshToken, "R2 was superseded by the retry");

        await AssertRefreshRefusedAsync(Harness, Harness.DeviceClientId, r2Prime.RefreshToken, "R2' must die with its family");
        Assert.Equal(HttpStatusCode.Unauthorized, await Harness.CallApiAsync(r2Prime.AccessToken));
        Assert.Equal(session.Id, Assert.Single(Harness.Grants.ReuseDetected).Session);
    }

    // Escenario: reintento fuera de la gracia de un Dispositivo
    [Fact]
    public async Task A_retry_of_a_Device_outside_the_grace_is_reuse()
    {
        var diego = PwaSubject(Harness);
        var (device, _) = await LinkDeviceAsync(Harness, diego.UserId);
        var r2 = await RefreshDeviceAsync(device.RefreshToken);
        Harness.Clock.Advance(TimeSpan.FromSeconds(11));
        var session = await SingleSessionAsync(Harness, diego.UserId, SessionKind.Device);

        await AssertRefreshRefusedAsync(Harness, Harness.DeviceClientId, device.RefreshToken, "11 s is outside the 10 s grace");

        await AssertRefreshRefusedAsync(Harness, Harness.DeviceClientId, r2.RefreshToken, "R2 must die with its family");
        Assert.Equal(session.Id, Assert.Single(Harness.Grants.ReuseDetected).Session);
        Assert.Equal(SessionStatus.Revoked, (await SingleSessionAsync(Harness, diego.UserId, SessionKind.Device)).Status);
    }

    // Escenario: tres canjes de R1 dentro de la gracia
    [Fact]
    public async Task After_three_redemptions_of_R1_inside_the_grace_only_the_newest_successor_works()
    {
        var diego = PwaSubject(Harness);
        var (device, _) = await LinkDeviceAsync(Harness, diego.UserId);
        var r1 = device.RefreshToken;
        await RefreshDeviceAsync(r1);
        Harness.Clock.Advance(TimeSpan.FromSeconds(3));
        var r2Prime = await RefreshDeviceAsync(r1);
        Harness.Clock.Advance(TimeSpan.FromSeconds(2));
        var r2Second = await RefreshDeviceAsync(r1);
        var session = await SingleSessionAsync(Harness, diego.UserId, SessionKind.Device);

        var r3 = await RefreshDeviceAsync(r2Second.RefreshToken);
        Assert.Empty(Harness.Grants.ReuseDetected);

        await AssertRefreshRefusedAsync(Harness, Harness.DeviceClientId, r2Prime.RefreshToken, "R2' was superseded by R2''");
        await AssertRefreshRefusedAsync(Harness, Harness.DeviceClientId, r3.RefreshToken, "R3 must die with its family");
        Assert.Equal(session.Id, Assert.Single(Harness.Grants.ReuseDetected).Session);
    }

    // Escenario: dos canjes concurrentes de R1 dentro de la gracia
    [Fact]
    public async Task Two_concurrent_redemptions_of_R1_inside_the_grace_are_serialized_and_only_the_newest_survives()
    {
        var diego = PwaSubject(Harness);
        var (device, _) = await LinkDeviceAsync(Harness, diego.UserId);
        var r1 = device.RefreshToken;
        await RefreshDeviceAsync(r1);
        Harness.Clock.Advance(TimeSpan.FromSeconds(2));

        // Barrier: the first redemption stays inside ValidateSessionAsync until the second one has had time to get there too.
        var firstInside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inside = 0;
        var maxInside = 0;
        Harness.Grants.OnValidate = async _ =>
        {
            var now = Interlocked.Increment(ref inside);
            InterlockedMax(ref maxInside, now);
            firstInside.TrySetResult();
            await release.Task;
            Interlocked.Decrement(ref inside);
        };

        var first = RefreshDeviceAsync(r1);
        var reached = await Task.WhenAny(firstInside.Task, first, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.True(reached == firstInside.Task, "The first retry of R1 inside the grace never reached ValidateSessionAsync.");
        var second = RefreshDeviceAsync(r1);
        await Task.Delay(TimeSpan.FromMilliseconds(750));
        Assert.Equal(1, Volatile.Read(ref inside));
        release.TrySetResult();
        var older = await first;
        var newer = await second;
        Harness.Grants.OnValidate = null;

        Assert.Equal(1, maxInside);
        Assert.NotEqual(older.RefreshToken, newer.RefreshToken);
        Assert.Empty(Harness.Grants.ReuseDetected);
        await RefreshDeviceAsync(newer.RefreshToken);
        await AssertRefreshRefusedAsync(Harness, Harness.DeviceClientId, older.RefreshToken, "The successor of the first redemption was superseded");
        Assert.Single(Harness.Grants.ReuseDetected);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        do seen = Volatile.Read(ref target); while (value > seen && Interlocked.CompareExchange(ref target, value, seen) != seen);
    }

    // Escenario: canje en gracia cuando un hermano ya se usó
    [Fact]
    public async Task A_retry_inside_the_grace_after_a_successor_was_redeemed_is_reuse()
    {
        var diego = PwaSubject(Harness);
        var (device, _) = await LinkDeviceAsync(Harness, diego.UserId);
        var r2 = await RefreshDeviceAsync(device.RefreshToken);
        var r3 = await RefreshDeviceAsync(r2.RefreshToken);
        Harness.Clock.Advance(TimeSpan.FromSeconds(2));
        var session = await SingleSessionAsync(Harness, diego.UserId, SessionKind.Device);

        await AssertRefreshRefusedAsync(Harness, Harness.DeviceClientId, device.RefreshToken, "R2 was already redeemed for real");

        await AssertRefreshRefusedAsync(Harness, Harness.DeviceClientId, r3.RefreshToken, "R3 must die with its family");
        Assert.Equal(HttpStatusCode.Unauthorized, await Harness.CallApiAsync(r3.AccessToken));
        Assert.Equal(session.Id, Assert.Single(Harness.Grants.ReuseDetected).Session);
    }

    // ---------------------------------------------------------------- flow face: lifetimes

    [Fact]
    public async Task The_lifetimes_come_from_the_settings()
    {
        var diego = PwaSubject(Harness);
        var pwa = await LoginAsync(diego);
        var (device, _) = await LinkDeviceAsync(Harness, diego.UserId);
        // expires_in may lose the second the token's exp claim rounds away.
        var access = (int)Harness.Settings.AccessTokenLifetime.TotalSeconds;
        Assert.InRange(pwa.Body.GetProperty("expires_in").GetInt32(), access - 1, access);
        Assert.InRange(device.Body.GetProperty("expires_in").GetInt32(), access - 1, access);

        Harness.Clock.Advance(Harness.Settings.AccessTokenLifetime + TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await Harness.CallApiAsync(pwa.AccessToken));

        // Each refresh renews the lifetime of its kind: PwaRefreshLifetime (2 days) and DeviceRefreshLifetime (8 days).
        Harness.Clock.Advance(TimeSpan.FromDays(1));
        var pwa2 = await RefreshPwaAsync(pwa.RefreshToken);
        Harness.Clock.Advance(Harness.Settings.PwaRefreshLifetime + TimeSpan.FromMinutes(1));
        await AssertRefreshRefusedAsync(Harness, Harness.PwaClientId, pwa2.RefreshToken, "The Pwa refresh token outlived PwaRefreshLifetime");
        var device2 = await RefreshDeviceAsync(device.RefreshToken);
        Harness.Clock.Advance(Harness.Settings.DeviceRefreshLifetime + TimeSpan.FromMinutes(1));
        await AssertRefreshRefusedAsync(Harness, Harness.DeviceClientId, device2.RefreshToken, "The Device refresh token outlived DeviceRefreshLifetime");
    }

    // ---------------------------------------------------------------- flow face: the link grant and the decisions of the application

    [Fact]
    public async Task The_link_grant_delegates_the_decision_and_reports_the_new_Device_Session()
    {
        var diego = PwaSubject(Harness);

        var (tokens, device) = await LinkDeviceAsync(Harness, diego.UserId);

        var redemption = Assert.Single(Harness.Grants.LinkRedemptions);
        Assert.Equal("Portátil", redemption.DeviceName);
        Assert.Equal("linux", redemption.Platform);
        Assert.Equal(Harness.DeviceClientId, redemption.ClientId.Value);
        Assert.Equal(device.Value, tokens.Body.GetProperty("device_id").GetGuid());
        var session = await SingleSessionAsync(Harness, diego.UserId, SessionKind.Device);
        var issued = Assert.Single(Harness.Grants.DeviceSessionsIssued);
        Assert.Equal((device, session.Id, false), issued);
        Assert.Equal(HttpStatusCode.OK, await Harness.CallApiAsync(tokens.AccessToken));
        await RefreshDeviceAsync(tokens.RefreshToken);

        var refused = await LinkAsync(Harness, "NOPE-0000");
        Assert.Equal("invalid_grant", await ErrorAsync(refused));
        Assert.Single(await SessionsAsync(Harness, new SessionQuery { UserId = diego.UserId }));
    }

    // Escenario: decisión denegada por la aplicación
    [Fact]
    public async Task A_refresh_denied_by_ValidateSession_is_invalid_grant_and_the_Session_is_revoked()
    {
        var diego = PwaSubject(Harness);
        var tokens = await LoginAsync(diego);
        var session = await SingleSessionAsync(Harness, diego.UserId, SessionKind.Pwa);
        Harness.Grants.DenyValidation = GrantDenialReason.SecurityStampChanged;

        await AssertRefreshRefusedAsync(Harness, Harness.PwaClientId, tokens.RefreshToken, "ValidateSessionAsync denied the Session");

        Assert.Equal(SessionStatus.Revoked, (await SingleSessionAsync(Harness, diego.UserId, SessionKind.Pwa)).Status);
        Assert.Equal((session.Id, GrantDenialReason.SecurityStampChanged), Assert.Single(Harness.Grants.Invalidated));
        Harness.Grants.DenyValidation = null;
        Assert.Equal(HttpStatusCode.Unauthorized, await Harness.CallApiAsync(tokens.AccessToken));
    }

    [Fact]
    public async Task An_access_token_denied_by_ValidateSession_is_401_and_the_Session_is_revoked()
    {
        var diego = PwaSubject(Harness);
        var (device, _) = await LinkDeviceAsync(Harness, diego.UserId);
        var session = await SingleSessionAsync(Harness, diego.UserId, SessionKind.Device);
        Harness.Grants.DenyValidation = GrantDenialReason.SessionNotCurrent;

        Assert.Equal(HttpStatusCode.Unauthorized, await Harness.CallApiAsync(device.AccessToken));

        Harness.Grants.DenyValidation = null;
        Assert.Equal(SessionStatus.Revoked, (await SingleSessionAsync(Harness, diego.UserId, SessionKind.Device)).Status);
        Assert.Equal((session.Id, GrantDenialReason.SessionNotCurrent), Assert.Single(Harness.Grants.Invalidated));
        await AssertRefreshRefusedAsync(Harness, Harness.DeviceClientId, device.RefreshToken, "The Session was revoked");
    }

    [Fact]
    public async Task Refresh_and_access_tokens_carry_the_Session_to_ValidateSession()
    {
        var diego = PwaSubject(Harness);
        var (device, deviceId) = await LinkDeviceAsync(Harness, diego.UserId);
        var session = await SingleSessionAsync(Harness, diego.UserId, SessionKind.Device);

        await RefreshDeviceAsync(device.RefreshToken);
        await Harness.CallApiAsync(device.AccessToken);

        Assert.NotEmpty(Harness.Grants.Validations);
        Assert.All(Harness.Grants.Validations, s =>
        {
            Assert.Equal(SessionKind.Device, s.Kind);
            Assert.Equal(deviceId, s.DeviceId);
            Assert.Equal(session.Id, s.Session);
        });
    }
}
