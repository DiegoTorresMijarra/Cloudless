using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Infrastructure;
using Xunit;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0308: confidential clients, their secret and the rules that depend on the type.</summary>
public sealed partial class OAuthClientManagementTests
{
    private Task<RegisterOAuthClientResult> RegisterTypeAsync(string? clientType, string uri = "https://cliente.example.org/cb",
        CurrentPrincipal? actor = null) =>
        Register().ExecuteAsync(actor ?? Superadmin, "Claude Desktop", [uri], ["openid"], clientType, null, Ct);

    private RecordClientAuthenticationFailure Failure() => new(_provider, _audit, _clock);

    [Fact]
    public void The_client_secret_is_256_random_bits_with_its_prefix()
    {
        var generator = new SecretGenerator();
        var (first, second) = (generator.NewClientSecret(), generator.NewClientSecret());

        Assert.Matches("^dc_cs_[A-Za-z0-9_-]{43}$", first);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task A_confidential_registration_returns_the_secret_once_and_audits_the_type_without_it()
    {
        var result = await RegisterTypeAsync("confidential");

        Assert.StartsWith("dc_cs_", result.ClientSecret);
        Assert.Equal(result.ClientSecret, _provider.LastRegistration!.ClientSecret);
        var record = Assert.Single(_audit.Records);
        Assert.Equal("confidential", record.Details.GetValueOrDefault("clientType"));
        Assert.DoesNotContain(record.Details.Values, v => v.Contains("dc_cs_"));
        Assert.DoesNotContain("dc_cs_", result.ToString() + _provider.LastRegistration);
        var listed = (await List().ExecuteAsync(Superadmin, null, Ct)).Clients.Single(c => c.ClientId == NewClient);
        Assert.Equal(("confidential", (DateTimeOffset?)DateTimeOffset.UnixEpoch), (listed.ClientType, listed.SecretRotatedAt));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("public")]
    public async Task A_public_registration_has_no_secret(string? clientType)
    {
        var result = await RegisterTypeAsync(clientType, "http://localhost/cb");

        Assert.Null(result.ErrorCode);
        Assert.Null(result.ClientSecret);
        Assert.Null(_provider.LastRegistration!.ClientSecret);
        Assert.Equal("public", Assert.Single(_audit.Records).Details.GetValueOrDefault("clientType"));
        var listed = (await List().ExecuteAsync(Superadmin, null, Ct)).Clients;
        Assert.All(listed, c => Assert.Equal(("public", (DateTimeOffset?)null), (c.ClientType, c.SecretRotatedAt)));
    }

    [Theory]
    [InlineData("secret")]
    [InlineData("Confidential")]
    [InlineData("")]
    public async Task Rejects_any_other_client_type(string clientType)
    {
        var result = await RegisterTypeAsync(clientType);

        Assert.Equal("invalid_request", result.ErrorCode);
        Assert.Null(_provider.LastRegistration);
    }

    [Theory]
    [InlineData("http://localhost/cb")]
    [InlineData("http://127.0.0.1:8976/cb")]
    public async Task A_confidential_client_takes_no_loopback_redirect(string uri)
    {
        var result = await RegisterTypeAsync("confidential", uri);

        Assert.Equal("invalid_redirect_uri", result.ErrorCode);
        Assert.Null(result.ClientSecret);
        Assert.Null(_provider.LastRegistration);

        var client = await RegisterTypeAsync("confidential");
        var edited = await Update().ExecuteAsync(Superadmin, client.ClientId!, null, [uri], null, null, null, Ct);
        Assert.Equal(new UpdateOAuthClientResult("invalid_redirect_uri", "loopback_not_allowed_for_confidential"), edited);
        Assert.Equal(["https://cliente.example.org/cb"], _provider.Clients.Single(c => c.ClientId.Value == NewClient).RedirectUris);
    }

    [Theory]
    [InlineData("public")]
    [InlineData("confidential")]
    public async Task The_client_type_cannot_be_edited(string clientType)
    {
        _provider.AddThirdParty();

        var edited = await Update().ExecuteAsync(Superadmin, "third", "Otro", null, null, clientType, null, Ct);

        Assert.Equal("client_type_immutable", edited.ErrorCode);
        Assert.Equal("Claude Desktop", _provider.Clients.Single(c => c.ClientId.Value == "third").DisplayName);
    }

    [Fact]
    public async Task An_admin_cannot_register_a_confidential_client()
    {
        var result = await RegisterTypeAsync("confidential", actor: Principal(ContractsRole.Admin));

        Assert.Equal("insufficient_role", result.ErrorCode);
        Assert.Null(result.ClientSecret);
        Assert.Null(_provider.LastRegistration);
        Assert.Equal(IdentityAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task An_authentication_failure_of_an_unknown_client_is_audited_bounded_and_without_secrets()
    {
        await Failure().ExecuteAsync("evil\r\n dc_cs_abcDEF123 " + new string('x', 5000), "203.0.113.7");

        var record = Assert.Single(_audit.Records);
        Assert.Equal((IdentityAuditActions.OAuthClientAuthenticationFailed, "Failed", (Guid?)null, "203.0.113.7"),
            (record.Action, record.Outcome.ToString(), record.TargetId, record.SourceAddress));
        var clientId = record.Details["clientId"];
        Assert.InRange(clientId.Length, 1, 64);
        Assert.DoesNotContain("abcDEF123", clientId);
        Assert.DoesNotContain(clientId, char.IsControl);
    }

    [Fact]
    public async Task An_authentication_failure_of_a_registered_client_points_at_it()
    {
        var client = await RegisterTypeAsync("confidential");
        _audit.Records.Clear();

        await Failure().ExecuteAsync(client.ClientId, null);

        var record = Assert.Single(_audit.Records);
        Assert.Equal((Guid?)Guid.Parse(client.ClientId!), record.TargetId);
        Assert.Equal(client.ClientId, record.Details["clientId"]);
    }
}
