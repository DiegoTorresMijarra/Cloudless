namespace DeviceCloud.Storage.Domain;

/// <summary>Who holds a reservation (storage.md 2.7). Only the Execution of a Backup holds one in E4.</summary>
public enum ReservationHolderKind
{
    BackupRun,
}

/// <summary>The holder of a reservation: at most one reservation per (kind, id).</summary>
public readonly record struct ReservationHolder(ReservationHolderKind Kind, Guid Id);

public enum ReservationState
{
    Active,
    Released,
}

public enum ReservationReleaseReason
{
    Completed,
    Expired,
    SpaceDeleted,
    Reconciled,
}

/// <summary>Result of changing a reservation: <see cref="NotActive"/> means it was already released and nothing changed.</summary>
public enum ReservationOutcome
{
    Applied,
    NotActive,
}

/// <summary>
/// Quota reserved for an Execution of a Backup in a Space and for the user that uploads (storage.md 2.7). The invariants are
/// <c>0 &lt;= RemainingBytes &lt;= ReservedBytes</c>; a released reservation is never consumed or extended.
/// </summary>
public sealed class QuotaReservation
{
    public QuotaReservation(QuotaReservationId id, ReservationHolder holder, SpaceId spaceId, UserId userId, long reservedBytes, long remainingBytes,
        ReservationState state, DateTimeOffset createdAt, DateTimeOffset expiresAt, DateTimeOffset? releasedAt, ReservationReleaseReason? releaseReason)
    {
        Id = id;
        Holder = holder;
        SpaceId = spaceId;
        UserId = userId;
        ReservedBytes = reservedBytes;
        RemainingBytes = remainingBytes;
        State = state;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        ReleasedAt = releasedAt;
        ReleaseReason = releaseReason;
    }

    public QuotaReservationId Id { get; }
    public ReservationHolder Holder { get; }
    public SpaceId SpaceId { get; }
    public UserId UserId { get; }
    public long ReservedBytes { get; }
    public long RemainingBytes { get; private set; }
    public ReservationState State { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? ReleasedAt { get; private set; }
    public ReservationReleaseReason? ReleaseReason { get; private set; }

    public bool IsActive => State == ReservationState.Active;

    public static QuotaReservation Create(ReservationHolder holder, SpaceId spaceId, UserId userId, long bytes, DateTimeOffset createdAt, DateTimeOffset expiresAt)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        return new QuotaReservation(QuotaReservationId.New(), holder, spaceId, userId, bytes, bytes, ReservationState.Active, createdAt, expiresAt, null, null);
    }

    /// <summary>Takes at most <see cref="RemainingBytes"/> of the <paramref name="requested"/> bytes.</summary>
    public ReservationOutcome TryConsume(long requested, out long consumed)
    {
        consumed = 0;
        if (!IsActive)
            return ReservationOutcome.NotActive;
        consumed = Math.Clamp(requested, 0, RemainingBytes);
        RemainingBytes -= consumed;
        return ReservationOutcome.Applied;
    }

    /// <summary>Releases what remains. Idempotent: returns the bytes released, 0 if it was not <see cref="ReservationState.Active"/>.</summary>
    public long Release(ReservationReleaseReason reason, DateTimeOffset at)
    {
        if (!IsActive)
            return 0;
        var released = RemainingBytes;
        RemainingBytes = 0;
        State = ReservationState.Released;
        ReleasedAt = at;
        ReleaseReason = reason;
        return released;
    }

    /// <summary>Moves <see cref="ExpiresAt"/> forward, never backwards.</summary>
    public ReservationOutcome Extend(DateTimeOffset expiresAt)
    {
        if (!IsActive)
            return ReservationOutcome.NotActive;
        if (expiresAt > ExpiresAt)
            ExpiresAt = expiresAt;
        return ReservationOutcome.Applied;
    }
}
