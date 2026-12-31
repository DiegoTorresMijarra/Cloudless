using DeviceCloud.Approvals.Application;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using Xunit;
using static DeviceCloud.Unit.Tests.Approvals.ApprovalFixtures;

namespace DeviceCloud.Unit.Tests.Approvals;

public class RequestApprovalTests
{
    private readonly FakeApprovalRepository _repository = new();
    private readonly FakeEvents _events = new();
    private readonly FakeAudit _audit = new();
    private readonly FakeApprovalsSettings _settings = new();
    private readonly FakeTime _time = new(Ten);
    private readonly NoopOperation _noop = new();

    private static readonly CurrentPrincipal Ai =
        new(PrincipalType.Token, Credential, Owner, GlobalRole.User, new TokenScope([], []), SessionId: null, SessionKind: null)
        {
            TokenKind = TokenCredentialKind.Ai,
        };

    private Task<RequestApprovalResult> Ask(string parameters = """{"x":1}""", CurrentPrincipal? principal = null,
        string operation = "test.noop") =>
        new RequestApproval(new ApprovalOperations([_noop]), _repository, new FakeUnitOfWork(), _events, new FakeLabels(), _audit,
                _settings, _time)
            .RequestAsync(principal ?? Ai, operation, Json(parameters), "call-1", CancellationToken.None);

    [Fact]
    public async Task An_ai_token_creates_a_pending_request_audited_and_published()
    {
        var created = Assert.IsType<RequestApprovalResult.Created>(await Ask());

        var request = Assert.Single(_repository.Items);
        Assert.Equal(created.Approval.Id, request.Id);
        Assert.Equal(ApprovalStatus.Pending, request.Status);
        Assert.Equal(Owner, request.OwnerUserId);
        Assert.Equal(RequesterKind.Token, request.RequesterKind);
        Assert.Equal(Credential, request.RequesterCredentialId);
        Assert.Equal("Asistente", request.RequesterLabel);
        Assert.Equal(Ten.AddHours(1), request.ExpiresAt);
        Assert.Equal("call-1", request.McpCallId);
        Assert.Contains("porque", request.AiTextJson);
        Assert.Equal(Ai, Assert.Single(_noop.PreparedBy));

        var record = Assert.Single(_audit.Records);
        Assert.Equal(ApprovalsAuditActions.RequestCreated, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(AuditPrincipal.Token(Credential, Owner), record.Principal);
        Assert.Equal(NoopOperation.Node, record.NodeId);
        Assert.Equal(request.Id.ToString(), record.TargetId?.ToString());
        Assert.Equal(request.ParamsHash, record.Details["paramsHash"]);
        Assert.Equal("test.noop", record.Details["operation"]);
        Assert.Equal("call-1", record.Details["mcpCallId"]);

        Assert.Equal(new ApprovalRequested(request.Id, Owner, "test.noop", Ten.AddHours(1)), Assert.Single(_events.Published));
    }

    [Fact]
    public async Task A_client_grant_creates_a_request_with_the_grant_as_credential()
    {
        var grant = Guid.NewGuid();
        var client = new CurrentPrincipal(PrincipalType.User, Owner, Owner, GlobalRole.User, null, Session, SessionKind.OAuthClient)
        {
            GrantId = grant,
            ClientId = "client-1",
        };

        Assert.IsType<RequestApprovalResult.Created>(await Ask(principal: client));

        var request = Assert.Single(_repository.Items);
        Assert.Equal(RequesterKind.ClientGrant, request.RequesterKind);
        Assert.Equal(grant, request.RequesterCredentialId);
        Assert.Equal("client-1", request.ClientId);
        Assert.Equal(Session, request.RequesterSessionId);
    }

    [Fact]
    public async Task The_same_request_in_another_notation_returns_the_pending_one()
    {
        var created = Assert.IsType<RequestApprovalResult.Created>(await Ask("""{"x":1}"""));
        var existing = Assert.IsType<RequestApprovalResult.Existing>(await Ask("""{"x":1.0}"""));

        Assert.Equal(created.Approval.Id, existing.Approval.Id);
        Assert.Single(_repository.Items);
        Assert.Single(_audit.Records);
        Assert.Single(_events.Published);
    }

    [Fact]
    public async Task The_rejection_of_the_operation_stores_nothing()
    {
        _noop.RejectWith = "node_not_found";

        Assert.Equal(new RequestApprovalResult.Rejected("node_not_found"), await Ask());
        Assert.Empty(_repository.Items);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task Over_the_limit_of_the_credential_the_retry_is_the_nearest_expiry()
    {
        _settings.Current = _settings.Current with { MaxPendingPerCredential = 2 };
        await Ask("""{"x":1}""");
        _time.Now = Ten.AddMinutes(10);
        await Ask("""{"x":2}""");

        var tooMany = Assert.IsType<RequestApprovalResult.TooMany>(await Ask("""{"x":3}"""));

        Assert.Equal(TimeSpan.FromMinutes(50), tooMany.RetryAfter);
        Assert.Equal(2, _repository.Items.Count);
    }

    [Fact]
    public async Task Over_the_limit_of_the_user_no_credential_can_ask()
    {
        _settings.Current = _settings.Current with { MaxPendingPerUser = 1 };
        await Ask();

        Assert.IsType<RequestApprovalResult.TooMany>(await Ask("""{"x":2}""", Ai with { PrincipalId = Guid.NewGuid() }));
    }

    [Fact]
    public async Task An_expired_pending_request_neither_deduplicates_nor_counts()
    {
        _settings.Current = _settings.Current with { MaxPendingPerCredential = 1 };
        var first = Assert.IsType<RequestApprovalResult.Created>(await Ask());
        _time.Now = Ten.AddHours(1);

        var second = Assert.IsType<RequestApprovalResult.Created>(await Ask());

        Assert.NotEqual(first.Approval.Id, second.Approval.Id);
        Assert.Equal(ApprovalStatus.Expired, _repository.Items[0].Status);
        Assert.Contains(new ApprovalExpired(first.Approval.Id, Owner), _events.Published);
    }

    [Fact]
    public async Task An_operation_limit_rejects_with_its_code_without_counting_repeated_or_expired_requests()
    {
        (_noop.MaxPendingPerCredential, _noop.TooManyPendingCode) = (2, "noop_too_many_pending");
        await Ask("""{"x":1}""");
        await Ask("""{"x":2}""");

        Assert.IsType<RequestApprovalResult.Existing>(await Ask("""{"x":1}"""));
        Assert.Equal("noop_too_many_pending", Assert.IsType<RequestApprovalResult.Rejected>(await Ask("""{"x":3}""")).Code);
        Assert.Equal(2, _repository.Items.Count);
        Assert.IsType<RequestApprovalResult.Created>(await Ask("""{"x":3}""", Ai with { PrincipalId = Guid.NewGuid() }));

        _time.Now = Ten.AddHours(1);
        Assert.IsType<RequestApprovalResult.Created>(await Ask("""{"x":4}"""));
    }

    public static TheoryData<CurrentPrincipal, string> NotAiCredentials => new()
    {
        { new CurrentPrincipal(PrincipalType.User, Owner, Owner, GlobalRole.User, null, Session, SessionKind.Pwa), "interactive_session_not_allowed" },
        { new CurrentPrincipal(PrincipalType.Device, Session, Owner, GlobalRole.User, null, Session, SessionKind.Device), "session_kind_not_allowed" },
        { Ai with { TokenKind = TokenCredentialKind.ApiKey }, "token_kind_not_allowed" },
        { Ai with { TokenKind = null }, "token_kind_not_allowed" },
        { new CurrentPrincipal(PrincipalType.User, Owner, Owner, GlobalRole.User, null, Session, SessionKind.OAuthClient), "session_kind_not_allowed" },
        { new CurrentPrincipal(PrincipalType.User, Owner, Owner, GlobalRole.User, null, null, null), "session_kind_not_allowed" },
    };

    [Theory]
    [MemberData(nameof(NotAiCredentials))]
    public async Task Only_ai_credentials_can_ask(CurrentPrincipal principal, string code)
    {
        Assert.Equal(new RequestApprovalResult.Rejected(code), await Ask(principal: principal));
        Assert.Empty(_repository.Items);
        Assert.Empty(_noop.PreparedBy);
    }

    [Fact]
    public async Task An_equal_interrupted_request_of_the_last_day_is_pointed_out()
    {
        var first = Assert.IsType<RequestApprovalResult.Created>(await Ask());
        _repository.Items[0].Approve(Owner, Session, Instance, false, Ten);
        _repository.Items[0].Interrupt(Ten);
        _time.Now = Ten.AddHours(2);

        var again = Assert.IsType<RequestApprovalResult.Created>(await Ask());

        Assert.Equal(first.Approval.Id, again.Approval.SimilarInterruptedId);
    }

    [Fact]
    public async Task An_equal_request_stuck_in_execution_is_pointed_out_as_an_interrupted_one()
    {
        var first = Assert.IsType<RequestApprovalResult.Created>(await Ask());
        _repository.Items[0].Approve(Owner, Session, Instance, false, Ten);

        _time.Now = Ten.AddMinutes(1);
        var soon = Assert.IsType<RequestApprovalResult.Created>(await Ask());
        Assert.Null(soon.Approval.SimilarInterruptedId);

        _repository.Items.Remove(_repository.Items[1]);
        _time.Now = Ten.AddMinutes(3);
        var again = Assert.IsType<RequestApprovalResult.Created>(await Ask());
        Assert.Equal(first.Approval.Id, again.Approval.SimilarInterruptedId);
    }

    [Fact]
    public async Task The_clock_is_read_once_the_owner_is_locked()
    {
        var first = Assert.IsType<RequestApprovalResult.Created>(await Ask());
        // Another request of the owner holds the lock until the pending one is past its expiry.
        _repository.Locking = () => _time.Now = Ten.AddHours(1);

        var again = Assert.IsType<RequestApprovalResult.Created>(await Ask());

        Assert.NotEqual(first.Approval.Id, again.Approval.Id);
        Assert.Equal(ApprovalStatus.Expired, _repository.Items[0].Status);
    }

    [Fact]
    public async Task An_unknown_operation_is_rejected() =>
        Assert.Equal(new RequestApprovalResult.Rejected("unknown_operation"), await Ask(operation: "nada.existe"));

    [Fact]
    public async Task Parameters_without_a_canonical_form_are_an_invalid_request() =>
        Assert.Equal(new RequestApprovalResult.Rejected("invalid_request"), await Ask("""{"x":1,"x":2}"""));

    [Fact]
    public void Two_operations_with_the_same_name_are_refused() =>
        Assert.Throws<InvalidOperationException>(() => new ApprovalOperations([new NoopOperation(), new NoopOperation()]));
}
