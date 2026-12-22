using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.SecurityNotices;

public sealed record NoticeIssuer(Guid Id, string UserName, string DisplayName);

public sealed record SecurityNotice(Guid Id, string Kind, NoticeIssuer? IssuedBy, DateTimeOffset IssuedAt, DateTimeOffset AcceptedAt);

public sealed record PasswordResetEntry(NoticeIssuer? IssuedBy, DateTimeOffset IssuedAt, DateTimeOffset AcceptedAt, DateTimeOffset? AcknowledgedAt);

public sealed record SecurityActivity(DateTimeOffset? PasswordChangedAt, IReadOnlyList<PasswordResetEntry> Resets);

/// <summary>Names of the users who issued resets; a deactivated issuer is still named.</summary>
internal static class NoticeIssuers
{
    public static async Task<IReadOnlyDictionary<UserId, NoticeIssuer>> LoadAsync(IUserRepository users,
        IEnumerable<PasswordResetNotice> notices, CancellationToken ct)
    {
        var issuers = new Dictionary<UserId, NoticeIssuer>();
        foreach (var id in notices.Select(n => n.IssuedByUserId).OfType<UserId>().Distinct())
        {
            if (await users.GetAsync(id, ct) is { } user)
                issuers[id] = new NoticeIssuer(user.Id.Value, user.UserName.Value, user.DisplayName);
        }

        return issuers;
    }

    public static NoticeIssuer? Of(this IReadOnlyDictionary<UserId, NoticeIssuer> issuers, PasswordResetNotice notice) =>
        notice.IssuedByUserId is { } id ? issuers.GetValueOrDefault(id) : null;
}

/// <summary>Use case <c>ListSecurityNotices</c> (identity.md 12.1): the unread notices of the signed-in user.</summary>
public sealed class ListSecurityNotices(IPasswordResetNoticeRepository notices, IUserRepository users)
{
    public const string PasswordResetByAdmin = "password_reset_by_admin";

    public async Task<IReadOnlyList<SecurityNotice>> ExecuteAsync(Guid userId, CancellationToken ct)
    {
        var unread = await notices.ListUnacknowledgedAsync(new UserId(userId), ct);
        var issuers = await NoticeIssuers.LoadAsync(users, unread, ct);
        return [.. unread.Select(n => new SecurityNotice(n.Id.Value, PasswordResetByAdmin, issuers.Of(n), n.IssuedAt, n.AcceptedAt))];
    }
}

/// <summary>Use case <c>AcknowledgeSecurityNotice</c>: marks a notice as read, once; repeating it changes nothing.</summary>
public sealed class AcknowledgeSecurityNotice(IPasswordResetNoticeRepository notices, IAuditLog audit, TimeProvider clock)
{
    /// <summary>Null on success, or the error code.</summary>
    public async Task<string?> ExecuteAsync(Guid userId, Guid? sessionId, Guid noticeId, string? sourceAddress, CancellationToken ct)
    {
        var id = new PasswordResetNoticeId(noticeId);
        if (await notices.FindAsync(id, ct) is not { } notice || notice.UserId.Value != userId)
            return IdentityErrorCodes.NoticeNotFound;

        var now = clock.GetUtcNow();
        // Only the caller that changes the row audits it, so repeated and concurrent calls leave one entry.
        if (await notices.TryAcknowledgeAsync(id, now, sessionId is { } session ? new SessionId(session) : null, ct))
            await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.User(userId), IdentityAuditActions.SecurityNoticeAcknowledged,
                AuditOutcome.Succeeded, null, userId, new Dictionary<string, string> { ["noticeId"] = noticeId.ToString() }, sourceAddress), ct);
        return null;
    }
}

/// <summary>Use case <c>GetSecurityActivity</c>: the last password change and the resets of the last year.</summary>
public sealed class GetSecurityActivity(IPasswordResetNoticeRepository notices, IUserRepository users, TimeProvider clock)
{
    private static readonly TimeSpan History = TimeSpan.FromDays(365);
    private const int MaxResets = 20;

    public async Task<SecurityActivity> ExecuteAsync(Guid userId, CancellationToken ct)
    {
        var id = new UserId(userId);
        var credential = await users.GetPasswordCredentialAsync(id, ct);
        var resets = await notices.ListRecentAsync(id, clock.GetUtcNow() - History, MaxResets, ct);
        var issuers = await NoticeIssuers.LoadAsync(users, resets, ct);
        return new SecurityActivity(credential?.ChangedAt,
            [.. resets.Select(n => new PasswordResetEntry(issuers.Of(n), n.IssuedAt, n.AcceptedAt, n.AcknowledgedAt))]);
    }
}
