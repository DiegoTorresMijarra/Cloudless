using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure;
using Xunit;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0310: rotating the secret of a confidential client.</summary>
public sealed partial class OAuthClientManagementTests
{
    private RotateOAuthClientSecret Rotate() =>
        new(_provider, new CheckGlobalRole(_audit, _clock), _audit, _clock, new SecretGenerator());

    private async Task<ClientId> ConfidentialClientAsync()
    {
        await RegisterTypeAsync("confidential");
        _audit.Records.Clear();
        _provider.Writes.Clear();
        return new ClientId(NewClient);
    }

    [Fact]
    public async Task Rotating_returns_a_new_secret_revokes_the_Sessions_of_the_client_and_audits_both_without_it()
    {
        var client = await ConfidentialClientAsync();
        AddSession(client);
        var other = AddSession(new ClientId("another"));

        var result = await Rotate().ExecuteAsync(Superadmin, NewClient, "10.0.0.1", Ct);

        Assert.Null(result.ErrorCode);
        Assert.Matches("^dc_cs_[A-Za-z0-9_-]{43}$", result.ClientSecret);
        Assert.Equal(result.ClientSecret, _provider.RotatedSecret);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddDays(1), result.RotatedAt);
        Assert.DoesNotContain("dc_cs_", result.ToString());
        Assert.Equal(SessionStatus.Active, _provider.Sessions.Single(s => s.Id == other).Status);
        Assert.Equal(["identity.oauth_client.secret_rotated", "identity.session.revoked"], AuditedActions);
        Assert.All(_audit.Records, r => Assert.Equal(AuditOutcome.Succeeded, r.Outcome));
        var revoked = _audit.Records.Single(r => r.Action == "identity.session.revoked");
        Assert.Equal("client_secret_rotated", revoked.Details.GetValueOrDefault("reason"));
        Assert.DoesNotContain(_audit.Records.SelectMany(r => r.Details.Values), v => v.Contains("dc_cs_"));
    }

    [Fact]
    public async Task A_caller_cancelling_once_the_secret_is_rotated_does_not_lose_it_nor_its_audit()
    {
        var client = await ConfidentialClientAsync();
        AddSession(client);
        using var gone = new CancellationTokenSource();
        _provider.AfterRotate = gone.Cancel;

        var result = await Rotate().ExecuteAsync(Superadmin, NewClient, null, gone.Token);

        Assert.Null(result.ErrorCode);
        Assert.NotNull(result.ClientSecret);
        Assert.Equal(["identity.oauth_client.secret_rotated", "identity.session.revoked"], AuditedActions);
    }

    [Theory]
    [InlineData("third", "client_not_confidential")]
    [InlineData("devicecloud-pwa", "client_is_first_party")]
    [InlineData("nope", "client_not_found")]
    public async Task Only_a_confidential_third_party_client_has_a_secret_to_rotate(string clientId, string code)
    {
        _provider.AddThirdParty();

        var result = await Rotate().ExecuteAsync(Superadmin, clientId, null, Ct);

        Assert.Equal((code, (string?)null), (result.ErrorCode, result.ClientSecret));
        Assert.Empty(_provider.Writes);
    }

    [Fact]
    public async Task A_disabled_client_is_not_rotated()
    {
        await ConfidentialClientAsync();
        await Disable().ExecuteAsync(Superadmin, NewClient, null, Ct);
        _provider.Writes.Clear();

        var result = await Rotate().ExecuteAsync(Superadmin, NewClient, null, Ct);

        Assert.Equal("client_disabled", result.ErrorCode);
        Assert.Empty(_provider.Writes);
    }

    [Fact]
    public async Task A_rotation_that_loses_the_race_reports_it_and_returns_no_secret()
    {
        await ConfidentialClientAsync();
        _provider.ConcurrentWrite = true;

        var result = await Rotate().ExecuteAsync(Superadmin, NewClient, null, Ct);

        Assert.Equal(("concurrent_update", (string?)null), (result.ErrorCode, result.ClientSecret));
        Assert.Empty(_audit.Records);
    }

    [Theory]
    [InlineData(ContractsRole.Admin)]
    [InlineData(ContractsRole.User)]
    public async Task Only_the_superadmin_rotates_a_secret_and_the_refusal_is_audited(ContractsRole role)
    {
        await ConfidentialClientAsync();

        var result = await Rotate().ExecuteAsync(Principal(role), NewClient, null, Ct);

        Assert.Equal(("insufficient_role", (string?)null), (result.ErrorCode, result.ClientSecret));
        Assert.Empty(_provider.Writes);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(("identity.access.denied", AuditOutcome.Denied), (record.Action, record.Outcome));
    }
}
