using DeviceCloud.Identity.Application.Queries;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0271: the name of the AI credential that asks for an approval.</summary>
public sealed class CredentialLabelTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private readonly TokenUseCaseTests.FakeTokens _tokens = new();
    private readonly FakeClientGrants _grants = new();
    private readonly FakeIdentityProvider _provider = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    private Task<string?> Label(AiCredentialRef credential) =>
        new IdentityQueries(null!, null!, null!, _provider, _tokens, _clock, _grants).GetAiCredentialLabelAsync(credential, Ct);

    private async Task<Token> AddTokenAsync(DateTimeOffset? expiresAt = null)
    {
        var token = Token.Issue(TokenId.New(), UserId.New(), TokenKind.Ai, "Asistente de casa", TokenPrefix.Create("abcd12345678"),
            SecretHash.FromBytes(new byte[SecretHash.ByteLength]), DeviceCloud.Identity.Domain.TokenScope.Create([Guid.NewGuid()], ["read"]), _clock.GetUtcNow(), expiresAt ?? _clock.GetUtcNow().AddDays(30),
            TimeSpan.FromDays(365));
        await _tokens.AddAsync(token, Ct);
        return token;
    }

    [Fact]
    public async Task A_Token_gives_its_name_also_when_revoked_or_expired()
    {
        var revoked = await AddTokenAsync();
        revoked.Revoke(revoked.OwnerUserId, _clock.GetUtcNow());
        var expired = await AddTokenAsync(_clock.GetUtcNow().AddDays(1));
        var live = await AddTokenAsync();
        _clock.Advance(TimeSpan.FromDays(2));

        foreach (var token in new[] { live, revoked, expired })
            Assert.Equal("Asistente de casa", await Label(AiCredentialRef.Token(token.Id.Value)));
    }

    [Fact]
    public async Task A_grant_gives_the_display_name_of_its_client_also_when_revoked_and_disabled()
    {
        var client = _provider.AddThirdParty();
        var grant = ClientGrant.Create(ClientGrantId.New(), UserId.New(), client.ClientId.Value, [Guid.NewGuid()], ["read"], ["dc.mcp"],
            true, 50, _clock.GetUtcNow());
        await _grants.AddAsync(grant, Ct);
        Assert.Equal("Claude Desktop", await Label(AiCredentialRef.ClientGrant(grant.Id.Value)));

        Assert.True(await _grants.RevokeAsync(grant.Id, grant.UserId, _clock.GetUtcNow(), Ct));
        await _provider.DisableClientAsync(client.ClientId, Ct);

        Assert.Equal("Claude Desktop", await Label(AiCredentialRef.ClientGrant(grant.Id.Value)));
    }

    [Fact]
    public async Task A_credential_that_does_not_exist_has_no_name()
    {
        Assert.Null(await Label(AiCredentialRef.Token(Guid.NewGuid())));
        Assert.Null(await Label(AiCredentialRef.ClientGrant(Guid.NewGuid())));
    }
}
