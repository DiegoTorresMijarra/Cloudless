using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Host.CommandLine;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0151: the notice of a password reset done by somebody else, over HTTP with PostgreSQL and real OpenIddict.</summary>
public sealed class SecurityNoticeFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string NewPassword = "tren azul montaña 42";
    private const string Acknowledged = "identity.security_notice.acknowledged";

    private async Task<(OidcTestHost Host, string ConnectionString)> StartAsync()
    {
        var connectionString = await RecoveryCommandTests.NewDatabaseAsync(fixture);
        var host = await OidcTestHost.StartAsync(connectionString, harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        return (host, connectionString);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task<string> ResetTokenAsync(OidcTestHost host, UserId target, string adminBearer)
    {
        var response = await SendAsync(host, HttpMethod.Post, $"/api/admin/users/{target.Value}/password-reset", null, adminBearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var url = (await JsonAsync(response)).GetProperty("resetUrl").GetString()!;
        return url[(url.IndexOf('#') + 1)..];
    }

    private static async Task AcceptAsync(OidcTestHost host, string token) =>
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendAsync(host, HttpMethod.Post, "/api/invitations/accept", new { token, password = NewPassword }, null)).StatusCode);

    private static async Task<JsonElement[]> NoticesAsync(OidcTestHost host, string bearer)
    {
        var response = await SendAsync(host, HttpMethod.Get, "/api/me/security-notices", null, bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await JsonAsync(response)).EnumerateArray()];
    }

    private static async Task<JsonElement> ActivityAsync(OidcTestHost host, string bearer)
    {
        var response = await SendAsync(host, HttpMethod.Get, "/api/me/security-activity", null, bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static Task<HttpResponseMessage> AcknowledgeAsync(OidcTestHost host, Guid id, string? bearer) =>
        SendAsync(host, HttpMethod.Post, $"/api/me/security-notices/{id}/acknowledge", null, bearer);

    /// <summary>marta (admin) resets the password of pablo, who is assigned to her; pablo accepts and logs in.</summary>
    private static async Task<(UserId Marta, UserId Pablo, string Bearer)> ResetByMartaAsync(OidcTestHost host)
    {
        var marta = await SeedUserAsync(host, "marta", GlobalRole.Admin);
        var pablo = await SeedUserAsync(host, "pablo", GlobalRole.User);
        await AssignAsync(host, marta, pablo);
        await AcceptAsync(host, await ResetTokenAsync(host, pablo, await LoginAsync(host, "marta")));
        return (marta, pablo, await LoginAsync(host, "pablo", NewPassword));
    }

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host, string action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == action).ToListAsync();
        return [.. entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!))];
    }

    // Escenario: restablecimiento por un admin
    [Fact]
    public async Task The_user_sees_who_reset_their_password_and_when()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        var (marta, _, bearer) = await ResetByMartaAsync(host);

        var notice = Assert.Single(await NoticesAsync(host, bearer));

        Assert.Equal("password_reset_by_admin", notice.GetProperty("kind").GetString());
        var issuer = notice.GetProperty("issuedBy");
        Assert.Equal(marta.Value, issuer.GetProperty("id").GetGuid());
        Assert.Equal("marta", issuer.GetProperty("userName").GetString());
        Assert.Equal("Persona marta", issuer.GetProperty("displayName").GetString());
        var issuedAt = notice.GetProperty("issuedAt").GetDateTimeOffset();
        Assert.InRange(issuedAt, before, DateTimeOffset.UtcNow);
        Assert.InRange(notice.GetProperty("acceptedAt").GetDateTimeOffset(), issuedAt, DateTimeOffset.UtcNow);
        var activity = await ActivityAsync(host, bearer);
        Assert.InRange(activity.GetProperty("passwordChangedAt").GetDateTimeOffset(), before, DateTimeOffset.UtcNow);
        Assert.Equal(JsonValueKind.Null, Assert.Single(activity.GetProperty("resets").EnumerateArray()).GetProperty("acknowledgedAt").ValueKind);
    }

    // Escenario: leído
    [Fact]
    public async Task Acknowledging_concurrently_and_again_is_204_audited_once_and_stays_in_the_activity()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var (_, _, bearer) = await ResetByMartaAsync(host);
        var id = Assert.Single(await NoticesAsync(host, bearer)).GetProperty("id").GetGuid();

        var concurrent = await Task.WhenAll(AcknowledgeAsync(host, id, bearer), AcknowledgeAsync(host, id, bearer));
        var again = await AcknowledgeAsync(host, id, bearer);

        Assert.All([.. concurrent, again], r => Assert.Equal(HttpStatusCode.NoContent, r.StatusCode));
        Assert.Empty(await NoticesAsync(host, bearer));
        var audited = Assert.Single(await AuditAsync(host, Acknowledged));
        Assert.Equal("succeeded", audited.Outcome, ignoreCase: true);
        var reset = Assert.Single((await ActivityAsync(host, bearer)).GetProperty("resets").EnumerateArray());
        Assert.Equal(JsonValueKind.String, reset.GetProperty("acknowledgedAt").ValueKind);
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().PasswordResetNotices.AsNoTracking().SingleAsync();
        Assert.NotNull(stored.AcknowledgedSessionId);
    }

    // Escenario: restablecimiento por el comando de recuperación
    [Fact]
    public async Task A_reset_by_the_recovery_command_has_no_issuer()
    {
        var (host, connectionString) = await StartAsync();
        await using var _h = host;
        await RecoveryCommandTests.SeedSuperadminAsync(host, "diego");
        var output = new RecoveryCommandTests.CapturingOutput();
        Assert.Equal(0, await HostCommandLine.RunAsync(["identity", "recover", "--user", "diego"], output,
            b => RecoveryCommandTests.Configure(b, connectionString)));
        var link = Assert.Single(output.Results, r => r.Contains("/invitation#")).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Single(w => w.Contains("/invitation#"));
        await AcceptAsync(host, link[(link.IndexOf('#') + 1)..]);

        var notice = Assert.Single(await NoticesAsync(host, await LoginAsync(host, "diego", NewPassword)));

        Assert.Equal(JsonValueKind.Null, notice.GetProperty("issuedBy").ValueKind);
    }

    // Escenario: el admin se desactiva
    [Fact]
    public async Task The_issuer_is_still_shown_after_being_deactivated()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var (marta, _, bearer) = await ResetByMartaAsync(host);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var admin = (await users.GetAsync(marta, CancellationToken.None))!;
            admin.Deactivate(marta, DateTimeOffset.UtcNow);
            await users.UpdateAsync(admin, CancellationToken.None);
        }

        Assert.Equal("marta", Assert.Single(await NoticesAsync(host, bearer)).GetProperty("issuedBy").GetProperty("userName").GetString());
    }

    // Escenario: aviso de otro usuario
    [Fact]
    public async Task The_notice_of_another_user_is_404_notice_not_found()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var (_, _, bearer) = await ResetByMartaAsync(host);
        var id = Assert.Single(await NoticesAsync(host, bearer)).GetProperty("id").GetGuid();
        await SeedUserAsync(host, "lucia", GlobalRole.User);

        var response = await AcknowledgeAsync(host, id, await LoginAsync(host, "lucia"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("notice_not_found", await CodeAsync(response));
        Assert.Single(await NoticesAsync(host, bearer));
        Assert.Empty(await AuditAsync(host, Acknowledged));
    }

    // Escenario: credencial no interactiva
    [Theory]
    [InlineData("token", "interactive_session_required")]
    [InlineData("oauth_client", "interactive_session_required")]
    [InlineData("device", "session_kind_not_allowed")]
    public async Task A_non_interactive_credential_is_refused_on_the_three_routes(string kind, string code)
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var pablo = await SeedUserAsync(host, "pablo", GlobalRole.User);
        string bearer;
        if (kind == "token")
        {
            await using var scope = host.Factory.Services.CreateAsyncScope();
            var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
            var now = DateTimeOffset.UtcNow;
            await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
                Token.Issue(TokenId.New(), pablo, TokenKind.ApiKey, "fixture", generated.Prefix, generated.Hash,
                    TokenScope.Create([Guid.NewGuid()], ["read"]), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
            bearer = generated.Secret;
        }
        else
        {
            bearer = await host.MintAsync(kind, userId: pablo.Value, deviceId: kind == "device" ? Guid.NewGuid() : null);
        }

        foreach (var response in new[]
                 {
                     await SendAsync(host, HttpMethod.Get, "/api/me/security-notices", null, bearer),
                     await AcknowledgeAsync(host, Guid.CreateVersion7(), bearer),
                     await SendAsync(host, HttpMethod.Get, "/api/me/security-activity", null, bearer),
                 })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(code, await CodeAsync(response));
        }

        // Denials are aggregated (authorization.md 8.3): one entry per principal and address, counting its repetitions.
        var denied = await AuditAsync(host, "identity.access.denied");
        Assert.All(denied, d => Assert.Equal("denied", d.Outcome, ignoreCase: true));
        await using var check = host.Factory.Services.CreateAsyncScope();
        Assert.Equal(3, await check.ServiceProvider.GetRequiredService<AuditDbContext>().Entries
            .Where(e => e.Action == "identity.access.denied").SumAsync(e => e.RepeatCount));
    }
}
