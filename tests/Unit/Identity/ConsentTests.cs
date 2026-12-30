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
        public bool Consumed;
        public bool TryConsume(string requestId) { var first = !Consumed; Consumed = true; return first; }
        public void Release(string requestId) => Consumed = false;
        public bool IsConsumed(string requestId) => Consumed;
    }

    private readonly FakeIdentityProvider _provider = new();
    private readonly Tickets _tickets = new();
    private readonly UserId _user = new(Guid.NewGuid());
    private readonly AuthenticatePasswordTests.FakeUsers _users = new();
    private readonly FakeClientGrants _grants = new();
    private readonly FakeAuditLog _audit = new();
    private static readonly Guid Folder = ApproveClientGrantTests.Folder;
    private static readonly ConsentScope Scope = new([Folder.ToString()], ["read"]);

    private DescribeConsent Describe() => new(_provider, _tickets, _users, _grants, null!, null!);

    private GrantConsent Grant() => new(_provider, _tickets,
        new ApproveClientGrant(_grants, _users, new ApproveClientGrantTests.Validator(), new ApproveClientGrantTests.Reads(),
            new ApproveClientGrantTests.Settings(), _audit, TimeProvider.System), _audit, TimeProvider.System, _users,
        new RevokeClientGrant(_grants, _provider, new FakeGrantEvents(), _audit, TimeProvider.System), _grants);

    public ConsentTests()
    {
        _provider.AddThirdParty();
        var account = User.Create(_user, UserName.Create("ana"), "Ana", GlobalRole.User, null, DateTimeOffset.UtcNow);
        account.Activate(DateTimeOffset.UtcNow);
        _users.User = account;
        _tickets.Request = new ConsentRequest(_user, "stamp", new ClientId("third"), "http://127.0.0.1:5000/callback", ["openid", "dc.api"], Query);
    }

    [Fact]
    public async Task Describes_the_pending_request()
    {
        var description = await Describe().ExecuteAsync(_user, "stamp", "rid", Ct);

        Assert.Null(description.ErrorCode);
        Assert.Equal(new ConsentClientView("third", "Claude Desktop", "127.0.0.1:5000", null, description.Client!.RegisteredAt),
            description.Client);
        Assert.Equal(["openid", "dc.api"], description.Scopes);
    }

    [Fact]
    public async Task Describes_the_resource_the_client_asks_for()
    {
        _tickets.Request = _tickets.Request! with { Scopes = ["dc.mcp"], Resource = "https://nube.casa/mcp" };

        var description = await Describe().ExecuteAsync(_user, "stamp", "rid", Ct);

        Assert.Equal("https://nube.casa/mcp", description.Resource);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_answer_resumes_exactly_the_request_that_was_shown(bool approve)
    {
        var result = await Grant().ExecuteAsync(_user, "stamp", "rid", approve, Scope, null, Ct);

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

        var grant = await Grant().ExecuteAsync(user, stamp, id, approve: true, Scope, null, Ct);
        var description = await Describe().ExecuteAsync(user, stamp, id, Ct);

        Assert.Equal("consent_request_invalid", grant.ErrorCode);
        Assert.Null(grant.RedirectUri);
        Assert.Equal("consent_request_invalid", description.ErrorCode);
        Assert.Null(_tickets.Decision);
    }

    [Fact]
    public async Task A_refused_approval_keeps_the_ticket_and_an_accepted_one_consumes_it()
    {
        var refused = await Grant().ExecuteAsync(_user, "stamp", "rid", true, new ConsentScope(null, null), null, Ct);
        var accepted = await Grant().ExecuteAsync(_user, "stamp", "rid", true, Scope, null, Ct);
        var replay = await Grant().ExecuteAsync(_user, "stamp", "rid", true, Scope, null, Ct);

        Assert.Equal(("grant_scope_required", null, "consent_request_invalid"), (refused.ErrorCode, accepted.ErrorCode, replay.ErrorCode));
        Assert.Single(_grants.Stored);
    }

    [Fact]
    public async Task Denying_leaves_the_grant_in_force_untouched()
    {
        var grant = _grants.Seed(_user, new ClientId("third"), DateTimeOffset.UtcNow);

        await Grant().ExecuteAsync(_user, "stamp", "rid", approve: false, Scope with { IfMatch = 1 }, null, Ct);

        Assert.Equal((1, false), (grant.Version, grant.IsRevoked));
        Assert.Same(grant, Assert.Single(_grants.Stored));
        Assert.Equal("identity.consent.denied", Assert.Single(_audit.Records).Action);
    }

    // Review of 0260 (identity.md 15.2)

    [Fact]
    public async Task A_consent_without_the_version_of_the_grant_in_force_is_refused()
    {
        var grant = _grants.Seed(_user, new ClientId("third"), DateTimeOffset.UtcNow);

        var result = await Grant().ExecuteAsync(_user, "stamp", "rid", approve: true, Scope, null, Ct);

        Assert.Equal("grant_version_mismatch", result.ErrorCode);
        Assert.True(grant.RequireOutOfBandApproval);
    }

    [Fact]
    public async Task The_audit_of_a_grant_has_the_granted_scopes_before_and_after()
    {
        var grant = _grants.Seed(_user, new ClientId("third"), DateTimeOffset.UtcNow);

        await Grant().ExecuteAsync(_user, "stamp", "rid", approve: true, Scope with { IfMatch = grant.Version }, null, Ct);

        var details = Assert.Single(_audit.Records).Details;
        Assert.Equal(("dc.mcp", "dc.mcp openid dc.api"),
            (details.GetValueOrDefault("previousGrantedScopes"), details.GetValueOrDefault("grantedScopes")));
    }

    [Fact]
    public async Task A_cancellation_right_after_saving_the_grant_still_leaves_it_audited()
    {
        using var aborted = new CancellationTokenSource();
        _grants.OnSaved = aborted.Cancel;

        await Grant().ExecuteAsync(_user, "stamp", "rid", approve: true, Scope, null, aborted.Token);

        Assert.Equal("identity.client_grant.created", Assert.Single(_audit.Records).Action);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_client_disabled_or_a_user_deactivated_as_the_grant_is_saved_gets_no_answer_and_loses_it(bool disableClient)
    {
        _grants.OnSaved = () =>
        {
            if (disableClient)
                _provider.DisableClientAsync(new ClientId("third"), Ct).GetAwaiter().GetResult();
            else
                _users.User!.Deactivate(new UserId(Guid.NewGuid()), DateTimeOffset.UtcNow);
        };

        var result = await Grant().ExecuteAsync(_user, "stamp", "rid", approve: true, Scope, null, Ct);

        Assert.Equal(("consent_request_invalid", null), (result.ErrorCode, result.RedirectUri));
        Assert.True(Assert.Single(_grants.Stored).IsRevoked);
        Assert.Contains(_audit.Records, r => r.Action == "identity.client_grant.revoked");
    }

    [Fact]
    public async Task An_answered_request_is_no_longer_described()
    {
        await Grant().ExecuteAsync(_user, "stamp", "rid", approve: false, Scope, null, Ct);

        Assert.Equal("consent_request_invalid", (await Describe().ExecuteAsync(_user, "stamp", "rid", Ct)).ErrorCode);
    }

    [Fact]
    public async Task The_redirect_host_is_the_ASCII_domain_and_the_port()
    {
        _tickets.Request = _tickets.Request! with { RedirectUri = "https://b\u00fccher.example:8443/cb" };

        var description = await Describe().ExecuteAsync(_user, "stamp", "rid", Ct);

        Assert.Equal("xn--bcher-kva.example:8443", description.Client!.RedirectHost);
    }
}
