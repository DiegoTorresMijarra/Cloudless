using System.Net;
using System.Net.Http.Json;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Passwords;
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

    /// <summary>The real hasher, plus: every success asks for a rehash on demand, and an action runs inside the next <c>Hash</c>.</summary>
    private sealed class HookHasher(IPasswordHasher inner) : IPasswordHasher
    {
        public bool ForceRehash { get; set; }
        public Action? BeforeNextHash { get; set; }

        public string Hash(string password)
        {
            var action = BeforeNextHash;
            BeforeNextHash = null;
            action?.Invoke();
            return inner.Hash(password);
        }

        public PasswordVerification Verify(string password, string phc) =>
            inner.Verify(password, phc) is var result && result == PasswordVerification.Succeeded && ForceRehash
                ? PasswordVerification.SucceededRehashNeeded
                : result;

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
}
