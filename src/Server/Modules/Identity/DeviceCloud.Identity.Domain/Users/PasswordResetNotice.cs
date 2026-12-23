namespace DeviceCloud.Identity.Domain;

/// <summary>
/// Tells a user that somebody else reset their password (identity.md 12.1, issue 0151). It is never deleted:
/// acknowledging only marks it as read.
/// </summary>
public sealed class PasswordResetNotice
{
    public PasswordResetNoticeId Id { get; private set; }
    public UserId UserId { get; private set; }
    public InvitationId InvitationId { get; private set; }
    /// <summary>Who issued the link; null for the out-of-band recovery command of issue 0040.</summary>
    public UserId? IssuedByUserId { get; private set; }
    public DateTimeOffset IssuedAt { get; private set; }
    public DateTimeOffset AcceptedAt { get; private set; }
    public DateTimeOffset? AcknowledgedAt { get; private set; }
    public SessionId? AcknowledgedSessionId { get; private set; }

    private PasswordResetNotice() { }

    /// <summary>The notice for accepting <paramref name="invitation"/>, or null when there is nothing to warn about.</summary>
    public static PasswordResetNotice? For(Invitation invitation, DateTimeOffset acceptedAt) =>
        invitation.Purpose != InvitationPurpose.PasswordReset || invitation.CreatedByUserId == invitation.UserId
            ? null
            : new PasswordResetNotice
            {
                Id = PasswordResetNoticeId.New(),
                UserId = invitation.UserId,
                InvitationId = invitation.Id,
                IssuedByUserId = invitation.CreatedByUserId,
                IssuedAt = invitation.CreatedAt,
                AcceptedAt = acceptedAt,
            };
}
