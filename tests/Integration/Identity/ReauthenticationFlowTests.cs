using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Reauthentication;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Persistence;
using DeviceCloud.Jobs.Maintenance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using ContractRole = DeviceCloud.Identity.Contracts.GlobalRole;
using SessionKind = DeviceCloud.Identity.Contracts.SessionKind;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0303: proofs of reauthentication over HTTP and PostgreSQL (ADR-0017, integration layer).</summary>
public sealed class ReauthenticationFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Password = "caballo grapa batería";
    private const string Wrong = "incorrecta incorrecta";
    private static readonly Guid Target = Guid.NewGuid();

    private sealed record Seeded(OidcTestHost Host, string Database, Guid UserId, Guid SessionId, string AccessToken) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<Seeded> StartAsync(Dictionary<string, string>? settings = null, CapturingLoggerProvider? logs = null)
    {
        var database = $"reauth_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var all = new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" };
        foreach (var (key, value) in settings ?? [])
            all[key] = value;
        var connection = fixture.ConnectionStringFor(database);
        var host = await OidcTestHost.StartAsync(connection, harness: true, settings: all, logProvider: logs);

        var userId = Guid.NewGuid();
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            var now = DateTimeOffset.UtcNow;
            var user = User.Create(new UserId(userId), UserName.Create("diego"), "Diego", GlobalRole.User, null, now);
            user.Activate(now);
            await users.AddAsync(user, UserCredential.CreatePassword(UserCredentialId.New(), user.Id, hasher.Hash(Password), now), CancellationToken.None);
        }
        var sessionId = Guid.NewGuid();
        var token = await host.MintAsync("pwa", userId: userId, sessionId: sessionId);
        return new Seeded(host, connection, userId, sessionId, token);
    }

    // ---- helpers ----

    private static Task<HttpResponseMessage> ReauthenticateAsync(HttpClient client, string? bearer, string password, Guid? target = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/reauthenticate")
        {
            Content = JsonContent.Create(new { password, purpose = "approval", targetId = target ?? Target }),
        };
        if (bearer is not null)
            request.Headers.Authorization = new("Bearer", bearer);
        return client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task<string> ProofAsync(Seeded s, Guid? target = null)
    {
        var response = await ReauthenticateAsync(s.Host.Client(), s.AccessToken, Password, target);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("reauthProof").GetString()!;
    }

    private static CurrentPrincipal Principal(Seeded s, Guid? session = null) =>
        new(PrincipalType.User, s.UserId, s.UserId, ContractRole.User, null, session ?? s.SessionId, SessionKind.Pwa);

    private static async Task<ReauthenticationCheck> ConsumeAsync(Seeded s, string proof, Guid? target = null, Guid? session = null)
    {
        await using var scope = s.Host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IReauthenticationVerifier>()
            .ConsumeAsync(Principal(s, session), "approval", target ?? Target, proof, CancellationToken.None);
    }

    private static async Task<List<ReauthenticationProof>> ProofsAsync(Seeded s)
    {
        await using var scope = s.Host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().ReauthenticationProofs.AsNoTracking().ToListAsync();
    }

    private static async Task<User> UserAsync(Seeded s)
    {
        await using var scope = s.Host.Factory.Services.CreateAsyncScope();
        var id = new UserId(s.UserId);
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == id);
    }

    private sealed record AuditRow(string Action, string Json)
    {
        private JsonElement Root => JsonDocument.Parse(Json).RootElement;
        public string Outcome => Root.GetProperty("outcome").GetString()!;
        public string Data(string name) => Root.GetProperty("data").GetProperty(name).GetString()!;
    }

    private static async Task<List<AuditRow>> AuditAsync(Seeded s)
    {
        await using var scope = s.Host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => new AuditRow(e.Action, e.DetailsJson)).ToList();
    }

    // ---- scenarios ----

    [Fact]
    public async Task The_right_password_gives_a_proof_of_five_minutes_without_cache_and_only_its_hash_is_stored()
    {
        await using var s = await StartAsync();
        var before = DateTimeOffset.UtcNow;

        var response = await ReauthenticateAsync(s.Host.Client(), s.AccessToken, Password);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await JsonAsync(response);
        var proof = body.GetProperty("reauthProof").GetString()!;
        Assert.StartsWith("dc_rp_", proof);
        Assert.Equal(6 + 43, proof.Length); // 256 bits in base64url
        Assert.InRange(body.GetProperty("expiresAt").GetDateTimeOffset(), before.AddMinutes(5).AddSeconds(-1), DateTimeOffset.UtcNow.AddMinutes(5));
        var stored = Assert.Single(await ProofsAsync(s));
        await using (var scope = s.Host.Factory.Services.CreateAsyncScope())
            Assert.Equal(scope.ServiceProvider.GetRequiredService<ISecretGenerator>().HashToken(proof), stored.ProofHash);
        Assert.Equal(Target, stored.TargetId);
        Assert.Equal(new SessionId(s.SessionId), stored.SessionId);
        var audit = Assert.Single(await AuditAsync(s), a => a.Action == "identity.reauthentication.succeeded");
        Assert.Equal("Succeeded", audit.Outcome);
        Assert.Equal(Target.ToString(), audit.Data("targetId"));
    }

    [Fact]
    public async Task The_login_cookie_without_Authorization_is_401_and_the_password_is_not_verified()
    {
        await using var s = await StartAsync();
        using var browser = s.Host.Browser();
        var login = await browser.PostAsJsonAsync("/api/auth/login", new { userName = "diego", password = Password });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        var response = await ReauthenticateAsync(browser, bearer: null, Wrong);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, (await UserAsync(s)).FailedLoginCount);
        Assert.Empty(await ProofsAsync(s));
    }

    [Fact]
    public async Task A_proof_asked_for_one_request_does_not_serve_another_and_stays_usable()
    {
        await using var s = await StartAsync();
        var proof = await ProofAsync(s);

        var other = await ConsumeAsync(s, proof, target: Guid.NewGuid());
        var consumedAfterRejection = Assert.Single(await ProofsAsync(s)).ConsumedAt;
        var own = await ConsumeAsync(s, proof);

        Assert.Equal(ReauthenticationCheck.Invalid(ReauthenticationFailure.OtherTarget), other);
        Assert.Null(consumedAfterRejection);
        Assert.Equal(ReauthenticationCheck.Valid, own);
        Assert.NotNull(Assert.Single(await ProofsAsync(s)).ConsumedAt);
    }

    [Fact]
    public async Task Failures_of_login_and_reauthentication_add_up_to_one_lockout()
    {
        await using var s = await StartAsync();
        var client = s.Host.Client();
        for (var i = 0; i < 4; i++)
            await client.PostAsJsonAsync("/api/auth/login", new { userName = "diego", password = Wrong });

        var fifth = await ReauthenticateAsync(client, s.AccessToken, Wrong);
        var login = await client.PostAsJsonAsync("/api/auth/login", new { userName = "diego", password = Password });

        Assert.Equal(HttpStatusCode.BadRequest, fifth.StatusCode);
        Assert.Equal("invalid_current_password", await CodeAsync(fifth));
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        var audit = await AuditAsync(s);
        var failed = Assert.Single(audit, a => a.Action == "identity.reauthentication.failed");
        Assert.Equal(("Failed", "bad_password"), (failed.Outcome, failed.Data("reason")));
        Assert.Single(audit, a => a.Action == "identity.user.locked");
    }

    [Fact]
    public async Task With_the_account_locked_it_answers_403_account_locked_without_verifying()
    {
        await using var s = await StartAsync();
        var client = s.Host.Client();
        for (var i = 0; i < 5; i++)
            await ReauthenticateAsync(client, s.AccessToken, Wrong);
        var before = (await UserAsync(s)).FailedLoginCount;

        var response = await ReauthenticateAsync(client, s.AccessToken, Password);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("account_locked", body.GetProperty("code").GetString());
        Assert.InRange(body.GetProperty("retryAfterSeconds").GetInt32(), 850, 900);
        Assert.Equal(before, (await UserAsync(s)).FailedLoginCount);
        Assert.Empty(await ProofsAsync(s));
        Assert.Equal("locked", (await AuditAsync(s)).Last(a => a.Action == "identity.reauthentication.failed").Data("reason"));
    }

    [Fact]
    public async Task An_unknown_purpose_is_400_invalid_purpose()
    {
        await using var s = await StartAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/reauthenticate")
        {
            Content = JsonContent.Create(new { password = Password, purpose = "other", targetId = Target }),
        };
        request.Headers.Authorization = new("Bearer", s.AccessToken);

        var response = await s.Host.Client().SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_purpose", await CodeAsync(response));
        Assert.Empty(await ProofsAsync(s));
    }

    // The OAuthClient and Device Sessions are seeded by the test harness: the real OAuth flow (issue 0032) does not exist yet.
    [Theory]
    [InlineData("oauth_client", "interactive_session_required")]
    [InlineData("device", "session_kind_not_allowed")]
    public async Task A_non_interactive_Session_is_forbidden_and_audited(string kind, string code)
    {
        await using var s = await StartAsync();
        var token = await s.Host.MintAsync(kind, userId: s.UserId, deviceId: kind == "device" ? Guid.NewGuid() : null);

        var response = await ReauthenticateAsync(s.Host.Client(), token, Password);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(code, await CodeAsync(response));
        var denied = Assert.Single(await AuditAsync(s), a => a.Action == "identity.access.denied");
        Assert.Equal(("Denied", code, "session.reauthenticate"), (denied.Outcome, denied.Data("reason"), denied.Data("operation")));
        Assert.Empty(await ProofsAsync(s));
    }

    [Fact]
    public async Task An_AI_Token_is_forbidden()
    {
        await using var s = await StartAsync();
        string secret;
        await using (var scope = s.Host.Factory.Services.CreateAsyncScope())
        {
            var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
            await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(Token.Issue(TokenId.New(), new UserId(s.UserId),
                TokenKind.ApiKey, "ia", generated.Prefix, generated.Hash, DeviceCloud.Identity.Domain.TokenScope.Create([Guid.NewGuid()], ["read"]),
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), TimeSpan.FromDays(365)), CancellationToken.None);
            secret = generated.Secret;
        }

        var response = await ReauthenticateAsync(s.Host.Client(), secret, Password);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("interactive_session_required", await CodeAsync(response));
        Assert.Empty(await ProofsAsync(s));
    }

    [Fact]
    public async Task A_proof_is_used_once_also_by_two_concurrent_consumptions()
    {
        await using var s = await StartAsync();
        var proof = await ProofAsync(s);
        await using var blocker = new NpgsqlConnection(s.Database);
        await blocker.OpenAsync();
        await using var transaction = await blocker.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("SELECT 1 FROM identity.reauthentication_proofs FOR UPDATE", blocker, transaction))
            await hold.ExecuteNonQueryAsync();

        var first = Task.Run(() => ConsumeAsync(s, proof));
        var second = Task.Run(() => ConsumeAsync(s, proof));
        // Both updates must be waiting for the row before it is released.
        await using (var monitor = new NpgsqlConnection(s.Database))
        {
            await monitor.OpenAsync();
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (true)
            {
                await using var waiting = new NpgsqlCommand(
                    "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'", monitor);
                if ((long)(await waiting.ExecuteScalarAsync())! >= 2) break;
                Assert.True(DateTime.UtcNow < deadline && !first.IsCompleted && !second.IsCompleted, "both consumptions should be waiting");
                await Task.Delay(20);
            }
        }
        await transaction.CommitAsync();
        var checks = await Task.WhenAll(first, second);

        Assert.Single(checks, c => c.IsValid);
        Assert.Single(checks, c => c.Failure == ReauthenticationFailure.Consumed);
        var rejected = Assert.Single(await AuditAsync(s), a => a.Action == "identity.reauthentication.proof_rejected");
        Assert.Equal(("Denied", "consumed"), (rejected.Outcome, rejected.Data("reason")));
    }

    [Fact]
    public async Task Expired_foreign_and_invented_proofs_are_rejected_with_their_reason_and_not_consumed()
    {
        await using var s = await StartAsync();
        var proof = await ProofAsync(s);

        Assert.Equal(ReauthenticationFailure.Unknown, (await ConsumeAsync(s, "dc_rp_invented")).Failure);
        Assert.Equal(ReauthenticationFailure.OtherSession, (await ConsumeAsync(s, proof, session: Guid.NewGuid())).Failure);
        Assert.Equal(ReauthenticationFailure.OtherTarget, (await ConsumeAsync(s, proof, target: Guid.NewGuid())).Failure);
        await using (var connection = new NpgsqlConnection(s.Database))
        {
            await connection.OpenAsync();
            await using var expire = new NpgsqlCommand(
                "UPDATE identity.reauthentication_proofs SET \"ExpiresAt\" = now() - interval '1 second'", connection);
            await expire.ExecuteNonQueryAsync();
        }
        Assert.Equal(ReauthenticationFailure.Expired, (await ConsumeAsync(s, proof)).Failure);
        Assert.Null(Assert.Single(await ProofsAsync(s)).ConsumedAt);
    }

    [Fact]
    public async Task The_configured_proof_lifetime_sets_the_expiry()
    {
        await using var s = await StartAsync(new() { ["Identity:Reauthentication:ProofLifetime"] = "00:12:00" });
        var before = DateTimeOffset.UtcNow;

        var body = await JsonAsync(await ReauthenticateAsync(s.Host.Client(), s.AccessToken, Password));

        var expiresAt = body.GetProperty("expiresAt").GetDateTimeOffset();
        Assert.InRange(expiresAt, before.AddMinutes(12).AddSeconds(-1), DateTimeOffset.UtcNow.AddMinutes(12).AddSeconds(1));
    }

    [Fact]
    public async Task Neither_the_password_nor_the_proof_reach_the_logs_or_the_audit()
    {
        var logs = new CapturingLoggerProvider();
        // Everything down to Trace: more places where a secret could show up, and request messages to prove the capture is alive.
        await using var s = await StartAsync(new() { ["Logging:LogLevel:Default"] = "Trace", ["Logging:LogLevel:Microsoft.AspNetCore"] = "Trace" }, logs);
        var proof = await ProofAsync(s);
        await ReauthenticateAsync(s.Host.Client(), s.AccessToken, Wrong);
        await ConsumeAsync(s, proof);
        await ConsumeAsync(s, proof);

        var everything = logs.Messages.Concat((await AuditAsync(s)).Select(a => a.Json)).ToList();

        // Without these two, a capture that stopped receiving messages would make the test pass on nothing.
        Assert.Contains(logs.Messages, m => m.Contains("/api/auth/reauthenticate", StringComparison.Ordinal));
        Assert.Contains(everything, m => m.Contains("approval", StringComparison.Ordinal));
        foreach (var secret in new[] { Password, Wrong, proof, proof["dc_rp_".Length..] })
            Assert.DoesNotContain(everything, m => m.Contains(secret, StringComparison.Ordinal));
    }

    // ---- Issue 0311: purge of the spent proofs and rate limit of their issue. ----

    private static PurgeReauthenticationProofsJobService Job(Seeded s) =>
        s.Host.Factory.Services.GetServices<IHostedService>().OfType<PurgeReauthenticationProofsJobService>().Single();

    private static async Task<Guid> SeedProofAsync(Seeded s, TimeSpan ago, bool consumed)
    {
        await using var scope = s.Host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var user = new UserId(s.UserId);
        var session = new SessionId(s.SessionId);
        var at = DateTimeOffset.UtcNow - ago;
        var lifetime = TimeSpan.FromMinutes(5);
        var proof = ReauthenticationProof.Issue(user, session, "approval", Target,
            SecretHash.FromBytes(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            consumed ? at - TimeSpan.FromMinutes(1) : at - lifetime, lifetime);
        if (consumed)
            Assert.Null(proof.Consume(user, session, "approval", Target, at));
        db.ReauthenticationProofs.Add(proof);
        await db.SaveChangesAsync();
        return proof.Id;
    }

    [Fact]
    public async Task The_registered_job_deletes_only_the_proofs_spent_more_than_24_hours_ago_and_a_second_pass_nothing()
    {
        await using var s = await StartAsync();
        await SeedProofAsync(s, TimeSpan.FromHours(25), consumed: true);
        await SeedProofAsync(s, TimeSpan.FromHours(25), consumed: false);
        var recentConsumed = await SeedProofAsync(s, TimeSpan.FromHours(1), consumed: true);
        var recentExpired = await SeedProofAsync(s, TimeSpan.FromHours(1), consumed: false);

        Assert.Equal(2, await Job(s).RunOnceAsync(CancellationToken.None));
        Assert.Equal(new[] { recentConsumed, recentExpired }.Order(), (await ProofsAsync(s)).Select(p => p.Id).Order());
        Assert.Equal(0, await Job(s).RunOnceAsync(CancellationToken.None));
    }

    [Fact]
    public async Task While_another_process_holds_the_lock_the_pass_does_nothing()
    {
        await using var s = await StartAsync();
        await SeedProofAsync(s, TimeSpan.FromHours(25), consumed: false);
        var passes = s.Host.Factory.Services.GetRequiredService<IIdentityMaintenanceLock>();

        await using (var held = await passes.TryAcquireAsync(CancellationToken.None))
        {
            Assert.NotNull(held);
            Assert.Null(await Job(s).RunOnceAsync(CancellationToken.None));
            Assert.Single(await ProofsAsync(s));
        }

        Assert.Equal(1, await Job(s).RunOnceAsync(CancellationToken.None));
    }

    [Fact]
    public async Task The_eleventh_reauthentication_in_a_minute_is_429_and_the_password_is_not_verified()
    {
        await using var s = await StartAsync(new() { ["Identity:RateLimitPerMinute"] = "10" });
        var client = s.Host.Client();
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.OK, (await ReauthenticateAsync(client, s.AccessToken, Password)).StatusCode);

        var response = await ReauthenticateAsync(client, s.AccessToken, Wrong);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("rate_limited", await CodeAsync(response));
        Assert.InRange(response.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
        Assert.Equal(0, (await UserAsync(s)).FailedLoginCount);
        Assert.DoesNotContain(await AuditAsync(s), a => a.Action == IdentityAuditActions.ReauthenticationFailed);
        Assert.Equal(10, (await ProofsAsync(s)).Count);
    }

    [Fact]
    public async Task The_reauthentication_limit_does_not_limit_the_login()
    {
        await using var s = await StartAsync(new() { ["Identity:RateLimitPerMinute"] = "2" });
        var client = s.Host.Client();
        for (var i = 0; i < 2; i++)
            await ReauthenticateAsync(client, s.AccessToken, Password);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ReauthenticateAsync(client, s.AccessToken, Password)).StatusCode);

        var login = await client.PostAsJsonAsync("/api/auth/login", new { userName = "diego", password = Password });

        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
    }

    // Escenario: permiso denegado: the purge is not one of the kinds of the maintenance API of 0060, which answers the role first.
    [Theory]
    [InlineData("superadmin", HttpStatusCode.NotFound, "maintenance_kind_not_found")]
    [InlineData("admin", HttpStatusCode.Forbidden, "superadmin_required")]
    public async Task The_purge_cannot_be_launched_through_the_maintenance_API(string role, HttpStatusCode status, string code)
    {
        await using var s = await StartAsync();
        await SeedProofAsync(s, TimeSpan.FromHours(25), consumed: false);
        var token = await s.Host.MintAsync("pwa", role: role);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/admin/storage/maintenance/reauth-proofs");
        request.Headers.Authorization = new("Bearer", token);

        var response = await s.Host.Client().SendAsync(request);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, await CodeAsync(response));
        Assert.Single(await ProofsAsync(s));
    }
}
