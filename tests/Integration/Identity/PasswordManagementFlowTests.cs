using System.Net;
using System.Net.Http.Json;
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
/// Issue 0027: change of the own password, reset by link, unlocking and the effect on real Sessions over HTTP with PostgreSQL and real
/// OpenIddict (ADR-0017, integration layer). The actors log in for real: the harness tokens carry no Session stamp.
/// </summary>
public sealed class PasswordManagementFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string NewPassword = "tren azul montaña 42";

    private sealed class RevocationSwitch
    {
        public volatile bool Fail;
    }

    /// <summary>Delegates to the real provider; <see cref="RevocationSwitch.Fail"/> makes <c>RevokeSessionsAsync</c> throw.</summary>
    private sealed class SwitchableProvider(IIdentityProvider inner, RevocationSwitch toggle) : IIdentityProvider
    {
        public Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct) => inner.ListSessionsAsync(query, ct);
        public Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct) => inner.RevokeSessionAsync(id, ct);

        public Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct) =>
            toggle.Fail ? throw new InvalidOperationException("authorization server down") : inner.RevokeSessionsAsync(query, ct);

        public Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration registration, CancellationToken ct) => inner.RegisterClientAsync(registration, ct);
        public Task UpdateClientAsync(ClientId clientId, OAuthClientUpdate update, CancellationToken ct) => inner.UpdateClientAsync(clientId, update, ct);
        public Task DisableClientAsync(ClientId clientId, CancellationToken ct) => inner.DisableClientAsync(clientId, ct);
        public Task<ClientSecretRotation> RotateClientSecretAsync(ClientId clientId, string secret, CancellationToken ct) => inner.RotateClientSecretAsync(clientId, secret, ct);
        public Task MarkDisableAuditedAsync(ClientId clientId, CancellationToken ct) => inner.MarkDisableAuditedAsync(clientId, ct);
        public Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct) => inner.ListClientsAsync(ct);
    }

    private async Task<OidcTestHost> StartAsync(RevocationSwitch? toggle = null)
    {
        var database = $"passwords_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" },
            configureServices: toggle is null ? null : services =>
            {
                var original = services.Single(d => d.ServiceType == typeof(IIdentityProvider));
                services.Remove(original);
                services.AddScoped<IIdentityProvider>(sp =>
                    new SwitchableProvider((IIdentityProvider)ActivatorUtilities.CreateInstance(sp, original.ImplementationType!), toggle));
            });
    }

    private static Task<HttpResponseMessage> GetAsync(OidcTestHost host, string path, string? bearer) => SendAsync(host, HttpMethod.Get, path, null, bearer);
    private static Task<HttpResponseMessage> ChangePasswordAsync(OidcTestHost host, string current, string next, string? bearer) =>
        SendAsync(host, HttpMethod.Post, "/api/me/password", new { currentPassword = current, newPassword = next }, bearer);
    private static Task<HttpResponseMessage> ResetAsync(OidcTestHost host, Guid id, string? bearer) =>
        SendAsync(host, HttpMethod.Post, $"/api/admin/users/{id}/password-reset", null, bearer);
    private static Task<HttpResponseMessage> UnlockAsync(OidcTestHost host, Guid id, string? bearer) =>
        SendAsync(host, HttpMethod.Post, $"/api/admin/users/{id}/unlock", null, bearer);

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task<HttpResponseMessage> AcceptAsync(OidcTestHost host, string token, string password) =>
        await SendAsync(host, HttpMethod.Post, "/api/invitations/accept", new { token, password }, null);

    private static async Task<string> ResetTokenAsync(OidcTestHost host, Guid id, string adminBearer)
    {
        var response = await ResetAsync(host, id, adminBearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var url = (await JsonAsync(response)).GetProperty("resetUrl").GetString()!;
        Assert.StartsWith("https://nube.example.org/invitation#", url);
        return url[(url.IndexOf('#') + 1)..];
    }

    private sealed record AuditRow(string Action, string Outcome, string? TargetId, string DetailsJson);

    private static async Task<List<AuditRow>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e =>
        {
            var json = JsonDocument.Parse(e.DetailsJson).RootElement;
            return new AuditRow(e.Action, json.GetProperty("outcome").GetString()!, json.TryGetProperty("targetId", out var t) ? t.GetString() : null, e.DetailsJson);
        }).ToList();
    }

    private static async Task<User> LoadAsync(OidcTestHost host, UserId id)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IUserRepository>().GetAsync(id, CancellationToken.None))!;
    }

    private static async Task<HttpStatusCode> LoginStatusAsync(OidcTestHost host, string userName, string password)
    {
        using var browser = host.Browser();
        return (await LoginAttemptAsync(browser, userName, password)).StatusCode;
    }

    // Escenario: cambio de la propia contraseña
    [Fact]
    public async Task Changing_the_own_password_revokes_the_other_session_keeps_the_current_one_and_is_audited()
    {
        await using var host = await StartAsync();
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        var current = await LoginSessionAsync(host, "lucia");
        var other = await LoginSessionAsync(host, "lucia");
        var stamp = (await LoadAsync(host, lucia)).SecurityStamp;

        var response = await ChangePasswordAsync(host, Password, NewPassword, current.AccessToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(host, "/api/me", current.AccessToken)).StatusCode); // the current Session stays operational
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(host, "/api/me", other.AccessToken)).StatusCode);
        Assert.Equal(stamp, (await LoadAsync(host, lucia)).SecurityStamp);
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(host, "lucia", Password));
        Assert.Equal(HttpStatusCode.NoContent, await LoginStatusAsync(host, "lucia", NewPassword));
        var audit = Assert.Single(await AuditAsync(host), a => a.Action == "identity.password.changed");
        Assert.Equal(lucia.Value.ToString(), audit.TargetId);
        Assert.DoesNotContain(NewPassword, audit.DetailsJson);
        Assert.DoesNotContain(Password, audit.DetailsJson);
    }

    // Escenario: falla la revocación de las demás Sesiones
    [Fact]
    public async Task A_failing_revocation_answers_500_session_revocation_failed_and_the_new_password_is_valid()
    {
        var toggle = new RevocationSwitch();
        await using var host = await StartAsync(toggle);
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var current = await LoginAsync(host, "lucia");
        toggle.Fail = true;

        var response = await ChangePasswordAsync(host, Password, NewPassword, current);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("session_revocation_failed", await CodeAsync(response));
        toggle.Fail = false;
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(host, "/api/me", current)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, await LoginStatusAsync(host, "lucia", NewPassword));
        var audit = await AuditAsync(host);
        Assert.Contains(audit, a => a.Action == "identity.session.revocation_failed");
        Assert.Contains(audit, a => a.Action == "identity.password.changed");
    }

    // Escenario: contraseña actual incorrecta
    [Fact]
    public async Task A_wrong_current_password_is_400_and_five_of_them_lock_the_account()
    {
        await using var host = await StartAsync();
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        var bearer = await LoginAsync(host, "lucia");

        var first = await ChangePasswordAsync(host, "no es esa contraseña", NewPassword, bearer);

        Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
        Assert.Equal("invalid_current_password", await CodeAsync(first));
        Assert.Equal(1, (await LoadAsync(host, lucia)).FailedLoginCount);
        for (var i = 1; i < 5; i++)
            await ChangePasswordAsync(host, "no es esa contraseña", NewPassword, bearer);
        Assert.True((await LoadAsync(host, lucia)).IsLockedOut(DateTimeOffset.UtcNow));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(host, "lucia", Password));
        Assert.Contains(await AuditAsync(host), a => a.Action == "identity.user.locked");
    }

    // Revisión final de E1, hallazgo 1 (identity.md 2.3): los fallos de /api/me/password también se cuentan de forma atómica
    [Fact]
    public async Task Five_concurrent_wrong_current_passwords_lock_the_account_once_and_none_is_lost()
    {
        await using var host = await StartAsync();
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        var bearer = await LoginAsync(host, "lucia");

        var attempts = await Task.WhenAll(Enumerable.Range(0, User.LockoutThreshold)
            .Select(_ => ChangePasswordAsync(host, "no es esa contraseña", NewPassword, bearer)));

        foreach (var attempt in attempts)
            Assert.Equal((HttpStatusCode.BadRequest, "invalid_current_password"), (attempt.StatusCode, await CodeAsync(attempt)));
        var user = await LoadAsync(host, lucia);
        Assert.True(user.IsLockedOut(DateTimeOffset.UtcNow), $"not locked: FailedLoginCount = {user.FailedLoginCount}");
        Assert.Equal(0, user.FailedLoginCount);
        Assert.Single(await AuditAsync(host), a => a.Action == "identity.user.locked");
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(host, "lucia", Password));
    }

    [Fact]
    public async Task A_new_password_that_breaks_the_policy_is_400_with_its_reasons()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var bearer = await LoginAsync(host, "lucia");

        var response = await ChangePasswordAsync(host, Password, "corta", bearer);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("password_policy_violation", body.GetProperty("code").GetString());
        Assert.Contains("too_short", body.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(HttpStatusCode.NoContent, await LoginStatusAsync(host, "lucia", Password));
    }

    [Fact]
    public async Task Changing_the_password_needs_an_interactive_session()
    {
        await using var host = await StartAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await ChangePasswordAsync(host, Password, NewPassword, null)).StatusCode);
    }

    // Escenario: restablecimiento por un admin
    [Fact]
    public async Task An_admin_resets_lucia_who_accepts_the_link_and_her_old_password_and_sessions_stop_working()
    {
        await using var host = await StartAsync();
        var anaId = await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        await IdentityHttp.AssignAsync(host, anaId, lucia);
        var adminBearer = await LoginAsync(host, "ana");
        var luciaSession = await LoginSessionAsync(host, "lucia");
        for (var i = 0; i < 5; i++) await LoginStatusAsync(host, "lucia", "no es esa contraseña"); // locked
        Assert.True((await LoadAsync(host, lucia)).IsLockedOut(DateTimeOffset.UtcNow));
        var token = await ResetTokenAsync(host, lucia.Value, adminBearer);

        var accept = await AcceptAsync(host, token, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, accept.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(host, "lucia", Password));
        Assert.Equal(HttpStatusCode.NoContent, await LoginStatusAsync(host, "lucia", NewPassword)); // unlocked at once
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(host, "/api/me", luciaSession.AccessToken)).StatusCode);
        using var browser = host.Browser();
        var refresh = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "devicecloud-pwa", ["refresh_token"] = luciaSession.RefreshToken,
        }));
        Assert.Equal("invalid_grant", (await JsonAsync(refresh)).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await AcceptAsync(host, token, "otra contraseña larga 77")).StatusCode); // the link works once
        var audit = await AuditAsync(host);
        Assert.Contains(audit, a => a.Action == "identity.password.reset_issued" && a.TargetId == lucia.Value.ToString());
        Assert.Contains(audit, a => a.Action == "identity.password.changed");
        Assert.DoesNotContain(audit, a => a.DetailsJson.Contains(token) || a.DetailsJson.Contains(NewPassword));
    }

    [Fact]
    public async Task The_inspected_reset_link_announces_its_purpose()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        var token = await ResetTokenAsync(host, lucia.Value, await LoginAsync(host, "root"));

        var inspect = await SendAsync(host, HttpMethod.Post, "/api/invitations/inspect", new { token }, null);

        Assert.Equal(HttpStatusCode.OK, inspect.StatusCode);
        Assert.Equal("password_reset", (await JsonAsync(inspect)).GetProperty("purpose").GetString());
    }

    // Escenario: un admin intenta restablecer a otro admin
    [Fact]
    public async Task An_admin_resetting_another_admin_is_403_user_not_manageable_and_audited()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var berta = await SeedUserAsync(host, "berta", GlobalRole.Admin);

        var response = await ResetAsync(host, berta.Value, await LoginAsync(host, "ana"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("user_not_manageable", await CodeAsync(response));
        var denied = Assert.Single(await AuditAsync(host), a => a.Action == "identity.access.denied");
        Assert.Equal("Denied", denied.Outcome);
        Assert.Equal(berta.Value.ToString(), denied.TargetId);
    }

    [Fact]
    public async Task A_reset_of_an_unknown_user_is_404()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var bearer = await LoginAsync(host, "root");

        var unknown = await ResetAsync(host, Guid.NewGuid(), bearer);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("user_not_found", await CodeAsync(unknown));
    }

    [Fact]
    public async Task A_reset_of_a_user_pending_activation_is_409_user_not_active()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var bearer = await LoginAsync(host, "root");
        var created = await SendAsync(host, HttpMethod.Post, "/api/admin/users", new { userName = "nuevo", displayName = "Nuevo", role = "user" }, bearer);
        var id = (await JsonAsync(created)).GetProperty("user").GetProperty("id").GetGuid();

        var response = await ResetAsync(host, id, bearer);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("user_not_active", await CodeAsync(response));
    }

    [Fact]
    public async Task A_plain_user_requesting_a_reset_is_403()
    {
        await using var host = await StartAsync();
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);

        var response = await ResetAsync(host, lucia.Value, await LoginAsync(host, "lucia"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("insufficient_role", await CodeAsync(response));
    }

    // Escenario: desbloqueo
    [Fact]
    public async Task An_admin_unlocks_lucia_who_can_log_in_at_once_with_the_counter_back_to_zero()
    {
        await using var host = await StartAsync();
        var anaId = await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        await IdentityHttp.AssignAsync(host, anaId, lucia);
        var adminBearer = await LoginAsync(host, "ana");
        for (var i = 0; i < 5; i++) await LoginStatusAsync(host, "lucia", "no es esa contraseña");
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(host, "lucia", Password)); // locked: even the right password fails

        var response = await UnlockAsync(host, lucia.Value, adminBearer);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, await LoginStatusAsync(host, "lucia", Password));
        var user = await LoadAsync(host, lucia);
        Assert.Equal(0, user.FailedLoginCount);
        Assert.Null(user.LockoutEndsAt);
        var audit = Assert.Single(await AuditAsync(host), a => a.Action == "identity.user.unlocked");
        Assert.Equal(lucia.Value.ToString(), audit.TargetId);
    }

    [Fact]
    public async Task An_admin_unlocking_another_admin_is_403_and_an_unknown_user_404()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var berta = await SeedUserAsync(host, "berta", GlobalRole.Admin);
        var bearer = await LoginAsync(host, "ana");

        var other = await UnlockAsync(host, berta.Value, bearer);
        var unknown = await UnlockAsync(host, Guid.NewGuid(), bearer);

        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        Assert.Equal("user_not_manageable", await CodeAsync(other));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    // Escenario: un user intenta desbloquear
    [Fact]
    public async Task A_plain_user_unlocking_is_403()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        var ana = await LoadByNameAsync(host, "ana");

        var response = await UnlockAsync(host, ana.Value, await LoginAsync(host, "lucia"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("insufficient_role", await CodeAsync(response));
        Assert.Equal(0, (await LoadAsync(host, lucia)).FailedLoginCount);
    }

    private static async Task<UserId> LoadByNameAsync(OidcTestHost host, string userName)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var user = await scope.ServiceProvider.GetRequiredService<IUserRepository>().FindByUserNameAsync(UserName.Create(userName).Normalized, CancellationToken.None);
        return user!.Id;
    }
}
