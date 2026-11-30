using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0025: creation of users and one-time Invitations over HTTP with PostgreSQL, real login and real OpenIddict
/// (ADR-0017, integration layer). The administrators log in for real: the harness tokens carry no Session stamp.
/// </summary>
public sealed class UserInvitationFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Password = "caballo grapa batería";
    private const string NewPassword = "tortuga lila escalera";
    private const string Callback = "https://nube.example.org/auth/callback";

    private sealed class CapturingLogs : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();
        public IReadOnlyCollection<string> Lines => _lines;
        public ILogger CreateLogger(string categoryName) => new Capture(categoryName, _lines);
        public void Dispose() { }

        private sealed class Capture(string category, ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue($"{category}: {formatter(state, exception)} {exception}");
        }
    }

    private async Task<(OidcTestHost Host, CapturingLogs Logs)> StartAsync(string rateLimit = "1000")
    {
        var database = $"invitations_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var logs = new CapturingLogs();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = rateLimit }, logProvider: logs);
        return (host, logs);
    }

    private static async Task<UserId> SeedAsync(OidcTestHost host, string userName, GlobalRole role)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var now = DateTimeOffset.UtcNow;
        var user = User.Create(UserId.New(), UserName.Create(userName), "Persona " + userName, role, null, now);
        user.Activate(now);
        await users.AddAsync(user, UserCredential.CreatePassword(UserCredentialId.New(), user.Id, hasher.Hash(Password), now), CancellationToken.None);
        return user.Id;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<HttpResponseMessage> LoginAttemptAsync(HttpClient browser, string userName, string password) =>
        await browser.PostAsJsonAsync("/api/auth/login", new { userName, password });

    /// <summary>Real login (password, authorize, token): an access token of a Pwa Session.</summary>
    private static async Task<string> LoginAsync(OidcTestHost host, string userName, string password = Password)
    {
        using var browser = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAttemptAsync(browser, userName, password)).StatusCode);
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var authorize = await browser.GetAsync("/connect/authorize?response_type=code&client_id=devicecloud-pwa" +
            $"&redirect_uri={Uri.EscapeDataString(Callback)}&scope={Uri.EscapeDataString("openid profile offline_access dc.api")}" +
            $"&state=st4te&nonce=n0nce&code_challenge={challenge}&code_challenge_method=S256");
        var code = System.Web.HttpUtility.ParseQueryString(authorize.Headers.Location!.Query)["code"]!;
        var redeem = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = "devicecloud-pwa", ["code"] = code,
            ["redirect_uri"] = Callback, ["code_verifier"] = verifier,
        }));
        return (await JsonAsync(redeem)).GetProperty("access_token").GetString()!;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task<HttpResponseMessage> PostAsync(OidcTestHost host, string path, object? body, string? bearer)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body ?? new { }) };
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        return await host.SecureClient().SendAsync(request);
    }

    private static Task<HttpResponseMessage> CreateAsync(OidcTestHost host, string bearer, string userName = "lucia", string role = "user") =>
        PostAsync(host, "/api/admin/users", new { userName, displayName = "Lucía Gómez", role }, bearer);

    private static string TokenOf(string invitationUrl) => invitationUrl[(invitationUrl.IndexOf('#') + 1)..];

    private static async Task<string> CreateLuciaLinkAsync(OidcTestHost host, string bearer)
    {
        var response = await CreateAsync(host, bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("invitationUrl").GetString()!;
    }

    private sealed record AuditRow(string Action, string Outcome, string? TargetId, string DetailsJson, string PrincipalType);

    private static async Task<List<AuditRow>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e =>
        {
            var json = JsonDocument.Parse(e.DetailsJson).RootElement;
            return new AuditRow(e.Action, json.GetProperty("outcome").GetString()!,
                json.TryGetProperty("targetId", out var t) ? t.GetString() : null, e.DetailsJson, e.PrincipalType);
        }).ToList();
    }

    // Escenario: alta por el superadmin
    [Fact]
    public async Task The_superadmin_creates_lucia_who_is_pending_and_cannot_sign_in_and_the_link_is_issued_once()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "root", GlobalRole.Superadmin);
        var bearer = await LoginAsync(host, "root");

        var response = await CreateAsync(host, bearer);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        var url = body.GetProperty("invitationUrl").GetString()!;
        Assert.StartsWith("https://nube.example.org/invitation#", url);
        Assert.Equal(43, TokenOf(url).Length);
        Assert.True(body.TryGetProperty("expiresAt", out _));
        Assert.Equal("lucia", body.GetProperty("user").GetProperty("userName").GetString());
        Assert.Equal("user", body.GetProperty("user").GetProperty("role").GetString());
        Assert.Equal("pendingactivation", body.GetProperty("user").GetProperty("status").GetString());

        using var browser = host.Browser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAttemptAsync(browser, "lucia", Password)).StatusCode);
    }

    // Escenario: aceptar la invitación
    [Fact]
    public async Task Accepting_the_link_activates_lucia_who_can_sign_in_and_it_is_audited()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "root", GlobalRole.Superadmin);
        var token = TokenOf(await CreateLuciaLinkAsync(host, await LoginAsync(host, "root")));

        var inspect = await PostAsync(host, "/api/invitations/inspect", new { token }, null);
        Assert.Equal(HttpStatusCode.OK, inspect.StatusCode);
        var info = await JsonAsync(inspect);
        Assert.Equal("lucia", info.GetProperty("userName").GetString());
        Assert.Equal("Lucía Gómez", info.GetProperty("displayName").GetString());
        Assert.Equal("activation", info.GetProperty("purpose").GetString());

        var accept = await PostAsync(host, "/api/invitations/accept", new { token, password = NewPassword }, null);

        Assert.Equal(HttpStatusCode.NoContent, accept.StatusCode);
        using var browser = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAttemptAsync(browser, "lucia", NewPassword)).StatusCode);
        Assert.Contains(await AuditAsync(host), a => a.Action == "identity.invitation.accepted" && a.Outcome == "Succeeded");
    }

    [Fact]
    public async Task A_weak_password_is_400_with_reasons_and_the_link_still_works()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "root", GlobalRole.Superadmin);
        var token = TokenOf(await CreateLuciaLinkAsync(host, await LoginAsync(host, "root")));

        var weak = await PostAsync(host, "/api/invitations/accept", new { token, password = "corta" }, null);

        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        var problem = await JsonAsync(weak);
        Assert.Equal("password_policy_violation", problem.GetProperty("code").GetString());
        Assert.Contains("too_short", problem.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(host, "/api/invitations/accept", new { token, password = NewPassword }, null)).StatusCode);
    }

    // Escenario: enlace usado dos veces
    [Fact]
    public async Task A_link_used_twice_is_404_invitation_invalid_in_inspect_and_accept()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "root", GlobalRole.Superadmin);
        var token = TokenOf(await CreateLuciaLinkAsync(host, await LoginAsync(host, "root")));
        await PostAsync(host, "/api/invitations/accept", new { token, password = NewPassword }, null);

        await AssertInvalidAsync(await PostAsync(host, "/api/invitations/inspect", new { token }, null));
        await AssertInvalidAsync(await PostAsync(host, "/api/invitations/accept", new { token, password = NewPassword }, null));
    }

    [Fact]
    public async Task Two_simultaneous_accepts_of_the_same_link_let_exactly_one_win()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "root", GlobalRole.Superadmin);
        var token = TokenOf(await CreateLuciaLinkAsync(host, await LoginAsync(host, "root")));

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PostAsync(host, "/api/invitations/accept", new { token, password = NewPassword }, null)));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.NoContent));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.NoContent), r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
    }

    // Escenario: enlace caducado o regenerado
    [Fact]
    public async Task A_regenerated_link_replaces_the_old_one_and_an_invented_token_answers_the_same_404()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "root", GlobalRole.Superadmin);
        var bearer = await LoginAsync(host, "root");
        var create = await CreateAsync(host, bearer);
        var created = await JsonAsync(create);
        var oldToken = TokenOf(created.GetProperty("invitationUrl").GetString()!);
        var userId = created.GetProperty("user").GetProperty("id").GetGuid();

        var reissue = await PostAsync(host, $"/api/admin/users/{userId}/invitation", null, bearer);

        Assert.Equal(HttpStatusCode.Created, reissue.StatusCode);
        var newToken = TokenOf((await JsonAsync(reissue)).GetProperty("invitationUrl").GetString()!);
        Assert.NotEqual(oldToken, newToken);
        var oldResponse = await PostAsync(host, "/api/invitations/inspect", new { token = oldToken }, null);
        var invented = await PostAsync(host, "/api/invitations/inspect", new { token = Base64Url(RandomNumberGenerator.GetBytes(32)) }, null);
        await AssertInvalidAsync(oldResponse);
        await AssertInvalidAsync(invented);
        Assert.Equal(await oldResponse.Content.ReadAsStringAsync(), await invented.Content.ReadAsStringAsync()); // indistinguishable
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(host, "/api/invitations/inspect", new { token = newToken }, null)).StatusCode);
    }

    [Fact]
    public async Task A_link_older_than_the_lifetime_is_404_invitation_invalid()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "root", GlobalRole.Superadmin);
        var token = TokenOf(await CreateLuciaLinkAsync(host, await LoginAsync(host, "root")));
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            await using var db = scope.ServiceProvider.GetRequiredService<DeviceCloud.Identity.Infrastructure.Persistence.IdentityDbContext>();
            await db.Database.ExecuteSqlRawAsync("UPDATE identity.invitations SET \"ExpiresAt\" = now() - interval '1 second'");
        }

        await AssertInvalidAsync(await PostAsync(host, "/api/invitations/inspect", new { token }, null));
        await AssertInvalidAsync(await PostAsync(host, "/api/invitations/accept", new { token, password = NewPassword }, null));
    }

    [Fact]
    public async Task Reissuing_for_an_unknown_or_already_active_user_answers_404_and_409()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        var root = await SeedAsync(host, "root", GlobalRole.Superadmin);
        var bearer = await LoginAsync(host, "root");

        var unknown = await PostAsync(host, $"/api/admin/users/{Guid.NewGuid()}/invitation", null, bearer);
        var active = await PostAsync(host, $"/api/admin/users/{root.Value}/invitation", null, bearer);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("user_not_found", (await JsonAsync(unknown)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Conflict, active.StatusCode);
        Assert.Equal("user_not_pending", (await JsonAsync(active)).GetProperty("code").GetString());
    }

    // Escenario: un admin intenta crear un admin
    [Theory]
    [InlineData("admin")]
    [InlineData("superadmin")]
    public async Task An_admin_creating_an_admin_or_superadmin_gets_403_role_not_assignable_and_it_is_audited(string role)
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "ana", GlobalRole.Admin);
        var bearer = await LoginAsync(host, "ana");

        var response = await CreateAsync(host, bearer, "nuevo", role);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("role_not_assignable", (await JsonAsync(response)).GetProperty("code").GetString());
        var denied = Assert.Single(await AuditAsync(host), a => a.Action == "identity.access.denied");
        Assert.Equal("Denied", denied.Outcome);
        Assert.Equal("user.create", JsonDocument.Parse(denied.DetailsJson).RootElement.GetProperty("data").GetProperty("operation").GetString());
    }

    [Fact]
    public async Task An_admin_creates_a_user()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "ana", GlobalRole.Admin);

        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(host, await LoginAsync(host, "ana"))).StatusCode);
    }

    // Escenario: un user intenta crear usuarios
    [Fact]
    public async Task A_user_creating_users_gets_403_and_it_is_audited_and_the_admin_endpoints_of_reissue_too()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "pepe", GlobalRole.User);
        var bearer = await LoginAsync(host, "pepe");

        var response = await CreateAsync(host, bearer);
        var reissue = await PostAsync(host, $"/api/admin/users/{Guid.NewGuid()}/invitation", null, bearer);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("insufficient_role", (await JsonAsync(response)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, reissue.StatusCode);
        Assert.Equal(2, (await AuditAsync(host)).Count(a => a.Action == "identity.access.denied"));
    }

    [Fact]
    public async Task Without_a_token_the_admin_endpoints_answer_401()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(host, "/api/admin/users", new { }, null)).StatusCode);
    }

    // Escenario: un principal no interactivo intenta crear usuarios
    [Theory]
    [InlineData("oauth_client", "interactive_session_required")]
    [InlineData("device", "session_kind_not_allowed")]
    public async Task A_non_interactive_principal_of_a_superadmin_cannot_create_users(string kind, string code)
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        var root = await SeedAsync(host, "root", GlobalRole.Superadmin);
        var bearer = await host.MintAsync(kind, userId: root.Value, deviceId: kind == "device" ? Guid.NewGuid() : null, role: "superadmin");

        var response = await CreateAsync(host, bearer);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(code, (await JsonAsync(response)).GetProperty("code").GetString());
        Assert.Contains(await AuditAsync(host), a => a.Action == "identity.access.denied");
        using var browser = host.Browser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAttemptAsync(browser, "lucia", Password)).StatusCode); // nothing was created
    }

    // Escenario: nombre ya usado
    [Fact]
    public async Task A_name_already_used_ignoring_case_is_409_username_taken()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "root", GlobalRole.Superadmin);
        var bearer = await LoginAsync(host, "root");
        await CreateLuciaLinkAsync(host, bearer);

        var response = await CreateAsync(host, bearer, "Lucia");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("username_taken", (await JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Invalid_input_is_400_with_its_code()
    {
        var (host, _) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "root", GlobalRole.Superadmin);
        var bearer = await LoginAsync(host, "root");

        var name = await CreateAsync(host, bearer, "a b");
        var role = await CreateAsync(host, bearer, "lucia", "root");

        Assert.Equal(HttpStatusCode.BadRequest, name.StatusCode);
        Assert.Equal("invalid_username", (await JsonAsync(name)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, role.StatusCode);
        Assert.Equal("invalid_role", (await JsonAsync(role)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_public_invitation_endpoints_are_rate_limited_per_address()
    {
        var (host, _) = await StartAsync(rateLimit: "2");
        await using var disposeHost = host;
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
            statuses.Add((await PostAsync(host, "/api/invitations/inspect", new { token }, null)).StatusCode);

        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.TooManyRequests], statuses);
    }

    // Tests requeridos: ningún log ni entrada de auditoría contiene el token
    [Fact]
    public async Task No_log_line_and_no_audit_entry_contains_the_token_nor_the_password_and_the_database_keeps_only_a_hash()
    {
        var (host, logs) = await StartAsync();
        await using var disposeHost = host;
        await SeedAsync(host, "root", GlobalRole.Superadmin);
        var bearer = await LoginAsync(host, "root");
        var token = TokenOf(await CreateLuciaLinkAsync(host, bearer));
        await PostAsync(host, "/api/invitations/inspect", new { token }, null);
        await PostAsync(host, "/api/invitations/accept", new { token, password = "corta" }, null);
        await PostAsync(host, "/api/invitations/accept", new { token, password = NewPassword }, null);
        await PostAsync(host, "/api/invitations/accept", new { token, password = NewPassword }, null);

        Assert.DoesNotContain(logs.Lines, l => l.Contains(token) || l.Contains(NewPassword));
        Assert.DoesNotContain(await AuditAsync(host), a => a.DetailsJson.Contains(token) || a.DetailsJson.Contains(NewPassword));

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DeviceCloud.Identity.Infrastructure.Persistence.IdentityDbContext>();
        var stored = await db.Invitations.AsNoTracking().SingleAsync();
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(token)), stored.TokenHash.Bytes.ToArray());
        Assert.NotNull(stored.ConsumedAt);
    }

    private static async Task AssertInvalidAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("invitation_invalid", (await JsonAsync(response)).GetProperty("code").GetString());
    }
}
