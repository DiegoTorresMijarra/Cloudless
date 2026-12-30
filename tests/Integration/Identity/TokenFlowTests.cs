using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0030: issue and use opaque Tokens over HTTP with PostgreSQL, real login and the policy scheme by bearer prefix (ADR-0017,
/// integration layer). Users log in for real: the harness tokens carry no Session stamp.
/// </summary>
public sealed partial class TokenFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private async Task<OidcTestHost> StartAsync(CapturingLoggerProvider? logs = null, Action<IServiceCollection>? configureServices = null)
    {
        var database = $"tokens_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, logProvider: logs, configureServices: configureServices);
    }

    private static readonly Guid Node = Guid.NewGuid();

    private static Task<HttpResponseMessage> IssueAsync(OidcTestHost host, string? bearer, string kind = "ai", string[]? actions = null,
        object? expiresAt = null, bool omitExpiry = false, string name = "asistente")
    {
        var body = new Dictionary<string, object?>
        {
            ["name"] = name, ["kind"] = kind, ["scopeNodeIds"] = new[] { Node }, ["scopeActions"] = actions ?? ["read", "history"],
        };
        if (!omitExpiry) body["expiresAt"] = expiresAt ?? DateTimeOffset.UtcNow.AddDays(30);
        return SendAsync(host, HttpMethod.Post, "/api/tokens", body, bearer);
    }

    private static Task<HttpResponseMessage> MeAsync(OidcTestHost host, string? bearer) => SendAsync(host, HttpMethod.Get, "/api/me", null, bearer);

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task<IReadOnlyList<Token>> StoredAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ITokenStore>().ListAsync(new TokenQuery(null, true, 0, 100), CancellationToken.None);
    }

    private static async Task<List<(string Action, string DetailsJson)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, e.DetailsJson)).ToList();
    }

    /// <summary>Inserts a Token straight into the database ("fixture en BD") and returns its complete secret.</summary>
    private static async Task<string> SeedTokenAsync(OidcTestHost host, UserId owner, TokenKind kind, DateTimeOffset issuedAt, TimeSpan lifetime)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var secrets = scope.ServiceProvider.GetRequiredService<ISecretGenerator>();
        var generated = secrets.NewToken(kind);
        await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
            Token.Issue(TokenId.New(), owner, kind, "fixture", generated.Prefix, generated.Hash, TokenScope.Create([Node], ["read"]),
                issuedAt, issuedAt + lifetime, TimeSpan.FromDays(365)), CancellationToken.None);
        return generated.Secret;
    }

    // Escenario: emitir un token de IA
    [Fact]
    public async Task Diego_issues_an_ai_token_the_secret_is_only_in_that_response_and_the_audit_has_no_secret()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = await StartAsync(logs);
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        var bearer = await LoginAsync(host, "diego");

        var response = await IssueAsync(host, bearer);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await JsonAsync(response);
        var secret = body.GetProperty("token").GetString()!;
        Assert.StartsWith("dc_ai_", secret);
        Assert.Equal(secret[6..18], body.GetProperty("prefix").GetString());
        Assert.Equal("ai", body.GetProperty("kind").GetString());

        var stored = Assert.Single(await StoredAsync(host));
        Assert.Equal(diego, stored.OwnerUserId);
        Assert.Equal(body.GetProperty("id").GetGuid(), stored.Id.Value);

        var audit = Assert.Single(await AuditAsync(host), a => a.Action == "identity.token.issued");
        Assert.DoesNotContain(secret, audit.DetailsJson);
        Assert.DoesNotContain(secret[18..], audit.DetailsJson);
        Assert.All(logs.Messages, m => Assert.DoesNotContain(secret[18..], m));

        // Nothing returns it again: the profile and the token use do not.
        var me = await MeAsync(host, secret);
        Assert.DoesNotContain(secret, await me.Content.ReadAsStringAsync());
        Assert.All(logs.Messages, m => Assert.DoesNotContain(secret[18..], m));
    }

    // Escenario: usar el token
    [Theory]
    [InlineData("api_key", "dc_ak_")]
    [InlineData("ai", "dc_ai_")]
    public async Task A_valid_token_calls_me_as_a_Token_principal_of_its_owner_with_its_scope(string kind, string marker)
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        var issued = await JsonAsync(await IssueAsync(host, await LoginAsync(host, "diego"), kind));
        var secret = issued.GetProperty("token").GetString()!;
        Assert.StartsWith(marker, secret);

        var response = await MeAsync(host, secret);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var me = await JsonAsync(response);
        Assert.Equal("token", me.GetProperty("principalType").GetString());
        Assert.Equal("diego", me.GetProperty("userName").GetString());
        var scope = me.GetProperty("scope");
        Assert.Equal([Node], scope.GetProperty("scopeNodeIds").EnumerateArray().Select(e => e.GetGuid()));
        Assert.Equal(["read", "history"], scope.GetProperty("scopeActions").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task LastUsedAt_is_recorded_when_the_token_is_used()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        var secret = (await JsonAsync(await IssueAsync(host, await LoginAsync(host, "diego"), "api_key"))).GetProperty("token").GetString()!;
        Assert.Null(Assert.Single(await StoredAsync(host)).LastUsedAt);

        await MeAsync(host, secret);

        Assert.NotNull(Assert.Single(await StoredAsync(host)).LastUsedAt);
    }

    // Escenario: acción prohibida
    [Theory]
    [InlineData("share")]
    [InlineData("admin")]
    [InlineData("token.issue")]
    public async Task A_sensitive_action_is_400_forbidden_scope_action_and_nothing_is_created(string action)
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "diego", GlobalRole.User, Node);

        var response = await IssueAsync(host, await LoginAsync(host, "diego"), actions: ["read", action]);

        Assert.Equal((HttpStatusCode.BadRequest, "forbidden_scope_action"), (response.StatusCode, await CodeAsync(response)));
        Assert.Empty(await StoredAsync(host));
        Assert.DoesNotContain(await AuditAsync(host), a => a.Action == "identity.token.issued");
    }

    // Escenario: sin caducidad o con caducidad excesiva
    [Fact]
    public async Task Without_expiry_it_is_400_expiration_required_and_beyond_the_maximum_400_expiration_too_long()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        var bearer = await LoginAsync(host, "diego");

        var missing = await IssueAsync(host, bearer, omitExpiry: true);
        var tooLong = await IssueAsync(host, bearer, expiresAt: DateTimeOffset.UtcNow.AddDays(366));

        Assert.Equal((HttpStatusCode.BadRequest, "expiration_required"), (missing.StatusCode, await CodeAsync(missing)));
        Assert.Equal((HttpStatusCode.BadRequest, "expiration_too_long"), (tooLong.StatusCode, await CodeAsync(tooLong)));
        Assert.Empty(await StoredAsync(host));
    }

    [Fact]
    public async Task A_body_with_a_malformed_node_id_or_an_unknown_kind_is_400_with_a_code()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        var bearer = await LoginAsync(host, "diego");

        var badNode = await SendAsync(host, HttpMethod.Post, "/api/tokens", new
        {
            name = "x", kind = "api_key", scopeNodeIds = new[] { "nope" }, scopeActions = new[] { "read" }, expiresAt = DateTimeOffset.UtcNow.AddDays(1),
        }, bearer);
        var badKind = await IssueAsync(host, bearer, kind: "service");

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_scope"), (badNode.StatusCode, await CodeAsync(badNode)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_token_kind"), (badKind.StatusCode, await CodeAsync(badKind)));
    }

    [Fact]
    public async Task Issuing_without_credentials_is_401()
    {
        await using var host = await StartAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await IssueAsync(host, null)).StatusCode);
    }

    // Escenario: token caducado, manipulado o de un usuario desactivado
    [Fact]
    public async Task An_expired_tampered_or_deactivated_owner_token_is_401_invalid_token()
    {
        await using var host = await StartAsync();
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        var live = (await JsonAsync(await IssueAsync(host, await LoginAsync(host, "diego"), "api_key"))).GetProperty("token").GetString()!;
        var expired = await SeedTokenAsync(host, diego, TokenKind.ApiKey, DateTimeOffset.UtcNow.AddDays(-10), TimeSpan.FromDays(1));
        var ofLucia = await SeedTokenAsync(host, lucia, TokenKind.Ai, DateTimeOffset.UtcNow, TimeSpan.FromDays(30));
        var tampered = live[..^1] + (live[^1] == 'A' ? 'B' : 'A');
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var user = (await users.GetAsync(lucia, CancellationToken.None))!;
            user.Deactivate(diego, DateTimeOffset.UtcNow);
            await users.UpdateAsync(user, CancellationToken.None);
        }

        Assert.Equal(HttpStatusCode.OK, (await MeAsync(host, live)).StatusCode);
        foreach (var bad in new[] { expired, tampered, ofLucia, "dc_ak_abcdefghijkl_notasecret", "dc_ai_" })
        {
            var response = await MeAsync(host, bad);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("invalid_token", await CodeAsync(response));
            Assert.Contains("invalid_token", response.Headers.WwwAuthenticate.ToString());
        }
    }

    [Fact]
    public async Task A_jwt_still_goes_to_OpenIddict_and_a_garbage_bearer_is_still_401()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        var bearer = await LoginAsync(host, "diego");

        Assert.Equal(HttpStatusCode.OK, (await MeAsync(host, bearer)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await MeAsync(host, "garbage")).StatusCode);
    }

    // Escenario: un Token intenta emitir Tokens
    [Fact]
    public async Task A_superadmin_token_cannot_issue_tokens_403_and_the_denial_is_audited()
    {
        await using var host = await StartAsync();
        var root = await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var secret = await SeedTokenAsync(host, root, TokenKind.ApiKey, DateTimeOffset.UtcNow, TimeSpan.FromDays(30));

        var response = await IssueAsync(host, secret);

        Assert.Equal((HttpStatusCode.Forbidden, "interactive_session_required"), (response.StatusCode, await CodeAsync(response)));
        var denied = Assert.Single(await AuditAsync(host), a => a.Action == "identity.access.denied");
        Assert.DoesNotContain(secret[18..], denied.DetailsJson);
        Assert.DoesNotContain(await StoredAsync(host), t => t.Name == "asistente");
    }

    // Escenario: un Token intenta gestionar usuarios
    [Fact]
    public async Task A_superadmin_token_cannot_manage_users()
    {
        await using var host = await StartAsync();
        var root = await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var secret = await SeedTokenAsync(host, root, TokenKind.Ai, DateTimeOffset.UtcNow, TimeSpan.FromDays(30));

        var response = await SendAsync(host, HttpMethod.Post, "/api/admin/users", new { userName = "nuevo", displayName = "Nuevo", role = "user" }, secret);

        Assert.Equal((HttpStatusCode.Forbidden, "interactive_session_required"), (response.StatusCode, await CodeAsync(response)));
    }
}
