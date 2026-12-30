using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0032: the consent answer is bound to the user and to the request that was shown.</summary>
public sealed class ConsentTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private const string Query = "client_id=third&scope=openid%20dc.api&state=x";

    private sealed class Tickets : IConsentTickets
    {
        public ConsentRequest? Request;
        public ConsentDecision? Decision;
        public string IssueRequest(ConsentRequest request) { Request = request; return "rid"; }
        public ConsentRequest? ReadRequest(string? requestId) => requestId == "rid" ? Request : null;
        public string IssueDecision(ConsentDecision decision) { Decision = decision; return "tok"; }
        public ConsentDecision? ReadDecision(string? token) => token == "tok" ? Decision : null;
    }

    private readonly FakeIdentityProvider _provider = new();
    private readonly Tickets _tickets = new();
    private readonly UserId _user = new(Guid.NewGuid());

    public ConsentTests()
    {
        _provider.AddThirdParty();
        _tickets.Request = new ConsentRequest(_user, "stamp", new ClientId("third"), "http://127.0.0.1:5000/callback", ["openid", "dc.api"], Query);
    }

    [Fact]
    public async Task Describes_the_pending_request()
    {
        var description = await new DescribeConsent(_provider, _tickets).ExecuteAsync(_user, "stamp", "rid", Ct);

        Assert.Null(description.ErrorCode);
        Assert.Equal(new ConsentClientView("third", "Claude Desktop", "127.0.0.1:5000"), description.Client);
        Assert.Equal(["openid", "dc.api"], description.Scopes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_answer_resumes_exactly_the_request_that_was_shown(bool approve)
    {
        var result = await new GrantConsent(_provider, _tickets).ExecuteAsync(_user, "stamp", "rid", approve, Ct);

        Assert.Null(result.ErrorCode);
        Assert.Equal($"/connect/authorize?{Query}&dc_consent=tok", result.RedirectUri);
        Assert.Equal(new ConsentDecision(_user, ConsentDecision.HashOf(Query), approve), _tickets.Decision);
    }

    [Theory]
    [InlineData("other_ticket")]
    [InlineData("other_user")]
    [InlineData("other_stamp")]
    [InlineData("disabled_client")]
    public async Task A_request_that_is_not_the_users_pending_one_is_refused(string variant)
    {
        if (variant == "disabled_client") await _provider.DisableClientAsync(new ClientId("third"), Ct);
        var user = variant == "other_user" ? new UserId(Guid.NewGuid()) : _user;
        var stamp = variant == "other_stamp" ? "new" : "stamp";
        var id = variant == "other_ticket" ? "forged" : "rid";

        var grant = await new GrantConsent(_provider, _tickets).ExecuteAsync(user, stamp, id, approve: true, Ct);
        var description = await new DescribeConsent(_provider, _tickets).ExecuteAsync(user, stamp, id, Ct);

        Assert.Equal("consent_request_invalid", grant.ErrorCode);
        Assert.Null(grant.RedirectUri);
        Assert.Equal("consent_request_invalid", description.ErrorCode);
        Assert.Null(_tickets.Decision);
    }
}
