using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Approvals;

/// <summary>Issue 0283: issuing and redeeming the confirmation token of MRTR.</summary>
public sealed class ConfirmationTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeProtector _protector = new();
    private readonly FakeNonces _nonces = new();
    private readonly CurrentPrincipal _ai = Ai(Guid.NewGuid());

    private Confirmations Subject => new(_protector, _nonces, new Fixed(), _time);

    private static CurrentPrincipal Ai(Guid token) =>
        new(PrincipalType.Token, token, Guid.NewGuid(), GlobalRole.User, new TokenScope([], []), null, null)
        {
            TokenKind = TokenCredentialKind.Ai,
        };

    private Task<string> Issue() => Subject.IssueAsync(_ai, "delete_nodes", "hash-1", CancellationToken.None);

    private async Task<string?> Redeem(string token, CurrentPrincipal? who = null, string tool = "delete_nodes", string hash = "hash-1") =>
        await Subject.RedeemAsync(who ?? _ai, tool, hash, token, CancellationToken.None) is ConfirmationRedemption.Invalid invalid
            ? invalid.Reason
            : null;

    [Fact]
    public async Task A_confirmation_is_redeemed_once()
    {
        var token = await Issue();
        Assert.Contains(token, _protector.Issued.Keys);
        var payload = _protector.Issued[token];
        Assert.Equal((_ai.PrincipalId, "delete_nodes", "hash-1", Now), (payload.Payload.CredentialId, payload.Payload.Tool,
            payload.Payload.ParamsHash, payload.Payload.IssuedAt));
        Assert.Equal(Now.AddMinutes(5), payload.ExpiresAt);
        Assert.Equal(4, payload.Payload.Jti.Version);

        Assert.Null(await Redeem(token));
        Assert.True(_nonces.Consumed[payload.Payload.Jti] >= payload.ExpiresAt);
        Assert.Equal("replayed", await Redeem(token));
    }

    [Theory]
    [InlineData("other_credential")]
    [InlineData("other_tool")]
    [InlineData("params_changed")]
    public async Task A_call_that_does_not_match_does_not_spend_the_confirmation(string reason)
    {
        var token = await Issue();

        Assert.Equal(reason, await Redeem(token,
            reason == "other_credential" ? Ai(Guid.NewGuid()) : null,
            reason == "other_tool" ? "empty_trash" : "delete_nodes",
            reason == "params_changed" ? "hash-2" : "hash-1"));

        Assert.Empty(_nonces.Consumed);
        Assert.Null(await Redeem(token));
    }

    [Fact]
    public async Task Signature_and_expiry_are_checked_before_anything_else()
    {
        var token = await Issue();
        var stranger = Ai(Guid.NewGuid());

        Assert.Equal("bad_signature", await Redeem(token + "x", stranger, "empty_trash", "hash-2"));
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal("expired", await Redeem(token, stranger, "empty_trash", "hash-2"));
        Assert.Empty(_nonces.Consumed);
    }

    [Fact]
    public async Task A_grant_is_the_credential_of_an_oauth_session_and_a_person_has_none()
    {
        var grant = Guid.NewGuid();
        var session = new CurrentPrincipal(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(),
            SessionKind.OAuthClient) { GrantId = grant };
        var token = await Subject.IssueAsync(session, "delete_nodes", "hash-1", CancellationToken.None);
        Assert.Contains(token, _protector.Issued.Keys);
        Assert.Equal(grant, _protector.Issued[token].Payload.CredentialId);

        var person = session with { SessionKind = SessionKind.Pwa, GrantId = null };
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Subject.IssueAsync(person, "delete_nodes", "hash-1", CancellationToken.None));
        Assert.Equal("other_credential", await Redeem(token, person));
    }

    private sealed class Fixed : IConfirmationSettings
    {
        public TimeSpan Lifetime => TimeSpan.FromMinutes(5);
    }

    private sealed class FakeProtector : IConfirmationProtector
    {
        public Dictionary<string, UnprotectedConfirmation> Issued { get; } = [];

        public string Protect(ConfirmationPayload payload, TimeSpan lifetime)
        {
            var token = $"token-{Issued.Count}";
            Issued[token] = new UnprotectedConfirmation(payload, payload.IssuedAt + lifetime);
            return token;
        }

        public UnprotectedConfirmation? Unprotect(string token) => Issued.GetValueOrDefault(token);
    }

    private sealed class FakeNonces : IConfirmationNonceStore
    {
        public Dictionary<Guid, DateTimeOffset> Consumed { get; } = [];

        public Task<bool> TryConsumeAsync(Guid jti, Guid credentialId, DateTimeOffset expiresAt, CancellationToken ct) =>
            Task.FromResult(Consumed.TryAdd(jti, expiresAt));

        public Task<int> PurgeExpiredAsync(DateTimeOffset now, CancellationToken ct) => Task.FromResult(0);
    }
}
