using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0032: third-party OAuth clients registered by hand, their consent and their Sessions, over HTTP with PostgreSQL.</summary>
public sealed partial class OAuthClientFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Loopback = "http://127.0.0.1/callback";
    private const string LoopbackRequest = "http://127.0.0.1:51234/callback";
    private const string Https = "https://cliente.example.org/cb";
    private const string AntiforgeryHeader = "X-DC-Antiforgery";
    private const string NewPassword = "correct horse battery staple 2027";
    private string _database = "";

    // Escenario: registrar un cliente y completar el flujo
    [Fact]
    public async Task A_registered_client_completes_the_flow_after_consent()
    {
        await using var host = await StartAsync();
        var (admin, diego) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Claude Desktop", [Loopback], ["openid", "offline_access", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        var (verifier, challenge) = Pkce();

        var requestId = await ConsentRequiredAsync(browser, AuthorizeUrl(clientId, LoopbackRequest, "openid offline_access dc.api", challenge));
        var description = await JsonAsync(await browser.GetAsync("/api/auth/consent/" + requestId));
        var client = description.GetProperty("client");
        Assert.Equal((clientId, "Claude Desktop", "127.0.0.1:51234"),
            (client.GetProperty("clientId").GetString(), client.GetProperty("displayName").GetString(), client.GetProperty("redirectHost").GetString()));
        Assert.Equal(["openid", "offline_access", "dc.api"], description.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()));

        var callback = await ApproveAsync(browser, requestId, approve: true);
        Assert.StartsWith(LoopbackRequest + "?", callback.OriginalString);
        var tokens = await ExchangeAsync(host, clientId, LoopbackRequest, Query(callback, "code")!, verifier);

        Assert.Equal(HttpStatusCode.OK, (await host.GetPrincipalAsync(tokens.Access, secure: true)).StatusCode);
        var session = Assert.Single(await SessionsAsync(host, clientId));
        Assert.Equal((SessionKind.OAuthClient, diego, SessionStatus.Active), (session.Kind, session.UserId, session.Status));
        var refreshed = await RefreshAsync(host, clientId, tokens.Refresh);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var audit = Assert.Single(await AuditAsync(host), a => a.Action == "identity.oauth_client.registered");
        Assert.Equal(("Succeeded", (Guid?)Guid.Parse(clientId)), (audit.Outcome, audit.TargetId));
    }

    // Escenario: denegar el consentimiento
    [Fact]
    public async Task Denying_consent_returns_access_denied_and_creates_no_Session()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["openid", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");

        var requestId = await ConsentRequiredAsync(browser, AuthorizeUrl(clientId, LoopbackRequest, "openid dc.api", Pkce().Challenge));
        var callback = await ApproveAsync(browser, requestId, approve: false);

        Assert.StartsWith(LoopbackRequest + "?", callback.OriginalString);
        Assert.Equal(("access_denied", "st", (string?)null), (Query(callback, "error"), Query(callback, "state"), Query(callback, "code")));
        Assert.Empty(await SessionsAsync(host, clientId));
    }

    [Fact]
    public async Task The_approval_is_remembered_per_user_and_client_and_scopes()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Https], ["openid", "profile", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        string Url(string scope = "openid dc.api", string extra = "") => AuthorizeUrl(clientId, Https, scope, Pkce().Challenge) + extra;

        var none = await browser.GetAsync(Url(extra: "&prompt=none"));
        Assert.Equal("consent_required", Query(none.Headers.Location!, "error"));

        await AuthorizeAsync(host, browser, clientId, "openid dc.api", Https);

        Assert.NotNull(Query((await browser.GetAsync(Url())).Headers.Location!, "code"));
        await ConsentRequiredAsync(browser, Url(extra: "&prompt=consent"));
        await ConsentRequiredAsync(browser, Url("openid profile dc.api"));
        using var other = await SignedInAsync(host, "lucia");
        await ConsentRequiredAsync(other, Url());
    }

    // RFC 8252 8.6: any local program can listen on loopback and use the client_id, so nothing is remembered there.
    [Fact]
    public async Task A_loopback_redirect_uri_always_asks_the_user()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback, Https], ["openid", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        await AuthorizeAsync(host, browser, clientId, "openid dc.api");
        string Url(string extra = "") => AuthorizeUrl(clientId, LoopbackRequest, "openid dc.api", Pkce().Challenge) + extra;

        await ConsentRequiredAsync(browser, Url());
        var none = await browser.GetAsync(Url("&prompt=none"));

        Assert.Equal(("consent_required", (string?)null), (Query(none.Headers.Location!, "error"), Query(none.Headers.Location!, "code")));
    }

    [Fact]
    public async Task An_approval_whose_code_was_never_exchanged_is_not_remembered()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Https], ["openid", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        string Url() => AuthorizeUrl(clientId, Https, "openid dc.api", Pkce().Challenge);

        await ApproveAsync(browser, await ConsentRequiredAsync(browser, Url()), approve: true);

        await ConsentRequiredAsync(browser, Url());
    }

    [Fact]
    public async Task Revoking_every_Session_the_user_sees_forgets_the_approval()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Https], ["openid", "offline_access", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        await AuthorizeAsync(host, browser, clientId, "openid offline_access dc.api", Https);
        var session = Assert.Single(await SessionsAsync(host, clientId));

        var revoked = await SendAsync(host, HttpMethod.Delete, $"/api/me/sessions/{session.Id.Value}", null, admin);

        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        await ConsentRequiredAsync(browser, AuthorizeUrl(clientId, Https, "openid offline_access dc.api", Pkce().Challenge));
    }

    [Fact]
    public async Task An_approval_of_an_expired_Session_is_not_remembered()
    {
        var clock = PresentClock();
        await using var host = await StartAsync(clock);
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Https], ["openid", "offline_access", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        await AuthorizeAsync(host, browser, clientId, "openid offline_access dc.api", Https);

        clock.Advance(TimeSpan.FromDays(400));
        using var later = await SignedInAsync(host, "diego");

        await ConsentRequiredAsync(later, AuthorizeUrl(clientId, Https, "openid offline_access dc.api", Pkce().Challenge));
    }

    // El consentimiento está ligado al usuario y a la petición exacta
    [Theory]
    [InlineData("scope")]
    [InlineData("redirect_uri")]
    [InlineData("code_challenge")]
    [InlineData("state")]
    [InlineData("forged_ticket")]
    public async Task An_approval_does_not_apply_to_a_request_different_from_the_one_shown(string variant)
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["openid", "profile", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        var challenge = Pkce().Challenge;
        var url = AuthorizeUrl(clientId, LoopbackRequest, "openid", challenge);
        var requestId = await ConsentRequiredAsync(browser, url);
        var resume = (await JsonAsync(await ConsentAsync(browser, requestId, approve: true))).GetProperty("redirectUri").GetString()!;

        var altered = variant switch
        {
            "scope" => resume.Replace("scope=openid", "scope=openid%20dc.api"),
            "redirect_uri" => resume.Replace("51234", "51235"),
            "code_challenge" => resume.Replace(challenge, Pkce().Challenge),
            "state" => resume.Replace("state=st", "state=xx"),
            _ => resume.Replace("dc_consent=", "dc_consent=x"),
        };
        Assert.NotEqual(resume, altered);
        var response = await browser.GetAsync(altered);

        Assert.StartsWith("/consent?requestId=", response.Headers.Location?.OriginalString);
        Assert.Empty(await SessionsAsync(host, clientId));
    }

    [Fact]
    public async Task The_consent_endpoints_only_serve_the_signed_in_user_the_request_was_shown_to()
    {
        var clock = PresentClock();
        await using var host = await StartAsync(clock);
        var (admin, _) = await SuperadminAsync(host);
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["openid"]);
        using var browser = await SignedInAsync(host, "diego");
        var requestId = await ConsentRequiredAsync(browser, AuthorizeUrl(clientId, LoopbackRequest, "openid", Pkce().Challenge));

        using var other = await SignedInAsync(host, "lucia");
        await AssertInvalidAsync(await ConsentAsync(other, requestId, approve: true), HttpStatusCode.BadRequest);
        await AssertInvalidAsync(await other.GetAsync("/api/auth/consent/" + requestId), HttpStatusCode.NotFound);
        await AssertInvalidAsync(await ConsentAsync(browser, requestId + "x", approve: true), HttpStatusCode.BadRequest);
        await AssertInvalidAsync(await browser.PostAsJsonAsync("/api/auth/consent", new { requestId, approve = true }), HttpStatusCode.BadRequest);

        using var anonymous = host.Browser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await ConsentAsync(anonymous, requestId, approve: true)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/auth/consent/" + requestId)).StatusCode);
        anonymous.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ConsentAsync(anonymous, requestId, approve: true)).StatusCode);

        clock.Advance(TimeSpan.FromMinutes(11));
        using var again = await SignedInAsync(host, "diego");
        await AssertInvalidAsync(await ConsentAsync(again, requestId, approve: true), HttpStatusCode.BadRequest);
    }

    // The approval is bound to the query string: a request sent as a form would carry nothing to bind it to.
    [Fact]
    public async Task A_third_party_client_cannot_send_the_authorization_request_as_a_form()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["openid"]);
        using var browser = await SignedInAsync(host, "diego");
        var form = new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = LoopbackRequest, ["scope"] = "openid",
            ["state"] = "st", ["code_challenge"] = Pkce().Challenge, ["code_challenge_method"] = "S256",
        };

        var response = await browser.PostAsync("/connect/authorize", new FormUrlEncodedContent(form));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    // Escenario: deshabilitar un cliente
    [Fact]
    public async Task Disabling_a_client_revokes_its_Sessions_and_admits_no_new_authorization()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["openid", "offline_access", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        var tokens = await AuthorizeAsync(host, browser, clientId, "openid offline_access dc.api");
        var (verifier, challenge) = Pkce();
        var requestId = await ConsentRequiredAsync(browser, AuthorizeUrl(clientId, LoopbackRequest, "openid offline_access dc.api", challenge));
        var pending = Query(await ApproveAsync(browser, requestId, approve: true), "code")!;

        var disabled = await SendAsync(host, HttpMethod.Post, $"/api/admin/oauth-clients/{clientId}/disable", null, admin);

        Assert.Equal(HttpStatusCode.NoContent, disabled.StatusCode);
        var refresh = await RefreshAsync(host, clientId, tokens.Refresh);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (refresh.StatusCode, (await JsonAsync(refresh)).GetProperty("error").GetString()));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(tokens.Access, secure: true)).StatusCode);
        var exchange = await TokenAsync(host, CodeGrant(clientId, LoopbackRequest, pending, verifier));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (exchange.StatusCode, (await JsonAsync(exchange)).GetProperty("error").GetString()));
        var authorize = await browser.GetAsync(AuthorizeUrl(clientId, LoopbackRequest, "openid", Pkce().Challenge));
        Assert.Equal("unauthorized_client", Query(authorize.Headers.Location!, "error"));
        Assert.All(await SessionsAsync(host, clientId), s => Assert.Equal(SessionStatus.Revoked, s.Status));
        var audit = await AuditAsync(host);
        Assert.Equal(("Succeeded", (Guid?)Guid.Parse(clientId)), audit.Where(a => a.Action == "identity.oauth_client.disabled").Select(a => (a.Outcome, a.TargetId)).Single());
        Assert.Contains(audit, a => a.Action == "identity.session.revoked");
        var listed = Assert.Single((await ListAsync(host, admin)), c => c.GetProperty("clientId").GetString() == clientId);
        Assert.NotEqual(JsonValueKind.Null, listed.GetProperty("disabledAt").ValueKind);
    }

    [Theory]
    [InlineData("http://127.0.0.1/callback", "http://127.0.0.1:1/callback", true)]
    [InlineData("http://127.0.0.1/callback", "http://127.0.0.1/callback", true)]
    [InlineData("http://127.0.0.1:8976/callback", "http://127.0.0.1:60000/callback", true)]
    [InlineData("http://localhost:3000/callback", "http://localhost:4000/callback", true)]
    [InlineData("http://127.0.0.1/callback", "http://localhost:4000/callback", false)]
    [InlineData("http://127.0.0.1/callback", "http://127.0.0.1:4000/other", false)]
    [InlineData("https://cliente.example.org/cb", "https://cliente.example.org/cb", true)]
    [InlineData("https://cliente.example.org/cb", "https://cliente.example.org:8443/cb", false)]
    [InlineData("https://localhost/cb", "https://localhost/cb", true)]
    [InlineData("https://localhost/cb", "https://localhost:8443/cb", false)]
    [InlineData("https://127.0.0.1/cb", "https://127.0.0.1:8443/cb", false)]
    public async Task Only_the_port_of_a_loopback_redirect_uri_is_free(string registered, string requested, bool accepted)
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        // Mixed client: a loopback URI next to an https one.
        var clientId = await RegisterAsync(host, admin, "Cliente",
            registered.StartsWith("https", StringComparison.Ordinal) ? [registered, Loopback] : [registered], ["openid"]);
        using var browser = await SignedInAsync(host, "diego");

        var response = await browser.GetAsync(AuthorizeUrl(clientId, requested, "openid", Pkce().Challenge));

        if (accepted)
        {
            Assert.StartsWith("/consent?requestId=", response.Headers.Location?.OriginalString);
        }
        else
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Null(response.Headers.Location);
        }
    }

    [Fact]
    public async Task A_client_only_gets_its_allowed_scopes_and_needs_PKCE()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["dc.api"]);
        using var browser = await SignedInAsync(host, "diego");

        var openid = await browser.GetAsync(AuthorizeUrl(clientId, LoopbackRequest, "openid dc.api", Pkce().Challenge));
        Assert.Equal("invalid_scope", Query(openid.Headers.Location!, "error"));
        var profile = await browser.GetAsync(AuthorizeUrl(clientId, LoopbackRequest, "profile", Pkce().Challenge));
        // Nor does a scope it does not have: OpenIddict answers that one itself too, with no redirect and no code.
        Assert.Equal((HttpStatusCode.BadRequest, (Uri?)null), (profile.StatusCode, profile.Headers.Location));
        Assert.Contains("error_uri:https://documentation.openiddict.com/errors/ID2051", await profile.Content.ReadAsStringAsync());
        var plain = await browser.GetAsync($"/connect/authorize?response_type=code&client_id={clientId}&redirect_uri={Uri.EscapeDataString(LoopbackRequest)}&scope=dc.api&state=st");
        // OpenIddict answers a request without PKCE itself: it never goes back to the redirect_uri.
        Assert.Equal((HttpStatusCode.BadRequest, (Uri?)null), (plain.StatusCode, plain.Headers.Location));
        Assert.Contains("error:invalid_request", await plain.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_token_of_a_third_party_client_without_dc_api_does_not_open_the_API()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["openid", "offline_access", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");

        var tokens = await AuthorizeAsync(host, browser, clientId, "openid offline_access");

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(tokens.Access, secure: true)).StatusCode);
    }

    // Escenario: el cliente de terceros no puede gestionar identidades
    [Fact]
    public async Task A_Session_of_an_OAuthClient_cannot_manage_identities_even_for_a_superadmin()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var pepe = await SeedUserAsync(host, "pepe", GlobalRole.User);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["openid", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        var tokens = await AuthorizeAsync(host, browser, clientId, "openid dc.api");

        foreach (var response in new[]
        {
            await SendAsync(host, HttpMethod.Post, "/api/admin/users", new { userName = "nuevo", displayName = "Nuevo", role = "user" }, tokens.Access),
            await SendAsync(host, HttpMethod.Put, $"/api/admin/users/{pepe.Value}/role", new { role = "admin" }, tokens.Access),
            await SendAsync(host, HttpMethod.Post, "/api/admin/oauth-clients", new { displayName = "Otro", redirectUris = new[] { Loopback }, allowedScopes = new[] { "openid" } }, tokens.Access),
        })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("interactive_session_required", await CodeAsync(response));
        }

        // Identical denials are aggregated into one audit row (AuditAggregation).
        Assert.Equal("Denied", Assert.Single(await AuditAsync(host), a => a.Action == "identity.access.denied").Outcome);
    }

    // Escenarios: admin, redirect inseguro, clientes de primera parte, contrato de administración
    [Fact]
    public async Task The_administration_endpoints_follow_the_contract()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var ana = await LoginAsync(host, "ana");
        object Body(params string[] uris) => new { displayName = "Cliente", redirectUris = uris, allowedScopes = new[] { "openid" } };

        var forbidden = await SendAsync(host, HttpMethod.Post, "/api/admin/oauth-clients", Body(Loopback), ana);
        Assert.Equal((HttpStatusCode.Forbidden, "insufficient_role"), (forbidden.StatusCode, await CodeAsync(forbidden)));
        var denied = Assert.Single(await AuditAsync(host), a => a.Action == "identity.access.denied");
        Assert.Equal("Denied", denied.Outcome);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(host, HttpMethod.Get, "/api/admin/oauth-clients", null, ana)).StatusCode);

        foreach (var uri in new[] { "http://ejemplo.com/cb", "https://*.ejemplo.com/cb" })
            await AssertProblemAsync(await SendAsync(host, HttpMethod.Post, "/api/admin/oauth-clients", Body(uri), admin), HttpStatusCode.BadRequest, "invalid_redirect_uri");
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Post, "/api/admin/oauth-clients",
            new { displayName = "Cliente", redirectUris = new[] { Loopback }, allowedScopes = new[] { "dc.mcp" } }, admin), HttpStatusCode.BadRequest, "invalid_scope");

        var clientId = await RegisterAsync(host, admin, "Cliente", ["http://127.0.0.1:9000/callback", "https://cliente.example.org:8443/cb"], ["openid"]);
        var patched = await SendAsync(host, HttpMethod.Patch, $"/api/admin/oauth-clients/{clientId}", new { displayName = "Renombrado" }, admin);
        Assert.Equal(HttpStatusCode.NoContent, patched.StatusCode);
        var list = await ListAsync(host, admin);
        var client = Assert.Single(list, c => c.GetProperty("clientId").GetString() == clientId);
        Assert.Equal(("Renombrado", "third_party"), (client.GetProperty("displayName").GetString(), client.GetProperty("kind").GetString()));
        // The loopback port is not stored: any port is accepted. The https one is kept.
        Assert.Equal(["http://127.0.0.1/callback", "https://cliente.example.org:8443/cb"],
            client.GetProperty("redirectUris").EnumerateArray().Select(u => u.GetString()).Order());
        Assert.Equal(["openid"], client.GetProperty("allowedScopes").EnumerateArray().Select(s => s.GetString()));
        Assert.Contains(list, c => c.GetProperty("clientId").GetString() == "devicecloud-pwa" && c.GetProperty("kind").GetString() == "first_party_pwa");
        Assert.DoesNotContain(list, c => c.GetProperty("clientId").GetString() == "test-minter");

        await AssertProblemAsync(await SendAsync(host, HttpMethod.Patch, "/api/admin/oauth-clients/devicecloud-pwa", new { displayName = "X" }, admin), HttpStatusCode.Conflict, "client_is_first_party");
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Post, "/api/admin/oauth-clients/devicecloud-pwa/disable", null, admin), HttpStatusCode.Conflict, "client_is_first_party");
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Patch, "/api/admin/oauth-clients/nope", new { displayName = "X" }, admin), HttpStatusCode.NotFound, "client_not_found");
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Post, "/api/admin/oauth-clients/nope/disable", null, admin), HttpStatusCode.NotFound, "client_not_found");
        Assert.Single(await AuditAsync(host), a => a.Action == "identity.oauth_client.updated");
    }

    // Retirar un scope corta las Sesiones que lo tienen
    [Fact]
    public async Task Removing_a_scope_ends_the_Sessions_that_hold_it()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["openid", "offline_access", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        var withoutApi = await AuthorizeAsync(host, browser, clientId, "openid offline_access");
        var withApi = await AuthorizeAsync(host, browser, clientId, "openid offline_access dc.api");

        var patched = await PatchAsync(host, admin, clientId, new { allowedScopes = new[] { "openid", "offline_access" } });

        Assert.Equal(HttpStatusCode.NoContent, patched.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(withApi.Access, secure: true)).StatusCode);
        await AssertInvalidGrantAsync(await RefreshAsync(host, clientId, withApi.Refresh));
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(host, clientId, withoutApi.Refresh)).StatusCode);
        var revoked = Assert.Single(await AuditAsync(host), a => a.Action == "identity.session.revoked");
        var ended = Assert.Single(await SessionsAsync(host, clientId), s => s.Status == SessionStatus.Revoked);
        Assert.Equal((ended.Id.Value, true), (revoked.TargetId, ended.Scopes.Contains("dc.api")));
    }

    [Fact]
    public async Task Changing_only_the_redirect_uris_ends_no_Session()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["openid", "offline_access", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        var tokens = await AuthorizeAsync(host, browser, clientId, "openid offline_access dc.api");

        var patched = await PatchAsync(host, admin, clientId, new { redirectUris = new[] { Https } });

        Assert.Equal(HttpStatusCode.NoContent, patched.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.GetPrincipalAsync(tokens.Access, secure: true)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(host, clientId, tokens.Refresh)).StatusCode);
    }

    // The token endpoint does not rely on the revocation having happened.
    [Fact]
    public async Task A_scope_the_client_lost_is_not_issued_again()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["openid", "offline_access", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        var tokens = await AuthorizeAsync(host, browser, clientId, "openid offline_access dc.api");

        await ChangeApplicationAsync(host, clientId, d => d.Permissions.Remove("scp:dc.api"));

        await AssertInvalidGrantAsync(await RefreshAsync(host, clientId, tokens.Refresh));
    }

    // Un deshabilitado interrumpido se completa al reintentar
    [Fact]
    public async Task Disabling_again_completes_a_disabling_that_was_interrupted()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["openid", "offline_access", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        await AuthorizeAsync(host, browser, clientId, "openid offline_access dc.api");
        // The mark was written and the process died before revoking.
        await ChangeApplicationAsync(host, clientId, d => d.Properties["dc_disabled_at"] = JsonSerializer.SerializeToElement(DateTimeOffset.UtcNow));

        for (var attempt = 0; attempt < 2; attempt++)
            Assert.Equal(HttpStatusCode.NoContent, (await DisableAsync(host, admin, clientId)).StatusCode);

        Assert.All(await SessionsAsync(host, clientId), s => Assert.Equal(SessionStatus.Revoked, s.Status));
        var audit = await AuditAsync(host);
        Assert.Single(audit, a => a.Action == "identity.oauth_client.disabled");
        Assert.Single(audit, a => a.Action == "identity.session.revoked");
    }

    // Editar y deshabilitar a la vez
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Editing_and_disabling_at_the_same_time_never_fails_the_disabling(bool disablingWritesFirst)
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Loopback], ["openid"]);
        await using var holder = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor(_database));
        await holder.OpenAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await using (var hold = new Npgsql.NpgsqlCommand("SELECT 1 FROM identity.oidc_applications FOR UPDATE", holder, transaction))
            await hold.ExecuteNonQueryAsync();

        Task<HttpResponseMessage> Disable() => DisableAsync(host, admin, clientId);
        Task<HttpResponseMessage> Edit() => PatchAsync(host, admin, clientId, new { displayName = "Otro" });
        var first = disablingWritesFirst ? Disable() : Edit();
        await WaitForBlockedAsync(1, first);
        var second = disablingWritesFirst ? Edit() : Disable();
        await WaitForBlockedAsync(2, second);
        await transaction.CommitAsync();
        var (disabled, edited) = disablingWritesFirst ? (await first, await second) : (await second, await first);

        Assert.Equal(HttpStatusCode.NoContent, disabled.StatusCode);
        if (disablingWritesFirst)
        {
            Assert.Equal(HttpStatusCode.Conflict, edited.StatusCode);
            await AssertProblemAsync(edited, HttpStatusCode.Conflict, "concurrent_update");
        }
        else
            Assert.Equal(HttpStatusCode.NoContent, edited.StatusCode);
        var client = Assert.Single(await ListAsync(host, admin), c => c.GetProperty("clientId").GetString() == clientId);
        Assert.NotEqual(JsonValueKind.Null, client.GetProperty("disabledAt").ValueKind);
    }

    // Una cookie de antes de cambiar la contraseña no abre nada (también en el mismo instante)
    [Fact]
    public async Task A_login_cookie_older_than_an_own_password_change_is_refused()
    {
        var clock = PresentClock();
        await using var host = await StartAsync(clock);
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Https], ["openid"]);
        using var browser = await SignedInAsync(host, "diego");
        var url = AuthorizeUrl(clientId, Https, "openid", Pkce().Challenge);
        var requestId = await ConsentRequiredAsync(browser, url);

        var changed = await SendAsync(host, HttpMethod.Post, "/api/me/password", new { currentPassword = Password, newPassword = NewPassword }, admin);
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        Assert.StartsWith("/login?", (await browser.GetAsync(url)).Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/auth/consent/" + requestId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ConsentAsync(browser, requestId, approve: true)).StatusCode);
        using var again = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAttemptAsync(again, "diego", NewPassword)).StatusCode);
        await ConsentRequiredAsync(again, url);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>A clock that starts now: the browser drops the login cookie by the real time.</summary>
    private static FakeClock PresentClock()
    {
        var clock = new FakeClock();
        clock.Advance(DateTimeOffset.UtcNow - clock.GetUtcNow());
        return clock;
    }

    private static Task<HttpResponseMessage> PatchAsync(OidcTestHost host, string admin, string clientId, object body) =>
        SendAsync(host, HttpMethod.Patch, $"/api/admin/oauth-clients/{clientId}", body, admin);

    private static Task<HttpResponseMessage> DisableAsync(OidcTestHost host, string admin, string clientId) =>
        SendAsync(host, HttpMethod.Post, $"/api/admin/oauth-clients/{clientId}/disable", null, admin);

    private static async Task AssertInvalidGrantAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_grant", (await JsonAsync(response)).GetProperty("error").GetString());
    }

    /// <summary>Writes the stored application behind the back of the use cases.</summary>
    private static async Task ChangeApplicationAsync(OidcTestHost host, string clientId, Action<OpenIddictApplicationDescriptor> change)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var application = (await applications.FindByClientIdAsync(clientId))!;
        var descriptor = new OpenIddictApplicationDescriptor();
        await applications.PopulateAsync(descriptor, application);
        change(descriptor);
        await applications.UpdateAsync(application, descriptor);
    }

    private async Task WaitForBlockedAsync(int count, Task request)
    {
        await using var monitor = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor(_database));
        await monitor.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'", monitor);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while ((long)(await command.ExecuteScalarAsync())! < count)
        {
            Assert.False(request.IsCompleted, "The request finished without reaching the lock.");
            Assert.True(DateTime.UtcNow < deadline, "The request never blocked.");
            await Task.Delay(20);
        }
    }

    private async Task<OidcTestHost> StartAsync(TimeProvider? clock = null, Microsoft.Extensions.Logging.ILoggerProvider? logs = null)
    {
        var database = _database = $"oauthclient_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, clock: clock, logProvider: logs,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private static async Task<(string Token, UserId Id)> SuperadminAsync(OidcTestHost host)
    {
        var id = await SeedUserAsync(host, "diego", GlobalRole.Superadmin);
        return (await LoginAsync(host, "diego"), id);
    }

    private static async Task<HttpClient> SignedInAsync(OidcTestHost host, string userName)
    {
        var browser = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAttemptAsync(browser, userName, Password)).StatusCode);
        return browser;
    }

    private static async Task<string> RegisterAsync(OidcTestHost host, string admin, string name, string[] redirectUris, string[] scopes)
    {
        var response = await SendAsync(host, HttpMethod.Post, "/api/admin/oauth-clients", new { displayName = name, redirectUris, allowedScopes = scopes }, admin);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var clientId = (await JsonAsync(response)).GetProperty("clientId").GetString()!;
        await SeedConsentFoldersAsync(host);
        return clientId;
    }

    /// <summary>A folder of their own for every seeded user: what <see cref="ConsentAsync"/> marks.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Guid> ConsentFolders = new();

    private static async Task SeedConsentFoldersAsync(OidcTestHost host)
    {
        List<Guid> users;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            users = [.. (await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.AsNoTracking().ToListAsync()).Select(u => u.Id.Value)];
        foreach (var user in users)
        {
            var folder = Guid.NewGuid();
            if (ConsentFolders.TryAdd(user, folder))
                await SeedOwnedNodeAsync(host, new UserId(user), $"consent {folder:N}", folder);
        }
    }

    private static async Task<List<JsonElement>> ListAsync(OidcTestHost host, string admin)
    {
        var response = await SendAsync(host, HttpMethod.Get, "/api/admin/oauth-clients", null, admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await JsonAsync(response)).EnumerateArray()];
    }

    private static (string Verifier, string Challenge) Pkce()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    private static string AuthorizeUrl(string clientId, string redirectUri, string scope, string challenge) =>
        $"/connect/authorize?response_type=code&client_id={clientId}&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
        $"&scope={Uri.EscapeDataString(scope)}&state=st&code_challenge={challenge}&code_challenge_method=S256";

    private static string? Query(Uri uri, string name)
    {
        var text = uri.OriginalString;
        var at = text.IndexOf('?');
        return at >= 0 && QueryHelpers.ParseQuery(text[at..]).TryGetValue(name, out var value) ? value.ToString() : null;
    }

    /// <summary>The authorization is sent to the consent screen: its <c>requestId</c>.</summary>
    private static async Task<string> ConsentRequiredAsync(HttpClient browser, string url)
    {
        var response = await browser.GetAsync(url);
        Assert.StartsWith("/consent?requestId=", response.Headers.Location?.OriginalString);
        return Query(response.Headers.Location!, "requestId")!;
    }

    private static async Task<HttpResponseMessage> ConsentAsync(HttpClient browser, string requestId, bool approve)
    {
        object body = new { requestId, approve };
        var shown = await browser.GetAsync($"/api/auth/consent/{requestId}");
        if (approve && shown.IsSuccessStatusCode
            && ConsentFolders.TryGetValue((await JsonAsync(shown)).GetProperty("user").GetProperty("id").GetGuid(), out var folder))
            body = new { requestId, approve, scopeNodeIds = new[] { folder }, scopeActions = new[] { "read" } };
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/consent") { Content = JsonContent.Create(body) };
        request.Headers.Add(AntiforgeryHeader, "1");
        return await browser.SendAsync(request);
    }

    /// <summary>Answers the consent and follows the returned URL: the redirection to the client.</summary>
    private static async Task<Uri> ApproveAsync(HttpClient browser, string requestId, bool approve)
    {
        var response = await ConsentAsync(browser, requestId, approve);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var resume = (await JsonAsync(response)).GetProperty("redirectUri").GetString()!;
        Assert.StartsWith("/connect/authorize?", resume);
        return (await browser.GetAsync(resume)).Headers.Location!;
    }

    private static async Task<(string Access, string Refresh)> AuthorizeAsync(OidcTestHost host, HttpClient browser, string clientId, string scope,
        string redirectUri = LoopbackRequest)
    {
        var (verifier, challenge) = Pkce();
        var requestId = await ConsentRequiredAsync(browser, AuthorizeUrl(clientId, redirectUri, scope, challenge));
        var callback = await ApproveAsync(browser, requestId, approve: true);
        return await ExchangeAsync(host, clientId, redirectUri, Query(callback, "code")!, verifier);
    }

    private static Dictionary<string, string> CodeGrant(string clientId, string redirectUri, string code, string verifier) => new()
    {
        ["grant_type"] = "authorization_code", ["client_id"] = clientId, ["redirect_uri"] = redirectUri, ["code"] = code, ["code_verifier"] = verifier,
    };

    private static async Task<HttpResponseMessage> TokenAsync(OidcTestHost host, Dictionary<string, string> form)
    {
        using var client = host.SecureClient();
        return await client.PostAsync("/connect/token", new FormUrlEncodedContent(form));
    }

    private static async Task<(string Access, string Refresh)> ExchangeAsync(OidcTestHost host, string clientId, string redirectUri, string code, string verifier)
    {
        var response = await TokenAsync(host, CodeGrant(clientId, redirectUri, code, verifier));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        return (body.GetProperty("access_token").GetString()!,
            body.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString()! : "");
    }

    private static Task<HttpResponseMessage> RefreshAsync(OidcTestHost host, string clientId, string refresh) =>
        TokenAsync(host, new() { ["grant_type"] = "refresh_token", ["client_id"] = clientId, ["refresh_token"] = refresh });

    private static async Task<IReadOnlyList<SessionInfo>> SessionsAsync(OidcTestHost host, string clientId)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IIdentityProvider>()
            .ListSessionsAsync(new SessionQuery { ClientId = new ClientId(clientId) }, CancellationToken.None);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code) =>
        Assert.Equal((status, code), (response.StatusCode, await CodeAsync(response)));

    private static Task AssertInvalidAsync(HttpResponseMessage response, HttpStatusCode status) =>
        AssertProblemAsync(response, status, "consent_request_invalid");

    private sealed record AuditRow(string Action, string Outcome, Guid? TargetId);

    private static async Task<List<AuditRow>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return [.. entries.Select(e => new AuditRow(e.Action, e.Outcome.ToString(), e.TargetId))];
    }
}
