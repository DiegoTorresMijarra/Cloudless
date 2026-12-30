using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0023: password login, Authorization Code + PKCE, userinfo, /api/me, InteractiveSession and rate limit (ADR-0017, integration layer).</summary>
public sealed class PasswordLoginFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Password = "caballo grapa batería";
    private const string Callback = "https://nube.example.org/auth/callback";
    private const string CookieName = "__Host-dc.auth";

    private static readonly IReadOnlyDictionary<string, string> LenientLimit = new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" };

    private async Task<OidcTestHost> StartAsync(IReadOnlyDictionary<string, string>? settings = null)
    {
        var database = $"login_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: settings ?? LenientLimit);
    }

    // ---- fixtures ----

    private static async Task<UserId> SeedAsync(OidcTestHost host, string userName, UserStatus status = UserStatus.Active,
        GlobalRole role = GlobalRole.User, string password = Password)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var now = DateTimeOffset.UtcNow;
        var user = User.Create(UserId.New(), UserName.Create(userName), "Diego Pérez", role, null, now);
        if (status == UserStatus.PendingActivation)
        {
            await users.AddAsync(user, CancellationToken.None); // an Invitation has not been accepted: no credential
            return user.Id;
        }
        user.Activate(now);
        if (status == UserStatus.Deactivated)
            user.Deactivate(UserId.New(), now);
        await users.AddAsync(user, UserCredential.CreatePassword(UserCredentialId.New(), user.Id, hasher.Hash(password), now), CancellationToken.None);
        return user.Id;
    }

    private static async Task ChangeUserAsync(OidcTestHost host, UserId id, Action<User> change)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var user = (await users.GetAsync(id, CancellationToken.None))!;
        change(user);
        await users.UpdateAsync(user, CancellationToken.None);
    }

    private static async Task<User> ReadUserAsync(OidcTestHost host, UserId id)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == id);
    }

    private sealed record AuditRow(string Action, string Outcome, string? TargetId, JsonElement Data, string PrincipalType);

    private static async Task<List<AuditRow>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e =>
        {
            var json = JsonDocument.Parse(e.DetailsJson).RootElement.Clone();
            return new AuditRow(e.Action, json.GetProperty("outcome").GetString()!,
                json.TryGetProperty("targetId", out var t) ? t.GetString() : null,
                json.TryGetProperty("data", out var d) ? d : default, e.PrincipalType);
        }).ToList();
    }

    // ---- protocol helpers ----

    private sealed record Pkce(string Verifier, string Challenge)
    {
        public static Pkce New()
        {
            var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            return new Pkce(verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
        }
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string AuthorizePath(Pkce pkce, string state = "st4te") =>
        "/connect/authorize?response_type=code&client_id=devicecloud-pwa" +
        $"&redirect_uri={Uri.EscapeDataString(Callback)}&scope={Uri.EscapeDataString("openid profile offline_access dc.api")}" +
        $"&state={state}&nonce=n0nce&code_challenge={pkce.Challenge}&code_challenge_method=S256";

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string userName, string password) =>
        client.PostAsJsonAsync("/api/auth/login", new { userName, password });

    private static async Task<string> CodeFromAuthorizeAsync(HttpClient browser, Pkce pkce)
    {
        var response = await browser.GetAsync(AuthorizePath(pkce));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!;
        Assert.StartsWith(Callback + "?", location.ToString());
        var query = System.Web.HttpUtility.ParseQueryString(location.Query);
        Assert.Equal("st4te", query["state"]);
        return query["code"] ?? throw new Xunit.Sdk.XunitException("no code in " + location);
    }

    private static Task<HttpResponseMessage> RedeemAsync(HttpClient client, string code, string verifier) =>
        client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = "devicecloud-pwa",
            ["code"] = code,
            ["redirect_uri"] = Callback,
            ["code_verifier"] = verifier,
        }));

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    /// <summary>Login, authorize and redeem: the whole flow of the PWA. Returns the token response.</summary>
    private static async Task<JsonElement> FullFlowAsync(OidcTestHost host, string userName, string password = Password)
    {
        using var browser = host.Browser();
        var login = await LoginAsync(browser, userName, password);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var pkce = Pkce.New();
        var code = await CodeFromAuthorizeAsync(browser, pkce);
        var token = await RedeemAsync(browser, code, pkce.Verifier);
        Assert.True(token.IsSuccessStatusCode, await token.Content.ReadAsStringAsync());
        return await JsonAsync(token);
    }

    private static HttpRequestMessage Bearer(HttpMethod method, string path, string accessToken)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", accessToken);
        return request;
    }

    private static async Task<(HttpStatusCode Status, string Code, string Title, string? Detail)> ProblemAsync(HttpResponseMessage response)
    {
        var body = await JsonAsync(response);
        return (response.StatusCode, body.GetProperty("code").GetString()!, body.GetProperty("title").GetString()!,
            body.TryGetProperty("detail", out var d) ? d.GetString() : null);
    }

    // Escenario: login correcto con PKCE
    [Fact]
    public async Task Login_authorize_and_redeem_give_a_15_minute_access_token_a_refresh_token_and_api_me_says_who_you_are()
    {
        await using var host = await StartAsync();
        var userId = await SeedAsync(host, "diego", role: GlobalRole.Admin);

        var tokens = await FullFlowAsync(host, "Diego");

        Assert.Equal("Bearer", tokens.GetProperty("token_type").GetString(), ignoreCase: true);
        Assert.InRange(tokens.GetProperty("expires_in").GetInt32(), 899, 900); // 15 minutes; the second may tick between issue and answer
        Assert.False(string.IsNullOrEmpty(tokens.GetProperty("refresh_token").GetString()));
        var accessToken = tokens.GetProperty("access_token").GetString()!;

        var me = await host.SecureClient().SendAsync(Bearer(HttpMethod.Get, "/api/me", accessToken));
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var body = await JsonAsync(me);
        Assert.Equal(userId.Value, body.GetProperty("id").GetGuid());
        Assert.Equal("diego", body.GetProperty("userName").GetString(), ignoreCase: true);
        Assert.Equal("Diego Pérez", body.GetProperty("displayName").GetString());
        Assert.Equal("admin", body.GetProperty("role").GetString());
        Assert.Equal("User", body.GetProperty("principalType").GetString(), ignoreCase: true);

        var audit = await AuditAsync(host);
        var succeeded = Assert.Single(audit, a => a.Action == "identity.login.succeeded");
        Assert.Equal(userId.Value.ToString(), succeeded.TargetId);
    }

    [Fact]
    public async Task The_access_token_is_a_Pwa_session_with_the_claims_of_the_contract()
    {
        await using var host = await StartAsync();
        var userId = await SeedAsync(host, "diego", role: GlobalRole.Admin);
        var tokens = await FullFlowAsync(host, "diego");

        var response = await host.GetPrincipalAsync(tokens.GetProperty("access_token").GetString(), secure: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var principal = await JsonAsync(response);
        Assert.Equal("Pwa", principal.GetProperty("sessionKind").GetString());
        Assert.Equal(userId.Value, principal.GetProperty("userId").GetGuid());
        Assert.Equal("Admin", principal.GetProperty("role").GetString());
        Assert.NotEqual(Guid.Empty, principal.GetProperty("sessionId").GetGuid());
    }

    [Fact]
    public async Task Userinfo_answers_with_the_profile_of_the_user_of_the_access_token()
    {
        await using var host = await StartAsync();
        var userId = await SeedAsync(host, "diego");
        var tokens = await FullFlowAsync(host, "diego");

        var response = await host.SecureClient().SendAsync(Bearer(HttpMethod.Get, "/connect/userinfo", tokens.GetProperty("access_token").GetString()!));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(userId.Value.ToString(), body.GetProperty("sub").GetString());
        Assert.Equal("diego", body.GetProperty("preferred_username").GetString());
        Assert.Equal("Diego Pérez", body.GetProperty("name").GetString());
    }

    [Fact]
    public async Task The_authorization_cookie_has_the_hardened_attributes_and_does_not_authenticate_the_api()
    {
        await using var host = await StartAsync();
        await SeedAsync(host, "diego");
        using var browser = host.Browser();

        var login = await LoginAsync(browser, "diego", Password);

        var cookie = Assert.Single(login.Headers.GetValues("Set-Cookie"), c => c.StartsWith(CookieName + "=", StringComparison.Ordinal));
        var attributes = cookie.Split(';').Select(a => a.Trim().ToLowerInvariant()).ToList();
        Assert.Contains("httponly", attributes);
        Assert.Contains("secure", attributes);
        Assert.Contains("samesite=strict", attributes);
        Assert.Contains("path=/", attributes);
        var expires = DateTimeOffset.Parse(attributes.Single(a => a.StartsWith("expires=", StringComparison.Ordinal))["expires=".Length..]);
        Assert.InRange(expires - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(11));

        // The cookie serves /connect/authorize only: it is not a credential for the API.
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/test/principal")).StatusCode);
    }

    // Escenario: contraseña incorrecta
    [Fact]
    public async Task A_wrong_password_answers_401_invalid_credentials_counts_and_audits_bad_password()
    {
        await using var host = await StartAsync();
        var userId = await SeedAsync(host, "diego");

        var response = await LoginAsync(host.Client(), "diego", "otra contraseña distinta");

        var (status, code, _, _) = await ProblemAsync(response);
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal("invalid_credentials", code);
        Assert.Empty(response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : []);
        Assert.Equal(1, (await ReadUserAsync(host, userId)).FailedLoginCount);
        var failed = Assert.Single(await AuditAsync(host), a => a.Action == "identity.login.failed");
        Assert.Equal("bad_password", failed.Data.GetProperty("reason").GetString());
        Assert.Equal(userId.Value.ToString(), failed.TargetId);
        Assert.DoesNotContain("caballo", failed.Data.GetRawText());
    }

    // Escenario: bloqueo al quinto fallo
    [Fact]
    public async Task The_fifth_failure_locks_the_account_and_even_the_correct_password_gets_401()
    {
        await using var host = await StartAsync();
        var userId = await SeedAsync(host, "diego");
        var client = host.Client();
        for (var i = 0; i < 4; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, "diego", "incorrecta incorrecta")).StatusCode);
        Assert.Equal(4, (await ReadUserAsync(host, userId)).FailedLoginCount);

        var fifth = await LoginAsync(client, "diego", "incorrecta incorrecta");

        Assert.Equal("invalid_credentials", (await ProblemAsync(fifth)).Code);
        Assert.True((await ReadUserAsync(host, userId)).IsLockedOut(DateTimeOffset.UtcNow));
        var locked = Assert.Single(await AuditAsync(host), a => a.Action == "identity.user.locked");
        Assert.Equal(userId.Value.ToString(), locked.TargetId);

        var correct = await LoginAsync(client, "diego", Password);
        Assert.Equal(HttpStatusCode.Unauthorized, correct.StatusCode);
        Assert.Equal("invalid_credentials", (await ProblemAsync(correct)).Code);
        Assert.DoesNotContain(await AuditAsync(host), a => a.Action == "identity.login.succeeded");
        Assert.Equal("locked", (await AuditAsync(host)).Last(a => a.Action == "identity.login.failed").Data.GetProperty("reason").GetString());
    }

    // Revisión final de E1, hallazgo 1 (identity.md 2.3): el contador se incrementa de forma atómica; una carrera nunca pierde un fallo
    [Fact]
    public async Task Five_concurrent_failures_lock_the_account_once_and_none_is_lost_to_a_concurrent_update()
    {
        await using var host = await StartAsync();
        var userId = await SeedAsync(host, "diego");
        var client = host.Client();

        var attempts = await Task.WhenAll(Enumerable.Range(0, User.LockoutThreshold).Select(_ => LoginAsync(client, "diego", "incorrecta incorrecta")));

        Assert.All(attempts, a => Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode));
        var user = await ReadUserAsync(host, userId);
        Assert.True(user.IsLockedOut(DateTimeOffset.UtcNow), $"not locked: FailedLoginCount = {user.FailedLoginCount}");
        Assert.Equal(0, user.FailedLoginCount);
        var audit = await AuditAsync(host);
        Assert.Single(audit, a => a.Action == "identity.user.locked");
        var reasons = audit.Where(a => a.Action == "identity.login.failed").Select(a => a.Data.GetProperty("reason").GetString()).ToList();
        Assert.Equal(Enumerable.Repeat("bad_password", User.LockoutThreshold), reasons);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, "diego", Password)).StatusCode);
    }

    // Escenario: usuario inexistente, pendiente o desactivado
    [Fact]
    public async Task Unknown_pending_and_deactivated_users_are_indistinguishable_from_a_wrong_password()
    {
        await using var host = await StartAsync();
        await SeedAsync(host, "diego");
        await SeedAsync(host, "pendiente", UserStatus.PendingActivation);
        await SeedAsync(host, "baja", UserStatus.Deactivated);
        var client = host.Client();
        _ = await LoginAsync(client, "diego", "calentando el hash"); // warm-up (JIT, connection pool)

        async Task<(HttpResponseMessage Response, TimeSpan Elapsed)> Attempt(string user, string password)
        {
            var watch = Stopwatch.StartNew();
            var response = await LoginAsync(client, user, password);
            return (response, watch.Elapsed);
        }

        var cases = new (string Label, string User, string Password)[]
        {
            ("wrong password", "diego", "otra contraseña distinta"),
            ("unknown", "nadie", Password),
            ("pending", "pendiente", Password),
            ("deactivated, right password", "baja", Password),
        };
        var results = new Dictionary<string, (HttpStatusCode, string, string, string?)>();
        var times = new Dictionary<string, TimeSpan>();
        // In turns, so that a busy moment of the machine falls on every case and not on all the attempts of one.
        for (var i = 0; i < 3; i++)
        {
            foreach (var (label, user, password) in cases)
            {
                var (response, elapsed) = await Attempt(user, password);
                results[label] = await ProblemAsync(response);
                times[label] = times.TryGetValue(label, out var best) && best < elapsed ? best : elapsed;
            }
        }

        var reference = results["wrong password"];
        Assert.Equal(HttpStatusCode.Unauthorized, reference.Item1);
        Assert.Equal("invalid_credentials", reference.Item2);
        foreach (var (label, result) in results)
            Assert.True(reference == result, $"{label} answered differently: {result}");
        var slowest = times.Values.Max();
        var fastest = times.Values.Min();
        Assert.True(slowest < fastest * 4, "timings differ too much: " + string.Join(", ", times.Select(t => $"{t.Key}={t.Value.TotalMilliseconds:F0}ms")));
    }

    [Fact]
    public async Task Unknown_pending_and_deactivated_users_are_audited_with_their_reason_and_never_counted()
    {
        await using var host = await StartAsync();
        var pending = await SeedAsync(host, "pendiente", UserStatus.PendingActivation);
        var deactivated = await SeedAsync(host, "baja", UserStatus.Deactivated);
        var client = host.Client();

        _ = await LoginAsync(client, "nadie", Password);
        _ = await LoginAsync(client, "pendiente", Password);
        _ = await LoginAsync(client, "baja", Password);

        var reasons = (await AuditAsync(host)).Where(a => a.Action == "identity.login.failed")
            .Select(a => a.Data.GetProperty("reason").GetString()).ToList();
        Assert.Equal(["unknown_user", "pending", "deactivated"], reasons);
        Assert.Equal(0, (await ReadUserAsync(host, pending)).FailedLoginCount);
        Assert.Equal(0, (await ReadUserAsync(host, deactivated)).FailedLoginCount);
    }

    // Escenario: code_verifier incorrecto
    [Fact]
    public async Task A_wrong_code_verifier_answers_invalid_grant_and_the_code_is_no_longer_usable()
    {
        await using var host = await StartAsync();
        await SeedAsync(host, "diego");
        using var browser = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(browser, "diego", Password)).StatusCode);
        var pkce = Pkce.New();
        var code = await CodeFromAuthorizeAsync(browser, pkce);

        var wrong = await RedeemAsync(browser, code, Pkce.New().Verifier);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("invalid_grant", (await JsonAsync(wrong)).GetProperty("error").GetString());

        var retry = await RedeemAsync(browser, code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.BadRequest, retry.StatusCode);
        Assert.Equal("invalid_grant", (await JsonAsync(retry)).GetProperty("error").GetString());
    }

    // Final review of E1: the Session created at /connect/authorize does not outlive a burned code.
    [Fact]
    public async Task A_wrong_code_verifier_also_revokes_the_Session_of_the_code()
    {
        await using var host = await StartAsync();
        var diego = await SeedAsync(host, "diego");
        using var browser = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(browser, "diego", Password)).StatusCode);
        var code = await CodeFromAuthorizeAsync(browser, Pkce.New());

        Assert.Equal(HttpStatusCode.BadRequest, (await RedeemAsync(browser, code, Pkce.New().Verifier)).StatusCode);

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var sessions = await scope.ServiceProvider.GetRequiredService<IIdentityProvider>()
            .ListSessionsAsync(new SessionQuery { UserId = diego }, CancellationToken.None);
        Assert.All(sessions, s => Assert.Equal(SessionStatus.Revoked, s.Status));
        Assert.Single(sessions);
    }

    // Final review of E1: an authorization whose code was never redeemed is not a Session the user has to see.
    [Fact]
    public async Task The_own_Session_list_leaves_out_a_Session_whose_code_was_never_redeemed()
    {
        await using var host = await StartAsync();
        await SeedAsync(host, "diego");
        using (var abandoned = host.Browser())
        {
            Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(abandoned, "diego", Password)).StatusCode);
            _ = await CodeFromAuthorizeAsync(abandoned, Pkce.New()); // the PWA never comes back with the code
        }
        var tokens = await FullFlowAsync(host, "diego");

        var list = await host.SecureClient().SendAsync(Bearer(HttpMethod.Get, "/api/me/sessions", tokens.GetProperty("access_token").GetString()!));

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var only = Assert.Single((await JsonAsync(list)).EnumerateArray());
        Assert.True(only.GetProperty("current").GetBoolean());
    }

    [Fact]
    public async Task A_code_can_be_redeemed_only_once()
    {
        await using var host = await StartAsync();
        await SeedAsync(host, "diego");
        using var browser = host.Browser();
        await LoginAsync(browser, "diego", Password);
        var pkce = Pkce.New();
        var code = await CodeFromAuthorizeAsync(browser, pkce);

        Assert.True((await RedeemAsync(browser, code, pkce.Verifier)).IsSuccessStatusCode);

        var again = await RedeemAsync(browser, code, pkce.Verifier);
        Assert.Equal("invalid_grant", (await JsonAsync(again)).GetProperty("error").GetString());
    }

    // Escenario: autorizar sin cookie
    [Fact]
    public async Task Authorize_without_the_cookie_redirects_to_login_keeping_the_request()
    {
        await using var host = await StartAsync();
        var pkce = Pkce.New();
        var path = AuthorizePath(pkce);

        var response = await host.Browser().GetAsync(path);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!.OriginalString;
        Assert.StartsWith("/login?request=", location);
        Assert.Equal(path, Uri.UnescapeDataString(location["/login?request=".Length..]));
        await using var scope = host.Factory.Services.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictTokenManager>().CountAsync());
    }

    [Fact]
    public async Task Authorize_with_the_cookie_of_a_user_who_was_deactivated_goes_back_to_login_without_a_code()
    {
        await using var host = await StartAsync();
        var userId = await SeedAsync(host, "diego");
        using var browser = host.Browser();
        await LoginAsync(browser, "diego", Password);
        await ChangeUserAsync(host, userId, u => u.Deactivate(UserId.New(), DateTimeOffset.UtcNow));

        var response = await browser.GetAsync(AuthorizePath(Pkce.New()));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/login?request=", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_user_deactivated_between_authorize_and_redeem_gets_invalid_grant()
    {
        await using var host = await StartAsync();
        var userId = await SeedAsync(host, "diego");
        using var browser = host.Browser();
        await LoginAsync(browser, "diego", Password);
        var pkce = Pkce.New();
        var code = await CodeFromAuthorizeAsync(browser, pkce);
        await ChangeUserAsync(host, userId, u => u.Deactivate(UserId.New(), DateTimeOffset.UtcNow));

        var response = await RedeemAsync(browser, code, pkce.Verifier);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_grant", (await JsonAsync(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task An_access_token_of_a_user_deactivated_afterwards_stops_working_on_api_me()
    {
        await using var host = await StartAsync();
        var userId = await SeedAsync(host, "diego");
        var tokens = await FullFlowAsync(host, "diego");
        var accessToken = tokens.GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await host.SecureClient().SendAsync(Bearer(HttpMethod.Get, "/api/me", accessToken))).StatusCode);

        await ChangeUserAsync(host, userId, u => u.Deactivate(UserId.New(), DateTimeOffset.UtcNow));

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.SecureClient().SendAsync(Bearer(HttpMethod.Get, "/api/me", accessToken))).StatusCode);
    }

    [Fact]
    public async Task Api_me_without_credentials_is_401()
    {
        await using var host = await StartAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.SecureClient().GetAsync("/api/me")).StatusCode);
    }

    // Escenario: sin credenciales por defecto
    [Theory]
    [InlineData("admin", "admin")]
    [InlineData("admin", "password")]
    [InlineData("root", "root")]
    public async Task There_are_no_default_credentials_after_the_first_start(string userName, string password)
    {
        await using var host = await StartAsync();
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var now = DateTimeOffset.UtcNow;
            var superadmin = User.CreateSuperadmin(UserId.New(), UserName.Create("propietario"), "Propietario", now);
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            Assert.True(await scope.ServiceProvider.GetRequiredService<IInstallationRepository>().TryCompleteAsync(superadmin,
                UserCredential.CreatePassword(UserCredentialId.New(), superadmin.Id, hasher.Hash(Password), now), CancellationToken.None));
        }

        var response = await LoginAsync(host.Client(), userName, password);

        Assert.Equal("invalid_credentials", (await ProblemAsync(response)).Code);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Escenario: principal no interactivo en un endpoint InteractiveSession
    [Theory]
    [InlineData("device", "session_kind_not_allowed")]
    [InlineData("oauth_client", "interactive_session_required")]
    public async Task A_non_interactive_session_is_forbidden_on_an_InteractiveSession_endpoint_and_audited(string kind, string expectedCode)
    {
        await using var host = await StartAsync();
        var owner = Guid.NewGuid();
        var device = kind == "device" ? Guid.NewGuid() : (Guid?)null;
        var accessToken = await host.MintAsync(kind, userId: owner, deviceId: device);

        var response = await host.Client().SendAsync(Bearer(HttpMethod.Get, "/test/interactive", accessToken));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(expectedCode, (await ProblemAsync(response)).Code);
        var denied = Assert.Single(await AuditAsync(host), a => a.Action == "identity.access.denied");
        Assert.Equal("Denied", denied.Outcome);
        Assert.Equal(expectedCode, denied.Data.GetProperty("reason").GetString());
        Assert.Equal("test.interactive", denied.Data.GetProperty("operation").GetString());
    }

    [Fact]
    public async Task A_Pwa_session_passes_the_InteractiveSession_endpoint_and_nothing_is_audited()
    {
        await using var host = await StartAsync();
        var accessToken = await host.MintAsync("pwa");

        var response = await host.Client().SendAsync(Bearer(HttpMethod.Get, "/test/interactive", accessToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(await AuditAsync(host), a => a.Action == "identity.access.denied");
    }

    [Fact]
    public async Task Without_a_bearer_the_InteractiveSession_endpoint_is_401_not_403()
    {
        await using var host = await StartAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client().GetAsync("/test/interactive")).StatusCode);
    }

    // Escenario: abuso del login
    [Fact]
    public async Task Beyond_the_limit_the_login_answers_429_without_verifying_the_password()
    {
        await using var host = await StartAsync(new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "3" });
        var userId = await SeedAsync(host, "diego");
        var client = host.Client();
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, "diego", "incorrecta incorrecta")).StatusCode);

        var limited = await LoginAsync(client, "diego", Password);

        Assert.Equal((HttpStatusCode)429, limited.StatusCode);
        Assert.Equal("rate_limited", (await ProblemAsync(limited)).Code);
        Assert.True(limited.Headers.Contains("Retry-After"));
        Assert.Equal(3, (await ReadUserAsync(host, userId)).FailedLoginCount); // no attempt was evaluated
        var audit = await AuditAsync(host);
        Assert.Equal(3, audit.Count(a => a.Action == "identity.login.failed"));
        Assert.DoesNotContain(audit, a => a.Action == "identity.login.succeeded");
    }
    // Revisión final de E1 (hallazgo 2): el tipo de Sesión lo decide el adaptador según el cliente, nunca la cookie.
    [Fact]
    public async Task Authorize_rejects_a_client_other_than_the_PWA_even_with_a_valid_login_cookie()
    {
        await using var host = await StartAsync();
        await SeedAsync(host, "diego");
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var applications = scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>();
            var descriptor = new OpenIddict.Abstractions.OpenIddictApplicationDescriptor
            {
                ClientId = "third-party",
                ClientType = OpenIddict.Abstractions.OpenIddictConstants.ClientTypes.Public,
                RedirectUris = { new Uri(Callback) },
            };
            foreach (var permission in new[]
            {
                OpenIddict.Abstractions.OpenIddictConstants.Permissions.Endpoints.Authorization,
                OpenIddict.Abstractions.OpenIddictConstants.Permissions.Endpoints.Token,
                OpenIddict.Abstractions.OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode,
                OpenIddict.Abstractions.OpenIddictConstants.Permissions.ResponseTypes.Code,
                OpenIddict.Abstractions.OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
                OpenIddict.Abstractions.OpenIddictConstants.Permissions.Prefixes.Scope + "openid",
                OpenIddict.Abstractions.OpenIddictConstants.Permissions.Prefixes.Scope + "profile",
                OpenIddict.Abstractions.OpenIddictConstants.Permissions.Prefixes.Scope + "offline_access",
                OpenIddict.Abstractions.OpenIddictConstants.Permissions.Prefixes.Scope + "dc.api",
            })
                descriptor.Permissions.Add(permission);
            await applications.CreateAsync(descriptor);
        }
        using var browser = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(browser, "diego", Password)).StatusCode);

        var response = await browser.GetAsync(AuthorizePath(Pkce.New()).Replace("client_id=devicecloud-pwa", "client_id=third-party"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var query = System.Web.HttpUtility.ParseQueryString(response.Headers.Location!.Query);
        Assert.Null(query["code"]);
        Assert.Equal("unauthorized_client", query["error"]);
        await using var check = host.Factory.Services.CreateAsyncScope();
        var authorizations = check.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictAuthorizationManager>();
        Assert.Equal(0, await authorizations.CountAsync()); // no Session was created
    }

    // Revisión final de E1 (hallazgo 5): la PWA usa GET; POST no se admite (evita el login CSRF por formulario).
    [Fact]
    public async Task Authorize_does_not_accept_POST()
    {
        await using var host = await StartAsync();
        await SeedAsync(host, "diego");
        using var browser = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(browser, "diego", Password)).StatusCode);
        var query = System.Web.HttpUtility.ParseQueryString(new Uri("https://x" + AuthorizePath(Pkce.New())).Query);
        var form = query.AllKeys.ToDictionary(k => k!, k => query[k]!);

        var response = await browser.PostAsync("/connect/authorize", new FormUrlEncodedContent(form));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }
}
