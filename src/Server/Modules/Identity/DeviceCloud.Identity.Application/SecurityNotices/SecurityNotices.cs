using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Ports;

#pragma warning disable CS9113 // skeleton

namespace DeviceCloud.Identity.Application.SecurityNotices;

public sealed record NoticeIssuer(Guid Id, string UserName, string DisplayName);

public sealed record SecurityNotice(Guid Id, string Kind, NoticeIssuer? IssuedBy, DateTimeOffset IssuedAt, DateTimeOffset AcceptedAt);

public sealed record PasswordResetEntry(NoticeIssuer? IssuedBy, DateTimeOffset IssuedAt, DateTimeOffset AcceptedAt, DateTimeOffset? AcknowledgedAt);

public sealed record SecurityActivity(DateTimeOffset? PasswordChangedAt, IReadOnlyList<PasswordResetEntry> Resets);

/// <summary>Use case <c>ListSecurityNotices</c> (identity.md 12.1): the unread notices of the signed-in user.</summary>
public sealed class ListSecurityNotices(IPasswordResetNoticeRepository notices, IUserRepository users)
{
    public Task<IReadOnlyList<SecurityNotice>> ExecuteAsync(Guid userId, CancellationToken ct) => Task.FromResult<IReadOnlyList<SecurityNotice>>([]);
}

/// <summary>Use case <c>AcknowledgeSecurityNotice</c>: marks a notice as read, once; repeating it changes nothing.</summary>
public sealed class AcknowledgeSecurityNotice(IPasswordResetNoticeRepository notices, IAuditLog audit, TimeProvider clock)
{
    /// <summary>Null on success, or the error code.</summary>
    public Task<string?> ExecuteAsync(Guid userId, Guid? sessionId, Guid noticeId, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult<string?>(null);
}

/// <summary>Use case <c>GetSecurityActivity</c>: the last password change and the resets of the last year.</summary>
public sealed class GetSecurityActivity(IPasswordResetNoticeRepository notices, IUserRepository users, TimeProvider clock)
{
    public Task<SecurityActivity> ExecuteAsync(Guid userId, CancellationToken ct) => Task.FromResult(new SecurityActivity(null, []));
}
