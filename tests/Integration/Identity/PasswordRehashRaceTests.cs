using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Passwords;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// A password change or reset confirmed between the verification of the old password and the write of what was computed from it must
/// win: the write is conditional on the stored hash still being the one that was read (identity.md 2.3).
/// </summary>
public sealed class PasswordRehashRaceTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Old = "caballo grapa batería";
    private const string New = "otra contraseña distinta";

    /// <summary>The real hasher, plus: every success asks for a rehash on demand, and an action runs inside the next <c>Hash</c> or right after the next <c>Verify</c>.</summary>
    private sealed class HookHasher(IPasswordHasher inner) : IPasswordHasher
    {
        public bool ForceRehash { get; set; }
        public Action? BeforeNextHash { get; set; }
        public Action? AfterNextVerify { get; set; }

        public string Hash(string password)
        {
            var action = BeforeNextHash;
            BeforeNextHash = null;
            action?.Invoke();
            return inner.Hash(password);
        }

        public PasswordVerification Verify(string password, string phc)
        {
            var result = inner.Verify(password, phc);
            if (result == PasswordVerification.Succeeded && ForceRehash)
                result = PasswordVerification.SucceededRehashNeeded;
            var action = AfterNextVerify;
            AfterNextVerify = null;
            action?.Invoke();
            return result;
        }

        public string DummyHash => inner.DummyHash;
    }

    private sealed record Seeded(OidcTestHost Host, HookHasher Hasher, string Database, Guid UserId, string AccessToken) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();

        public async Task<string> SecretAsync()
        {
            await using var connection = new NpgsqlConnection(Database);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT \"Secret\" FROM identity.user_credentials WHERE \"UserId\" = @user", connection);
            command.Parameters.AddWithValue("user", UserId);
            return (string)(await command.ExecuteScalarAsync())!;
        }

        public async Task<int> FailedLoginCountAsync()
        {
            await using var connection = new NpgsqlConnection(Database);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT \"FailedLoginCount\" FROM identity.users WHERE \"Id\" = @user", connection);
            command.Parameters.AddWithValue("user", UserId);
            return (int)(await command.ExecuteScalarAsync())!;
        }

        /// <summary>Outcome and reason of every audit entry of one action about the seeded user.</summary>
        public async Task<List<(string Outcome, string? Reason)>> AuditAsync(string action)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
                .Where(e => e.Action == action).OrderBy(e => e.At).ToListAsync();
            return entries.Select(e =>
            {
                using var json = JsonDocument.Parse(e.DetailsJson);
                var root = json.RootElement;
                return (root.GetProperty("outcome").GetString()!,
                    root.TryGetProperty("details", out var details) && details.TryGetProperty("reason", out var reason) ? reason.GetString()
                        : root.TryGetProperty("reason", out reason) ? reason.GetString() : null);
            }).ToList();
        }

        /// <summary>Arms the hook: another request runs after this one has verified the password, before it records the success.</summary>
        public void AfterVerification(Func<Task> meanwhile) => Hasher.AfterNextVerify = () => Task.Run(meanwhile).GetAwaiter().GetResult();

        /// <summary>Arms the hook: another request commits a new password while this one is computing its hash.</summary>
        public string ChangePasswordMeanwhile()
        {
            var hash = Hasher.Hash(New);
            Hasher.BeforeNextHash = () =>
            {
                using var connection = new NpgsqlConnection(Database);
                connection.Open();
                using var command = new NpgsqlCommand("UPDATE identity.user_credentials SET \"Secret\" = @secret WHERE \"UserId\" = @user", connection);
                command.Parameters.AddWithValue("secret", hash);
                command.Parameters.AddWithValue("user", UserId);
                Assert.Equal(1, command.ExecuteNonQuery());
            };
            return hash;
        }
    }

    private async Task<Seeded> StartAsync()
    {
        var database = $"rehash_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connection = fixture.ConnectionStringFor(database);
        HookHasher? hasher = null;
        var host = await OidcTestHost.StartAsync(connection, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" },
            configureServices: services => services.AddSingleton<IPasswordHasher>(sp =>
                hasher = new HookHasher(ActivatorUtilities.CreateInstance<Argon2idPasswordHasher>(sp))));

        var userId = Guid.NewGuid();
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var seedHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            var now = DateTimeOffset.UtcNow;
            var user = User.Create(new UserId(userId), UserName.Create("diego"), "Diego", GlobalRole.User, null, now);
            user.Activate(now);
            await users.AddAsync(user, UserCredential.CreatePassword(UserCredentialId.New(), user.Id, seedHasher.Hash(Old), now), CancellationToken.None);
        }
        var token = await host.MintAsync("pwa", userId: userId, sessionId: Guid.NewGuid());
        return new Seeded(host, hasher!, connection, userId, token);
    }

    private static Task<HttpResponseMessage> PostAsync(Seeded s, string path, object body, bool authenticated)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (authenticated)
            request.Headers.Authorization = new("Bearer", s.AccessToken);
        return s.Host.Client().SendAsync(request);
    }

    private static Task<HttpResponseMessage> LoginAsync(Seeded s, string password) =>
        PostAsync(s, "/api/auth/login", new { userName = "diego", password }, authenticated: false);

    [Fact]
    public async Task The_rehash_of_a_login_is_stored_when_nothing_changed()
    {
        await using var s = await StartAsync();
        var before = await s.SecretAsync();
        s.Hasher.ForceRehash = true;

        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(s, Old)).StatusCode);

        Assert.NotEqual(before, await s.SecretAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(s, Old)).StatusCode);
    }

    [Fact]
    public async Task The_rehash_of_a_login_does_not_bring_back_a_password_changed_meanwhile()
    {
        await using var s = await StartAsync();
        var changed = s.ChangePasswordMeanwhile();
        s.Hasher.ForceRehash = true;

        await LoginAsync(s, Old);

        Assert.Equal(changed, await s.SecretAsync());
        s.Hasher.ForceRehash = false;
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(s, New)).StatusCode);
    }

    [Fact]
    public async Task The_rehash_of_a_reauthentication_does_not_bring_back_a_password_changed_meanwhile()
    {
        await using var s = await StartAsync();
        var changed = s.ChangePasswordMeanwhile();
        s.Hasher.ForceRehash = true;

        await PostAsync(s, "/api/auth/reauthenticate", new { password = Old, purpose = "approval", targetId = Guid.NewGuid() }, authenticated: true);

        Assert.Equal(changed, await s.SecretAsync());
    }

    [Fact]
    public async Task A_password_change_does_not_overwrite_a_password_changed_meanwhile()
    {
        await using var s = await StartAsync();
        var changed = s.ChangePasswordMeanwhile();

        var response = await PostAsync(s, "/api/me/password",
            new { currentPassword = Old, newPassword = "una tercera contraseña" }, authenticated: true);

        Assert.Equal(changed, await s.SecretAsync());
        Assert.Contains("invalid_current_password", await response.Content.ReadAsStringAsync());
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("code").GetString()!;
    }

    /// <summary>A real reset: an administrator issues the link and somebody accepts it.</summary>
    private static async Task ResetAsync(Seeded s)
    {
        var admin = await s.Host.MintAsync("pwa", userId: Guid.NewGuid(), sessionId: Guid.NewGuid(), role: "admin");
        using var issue = new HttpRequestMessage(HttpMethod.Post, $"/api/admin/users/{s.UserId}/password-reset");
        issue.Headers.Authorization = new("Bearer", admin);
        var issued = await s.Host.Client().SendAsync(issue);
        Assert.True(issued.IsSuccessStatusCode, await issued.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await issued.Content.ReadAsStringAsync());
        var token = json.RootElement.GetProperty("resetUrl").GetString()!.Split('#')[1];
        var accepted = await PostAsync(s, "/api/invitations/accept", new { token, password = New }, authenticated: false);
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
    }

    private static async Task ChangeOwnAsync(Seeded s) => Assert.Equal(HttpStatusCode.NoContent,
        (await PostAsync(s, "/api/me/password", new { currentPassword = Old, newPassword = New }, authenticated: true)).StatusCode);

    [Theory]
    [InlineData("reset")]
    [InlineData("own_change")]
    public async Task A_login_with_the_old_password_is_refused_if_it_is_replaced_before_the_success_is_recorded(string how)
    {
        await using var s = await StartAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(s, "no es la contraseña")).StatusCode);
        var failuresBefore = 0;
        s.AfterVerification(async () =>
        {
            await (how == "reset" ? ResetAsync(s) : ChangeOwnAsync(s));
            failuresBefore = await s.FailedLoginCountAsync();
        });

        var response = await LoginAsync(s, Old);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("invalid_credentials", await CodeAsync(response));
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Empty(await s.AuditAsync("identity.login.succeeded"));
        Assert.Equal(("failed", "bad_password"), (await s.AuditAsync("identity.login.failed"))[^1]);
        Assert.Equal(failuresBefore, await s.FailedLoginCountAsync());
    }

    [Theory]
    [InlineData("reset")]
    [InlineData("own_change")]
    public async Task A_reauthentication_with_the_old_password_gets_no_proof_if_it_is_replaced_before_the_success_is_recorded(string how)
    {
        await using var s = await StartAsync();
        // The hook also covers the reauthentication itself: the replacement runs after its verification.
        s.AfterVerification(() => how == "reset" ? ResetAsync(s) : ChangeOwnAsync(s));

        var response = await PostAsync(s, "/api/auth/reauthenticate", new { password = Old, purpose = "approval", targetId = Guid.NewGuid() },
            authenticated: true);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_current_password", await CodeAsync(response));
        Assert.Empty(await s.AuditAsync("identity.reauthentication.succeeded"));
        Assert.Equal(("failed", "bad_password"), (await s.AuditAsync("identity.reauthentication.failed"))[^1]);
    }

    [Fact]
    public async Task Two_logins_at_once_with_a_pending_rehash_both_succeed()
    {
        await using var s = await StartAsync();
        var before = await s.SecretAsync();
        s.Hasher.ForceRehash = true;
        HttpStatusCode? other = null;
        s.AfterVerification(async () => other = (await LoginAsync(s, Old)).StatusCode);

        var response = await LoginAsync(s, Old);

        Assert.Equal(HttpStatusCode.NoContent, other);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.NotEqual(before, await s.SecretAsync());
        Assert.Equal(2, (await s.AuditAsync("identity.login.succeeded")).Count);
    }
}
