using System.Text.Json;
using DeviceCloud.Approvals.Application;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Approvals;

/// <summary>Issue 0273: the inbox, its count and the detail (approvals.md sections 5 and 10).</summary>
public sealed class QueryTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 10, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Ana = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Luis = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Root = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private readonly FakeApprovalRepository _repository = new();
    private readonly FakeAudit _audit = new();
    private readonly FakeTime _time = new(Now);
    private readonly NoopOperation _operation = new();
    private readonly FakeIdentity _identity = new();
    private readonly FakeCursors _cursors = new();

    private static CurrentPrincipal Pwa(Guid user, GlobalRole role = GlobalRole.User) =>
        new(PrincipalType.User, user, user, role, null, Guid.NewGuid(), SessionKind.Pwa);

    private ApprovalRequest Add(Guid? owner = null, TimeSpan? age = null, string label = "Asistente",
        string aiText = """[{"label":"Motivo","value":"urgente"}]""")
    {
        var request = ApprovalRequest.Create(new NewApprovalRequest(owner ?? Ana, RequesterKind.Token, Guid.NewGuid(), label,
            "test.noop", ApprovalFixtures.Json("""{"a":1}"""), ApprovalFixtures.Json($$"""[{"id":"{{NoopOperation.Node}}","version":1}]"""),
            [NoopOperation.Node], "Operación de prueba")
        { AiText = ApprovalFixtures.Json(aiText) }, TimeSpan.FromHours(1),
            Now - (age ?? TimeSpan.Zero));
        _repository.Items.Add(request);
        return request;
    }

    [Fact]
    public async Task A_request_stored_with_the_old_object_shape_of_aiText_is_read_as_labelled_entries()
    {
        var request = Add(aiText: """{"jobName":"Fotos\u202E","sourceNames":["a","b"],"other":null}""");

        var detail = (await Get(Pwa(Ana), request.Id)).Value!;

        Assert.Equal(JsonValueKind.Array, detail.AiText!.Value.ValueKind);
        Assert.Equal(["Fotos", "a", "b"], detail.AiText!.Value.EnumerateArray().Select(e => e.GetProperty("value").GetString()!));
        Assert.All(detail.AiText!.Value.EnumerateArray(), e => Assert.Equal("Texto de la IA", e.GetProperty("label").GetString()));
    }

    private Task<ApprovalQueryResult<ApprovalList>> List(CurrentPrincipal who, string? status = null, string? scope = null,
        string? cursor = null) =>
        new ListApprovals(_repository, _identity, _audit, _cursors, _time)
            .ExecuteAsync(who, status, scope, cursor, "10.0.0.1", CancellationToken.None);

    private Task<ApprovalQueryResult<ApprovalDetail>> Get(CurrentPrincipal who, Guid id) =>
        new GetApproval(new ApprovalOperations([_operation]), _repository, _identity, _audit, new FakeApprovalsSettings(), _time)
            .ExecuteAsync(who, id, "10.0.0.1", CancellationToken.None);

    [Fact]
    public async Task The_owner_lists_only_their_own_without_owner_and_counts_the_pending_ones()
    {
        var first = Add(age: TimeSpan.FromMinutes(5));
        var second = Add();
        Add(owner: Luis);
        Add(age: TimeSpan.FromHours(2)); // due, not yet stored as expired

        var list = (await List(Pwa(Ana), status: "pending")).Value;
        var count = await new GetApprovalSummaryCount(_repository, _time).ExecuteAsync(Pwa(Ana), CancellationToken.None);

        Assert.Equal([second.Id, first.Id], list!.Items.Select(x => x.Id));
        Assert.All(list.Items, x => Assert.Equal(("pending", null, "token", "Asistente"), (x.Status, x.Owner, x.Requester.Kind, x.Requester.Label)));
        Assert.Equal(new ApprovalCounts(2, 0), count.Value);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task The_stored_requester_name_is_cleaned_when_it_is_shown()
    {
        var request = Add(label: "Asis\u202Etente\r\nfalso\u200B");

        var item = Assert.Single((await List(Pwa(Ana))).Value!.Items);
        var detail = (await Get(Pwa(Ana), request.Id)).Value!;

        Assert.Equal(("Asistente falso", "Asistente falso"), (item.Requester.Label, detail.Requester.Label));
        Assert.Equal("Asis\u202Etente\r\nfalso\u200B", request.RequesterLabel);
    }

    [Theory]
    [InlineData(GlobalRole.User)]
    [InlineData(GlobalRole.Admin)]
    public async Task Scope_all_needs_the_superadmin(GlobalRole role)
    {
        Add();

        var result = await List(Pwa(Luis, role), scope: "all");

        Assert.Equal("superadmin_required", result.Code);
        Assert.Empty(_repository.Queries);
    }

    [Fact]
    public async Task The_superadmin_lists_everybody_with_the_owner_and_one_aggregated_audit_entry()
    {
        Add();
        Add(owner: Luis, age: TimeSpan.FromMinutes(1));

        var list = (await List(Pwa(Root, GlobalRole.Superadmin), scope: "all")).Value;

        Assert.Equal(["ana", "luis"], list!.Items.Select(x => x.Owner?.UserName));
        var entry = Assert.Single(_audit.Records);
        Assert.Equal((ApprovalsAuditActions.SuperadminAccess, AuditOutcome.Succeeded), (entry.Action, entry.Outcome));
    }

    [Fact]
    public async Task A_decided_request_says_who_decided_it_and_whether_the_superadmin_rejected_it()
    {
        var request = Add();
        FakeApprovalRepository.Set(request, nameof(ApprovalRequest.Status), ApprovalStatus.Rejected);
        FakeApprovalRepository.Set(request, nameof(ApprovalRequest.DecidedByUserId), (Guid?)Root);
        FakeApprovalRepository.Set(request, nameof(ApprovalRequest.DecidedAt), (DateTimeOffset?)Now);
        FakeApprovalRepository.Set(request, nameof(ApprovalRequest.DecidedBySuperadmin), true);

        var item = Assert.Single((await List(Pwa(Ana))).Value!.Items);
        var detail = (await Get(Pwa(Ana), request.Id)).Value;

        Assert.Equal(("rejected", true), (item.Status, item.RejectedBySuperadmin));
        Assert.Equal((true, new ApprovalDecider("root", "root", true)), (detail?.RejectedBySuperadmin, detail?.DecidedBy));
        Assert.Equal((false, false), (detail?.CanDecide, detail?.CanReject));
    }

    [Theory]
    [InlineData("nope", null, null, "invalid_query")]
    [InlineData(null, "yours", null, "invalid_query")]
    [InlineData(null, null, "garbage", "invalid_cursor")]
    public async Task Invalid_parameters_are_rejected(string? status, string? scope, string? cursor, string code) =>
        Assert.Equal(code, (await List(Pwa(Ana), status, scope, cursor)).Code);

    [Fact]
    public async Task A_page_has_a_limit_and_the_protected_cursor_continues_it()
    {
        for (var i = 0; i <= ListApprovals.PageSize; i++)
            Add(age: TimeSpan.FromSeconds(i));

        var first = (await List(Pwa(Ana))).Value!;
        var second = (await List(Pwa(Ana), cursor: first.NextCursor)).Value!;

        Assert.Equal(ListApprovals.PageSize, first.Items.Count);
        Assert.Single(second.Items);
        Assert.Null(second.NextCursor);
        Assert.Equal("invalid_cursor", (await List(Pwa(Luis), cursor: first.NextCursor)).Code);
    }

    [Fact]
    public async Task The_owner_reads_the_detail_with_the_ai_text_apart()
    {
        var request = Add();

        var detail = (await Get(Pwa(Ana), request.Id)).Value;

        Assert.NotNull(detail);
        Assert.Equal((true, true, false, 1, request.ParamsHash, "view-1", "pending"),
            (detail.CanDecide, detail.CanReject, detail.RequiresReauthentication, detail.Version, detail.ParamsHash, detail.ViewHash, detail.Status));
        Assert.DoesNotContain("urgente", detail.Summary);
        Assert.Equal("urgente", detail.AiText?[0].GetProperty("value").GetString());
        Assert.Null(detail.Owner);
        Assert.Empty(_audit.Records);
    }

    [Theory]
    [InlineData(GlobalRole.User)]
    [InlineData(GlobalRole.Admin)]
    public async Task A_foreign_detail_is_not_found(GlobalRole role)
    {
        var request = Add();

        var result = await Get(Pwa(Luis, role), request.Id);

        Assert.Equal(("approval_not_found", null), (result.Code, result.Value));
        Assert.Empty(_operation.DescribedBy);
        var entry = Assert.Single(_audit.Records);
        Assert.Equal((ApprovalsAuditActions.AccessDenied, AuditOutcome.Denied), (entry.Action, entry.Outcome));
    }

    [Fact]
    public async Task The_superadmin_reads_a_foreign_detail_without_being_able_to_approve_and_it_is_audited()
    {
        var request = Add();

        var detail = (await Get(Pwa(Root, GlobalRole.Superadmin), request.Id)).Value;

        Assert.Equal((false, true, "ana"), (detail?.CanDecide, detail?.CanReject, detail?.Owner?.UserName));
        var entry = Assert.Single(_audit.Records);
        Assert.Equal((ApprovalsAuditActions.SuperadminAccess, AuditOutcome.Succeeded), (entry.Action, entry.Outcome));
        Assert.Equal(request.Id, entry.TargetId);
    }

    [Fact]
    public async Task A_due_request_reads_as_expired_and_cannot_be_decided()
    {
        var request = Add(age: TimeSpan.FromMinutes(61));

        var detail = (await Get(Pwa(Ana), request.Id)).Value;

        Assert.Equal(("expired", false, false), (detail?.Status, detail?.CanDecide, detail?.CanReject));
    }

    [Fact]
    public async Task A_session_that_is_not_the_web_application_reads_nothing()
    {
        var request = Add();
        var ai = new CurrentPrincipal(PrincipalType.User, Ana, Ana, GlobalRole.User, null, Guid.NewGuid(), SessionKind.OAuthClient);

        Assert.Equal("interactive_session_required", (await Get(ai, request.Id)).Code);
        Assert.Equal("interactive_session_required", (await List(ai)).Code);
    }

    private sealed class FakeCursors : IApprovalCursorProtector
    {
        public string Protect(Guid userId, string query, string position) => $"{userId}|{query}|{position}";

        public string? Unprotect(Guid userId, string query, string cursor) =>
            cursor.StartsWith($"{userId}|{query}|", StringComparison.Ordinal) ? cursor[$"{userId}|{query}|".Length..] : null;
    }

    private sealed class FakeIdentity : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct)
        {
            var name = userId == Ana ? "ana" : userId == Luis ? "luis" : "root";
            return Task.FromResult<IdentityUserSummary?>(new IdentityUserSummary(userId, name, name, GlobalRole.User,
                IdentityUserStatus.Active, null));
        }

        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
    }
}
