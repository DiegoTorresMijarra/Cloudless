using DeviceCloud.Approvals.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using static DeviceCloud.Unit.Tests.Approvals.ApprovalFixtures;

namespace DeviceCloud.Unit.Tests.Approvals;

/// <summary>Issue 0269: state machine and expiry of approval requests (approvals.md section 2.2).</summary>
public class ApprovalRequestTests
{
    public enum Act { Approve, Reject, Cancel, Expire, Succeed, Fail, Interrupt }

    private static readonly (ApprovalStatus From, Act Act, ApprovalStatus To)[] Allowed =
    [
        (ApprovalStatus.Pending, Act.Approve, ApprovalStatus.Executing),
        (ApprovalStatus.Pending, Act.Reject, ApprovalStatus.Rejected),
        (ApprovalStatus.Pending, Act.Cancel, ApprovalStatus.Cancelled),
        (ApprovalStatus.Pending, Act.Expire, ApprovalStatus.Expired),
        (ApprovalStatus.Executing, Act.Succeed, ApprovalStatus.Succeeded),
        (ApprovalStatus.Executing, Act.Fail, ApprovalStatus.Failed),
        (ApprovalStatus.Executing, Act.Interrupt, ApprovalStatus.Interrupted),
        (ApprovalStatus.Interrupted, Act.Succeed, ApprovalStatus.Succeeded),
        (ApprovalStatus.Interrupted, Act.Fail, ApprovalStatus.Failed),
    ];

    public static TheoryData<ApprovalStatus, Act> Table()
    {
        var data = new TheoryData<ApprovalStatus, Act>();
        foreach (var status in Enum.GetValues<ApprovalStatus>())
            foreach (var act in Enum.GetValues<Act>())
                data.Add(status, act);
        return data;
    }

    private static ApprovalTransition Apply(ApprovalRequest request, Act act, DateTimeOffset at) => act switch
    {
        Act.Approve => request.Approve(Owner, Session, Instance, false, at),
        Act.Reject => request.Reject(Owner, Session, at),
        Act.Cancel => request.Cancel(null, at),
        Act.Expire => request.Expire(at),
        Act.Succeed => request.Succeed(Instance, null, at),
        Act.Fail => request.Fail(Instance, "busy", null, at),
        _ => request.Interrupt(at),
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void Only_the_transitions_of_the_table_are_allowed(ApprovalStatus from, Act act)
    {
        var request = In(from);
        Assert.Equal(from, request.Status);
        var version = request.Version;
        // Expire needs a due request; every other act happens before the deadline.
        var at = act == Act.Expire ? Ten + Lifetime : Ten.AddMinutes(40);

        var rule = Allowed.Where(a => a.From == from && a.Act == act).ToArray();
        if (rule.Length == 1)
        {
            var transition = Apply(request, act, at);
            Assert.Equal(rule[0].To, request.Status);
            Assert.Equal(from, transition.From);
            Assert.Equal(rule[0].To, transition.To);
            Assert.Equal(version + 1, request.Version);
        }
        else
        {
            Assert.ThrowsAny<Exception>(() => Apply(request, act, at));
            Assert.Equal(from, request.Status);
            Assert.Equal(version, request.Version);
        }
    }

    [Fact]
    public void A_new_request_is_pending_in_version_1_and_expires_one_lifetime_later()
    {
        var request = Pending();

        Assert.NotEqual(Guid.Empty, request.Id);
        Assert.Equal(7, request.Id.Version);
        Assert.Equal(ApprovalStatus.Pending, request.Status);
        Assert.Equal(1, request.Version);
        Assert.Equal(Ten, request.CreatedAt);
        Assert.Equal(Ten.AddHours(1), request.ExpiresAt);
        Assert.Equal(Owner, request.OwnerUserId);
        Assert.Equal("""{"nodeId":"n1"}""", request.ParamsJson);
        Assert.Equal(CanonicalJson.Hash(request.ParamsJson), request.ParamsHash);
        Assert.Equal(64, request.ParamsHash.Length);
    }

    [Fact]
    public void Approval_at_10_30_executes_and_records_who_decided_and_where()
    {
        var request = Pending();

        request.Approve(Owner, Session, Instance, true, Ten.AddMinutes(30));

        Assert.Equal(ApprovalStatus.Executing, request.Status);
        Assert.Equal(Ten.AddMinutes(30), request.DecidedAt);
        Assert.Equal(Owner, request.DecidedByUserId);
        Assert.Equal(Session, request.DecidedSessionId);
        Assert.Equal(Ten.AddMinutes(30), request.ExecutingSince);
        Assert.Equal(Instance, request.ExecutingInstanceId);
        Assert.True(request.Reauthenticated);
        Assert.Null(request.FinishedAt);
    }

    [Fact]
    public void A_rejection_by_someone_else_than_the_owner_is_flagged()
    {
        var own = Pending();
        own.Reject(Owner, Session, Ten);
        var other = Pending();
        other.Reject(Guid.NewGuid(), Session, Ten);

        Assert.False(own.DecidedBySuperadmin);
        Assert.True(other.DecidedBySuperadmin);
    }

    [Theory]
    [InlineData(Act.Approve)]
    [InlineData(Act.Reject)]
    [InlineData(Act.Cancel)]
    public void A_rejected_request_throws_not_pending_and_does_not_change(Act act)
    {
        var request = In(ApprovalStatus.Rejected);
        var version = request.Version;

        Assert.Throws<ApprovalNotPendingException>(() => Apply(request, act, Ten.AddMinutes(40)));

        Assert.Equal(ApprovalStatus.Rejected, request.Status);
        Assert.Equal(version, request.Version);
    }

    [Theory]
    [InlineData(Act.Approve)]
    [InlineData(Act.Reject)]
    [InlineData(Act.Cancel)]
    public void A_decision_at_11_00_01_throws_expired_and_leaves_the_request_expired(Act act)
    {
        var time = new FakeTimeProvider(Ten);
        var request = ApprovalRequest.Create(Draft(), Lifetime, time.GetUtcNow());
        time.Advance(Lifetime + TimeSpan.FromSeconds(1));

        var error = Assert.Throws<ApprovalExpiredException>(() => Apply(request, act, time.GetUtcNow()));

        Assert.Equal(ApprovalStatus.Expired, request.Status);
        Assert.Equal(ApprovalStatus.Expired, error.Transition?.To);
        Assert.Equal(2, request.Version);
        Assert.Null(request.DecidedByUserId);
    }

    [Fact]
    public void Expiry_is_exact_at_the_boundary()
    {
        var request = Pending();
        var deadline = Ten + Lifetime;

        Assert.False(request.IsExpired(deadline.AddTicks(-1)));
        Assert.True(request.IsExpired(deadline));
        Assert.ThrowsAny<Exception>(() => request.Expire(deadline.AddTicks(-1)));
        Assert.Equal(ApprovalStatus.Pending, request.Status);
        Assert.Throws<ApprovalExpiredException>(() => request.Approve(Owner, Session, Instance, false, deadline));

        var other = Pending();
        other.Approve(Owner, Session, Instance, false, deadline.AddTicks(-1));
        Assert.Equal(ApprovalStatus.Executing, other.Status);
    }

    [Fact]
    public void A_decision_on_an_already_expired_request_still_says_expired()
    {
        var request = In(ApprovalStatus.Expired);

        var error = Assert.Throws<ApprovalExpiredException>(
            () => request.Approve(Owner, Session, Instance, false, Ten.AddHours(2)));

        Assert.Null(error.Transition);
    }

    [Fact]
    public void A_late_result_of_an_interrupted_execution_is_accepted()
    {
        var request = In(ApprovalStatus.Interrupted);
        Assert.Equal(ApprovalStatus.Interrupted, request.Status);

        request.Succeed(Instance, Json("""{"ok":true}"""), Ten.AddMinutes(50));

        Assert.Equal(ApprovalStatus.Succeeded, request.Status);
        Assert.Equal("""{"ok":true}""", request.ResultJson);
        Assert.Equal(Ten.AddMinutes(50), request.FinishedAt);
        Assert.ThrowsAny<Exception>(() => In(ApprovalStatus.Rejected).Succeed(Instance, null, Ten.AddMinutes(50)));
    }

    [Fact]
    public void The_result_is_kept_as_canonical_JSON()
    {
        var request = In(ApprovalStatus.Executing);

        var transition = request.Succeed(Instance, Json("""{ "b": 1.0, "a": "x" }"""), Ten.AddMinutes(50));

        Assert.Equal("""{"a":"x","b":1}""", request.ResultJson);
        Assert.Equal(request.ResultJson, transition.ResultJson);
        Assert.Equal(Instance, transition.ExecutingInstanceId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_result_without_a_canonical_form_fails_in_the_domain_and_changes_nothing(bool failed)
    {
        var request = In(ApprovalStatus.Executing);
        var result = Json("""{"a":1,"a":2}""");

        Assert.Throws<CanonicalJsonException>(() => failed
            ? request.Fail(Instance, "busy", result, Ten.AddMinutes(50))
            : request.Succeed(Instance, result, Ten.AddMinutes(50)));

        Assert.Equal((ApprovalStatus.Executing, null), (request.Status, request.ResultJson));
    }

    [Theory]
    [InlineData(ApprovalStatus.Executing)]
    [InlineData(ApprovalStatus.Interrupted)]
    public void A_result_of_another_process_instance_is_not_accepted(ApprovalStatus status)
    {
        var request = In(status);

        Assert.ThrowsAny<Exception>(() => request.Succeed(Guid.NewGuid(), null, Ten.AddMinutes(50)));

        Assert.Equal(status, request.Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Failed_without_a_code_is_rejected(string? code)
    {
        var request = In(ApprovalStatus.Executing);

        Assert.ThrowsAny<ArgumentException>(() => request.Fail(Instance, code!, null, Ten.AddMinutes(40)));

        Assert.Equal(ApprovalStatus.Executing, request.Status);
    }

    [Fact]
    public void Failed_keeps_its_code_and_Cancelled_keeps_its_reason()
    {
        Assert.Equal("busy", In(ApprovalStatus.Failed).FailureCode);
        var revoked = Pending();
        revoked.Cancel(ApprovalErrorCodes.RequesterRevoked, Ten);
        Assert.Equal("requester_revoked", revoked.FailureCode);
        Assert.Equal(Ten, revoked.FinishedAt);
    }

    [Fact]
    public void Target_fingerprints_compare_by_value_regardless_of_key_order()
    {
        var request = Pending();

        Assert.Equal(TargetFingerprint.From(Json("""[{"version":3.0,"id":"n1"}]""")), request.Targets);
        Assert.NotEqual(TargetFingerprint.From(Json("""[{"id":"n1","version":4}]""")), request.Targets);
    }
}
