using DeviceCloud.Approvals.Application;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Identity.Contracts;
using Xunit;
using static DeviceCloud.Unit.Tests.Approvals.ApprovalFixtures;

namespace DeviceCloud.Unit.Tests.Approvals;

/// <summary>Issue 0286: what a credential reads and withdraws of its own requests.</summary>
public sealed class RequesterTests
{
    private static readonly Guid Grant = Guid.NewGuid();

    private readonly FakeApprovalRepository _repository = new();
    private readonly FakeAudit _audit = new();
    private readonly FakeTime _time = new(Ten);

    private static CurrentPrincipal Token(Guid id) =>
        new(PrincipalType.Token, id, Owner, GlobalRole.User, null, null, null) { TokenKind = TokenCredentialKind.Ai };

    private static CurrentPrincipal Connection(Guid session) =>
        new(PrincipalType.User, Owner, Owner, GlobalRole.User, null, session, SessionKind.OAuthClient) { GrantId = Grant, ClientId = "cli-ia" };

    private ApprovalRequest Add(RequesterKind kind = RequesterKind.Token, Guid? credential = null)
    {
        var request = ApprovalRequest.Create(Draft() with { RequesterKind = kind, RequesterCredentialId = credential ?? Credential },
            Lifetime, Ten);
        _repository.Items.Add(request);
        return request;
    }

    private Task<ApprovalQueryResult<RequesterApproval>> GetAsync(CurrentPrincipal principal, Guid id) =>
        new GetApprovalForRequester(_repository, _audit, _time).ExecuteAsync(principal, id, CancellationToken.None);

    private Task<string?> CancelAsync(CurrentPrincipal principal, Guid id) =>
        new CancelApproval(_repository, _audit, _time).ExecuteAsync(principal, id, CancellationToken.None);

    [Fact]
    public async Task The_requester_does_not_receive_what_the_result_marks_as_withheld()
    {
        var request = Add();
        var session = Guid.NewGuid();
        var instance = Guid.NewGuid();
        request.Approve(request.OwnerUserId, session, instance, reauthenticated: false, Ten);
        request.Succeed(instance, ApprovalFixtures.Json("""{"id":"x","nodeCount":3,"withheldFromRequester":["nodeCount"]}"""), Ten);

        var read = await GetAsync(Token(Credential), request.Id);

        Assert.Equal("""{"id":"x"}""", read.Value!.Result?.GetRawText());
    }

    [Fact]
    public async Task Another_session_of_the_same_grant_reads_the_request()
    {
        var request = Add(RequesterKind.ClientGrant, Grant);

        var read = await GetAsync(Connection(Guid.NewGuid()), request.Id);

        Assert.Null(read.Code);
        Assert.Equal("pending", read.Value!.Status);
    }

    [Theory]
    [InlineData(RequesterKind.Token, false)]
    [InlineData(RequesterKind.ClientGrant, true)]
    public async Task Another_credential_of_the_same_user_does_not_find_it(RequesterKind kind, bool sameId)
    {
        var request = Add(kind);
        var other = Token(sameId ? Credential : Guid.NewGuid());

        Assert.Equal("approval_not_found", (await GetAsync(other, request.Id)).Code);
        Assert.Equal("approval_not_found", await CancelAsync(other, request.Id));

        Assert.Equal(ApprovalStatus.Pending, request.Status);
        Assert.All(_audit.Records, x => Assert.Equal(("approvals.access.denied", "Denied"), (x.Action, x.Outcome.ToString())));
        Assert.Equal(2, _audit.Records.Count);
    }

    [Fact]
    public async Task An_unknown_id_is_not_found()
    {
        Assert.Equal("approval_not_found", (await GetAsync(Token(Credential), Guid.NewGuid())).Code);
        Assert.Equal("approval_not_found", await CancelAsync(Token(Credential), Guid.NewGuid()));
    }

    [Fact]
    public async Task A_due_request_reads_as_expired_and_cannot_be_cancelled()
    {
        var request = Add();
        _time.Now = Ten + Lifetime + TimeSpan.FromSeconds(1);

        Assert.Equal("expired", (await GetAsync(Token(Credential), request.Id)).Value!.Status);
        Assert.Equal("approval_not_pending", await CancelAsync(Token(Credential), request.Id));
    }

    [Fact]
    public async Task Cancelling_leaves_it_cancelled_and_audited()
    {
        var request = Add();

        Assert.Null(await CancelAsync(Token(Credential), request.Id));

        Assert.Equal(ApprovalStatus.Cancelled, _repository.Items.Single().Status);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(("approvals.request.cancelled", "Succeeded"), (record.Action, record.Outcome.ToString()));
    }
}
