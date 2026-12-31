using DeviceCloud.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text.Json;
using DeviceCloud.Identity.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Rotating the secret of a confidential client (issue 0310).</summary>
public sealed partial class OAuthClientFlowTests
{
    private const string SecretRotated = "identity.oauth_client.secret_rotated";

    private static Task<HttpResponseMessage> RotateAsync(OidcTestHost host, string clientId, string? bearer) =>
        SendAsync(host, HttpMethod.Post, $"/api/admin/oauth-clients/{clientId}/secret", null, bearer);

    private static async Task<JsonElement> ListedClientAsync(OidcTestHost host, string clientId, string admin) =>
        (await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/admin/oauth-clients", null, admin)))
            .EnumerateArray().Single(c => c.GetProperty("clientId").GetString() == clientId);

    private static async Task<(string Access, string Refresh)> ConnectAsync(OidcTestHost host, Confidential c) =>
        await TokensAsync(await AuthenticatedAsync(host, "/connect/token", await AuthorizedCodeAsync(host, c), c.ClientId, c.Secret, basic: true));

    // Scenario: rotate the secret
    [Fact]
    public async Task Rotating_voids_the_old_secret_and_the_tokens_issued_with_it_and_keeps_the_grant()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = await StartAsync(logs: logs, configure: s => s.AddMcpServer().WithTools<WhoTools>());
        var c = await RegisterConfidentialAsync(host);
        var tokens = await ConnectAsync(host, c);
        Assert.Equal(HttpStatusCode.OK, (await McpAsync(host, tokens.Access)).StatusCode);
        var issuedAt = (await ListedClientAsync(host, c.ClientId, c.Admin)).GetProperty("secretRotatedAt").GetDateTimeOffset();

        var response = await RotateAsync(host, c.ClientId, c.Admin);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? "");
        var body = await JsonAsync(response);
        var secret = body.GetProperty("clientSecret").GetString()!;
        Assert.StartsWith("dc_cs_", secret);
        Assert.NotEqual(c.Secret, secret);
        var rotatedAt = body.GetProperty("rotatedAt").GetDateTimeOffset();
        var listed = (await ListedClientAsync(host, c.ClientId, c.Admin)).GetProperty("secretRotatedAt").GetDateTimeOffset();
        Assert.True(listed > issuedAt);
        Assert.InRange(listed - rotatedAt, TimeSpan.FromMilliseconds(-1), TimeSpan.FromMilliseconds(1));

        Assert.All(await SessionsAsync(host, c.ClientId), s => Assert.Equal(SessionStatus.Revoked, s.Status));
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpAsync(host, tokens.Access)).StatusCode);
        var refresh = RefreshGrant(c.ClientId, tokens.Refresh);
        await AssertOAuthErrorAsync(await AuthenticatedAsync(host, "/connect/token", refresh, c.ClientId, c.Secret, basic: true),
            HttpStatusCode.Unauthorized, "invalid_client");
        await AssertOAuthErrorAsync(await AuthenticatedAsync(host, "/connect/token", refresh, c.ClientId, secret, basic: true),
            HttpStatusCode.BadRequest, "invalid_grant");

        // The grant stays: authorizing again goes straight back with a code, without the consent screen.
        using var browser = await SignedInAsync(host, "diego");
        var (verifier, challenge) = Pkce();
        var authorize = await browser.GetAsync(AuthorizeUrl(c.ClientId, Https, McpScope, challenge) + "&resource=" + Uri.EscapeDataString(McpResource));
        var code = Query(authorize.Headers.Location!, "code");
        Assert.NotNull(code);
        var again = await TokensAsync(await AuthenticatedAsync(host, "/connect/token",
            With(CodeGrant(c.ClientId, Https, code, verifier), McpResource), c.ClientId, secret, basic: false));
        Assert.Equal(HttpStatusCode.OK, (await McpAsync(host, again.Access)).StatusCode);

        var audit = Assert.Single(await AuditEntriesAsync(host, SecretRotated));
        Assert.Equal(Guid.Parse(c.ClientId), audit.TargetId);
        Assert.DoesNotContain("dc_cs_", JsonSerializer.Serialize(await AuditEntriesAsync(host, SecretRotated)));
        Assert.DoesNotContain("dc_cs_", JsonSerializer.Serialize(await AuditEntriesAsync(host, "identity.session.revoked")));
        Assert.DoesNotContain(logs.Messages, m => m.Contains(secret));
        await AssertNowhereInDatabaseAsync(host, secret);
    }

    [Fact]
    public async Task Two_rotations_at_once_leave_one_secret_and_the_other_gets_a_conflict()
    {
        await using var host = await StartAsync();
        var c = await RegisterConfidentialAsync(host);
        await ConnectAsync(host, c);

        // Both read the client and wait for its row, so the second writes over a version that is gone.
        await using var holder = new NpgsqlConnection(host.ConnectionString);
        await holder.OpenAsync();
        Task<HttpResponseMessage>[] rotations;
        await using (var transaction = await holder.BeginTransactionAsync())
        {
            await using (var hold = new NpgsqlCommand("SELECT 1 FROM identity.oidc_applications WHERE \"ClientId\" = @id FOR UPDATE", holder, transaction))
            {
                hold.Parameters.AddWithValue("id", c.ClientId);
                Assert.NotNull(await hold.ExecuteScalarAsync());
            }

            rotations = [RotateAsync(host, c.ClientId, c.Admin), RotateAsync(host, c.ClientId, c.Admin)];
            await WaitForBlockedAsync(host, 2);
            await transaction.CommitAsync();
        }

        var responses = await Task.WhenAll(rotations);
        var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        await AssertProblemAsync(Assert.Single(responses, r => r != winner), HttpStatusCode.Conflict, "concurrent_update");
        var secret = (await JsonAsync(winner)).GetProperty("clientSecret").GetString()!;
        var form = RefreshGrant(c.ClientId, "x");
        await AssertOAuthErrorAsync(await AuthenticatedAsync(host, "/connect/token", form, c.ClientId, secret, basic: true),
            HttpStatusCode.BadRequest, "invalid_grant");
        Assert.Single(await AuditEntriesAsync(host, SecretRotated));
    }

    private static async Task WaitForBlockedAsync(OidcTestHost host, int count)
    {
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'", connection);
            if ((long)(await command.ExecuteScalarAsync())! >= count)
                return;
            Assert.True(DateTime.UtcNow < deadline, "The rotations never waited for the row.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task A_rotation_that_fails_half_way_keeps_the_old_secret_and_its_Sessions()
    {
        await using var host = await StartAsync();
        var c = await RegisterConfidentialAsync(host);
        var tokens = await ConnectAsync(host, c);
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync();
        await using (var command = new NpgsqlCommand(
            "CREATE FUNCTION identity.refuse() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'refused'; END $$; " +
            "CREATE TRIGGER refuse BEFORE UPDATE ON identity.oidc_authorizations FOR EACH ROW EXECUTE FUNCTION identity.refuse();", connection))
        {
            await command.ExecuteNonQueryAsync();
        }

        var response = await RotateAsync(host, c.ClientId, c.Admin);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.All(await SessionsAsync(host, c.ClientId), s => Assert.Equal(SessionStatus.Active, s.Status));
        Assert.Empty(await AuditEntriesAsync(host, SecretRotated));
        await using (var command = new NpgsqlCommand("DROP TRIGGER refuse ON identity.oidc_authorizations", connection))
        {
            await command.ExecuteNonQueryAsync();
        }

        var refresh = RefreshGrant(c.ClientId, tokens.Refresh);
        await TokensAsync(await AuthenticatedAsync(host, "/connect/token", refresh, c.ClientId, c.Secret, basic: true));
    }

    // Scenarios: a client that is not confidential, and a caller who may not
    [Fact]
    public async Task Refuses_to_rotate_what_has_no_secret_and_whoever_is_not_the_superadmin_in_the_Pwa()
    {
        await using var host = await StartAsync();
        var c = await RegisterConfidentialAsync(host);
        // ConsentFolders is shared by every test of the class: ask for the folder of this Host's diego, its only user so far.
        var diegoId = await WithAsync<IdentityDbContext, Guid>(host, async db => (await db.Users.AsNoTracking().SingleAsync()).Id.Value);
        var diegoFolder = ConsentFolders[diegoId];
        var publicId = (await JsonAsync(await PostClientAsync(host, c.Admin, "public"))).GetProperty("clientId").GetString()!;

        await AssertProblemAsync(await RotateAsync(host, publicId, c.Admin), HttpStatusCode.Conflict, "client_not_confidential");
        await AssertProblemAsync(await RotateAsync(host, "devicecloud-pwa", c.Admin), HttpStatusCode.Conflict, "client_is_first_party");
        await AssertProblemAsync(await RotateAsync(host, Guid.NewGuid().ToString(), c.Admin), HttpStatusCode.NotFound, "client_not_found");

        var admin = await host.MintAsync("pwa", (await SeedUserAsync(host, "ana", DeviceCloud.Identity.Domain.GlobalRole.Admin)).Value);
        await AssertProblemAsync(await RotateAsync(host, c.ClientId, admin), HttpStatusCode.Forbidden, "insufficient_role");
        var denied = await AuditEntriesAsync(host, "identity.access.denied");
        Assert.Contains(denied, e => e.Outcome == "Denied" && JsonSerializer.Serialize(e).Contains("oauth_client.rotate_secret"));

        var issued = await SendAsync(host, HttpMethod.Post, "/api/tokens", new Dictionary<string, object?>
        {
            ["name"] = "asistente", ["kind"] = "api_key", ["scopeNodeIds"] = new[] { diegoFolder },
            ["scopeActions"] = new[] { "read" }, ["expiresAt"] = DateTimeOffset.UtcNow.AddDays(30),
        }, c.Admin);
        var key = (await JsonAsync(issued)).GetProperty("token").GetString()!;
        await AssertProblemAsync(await RotateAsync(host, c.ClientId, key), HttpStatusCode.Forbidden, "interactive_session_required");

        await DisableAsync(host, c.Admin, c.ClientId);
        await AssertProblemAsync(await RotateAsync(host, c.ClientId, c.Admin), HttpStatusCode.Conflict, "client_disabled");
        Assert.Empty(await AuditEntriesAsync(host, SecretRotated));
    }
}
