using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0261 (identity.md 10.2): a third-party client gets the name only with <c>profile</c>, and never the role.</summary>
public sealed partial class OAuthClientFlowTests
{
    private static async Task<(JsonElement UserInfo, JsonElement IdToken, string Access)> IdentifiedAsync(OidcTestHost host, string clientId, string scope)
    {
        using var browser = await SignedInAsync(host, "diego");
        var (verifier, challenge) = Pkce();
        var requestId = await ConsentRequiredAsync(browser, AuthorizeUrl(clientId, Https, scope, challenge));
        var callback = await ApproveAsync(browser, requestId, approve: true);
        var response = await TokenAsync(host, CodeGrant(clientId, Https, Query(callback, "code")!, verifier));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tokens = await JsonAsync(response);
        var access = tokens.GetProperty("access_token").GetString()!;
        var payload = tokens.GetProperty("id_token").GetString()!.Split('.')[1].Replace('-', '+').Replace('_', '/');
        var idToken = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload.PadRight((payload.Length + 3) / 4 * 4, '=')))).RootElement.Clone();
        var userInfo = await SendAsync(host, HttpMethod.Get, "/connect/userinfo", null, access);
        Assert.Equal(HttpStatusCode.OK, userInfo.StatusCode);
        return (await JsonAsync(userInfo), idToken, access);
    }

    private static string[] ClaimsOf(JsonElement element) => [.. element.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)];

    // Escenario: un cliente de terceros solo recibe lo consentido
    [Fact]
    public async Task A_third_party_client_gets_the_name_only_with_profile_and_never_the_role()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Https], ["openid", "profile", "offline_access", "dc.api"]);

        var basic = await IdentifiedAsync(host, clientId, "openid offline_access dc.api");
        Assert.Equal(["sub"], ClaimsOf(basic.UserInfo));
        var profile = await IdentifiedAsync(host, clientId, "openid profile offline_access dc.api");
        Assert.Equal(["name", "preferred_username", "sub"], ClaimsOf(profile.UserInfo));

        foreach (var (_, idToken, access) in new[] { basic, profile })
        {
            Assert.DoesNotContain(ClaimsOf(idToken), c => c is "name" or "preferred_username" or "dc_role" or "role");
            // The access token is encrypted (JWE, five parts): the client cannot read the role it carries for the server.
            Assert.Equal(5, access.Split('.').Length);
        }

        // The first-party Session of the same user does not change.
        var first = await SendAsync(host, HttpMethod.Get, "/connect/userinfo", null, await LoginAsync(host, "diego"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(["dc_role", "name", "preferred_username", "sub"], ClaimsOf(await JsonAsync(first)));
    }
}
