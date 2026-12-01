using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using SessionKind = DeviceCloud.Identity.Contracts.SessionKind;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0024: Sessions with rotating refresh tokens, reuse detection, per-request validation and logout, with PostgreSQL and the
/// real OpenIddict (ADR-0017, integration layer). The clock is an adjustable <see cref="TimeProvider"/>, no real waits.
/// </summary>
public sealed class SessionFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Password = "caballo grapa batería";
    private const string Callback = "https://nube.example.org/auth/callback";

    private sealed class AdjustableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed record Tokens(string Access, string Refresh);

    private sealed class Env(OidcTestHost host, AdjustableClock clock)
    {
        public OidcTestHost Host { get; } = host;
        public AdjustableClock Clock { get; } = clock;
    }

    private async Task<Env> StartAsync()
    {
        var database = $"sessions_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var clock = new AdjustableClock();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, clock: clock);
        return new Env(host, clock);
    }

    // ---- fixtures and protocol helpers ----

    private static async Task<UserId> SeedAsync(OidcTestHost host, string userName, GlobalRole role = GlobalRole.User)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var now = DateTimeOffset.UtcNow;
        var user = User.Create(UserId.New(), UserName.Create(userName), "Diego Pérez", role, null, now);
        user.Activate(now);
        await users.AddAsync(user, UserCredential.CreatePassword(UserCredentialId.New(), user.Id, hasher.Hash(Password), now), CancellationToken.None);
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

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Login, authorize and redeem the code: a new Pwa Session. One browser (cookie jar) per call.</summary>
    private static async Task<Tokens> LoginAsync(OidcTestHost host, string userName)
    {
        using var browser = host.Browser();
        var login = await browser.PostAsJsonAsync("/api/auth/login", new { userName, password = Password });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var authorize = await browser.GetAsync("/connect/authorize?response_type=code&client_id=devicecloud-pwa" +
            $"&redirect_uri={Uri.EscapeDataString(Callback)}&scope={Uri.EscapeDataString("openid profile offline_access dc.api")}" +
            $"&state=st4te&nonce=n0nce&code_challenge={challenge}&code_challenge_method=S256");
        Assert.Equal(HttpStatusCode.Redirect, authorize.StatusCode);
        var code = System.Web.HttpUtility.ParseQueryString(authorize.Headers.Location!.Query)["code"]!;

        var redeem = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = "devicecloud-pwa", ["code"] = code,
            ["redirect_uri"] = Callback, ["code_verifier"] = verifier,
        }));
        var body = await JsonAsync(redeem);
        Assert.True(redeem.IsSuccessStatusCode, body.ToString());
        return new Tokens(body.GetProperty("access_token").GetString()!, body.GetProperty("refresh_token").GetString()!);
    }

    private static Task<HttpResponseMessage> RefreshAsync(OidcTestHost host, string refreshToken) =>
        host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "devicecloud-pwa", ["refresh_token"] = refreshToken,
        }));

    private static async Task<Tokens> RefreshOkAsync(OidcTestHost host, string refreshToken)
    {
        var response = await RefreshAsync(host, refreshToken);
        var body = await JsonAsync(response);
        Assert.True(response.IsSuccessStatusCode, body.ToString());
        return new Tokens(body.GetProperty("access_token").GetString()!, body.GetProperty("refresh_token").GetString()!);
    }

    private static async Task AssertInvalidGrantAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_grant", (await JsonAsync(response)).GetProperty("error").GetString());
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static HttpRequestMessage Bearer(HttpMethod method, string path, string accessToken)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", accessToken);
        return request;
    }

    private static async Task<HttpStatusCode> StatusOfAsync(OidcTestHost host, string accessToken, string path = "/api/me") =>
        (await host.SecureClient().SendAsync(Bearer(HttpMethod.Get, path, accessToken))).StatusCode;

    private static async Task<Guid> SessionIdOfAsync(OidcTestHost host, string accessToken)
    {
        var response = await host.GetPrincipalAsync(accessToken, secure: true);
        return (await JsonAsync(response)).GetProperty("sessionId").GetGuid();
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

    // Escenario: refresh rotatorio
    [Fact]
    public async Task Redeeming_a_refresh_token_gives_a_new_access_token_and_a_different_refresh_token_valid_for_30_days_from_now()
    {
        await using var host = (await StartAsync()).Host;
        await SeedAsync(host, "diego");
        var first = await LoginAsync(host, "diego");

        var second = await RefreshOkAsync(host, first.Refresh);

        Assert.NotEqual(first.Access, second.Access);
        Assert.NotEqual(first.Refresh, second.Refresh);
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(host, second.Access));
        Assert.Equal(await SessionIdOfAsync(host, first.Access), await SessionIdOfAsync(host, second.Access)); // the same Session
        await RefreshOkAsync(host, second.Refresh); // the chain continues
    }

    [Fact]
    public async Task The_refreshed_refresh_token_expires_30_days_after_the_refresh_and_not_after_the_first_login()
    {
        var env = await StartAsync();
        await using var host = env.Host;
        await SeedAsync(host, "diego");
        var first = await LoginAsync(host, "diego");
        env.Clock.Advance(TimeSpan.FromDays(20));

        var second = await RefreshOkAsync(host, first.Refresh);
        var refreshedAt = env.Clock.GetUtcNow();

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<OidcDbContext>()
            .Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreToken<Guid>>().AsNoTracking()
            .Where(t => t.Type == OpenIddict.Abstractions.OpenIddictConstants.TokenTypeIdentifiers.RefreshToken && t.Status == OpenIddict.Abstractions.OpenIddictConstants.Statuses.Valid)
            .Select(t => new { t.Id, t.ExpirationDate, t.Status, t.Type }).ToListAsync();
        DateTimeOffset? latest = stored.Where(t => t.ExpirationDate != null)
            .Select(t => (DateTimeOffset?)new DateTimeOffset(DateTime.SpecifyKind(t.ExpirationDate!.Value, DateTimeKind.Utc))).Max();
        Assert.NotNull(latest);
        Assert.InRange((latest.Value - refreshedAt).TotalDays, 29.99, 30.01);
        Assert.False(string.IsNullOrEmpty(second.Refresh));
    }

    // Escenario: reutilización de un refresh token
    [Fact]
    public async Task Presenting_a_redeemed_refresh_token_revokes_the_family_the_live_access_token_and_audits_reuse_detected()
    {
        await using var host = (await StartAsync()).Host;
        var userId = await SeedAsync(host, "diego");
        var r1 = await LoginAsync(host, "diego");
        var r2 = await RefreshOkAsync(host, r1.Refresh);
        var sessionId = await SessionIdOfAsync(host, r2.Access);
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(host, r2.Access));

        await AssertInvalidGrantAsync(await RefreshAsync(host, r1.Refresh)); // R1 again

        await AssertInvalidGrantAsync(await RefreshAsync(host, r2.Refresh)); // R2 is dead
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, r2.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, r1.Access));

        var reuse = Assert.Single(await AuditAsync(host), a => a.Action == "identity.session.reuse_detected");
        Assert.Equal(sessionId.ToString(), reuse.TargetId);
        Assert.Equal("System", reuse.PrincipalType, ignoreCase: true);
        Assert.Equal(userId.Value.ToString(), reuse.Data.GetProperty("userId").GetString());
    }

    // Escenario: sin gracia para una Sesión Pwa (Q33)
    [Fact]
    public async Task A_refresh_token_redeemed_one_second_ago_is_reuse_there_is_no_grace_for_a_Pwa_session()
    {
        var env = await StartAsync();
        await using var host = env.Host;
        await SeedAsync(host, "diego");
        var r1 = await LoginAsync(host, "diego");
        var r2 = await RefreshOkAsync(host, r1.Refresh);
        env.Clock.Advance(TimeSpan.FromSeconds(1));

        await AssertInvalidGrantAsync(await RefreshAsync(host, r1.Refresh));

        await AssertInvalidGrantAsync(await RefreshAsync(host, r2.Refresh));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, r2.Access));
        Assert.Single(await AuditAsync(host), a => a.Action == "identity.session.reuse_detected");
    }

    // Escenario: caducidad deslizante
    [Fact]
    public async Task A_refresh_token_not_used_for_more_than_the_lifetime_is_invalid_grant()
    {
        var env = await StartAsync();
        await using var host = env.Host;
        await SeedAsync(host, "diego");
        var r1 = await LoginAsync(host, "diego");
        env.Clock.Advance(TimeSpan.FromDays(30) + TimeSpan.FromMinutes(1));

        await AssertInvalidGrantAsync(await RefreshAsync(host, r1.Refresh));
    }

    [Fact]
    public async Task Each_use_renews_the_expiry_so_a_session_used_every_20_days_never_expires()
    {
        var env = await StartAsync();
        await using var host = env.Host;
        await SeedAsync(host, "diego");
        var tokens = await LoginAsync(host, "diego");

        for (var i = 0; i < 3; i++)
        {
            env.Clock.Advance(TimeSpan.FromDays(20));
            tokens = await RefreshOkAsync(host, tokens.Refresh);
        }

        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(host, tokens.Access));
    }

    // Escenario: cierre de sesión
    [Fact]
    public async Task Logout_revokes_the_session_its_refresh_token_and_its_access_token_and_clears_the_login_cookie()
    {
        await using var host = (await StartAsync()).Host;
        var userId = await SeedAsync(host, "diego");
        var tokens = await LoginAsync(host, "diego");
        var sessionId = await SessionIdOfAsync(host, tokens.Access);

        var response = await host.SecureClient().SendAsync(Bearer(HttpMethod.Post, "/api/auth/logout", tokens.Access));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("__Host-dc.auth=;", StringComparison.Ordinal));
        await AssertInvalidGrantAsync(await RefreshAsync(host, tokens.Refresh));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, tokens.Access));

        var revoked = Assert.Single(await AuditAsync(host), a => a.Action == "identity.session.revoked");
        Assert.Equal(sessionId.ToString(), revoked.TargetId);
        Assert.Equal("logout", revoked.Data.GetProperty("reason").GetString());
        Assert.Equal("User", revoked.PrincipalType, ignoreCase: true);
        Assert.NotEqual(Guid.Empty, userId.Value);
    }

    [Fact]
    public async Task Logout_without_credentials_is_401()
    {
        await using var host = (await StartAsync()).Host;

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.SecureClient().PostAsync("/api/auth/logout", null)).StatusCode);
    }

    // Escenario: revocar otra Sesión propia
    [Fact]
    public async Task Revoking_another_own_session_closes_it_and_the_current_one_keeps_working()
    {
        await using var host = (await StartAsync()).Host;
        await SeedAsync(host, "diego");
        var current = await LoginAsync(host, "diego");
        var other = await LoginAsync(host, "diego");
        var otherId = await SessionIdOfAsync(host, other.Access);
        var currentId = await SessionIdOfAsync(host, current.Access);

        var list = await host.SecureClient().SendAsync(Bearer(HttpMethod.Get, "/api/me/sessions", current.Access));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var sessions = (await JsonAsync(list)).EnumerateArray().ToList();
        Assert.Equal(2, sessions.Count);
        Assert.Equal(currentId, Assert.Single(sessions, s => s.GetProperty("current").GetBoolean()).GetProperty("id").GetGuid());
        Assert.All(sessions, s => Assert.Equal("pwa", s.GetProperty("kind").GetString()));
        Assert.All(sessions, s => Assert.Equal("devicecloud-pwa", s.GetProperty("clientId").GetString()));

        var delete = await host.SecureClient().SendAsync(Bearer(HttpMethod.Delete, $"/api/me/sessions/{otherId}", current.Access));

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, other.Access));
        await AssertInvalidGrantAsync(await RefreshAsync(host, other.Refresh));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(host, current.Access));
        var after = await JsonAsync(await host.SecureClient().SendAsync(Bearer(HttpMethod.Get, "/api/me/sessions", current.Access)));
        Assert.Single(after.EnumerateArray());
        Assert.Contains((await AuditAsync(host)), a => a.Action == "identity.session.revoked" && a.TargetId == otherId.ToString()
            && a.Data.GetProperty("reason").GetString() == "user_request");
    }

    // Escenario: revocar todas las Sesiones Pwa salvo una
    [Fact]
    public async Task RevokeSessionsAsync_with_type_Pwa_except_the_second_leaves_only_the_second_working()
    {
        await using var host = (await StartAsync()).Host;
        var userId = await SeedAsync(host, "diego");
        var first = await LoginAsync(host, "diego");
        var second = await LoginAsync(host, "diego");
        var third = await LoginAsync(host, "diego");
        var secondId = await SessionIdOfAsync(host, second.Access);

        int revoked;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            revoked = await scope.ServiceProvider.GetRequiredService<IIdentityProvider>().RevokeSessionsAsync(
                new SessionQuery { UserId = userId, Kinds = [SessionKind.Pwa], ExceptSessionId = new SessionId(secondId) }, CancellationToken.None);

        Assert.Equal(2, revoked);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, first.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, third.Access));
        await AssertInvalidGrantAsync(await RefreshAsync(host, first.Refresh));
        await AssertInvalidGrantAsync(await RefreshAsync(host, third.Refresh));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(host, second.Access));
        await RefreshOkAsync(host, second.Refresh);
    }

    [Fact]
    public async Task ListSessionsAsync_filters_by_user_kinds_client_and_status_and_can_exclude_one_session()
    {
        await using var host = (await StartAsync()).Host;
        var diego = await SeedAsync(host, "diego");
        var ana = await SeedAsync(host, "ana");
        var d1 = await LoginAsync(host, "diego");
        var d2 = await LoginAsync(host, "diego");
        await LoginAsync(host, "ana");
        var d1Id = new SessionId(await SessionIdOfAsync(host, d1.Access));
        var d2Id = new SessionId(await SessionIdOfAsync(host, d2.Access));

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider.GetRequiredService<IIdentityProvider>();

        var mine = await provider.ListSessionsAsync(new SessionQuery { UserId = diego }, CancellationToken.None);
        Assert.Equal(new[] { d1Id, d2Id }.Select(i => i.Value).Order(), mine.Select(s => s.Id.Value).Order());
        Assert.All(mine, s => { Assert.Equal(diego, s.UserId); Assert.Equal(SessionKind.Pwa, s.Kind); Assert.Equal(SessionStatus.Active, s.Status); });
        Assert.All(mine, s => Assert.Equal("devicecloud-pwa", s.ClientId.Value));

        Assert.Equal([d2Id], (await provider.ListSessionsAsync(new SessionQuery { UserId = diego, ExceptSessionId = d1Id }, CancellationToken.None)).Select(s => s.Id));
        Assert.Empty(await provider.ListSessionsAsync(new SessionQuery { UserId = diego, Kinds = [SessionKind.Device] }, CancellationToken.None));
        Assert.Empty(await provider.ListSessionsAsync(new SessionQuery { UserId = diego, ClientId = new ClientId("devicecloud-agent") }, CancellationToken.None));
        Assert.Single(await provider.ListSessionsAsync(new SessionQuery { UserId = ana, ClientId = new ClientId("devicecloud-pwa") }, CancellationToken.None));

        Assert.True(await provider.RevokeSessionAsync(d1Id, CancellationToken.None));
        Assert.Equal([d1Id], (await provider.ListSessionsAsync(new SessionQuery { UserId = diego, Status = SessionStatus.Revoked }, CancellationToken.None)).Select(s => s.Id));
        Assert.False(await provider.RevokeSessionAsync(SessionId.New(), CancellationToken.None));
    }

    // Escenario: revocar una Sesión ajena
    [Fact]
    public async Task Revoking_a_session_of_another_user_is_404_session_not_found_and_leaves_it_active()
    {
        await using var host = (await StartAsync()).Host;
        await SeedAsync(host, "diego");
        await SeedAsync(host, "ana");
        var mine = await LoginAsync(host, "diego");
        var foreign = await LoginAsync(host, "ana");
        var foreignId = await SessionIdOfAsync(host, foreign.Access);

        var response = await host.SecureClient().SendAsync(Bearer(HttpMethod.Delete, $"/api/me/sessions/{foreignId}", mine.Access));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("session_not_found", (await JsonAsync(response)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(host, foreign.Access));
        await RefreshOkAsync(host, foreign.Refresh);

        var missing = await host.SecureClient().SendAsync(Bearer(HttpMethod.Delete, $"/api/me/sessions/{Guid.NewGuid()}", mine.Access));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(host, mine.Access));
    }

    [Fact]
    public async Task The_sessions_endpoints_refuse_a_token_that_is_not_an_interactive_session()
    {
        await using var host = (await StartAsync()).Host;
        var device = await host.MintAsync("device", deviceId: Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(host, device, "/api/me/sessions"));
    }

    // Escenario: SecurityStamp cambiado en una Sesión Pwa
    [Fact]
    public async Task A_changed_stamp_makes_the_access_token_401_and_revokes_the_session()
    {
        await using var host = (await StartAsync()).Host;
        var userId = await SeedAsync(host, "diego");
        var tokens = await LoginAsync(host, "diego");
        var sessionId = await SessionIdOfAsync(host, tokens.Access);
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(host, tokens.Access));

        await ChangeUserAsync(host, userId, u => u.ChangeRole(GlobalRole.Admin)); // regenerates the stamp

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, tokens.Access));
        await AssertInvalidGrantAsync(await RefreshAsync(host, tokens.Refresh));
        var revoked = Assert.Single(await AuditAsync(host), a => a.Action == "identity.session.revoked");
        Assert.Equal(sessionId.ToString(), revoked.TargetId);
        Assert.Equal("security_stamp_changed", revoked.Data.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task A_changed_stamp_makes_the_refresh_token_invalid_grant_and_revokes_the_session()
    {
        await using var host = (await StartAsync()).Host;
        var userId = await SeedAsync(host, "diego");
        var tokens = await LoginAsync(host, "diego");
        var sessionId = new SessionId(await SessionIdOfAsync(host, tokens.Access));
        await ChangeUserAsync(host, userId, u => u.ChangeRole(GlobalRole.Admin));

        await AssertInvalidGrantAsync(await RefreshAsync(host, tokens.Refresh));

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var session = Assert.Single(await scope.ServiceProvider.GetRequiredService<IIdentityProvider>()
            .ListSessionsAsync(new SessionQuery { UserId = userId }, CancellationToken.None));
        Assert.Equal(sessionId, session.Id);
        Assert.Equal(SessionStatus.Revoked, session.Status);
    }

    [Fact]
    public async Task A_deactivated_user_cannot_refresh_and_the_session_is_revoked()
    {
        await using var host = (await StartAsync()).Host;
        var userId = await SeedAsync(host, "diego");
        var tokens = await LoginAsync(host, "diego");
        await ChangeUserAsync(host, userId, u => u.Deactivate(UserId.New(), DateTimeOffset.UtcNow));

        await AssertInvalidGrantAsync(await RefreshAsync(host, tokens.Refresh));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, tokens.Access));
    }

    // Escenario: el rol del principal es el actual (ValidateSessionAsync)
    [Fact]
    public async Task The_principal_of_a_request_carries_the_current_role_not_the_one_in_the_access_token()
    {
        await using var host = (await StartAsync()).Host;
        var userId = await SeedAsync(host, "diego");
        var tokens = await LoginAsync(host, "diego");
        var before = await JsonAsync(await host.GetPrincipalAsync(tokens.Access, secure: true));
        Assert.Equal("User", before.GetProperty("role").GetString(), ignoreCase: true);

        // Direct update that leaves the stamp alone (the use cases that change a role also regenerate it).
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Database
                .ExecuteSqlRawAsync("UPDATE identity.users SET \"Role\" = 'Admin' WHERE \"Id\" = {0}", userId.Value);

        var after = await host.GetPrincipalAsync(tokens.Access, secure: true);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.Equal("Admin", (await JsonAsync(after)).GetProperty("role").GetString(), ignoreCase: true);
        var me = await JsonAsync(await host.SecureClient().SendAsync(Bearer(HttpMethod.Get, "/api/me", tokens.Access)));
        Assert.Equal("admin", me.GetProperty("role").GetString());
    }

    // Escenario: POST /connect/revoke
    [Theory]
    [InlineData("refresh_token")]
    [InlineData("access_token")]
    public async Task Revoking_a_token_at_connect_revoke_closes_the_whole_session(string tokenKind)
    {
        await using var host = (await StartAsync()).Host;
        await SeedAsync(host, "diego");
        var tokens = await LoginAsync(host, "diego");

        var response = await host.SecureClient().PostAsync("/connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = "devicecloud-pwa",
            ["token"] = tokenKind == "refresh_token" ? tokens.Refresh : tokens.Access,
            ["token_type_hint"] = tokenKind,
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await AssertInvalidGrantAsync(await RefreshAsync(host, tokens.Refresh));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, tokens.Access));
        Assert.Single(await AuditAsync(host), a => a.Action == "identity.session.revoked");
    }

    [Fact]
    public async Task Revoking_garbage_at_connect_revoke_answers_200_and_touches_no_session()
    {
        await using var host = (await StartAsync()).Host;
        await SeedAsync(host, "diego");
        var tokens = await LoginAsync(host, "diego");

        var response = await host.SecureClient().PostAsync("/connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = "devicecloud-pwa", ["token"] = "not-a-token",
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(host, tokens.Access));
    }
}
