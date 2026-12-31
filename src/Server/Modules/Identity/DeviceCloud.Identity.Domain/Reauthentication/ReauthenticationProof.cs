namespace DeviceCloud.Identity.Domain;

/// <summary>Why a proof of reauthentication is not accepted (identity.md 15.10).</summary>
public enum ReauthenticationRejection
{
    Unknown,
    Expired,
    Consumed,
    OtherSession,
    OtherTarget,
}

/// <summary>
/// Single-use, short-lived proof that the user typed the password again (ADR-0037). It is bound to the user, the Session, a purpose and
/// the object it was asked for; only the hash of the secret is stored.
/// </summary>
public sealed class ReauthenticationProof
{
    public const string ApprovalPurpose = "approval";

    public Guid Id { get; private set; }
    public UserId UserId { get; private set; }
    public SessionId SessionId { get; private set; }
    public string Purpose { get; private set; } = "";
    public Guid TargetId { get; private set; }
    public SecretHash ProofHash { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? ConsumedAt { get; private set; }

    private ReauthenticationProof() { }

    public static ReauthenticationProof Issue(UserId userId, SessionId sessionId, string purpose, Guid targetId, SecretHash proofHash,
        DateTimeOffset now, TimeSpan lifetime)
    {
        if (lifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lifetime));
        return new ReauthenticationProof
        {
            Id = Guid.CreateVersion7(), UserId = userId, SessionId = sessionId, Purpose = purpose, TargetId = targetId, ProofHash = proofHash,
            CreatedAt = now, ExpiresAt = now + lifetime,
        };
    }

    /// <summary>Why this proof cannot be used here and now; null when it can.</summary>
    public ReauthenticationRejection? RejectionFor(UserId userId, SessionId? sessionId, string purpose, Guid targetId, DateTimeOffset now)
    {
        if (ConsumedAt is not null) return ReauthenticationRejection.Consumed;
        if (now >= ExpiresAt) return ReauthenticationRejection.Expired;
        if (userId != UserId || sessionId != SessionId) return ReauthenticationRejection.OtherSession;
        if (purpose != Purpose || targetId != TargetId) return ReauthenticationRejection.OtherTarget;
        return null;
    }

    /// <summary>Marks the proof used if it is accepted; returns the rejection otherwise, leaving it untouched.</summary>
    public ReauthenticationRejection? Consume(UserId userId, SessionId? sessionId, string purpose, Guid targetId, DateTimeOffset now)
    {
        var rejection = RejectionFor(userId, sessionId, purpose, targetId, now);
        if (rejection is null) ConsumedAt = now;
        return rejection;
    }
}
