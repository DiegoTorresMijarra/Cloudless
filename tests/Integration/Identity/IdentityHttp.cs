using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Shared helpers of the HTTP flows of Identity: a real login (password, authorize and token), JSON reading and user seeding.</summary>
internal static class IdentityHttp
{
    public const string Password = "caballo grapa batería";
    public const string Callback = "https://nube.example.org/auth/callback";

    public sealed record LoginTokens(string AccessToken, string RefreshToken);

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static async Task<HttpResponseMessage> LoginAttemptAsync(HttpClient browser, string userName, string password) =>
        await browser.PostAsJsonAsync("/api/auth/login", new { userName, password });

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    /// <summary>Real login (password, authorize, token): the tokens of a Pwa Session.</summary>
    public static async Task<LoginTokens> LoginSessionAsync(OidcTestHost host, string userName, string password = Password)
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
        var body = await JsonAsync(redeem);
        return new LoginTokens(body.GetProperty("access_token").GetString()!, body.GetProperty("refresh_token").GetString()!);
    }

    /// <summary>Real login: an access token of a Pwa Session.</summary>
    public static async Task<string> LoginAsync(OidcTestHost host, string userName, string password = Password) =>
        (await LoginSessionAsync(host, userName, password)).AccessToken;

    /// <summary>Creates an Active user with <see cref="Password"/> directly through the repositories.</summary>
    public static async Task<UserId> SeedUserAsync(OidcTestHost host, string userName, GlobalRole role, Guid? ownedNode = null)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var now = DateTimeOffset.UtcNow;
        var user = User.Create(UserId.New(), UserName.Create(userName), "Persona " + userName, role, null, now);
        user.Activate(now);
        await users.AddAsync(user, UserCredential.CreatePassword(UserCredentialId.New(), user.Id, hasher.Hash(Password), now), CancellationToken.None);
        if (ownedNode is { } node) await SeedOwnedNodeAsync(host, user.Id, userName, node);
        return user.Id;
    }

    /// <summary>
    /// Issue 0088: a Token is issued only over a Node that exists, is active and on which the issuer holds <c>token.issue</c>. This puts a
    /// real Shared Space owned by <paramref name="owner"/> whose root is <paramref name="nodeId"/> (the owner holds every action).
    /// </summary>
    public static async Task SeedOwnedNodeAsync(OidcTestHost host, UserId owner, string spaceName, Guid nodeId)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var (space, root) = DeviceCloud.Storage.Domain.Space.Create(DeviceCloud.Storage.Domain.SpaceId.New(), new DeviceCloud.Storage.Domain.NodeId(nodeId),
            DeviceCloud.Storage.Domain.NodeName.Create("Espacio " + spaceName), DeviceCloud.Storage.Domain.SpaceKind.Shared,
            new DeviceCloud.Storage.Domain.UserId(owner.Value), null, null, 30, DateTimeOffset.UtcNow);
        await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Ports.ISpaceRepository>().AddAsync(space, root, CancellationToken.None);
    }

    /// <summary>Issue 0080: an admin manages only the users assigned to it; this assigns <paramref name="user"/> to <paramref name="admin"/> directly in the database.</summary>
    public static async Task AssignAsync(OidcTestHost host, UserId admin, UserId user)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var assignment = DeviceCloud.Authorization.Domain.AdminAssignment.Create(admin.Value, DeviceCloud.Authorization.Domain.AccessRole.Admin,
            DeviceCloud.Authorization.Domain.AdminTargetType.User, user.Value, DeviceCloud.Authorization.Domain.AccessRole.User,
            DeviceCloud.Authorization.Domain.AdminAssignmentOrigin.Manual);
        Assert.True(await scope.ServiceProvider.GetRequiredService<DeviceCloud.Authorization.Application.Ports.IAdminAssignmentRepository>().AddAsync(assignment, CancellationToken.None));
    }

    public static async Task<HttpResponseMessage> SendAsync(OidcTestHost host, HttpMethod method, string path, object? body, string? bearer)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        return await host.SecureClient().SendAsync(request);
    }
}
