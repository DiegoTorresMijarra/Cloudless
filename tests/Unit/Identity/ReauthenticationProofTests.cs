using DeviceCloud.Identity.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0303: the rules of a proof of reauthentication (ADR-0017, domain layer).</summary>
public sealed class ReauthenticationProofTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private static readonly UserId User = UserId.New();
    private static readonly SessionId Session = SessionId.New();
    private static readonly Guid Target = Guid.NewGuid();
    private const string Purpose = ReauthenticationProof.ApprovalPurpose;

    private static ReauthenticationProof Proof() =>
        ReauthenticationProof.Issue(User, Session, Purpose, Target, SecretHash.FromBytes(new byte[32]), Now, Lifetime);

    [Fact]
    public void A_proof_expires_after_its_lifetime()
    {
        var proof = Proof();

        Assert.Equal(Now + Lifetime, proof.ExpiresAt);
        Assert.Null(proof.RejectionFor(User, Session, Purpose, Target, Now + Lifetime - TimeSpan.FromSeconds(1)));
        Assert.Equal(ReauthenticationRejection.Expired, proof.RejectionFor(User, Session, Purpose, Target, Now + Lifetime));
    }

    [Fact]
    public void A_proof_only_serves_its_user_and_Session()
    {
        var proof = Proof();

        Assert.Equal(ReauthenticationRejection.OtherSession, proof.RejectionFor(UserId.New(), Session, Purpose, Target, Now));
        Assert.Equal(ReauthenticationRejection.OtherSession, proof.RejectionFor(User, SessionId.New(), Purpose, Target, Now));
        Assert.Equal(ReauthenticationRejection.OtherSession, proof.RejectionFor(User, null, Purpose, Target, Now));
    }

    [Fact]
    public void A_proof_only_serves_its_purpose_and_object()
    {
        var proof = Proof();

        Assert.Equal(ReauthenticationRejection.OtherTarget, proof.RejectionFor(User, Session, "other", Target, Now));
        Assert.Equal(ReauthenticationRejection.OtherTarget, proof.RejectionFor(User, Session, Purpose, Guid.NewGuid(), Now));
    }

    [Fact]
    public void A_proof_is_used_once()
    {
        var proof = Proof();

        Assert.Null(proof.Consume(User, Session, Purpose, Target, Now));
        Assert.Equal(Now, proof.ConsumedAt);
        Assert.Equal(ReauthenticationRejection.Consumed, proof.Consume(User, Session, Purpose, Target, Now));
    }

    [Fact]
    public void A_rejected_use_does_not_consume_the_proof()
    {
        var proof = Proof();

        Assert.Equal(ReauthenticationRejection.OtherTarget, proof.Consume(User, Session, Purpose, Guid.NewGuid(), Now));
        Assert.Null(proof.ConsumedAt);
    }
}
