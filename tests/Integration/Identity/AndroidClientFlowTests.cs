using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0222: the first-party OAuth client <c>devicecloud-android</c> and the owner of the Device in the link response, over HTTP with
/// PostgreSQL and the real OpenIddict (ADR-0017, integration layer).
/// </summary>
public sealed class AndroidClientFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string AndroidClient = "devicecloud-android";
    private const string AndroidCallback = "https://app.devicecloud.invalid/oauth/callback";
    private const string Scopes = "openid profile offline_access dc.api";
    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    private async Task<OidcTestHost> StartAsync(Action<IServiceCollection>? configureServices = null)
    {
        var database = $"android_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, configureServices: configureServices);
    }

    private static async Task<UserId> SeedLuciaAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var now = DateTimeOffset.UtcNow;
        var user = User.Create(UserId.New(), UserName.Create("lucia"), "Lucía", GlobalRole.User, null, now);
        user.Activate(now);
        await users.AddAsync(user, UserCredential.CreatePassword(UserCredentialId.New(), user.Id, hasher.Hash(Password), now), CancellationToken.None);
        return user.Id;
    }

    private static string AuthorizePath(string? challenge, string? method = "S256", string redirectUri = AndroidCallback) =>
        $"/connect/authorize?response_type=code&client_id={AndroidClient}" +
        $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope={Uri.EscapeDataString(Scopes)}&state=st4te&nonce=n0nce" +
        (challenge is null ? "" : $"&code_challenge={challenge}") +
        (method is null ? "" : $"&code_challenge_method={method}");

    private static (string Verifier, string Challenge) Pkce()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    private static Task<HttpResponseMessage> TokenAsync(HttpClient client, params (string Key, string Value)[] form) =>
        client.PostAsync("/connect/token", new FormUrlEncodedContent(form.ToDictionary(f => f.Key, f => f.Value)));

    private static Task<HttpResponseMessage> RefreshAsync(HttpClient client, string refreshToken) =>
        TokenAsync(client, ("grant_type", "refresh_token"), ("client_id", AndroidClient), ("refresh_token", refreshToken));

    /// <summary>The whole flow of the app: the cookie login in its own browser, authorize and redeem with PKCE.</summary>
    private static async Task<JsonElement> AppLoginAsync(OidcTestHost host, string userName = "lucia")
    {
        using var webView = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAttemptAsync(webView, userName, Password)).StatusCode);
        var (verifier, challenge) = Pkce();
        var authorize = await webView.GetAsync(AuthorizePath(challenge));
        Assert.True(authorize.StatusCode == HttpStatusCode.Redirect, $"{(int)authorize.StatusCode} {await authorize.Content.ReadAsStringAsync()}");
        var location = authorize.Headers.Location!;
        Assert.StartsWith(AndroidCallback + "?", location.ToString());
        var code = System.Web.HttpUtility.ParseQueryString(location.Query)["code"];
        Assert.False(string.IsNullOrEmpty(code), location.ToString());
        var redeem = await TokenAsync(webView, ("grant_type", "authorization_code"), ("client_id", AndroidClient), ("code", code!),
            ("redirect_uri", AndroidCallback), ("code_verifier", verifier));
        Assert.True(redeem.IsSuccessStatusCode, await redeem.Content.ReadAsStringAsync());
        return await JsonAsync(redeem);
    }

    private static string Access(JsonElement tokens) => tokens.GetProperty("access_token").GetString()!;

    // Escenario: inicio de sesión de la app
    [Fact]
    public async Task The_app_logs_in_with_PKCE_and_gets_an_access_token_and_a_refresh_token_that_rotates()
    {
        await using var host = await StartAsync();
        var lucia = await SeedLuciaAsync(host);

        var tokens = await AppLoginAsync(host);

        var me = await SendAsync(host, HttpMethod.Get, "/api/me", null, Access(tokens));
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(lucia.Value, (await JsonAsync(me)).GetProperty("id").GetGuid());
        var refreshed = await RefreshAsync(host.SecureClient(), tokens.GetProperty("refresh_token").GetString()!);
        Assert.True(refreshed.IsSuccessStatusCode, await refreshed.Content.ReadAsStringAsync());
    }

    // La Sesión de la app no tiene gracia de reutilización, como la de la PWA (identity.md §14.1).
    [Fact]
    public async Task A_refresh_token_of_the_app_used_twice_revokes_its_Session_without_grace()
    {
        await using var host = await StartAsync();
        await SeedLuciaAsync(host);
        var first = (await AppLoginAsync(host)).GetProperty("refresh_token").GetString()!;
        var second = (await JsonAsync(await RefreshAsync(host.SecureClient(), first))).GetProperty("refresh_token").GetString()!;

        Assert.Equal("invalid_grant", (await JsonAsync(await RefreshAsync(host.SecureClient(), first))).GetProperty("error").GetString());
        Assert.Equal("invalid_grant", (await JsonAsync(await RefreshAsync(host.SecureClient(), second))).GetProperty("error").GetString());
    }

    // Escenario: la Sesión de la app es una Sesión Pwa
    [Fact]
    public async Task The_Session_of_the_app_is_a_Pwa_Session_and_can_create_a_link_code()
    {
        await using var host = await StartAsync();
        await SeedLuciaAsync(host);
        var tokens = await AppLoginAsync(host);

        var principal = await JsonAsync(await host.GetPrincipalAsync(Access(tokens), secure: true));
        var created = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, Access(tokens));

        Assert.Equal("Pwa", principal.GetProperty("sessionKind").GetString());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    // Escenario: redirect_uri distinta
    [Theory]
    [InlineData("https://localhost/auth/callback")]
    [InlineData("https://nube.example.org/auth/callback")]
    [InlineData(AndroidCallback + "/")]
    public async Task Another_redirect_uri_is_400_invalid_request_and_does_not_redirect(string redirectUri)
    {
        await using var host = await StartAsync();
        await SeedLuciaAsync(host);
        using var webView = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAttemptAsync(webView, "lucia", Password)).StatusCode);

        var response = await webView.GetAsync(AuthorizePath(Pkce().Challenge, redirectUri: redirectUri));

        await AssertInvalidRequestWithoutRedirectAsync(response, "redirect_uri");
    }

    // Escenario: petición sin PKCE
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "plain")]
    [InlineData(false, "S256")]
    public async Task Without_S256_PKCE_the_answer_is_400_invalid_request_without_redirect(bool withChallenge, string? method)
    {
        await using var host = await StartAsync();
        await SeedLuciaAsync(host);
        using var webView = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAttemptAsync(webView, "lucia", Password)).StatusCode);

        var response = await webView.GetAsync(AuthorizePath(withChallenge ? Pkce().Challenge : null, method));

        await AssertInvalidRequestWithoutRedirectAsync(response, "code_challenge");
    }

    private static async Task AssertInvalidRequestWithoutRedirectAsync(HttpResponseMessage response, string parameter)
    {
        var body = await response.Content.ReadAsStringAsync();
        var description = $"{(int)response.StatusCode} location={response.Headers.Location} body={body}";
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, description);
        Assert.Null(response.Headers.Location);
        Assert.True(body.Contains("invalid_request", StringComparison.Ordinal), description);
        Assert.True(body.Contains(parameter, StringComparison.Ordinal), description); // rejected for this, not for an unknown client
    }

    [Fact]
    public async Task The_app_client_is_seeded_as_a_public_first_party_client_with_one_exact_redirect_uri()
    {
        await using var host = await StartAsync();
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();

        var application = await manager.FindByClientIdAsync(AndroidClient);

        Assert.NotNull(application);
        var descriptor = new OpenIddictApplicationDescriptor();
        await manager.PopulateAsync(descriptor, application);
        Assert.Equal(OpenIddictConstants.ClientTypes.Public, descriptor.ClientType);
        Assert.Equal(OpenIddictConstants.ConsentTypes.Implicit, descriptor.ConsentType);
        Assert.Equal([AndroidCallback], descriptor.RedirectUris.Select(u => u.ToString()));
        Assert.Equal("first_party", descriptor.Properties["dc_client_kind"].GetString());
    }

    // Escenario: el cliente de primera parte no se modifica
    [Fact]
    public async Task Editing_a_first_party_client_is_409_client_is_first_party()
    {
        await using var host = await StartAsync();
        var admin = await host.MintAsync("pwa", role: "superadmin");

        var edited = await SendAsync(host, HttpMethod.Patch, $"/api/admin/oauth-clients/{AndroidClient}", new { displayName = "Otro" }, admin);
        var disabled = await SendAsync(host, HttpMethod.Post, $"/api/admin/oauth-clients/{AndroidClient}/disable", null, admin);

        foreach (var response in new[] { edited, disabled })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("client_is_first_party", (await JsonAsync(response)).GetProperty("code").GetString());
        }
    }

    // Escenario: cuenta dueña al vincular (también al revincular, identity.md §14.3)
    [Fact]
    public async Task Linking_and_relinking_say_whose_account_the_Device_belongs_to()
    {
        await using var host = await StartAsync();
        await SeedLuciaAsync(host);
        var bearer = await LoginAsync(host, "lucia");

        var linked = await LinkAsync(host, bearer);
        var deviceId = linked.GetProperty("device_id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Post, $"/api/devices/{deviceId}/force-relink", null, bearer)).StatusCode);
        var relinked = await LinkAsync(host, bearer, deviceId);
        Assert.Equal(deviceId, relinked.GetProperty("device_id").GetGuid());

        foreach (var response in new[] { linked, relinked })
        {
            Assert.True(response.TryGetProperty("dc_owner_user_name", out _), "dc_owner_user_name is missing: " + response);
            Assert.Equal("lucia", response.GetProperty("dc_owner_user_name").GetString());
            Assert.Equal("Lucía", response.GetProperty("dc_owner_display_name").GetString());
        }
        // Only the answer to the link grant carries them.
        var refreshed = await TokenAsync(host.SecureClient(), ("grant_type", "refresh_token"), ("client_id", "devicecloud-agent"),
            ("refresh_token", relinked.GetProperty("refresh_token").GetString()!));
        Assert.False((await JsonAsync(refreshed)).TryGetProperty("dc_owner_user_name", out _));
    }

    // The code is consumed by the use case: nothing read after that may leave the app without its tokens (identity.md §14.3).
    [Fact]
    public async Task The_owner_is_not_read_again_after_the_code_is_consumed()
    {
        var users = new UserReadsFailAfterRedeem();
        await using var host = await StartAsync(users.Decorate);
        await SeedLuciaAsync(host);
        var bearer = await LoginAsync(host, "lucia");

        users.Enabled = true;
        var linked = await LinkAsync(host, bearer);
        users.Enabled = false;
        var deviceId = linked.GetProperty("device_id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Post, $"/api/devices/{deviceId}/force-relink", null, bearer)).StatusCode);
        var code = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", new { deviceId }, bearer);
        var relinkCode = (await JsonAsync(code)).GetProperty("code").GetString()!;
        users.Enabled = true;
        var relinked = await RedeemAsync(host, relinkCode);

        foreach (var response in new[] { linked, relinked })
        {
            Assert.Equal("lucia", response.GetProperty("dc_owner_user_name").GetString());
            Assert.Equal("Lucía", response.GetProperty("dc_owner_display_name").GetString());
        }
    }

    /// <summary>While enabled, every user read after a link code has been redeemed fails.</summary>
    private sealed class UserReadsFailAfterRedeem
    {
        private volatile bool _enabled;
        private volatile bool _redeemed;

        public bool Enabled
        {
            set
            {
                _redeemed = false;
                _enabled = value;
            }
        }

        public void Decorate(IServiceCollection services)
        {
            Wrap<IDeviceLinkCodeRepository>(services, method =>
            {
                if (method == nameof(IDeviceLinkCodeRepository.TryRedeemAsync)) _redeemed = true;
            });
            Wrap<IUserRepository>(services, method =>
            {
                if (_enabled && _redeemed && method.StartsWith("Get", StringComparison.Ordinal))
                    throw new InvalidOperationException("The user was read after the link code was consumed.");
            });
        }

        private static void Wrap<T>(IServiceCollection services, Action<string> before) where T : class
        {
            var inner = services.Last(d => d.ServiceType == typeof(T));
            services.Remove(inner);
            services.Add(new ServiceDescriptor(typeof(T), provider =>
            {
                var target = inner.ImplementationFactory?.Invoke(provider)
                    ?? inner.ImplementationInstance
                    ?? ActivatorUtilities.CreateInstance(provider, inner.ImplementationType!);
                var proxy = DispatchProxy.Create<T, Interceptor<T>>();
                var interceptor = (Interceptor<T>)(object)proxy;
                interceptor.Target = (T)target;
                interceptor.Before = before;
                return proxy;
            }, inner.Lifetime));
        }
    }

    public class Interceptor<T> : DispatchProxy where T : class
    {
        public T Target { get; set; } = null!;
        public Action<string> Before { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Before(targetMethod!.Name);
            return targetMethod.Invoke(Target, args);
        }
    }

    private static async Task<JsonElement> LinkAsync(OidcTestHost host, string bearer, Guid? deviceId = null)
    {
        var code = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", deviceId is null ? null : new { deviceId }, bearer);
        Assert.Equal(HttpStatusCode.Created, code.StatusCode);
        return await RedeemAsync(host, (await JsonAsync(code)).GetProperty("code").GetString()!);
    }

    private static async Task<JsonElement> RedeemAsync(OidcTestHost host, string code)
    {
        var response = await TokenAsync(host.SecureClient(), ("grant_type", LinkGrant), ("client_id", "devicecloud-agent"),
            ("scope", "offline_access dc.api"), ("link_code", code), ("device_name", "Pixel"), ("platform", "android"));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await JsonAsync(response);
    }

    // Escenario: la lista de Sesiones distingue la app del navegador
    [Fact]
    public async Task The_own_Session_list_tells_the_app_Session_from_the_browser_Session()
    {
        await using var host = await StartAsync();
        await SeedLuciaAsync(host);
        await AppLoginAsync(host);
        var browser = await LoginAsync(host, "lucia");

        var sessions = await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/me/sessions", null, browser));

        var clients = sessions.EnumerateArray().Select(s => (s.GetProperty("kind").GetString(), s.GetProperty("clientId").GetString())).Order().ToList();
        Assert.Equal([("pwa", AndroidClient), ("pwa", "devicecloud-pwa")], clients);
    }
}
