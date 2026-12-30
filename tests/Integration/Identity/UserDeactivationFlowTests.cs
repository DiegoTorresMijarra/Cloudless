using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0033: deactivate and reactivate users over HTTP with PostgreSQL and the real OpenIddict (ADR-0017, integration layer). Every kind
/// of credential (Pwa Session, Device Session, opaque Token, password) is obtained for real and checked after the deactivation.
/// </summary>
public sealed class UserDeactivationFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    /// <summary>The real provider, except that revoking Sessions in bulk fails (scenario «fallo del proveedor al revocar Sesiones»).</summary>
    private sealed class FailingBulkRevocation(IIdentityProvider inner) : IIdentityProvider
    {
        public Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct) => inner.ListSessionsAsync(query, ct);
        public Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct) => inner.RevokeSessionAsync(id, ct);
        public Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct) => throw new InvalidOperationException("authorization server unavailable");
        public Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration registration, CancellationToken ct) => inner.RegisterClientAsync(registration, ct);
        public Task UpdateClientAsync(ClientId clientId, OAuthClientUpdate update, CancellationToken ct) => inner.UpdateClientAsync(clientId, update, ct);
        public Task DisableClientAsync(ClientId clientId, CancellationToken ct) => inner.DisableClientAsync(clientId, ct);
        public Task<ClientSecretRotation> RotateClientSecretAsync(ClientId clientId, string secret, CancellationToken ct) => inner.RotateClientSecretAsync(clientId, secret, ct);
        public Task MarkDisableAuditedAsync(ClientId clientId, CancellationToken ct) => inner.MarkDisableAuditedAsync(clientId, ct);
        public Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct) => inner.ListClientsAsync(ct);
    }

    private sealed record Credentials(string PwaAccess, string PwaRefresh, Guid DeviceId, string DeviceAccess, string DeviceRefresh, Guid TokenId, string Token);

    /// <summary>Issue 0088: the Node of the Space of lucia over which her Token is issued (a Token needs an existing Node with token.issue).</summary>
    private static readonly Guid LuciaNode = Guid.NewGuid();

    private async Task<OidcTestHost> StartAsync(bool failingRevocation = false)
    {
        var database = $"deactivation_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" },
            configureServices: failingRevocation ? DecorateProvider : null);
    }

    private static void DecorateProvider(IServiceCollection services)
    {
        var original = services.Last(d => d.ServiceType == typeof(IIdentityProvider));
        services.Remove(original);
        services.AddScoped<IIdentityProvider>(sp => new FailingBulkRevocation(
            (IIdentityProvider)ActivatorUtilities.CreateInstance(sp, original.ImplementationType!)));
    }

    /// <summary>A Pwa Session, a linked Device and an issued Token for <paramref name="userName"/>, all checked to work.</summary>
    private static async Task<Credentials> CredentialsAsync(OidcTestHost host, string userName)
    {
        var pwa = await LoginSessionAsync(host, userName);

        var codeResponse = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, pwa.AccessToken);
        Assert.Equal(HttpStatusCode.Created, codeResponse.StatusCode);
        var code = (await JsonAsync(codeResponse)).GetProperty("code").GetString()!;
        var linked = await host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = LinkGrant, ["client_id"] = "devicecloud-agent", ["scope"] = "offline_access dc.api",
            ["link_code"] = code, ["device_name"] = "Portátil", ["platform"] = "linux",
        }));
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        var device = await JsonAsync(linked);

        var issued = await SendAsync(host, HttpMethod.Post, "/api/tokens", new
        {
            name = "asistente", kind = "api_key", scopeNodeIds = new[] { LuciaNode }, scopeActions = new[] { "read" },
            expiresAt = DateTimeOffset.UtcNow.AddDays(30),
        }, pwa.AccessToken);
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        var token = await JsonAsync(issued);

        var credentials = new Credentials(pwa.AccessToken, pwa.RefreshToken, device.GetProperty("device_id").GetGuid(),
            device.GetProperty("access_token").GetString()!, device.GetProperty("refresh_token").GetString()!,
            token.GetProperty("id").GetGuid(), token.GetProperty("token").GetString()!);
        foreach (var bearer in new[] { credentials.PwaAccess, credentials.DeviceAccess, credentials.Token })
            Assert.Equal(HttpStatusCode.OK, (await MeAsync(host, bearer)).StatusCode);
        return credentials;
    }

    private static Task<HttpResponseMessage> MeAsync(OidcTestHost host, string bearer) => SendAsync(host, HttpMethod.Get, "/api/me", null, bearer);

    private static Task<HttpResponseMessage> RefreshAsync(OidcTestHost host, string client, string refreshToken) =>
        host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = client, ["refresh_token"] = refreshToken,
        }));

    private static async Task<string?> ErrorAsync(HttpResponseMessage response)
    {
        var body = await JsonAsync(response);
        return body.TryGetProperty("error", out var e) ? e.GetString() : body.TryGetProperty("code", out var c) ? c.GetString() : null;
    }

    private static Task<HttpResponseMessage> DeactivateAsync(OidcTestHost host, string bearer, UserId target) =>
        SendAsync(host, HttpMethod.Post, $"/api/admin/users/{target.Value}/deactivate", null, bearer);

    private static Task<HttpResponseMessage> ReactivateAsync(OidcTestHost host, string bearer, UserId target) =>
        SendAsync(host, HttpMethod.Post, $"/api/admin/users/{target.Value}/reactivate", null, bearer);

    private static async Task<List<(string Action, string Outcome, Guid? TargetId, string DetailsJson)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e =>
        {
            using var json = JsonDocument.Parse(e.DetailsJson);
            var root = json.RootElement;
            Guid? target = root.TryGetProperty("targetId", out var t) ? t.GetGuid() : null;
            return (e.Action, root.GetProperty("outcome").GetString()!, target, e.DetailsJson);
        }).ToList();
    }

    private static async Task<User> UserAsync(OidcTestHost host, UserId id)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IUserRepository>().GetAsync(id, CancellationToken.None))!;
    }

    /// <summary>Every credential of the user is refused: API with each bearer (401), each refresh (invalid_grant) and the password login.</summary>
    private static async Task AssertEverythingRefusedAsync(OidcTestHost host, string userName, Credentials c)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await MeAsync(host, c.PwaAccess)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await MeAsync(host, c.DeviceAccess)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await MeAsync(host, c.Token)).StatusCode);
        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, "devicecloud-pwa", c.PwaRefresh)));
        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, "devicecloud-agent", c.DeviceRefresh)));
        using var browser = host.Browser();
        var login = await LoginAttemptAsync(browser, userName, Password);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.Equal("invalid_credentials", await ErrorAsync(login));
    }

    // Escenario: desactivar un usuario
    [Fact]
    public async Task Deactivating_lucia_refuses_every_credential_revokes_her_sessions_device_and_token_and_is_audited()
    {
        await using var host = await StartAsync();
        var root = await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User, LuciaNode);
        var credentials = await CredentialsAsync(host, "lucia");

        var response = await DeactivateAsync(host, await LoginAsync(host, "root"), lucia);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await AssertEverythingRefusedAsync(host, "lucia", credentials);

        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var device = (await scope.ServiceProvider.GetRequiredService<IDeviceRepository>().GetAsync(new DeviceId(credentials.DeviceId), CancellationToken.None))!;
            Assert.Equal(DeviceStatus.Revoked, device.Status);
            Assert.Equal(root, device.RevokedByUserId);
            var token = (await scope.ServiceProvider.GetRequiredService<ITokenStore>().FindByIdAsync(new TokenId(credentials.TokenId), CancellationToken.None))!;
            Assert.NotNull(token.RevokedAt);
            Assert.Equal(root, token.RevokedByUserId);
            // The Sessions were revoked explicitly, not only refused by the status check.
            var sessions = await scope.ServiceProvider.GetRequiredService<IIdentityProvider>().ListSessionsAsync(new SessionQuery { UserId = lucia }, CancellationToken.None);
            Assert.Contains(sessions, s => s.Kind == SessionKind.Pwa);
            Assert.Contains(sessions, s => s.Kind == SessionKind.Device);
            Assert.All(sessions, s => Assert.Equal(SessionStatus.Revoked, s.Status));
        }

        var audited = Assert.Single(await AuditAsync(host), e => e.Action == "identity.user.deactivated");
        Assert.Equal(lucia.Value, audited.TargetId);
        Assert.Equal("Succeeded", audited.Outcome);
        Assert.DoesNotContain(await AuditAsync(host), e => e.Action == "identity.session.revocation_failed");
    }

    // Escenario: los datos se conservan
    [Fact]
    public async Task A_deactivated_user_still_exists_as_deactivated_and_no_associated_row_was_deleted()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User, LuciaNode);
        var credentials = await CredentialsAsync(host, "lucia");
        var bearer = await LoginAsync(host, "root");
        Assert.Equal(HttpStatusCode.NoContent, (await DeactivateAsync(host, bearer, lucia)).StatusCode);

        var detail = await SendAsync(host, HttpMethod.Get, $"/api/admin/users/{lucia.Value}", null, bearer);

        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var body = await JsonAsync(detail);
        Assert.Equal("deactivated", body.GetProperty("status").GetString());
        Assert.Equal(0, body.GetProperty("activeDevices").GetInt32());
        Assert.Equal(0, body.GetProperty("activeTokens").GetInt32());
        var devices = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/devices?userId={lucia.Value}&includeRevoked=true", null, bearer));
        Assert.Equal([credentials.DeviceId], devices.EnumerateArray().Select(d => d.GetProperty("id").GetGuid()));
        var tokens = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/tokens?ownerId={lucia.Value}&includeRevoked=true", null, bearer));
        Assert.Equal([credentials.TokenId], tokens.EnumerateArray().Select(t => t.GetProperty("id").GetGuid()));
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        Assert.NotNull(await users.GetPasswordCredentialAsync(lucia, CancellationToken.None));
        var user = (await users.GetAsync(lucia, CancellationToken.None))!;
        Assert.Equal(UserStatus.Deactivated, user.Status);
        Assert.NotNull(user.DeactivatedAt);
    }

    [Fact]
    public async Task Deactivating_invalidates_her_pending_device_link_code_and_a_pending_user_s_invitation()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User, LuciaNode);
        var luciaBearer = await LoginAsync(host, "lucia");
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, luciaBearer)).StatusCode);
        var bearer = await LoginAsync(host, "root");
        var createdResponse = await SendAsync(host, HttpMethod.Post, "/api/admin/users", new { userName = "nuevo", displayName = "Nuevo", role = "user" }, bearer);
        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        var created = await JsonAsync(createdResponse);
        var nuevo = new UserId(created.GetProperty("user").GetProperty("id").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await DeactivateAsync(host, bearer, lucia)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await DeactivateAsync(host, bearer, nuevo)).StatusCode);

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DeviceCloud.Identity.Infrastructure.Persistence.IdentityDbContext>();
        var codes = await db.DeviceLinkCodes.AsNoTracking().Where(c => c.UserId == lucia).ToListAsync();
        Assert.Single(codes);
        Assert.All(codes, c => Assert.NotNull(c.InvalidatedAt));
        var invitations = await db.Invitations.AsNoTracking().Where(i => i.UserId == nuevo).ToListAsync();
        Assert.Single(invitations);
        Assert.All(invitations, i => Assert.NotNull(i.InvalidatedAt));
        Assert.Equal(UserStatus.Deactivated, (await UserAsync(host, nuevo)).Status);
    }

    // Escenario: fallo del proveedor al revocar Sesiones
    [Fact]
    public async Task If_the_provider_fails_to_revoke_the_deactivation_is_confirmed_the_error_audited_and_old_tokens_are_refused()
    {
        await using var host = await StartAsync(failingRevocation: true);
        await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User, LuciaNode);
        var credentials = await CredentialsAsync(host, "lucia");

        var response = await DeactivateAsync(host, await LoginAsync(host, "root"), lucia);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(UserStatus.Deactivated, (await UserAsync(host, lucia)).Status);
        var audit = await AuditAsync(host);
        var failed = Assert.Single(audit, e => e.Action == "identity.session.revocation_failed");
        Assert.Equal(lucia.Value, failed.TargetId);
        Assert.Contains("user_deactivated", failed.DetailsJson);
        Assert.Single(audit, e => e.Action == "identity.user.deactivated");
        await AssertEverythingRefusedAsync(host, "lucia", credentials);
    }

    // Escenario: desactivarse a uno mismo
    [Fact]
    public async Task An_admin_deactivating_themselves_is_409_cannot_deactivate_self_and_a_lone_superadmin_too()
    {
        await using var host = await StartAsync();
        var root = await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var ana = await SeedUserAsync(host, "ana", GlobalRole.Admin);

        var own = await DeactivateAsync(host, await LoginAsync(host, "ana"), ana);
        var lone = await DeactivateAsync(host, await LoginAsync(host, "root"), root);

        Assert.Equal(HttpStatusCode.Conflict, own.StatusCode);
        Assert.Equal("cannot_deactivate_self", await ErrorAsync(own));
        Assert.Equal(HttpStatusCode.Conflict, lone.StatusCode);
        Assert.Equal("cannot_deactivate_self", await ErrorAsync(lone));
        Assert.Equal(UserStatus.Active, (await UserAsync(host, ana)).Status);
        Assert.Equal(UserStatus.Active, (await UserAsync(host, root)).Status);
    }

    // Escenario: un admin desactiva a un admin
    [Fact]
    public async Task An_admin_deactivating_another_admin_is_403_user_not_manageable_and_identity_access_denied_is_audited()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var berta = await SeedUserAsync(host, "berta", GlobalRole.Admin);

        var response = await DeactivateAsync(host, await LoginAsync(host, "ana"), berta);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("user_not_manageable", await ErrorAsync(response));
        var denied = Assert.Single(await AuditAsync(host), e => e.Action == "identity.access.denied");
        Assert.Equal(berta.Value, denied.TargetId);
        Assert.Contains("user_not_manageable", denied.DetailsJson);
        Assert.Equal(UserStatus.Active, (await UserAsync(host, berta)).Status);
    }

    // Escenario: un user intenta desactivar
    [Fact]
    public async Task A_user_calling_deactivate_or_reactivate_gets_403()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User, LuciaNode);
        var bearer = await LoginAsync(host, "diego");

        Assert.Equal(HttpStatusCode.Forbidden, (await DeactivateAsync(host, bearer, lucia)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ReactivateAsync(host, bearer, lucia)).StatusCode);
        Assert.Equal(UserStatus.Active, (await UserAsync(host, lucia)).Status);
    }

    // Escenario: reactivar
    [Fact]
    public async Task Reactivated_lucia_logs_in_with_her_password_but_her_device_and_token_stay_revoked()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var anaId = await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User, LuciaNode);
        await IdentityHttp.AssignAsync(host, anaId, lucia); // issue 0080: an admin manages only the users assigned to it
        var credentials = await CredentialsAsync(host, "lucia");
        Assert.Equal(HttpStatusCode.NoContent, (await DeactivateAsync(host, await LoginAsync(host, "root"), lucia)).StatusCode);
        var ana = await LoginAsync(host, "ana");

        var response = await ReactivateAsync(host, ana, lucia);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(UserStatus.Active, (await UserAsync(host, lucia)).Status);
        Assert.Equal(HttpStatusCode.OK, (await MeAsync(host, await LoginAsync(host, "lucia"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await MeAsync(host, credentials.DeviceAccess)).StatusCode);
        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, "devicecloud-agent", credentials.DeviceRefresh)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await MeAsync(host, credentials.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await MeAsync(host, credentials.PwaAccess)).StatusCode);
        Assert.Single(await AuditAsync(host), e => e.Action == "identity.user.reactivated" && e.TargetId == lucia.Value);

        var again = await ReactivateAsync(host, ana, lucia);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("user_not_deactivated", await ErrorAsync(again));
    }
}
